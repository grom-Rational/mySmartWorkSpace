<#
.SYNOPSIS
  Publishes a mySmartWorkSpace setup build (Velopack release folder) to the internal share.
  Clients read the share for updates, and users start mySmartWorkSpace-Setup.exe (the launcher) from there.
.DESCRIPTION
  The index files (releases.win.json etc.) are copied last, so a client never sees a version whose
  packages are not complete yet. Older release files on the share are kept.
  Rollback: build the old commit again with a NEW, higher version and publish that
  (clients do not downgrade).
.PARAMETER Version
  Version to publish (X.Y.Z), as shown by the CI run (artifact "mySmartWorkSpace-setup-<Version>").
.PARAMETER Source
  Folder with the release files (the unzipped CI artifact or artifacts\releases of a local
  package-setup.ps1 run). Without it, the artifact is downloaded with the GitHub CLI (gh).
.PARAMETER Share
  Target folder. Default: the Rational software share.
.PARAMETER Force
  Allows publishing a version that is not higher than the latest one on the share.
.EXAMPLE
  .\build\publish-to-share.ps1 -Version 1.2.0
.EXAMPLE
  .\build\publish-to-share.ps1 -Version 1.2.0 -Source C:\Temp\mySmartWorkSpace-setup-1.2.0
#>
param(
  [Parameter(Mandatory)][string]$Version,
  [string]$Source,
  [string]$Share = '\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest',
  [string]$Repository = 'grom-Rational/mySmartWorkSpace',
  [switch]$Force
)
$ErrorActionPreference = 'Stop'

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version '$Version' (expected X.Y.Z)" }

$tempDir = $null
if (-not $Source) {
  if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    throw 'GitHub CLI (gh) not found. Download the artifact "mySmartWorkSpace-setup-' + $Version + '" from the GitHub Actions run, unzip it and pass the folder with -Source.'
  }
  $name = "mySmartWorkSpace-setup-$Version"
  $runId = gh api "repos/$Repository/actions/artifacts?name=$name" --jq '[.artifacts[] | select(.expired == false)][0].workflow_run.id'
  if ($LASTEXITCODE -ne 0 -or -not $runId -or $runId -eq 'null') { throw "No CI artifact '$name' found (expired or build not finished?)." }
  $tempDir = Join-Path ([IO.Path]::GetTempPath()) ("msw-publish-" + [guid]::NewGuid().ToString('N'))
  gh run download $runId --repo $Repository -n $name -D $tempDir
  if ($LASTEXITCODE -ne 0) { throw "Download of '$name' failed." }
  $Source = $tempDir
}

try {
  $Source = (Resolve-Path -LiteralPath $Source).Path   # .NET file streams below do not know PowerShell's current folder
  if (-not [IO.Path]::IsPathRooted($Share)) { $Share = [IO.Path]::GetFullPath((Join-Path (Get-Location).ProviderPath $Share)) }
  $indexFile = Join-Path $Source 'releases.win.json'
  if (-not (Test-Path $indexFile)) { throw "releases.win.json not found in '$Source'." }
  $assets = (Get-Content $indexFile -Raw | ConvertFrom-Json).Assets
  if (-not ($assets | Where-Object { $_.Type -eq 'Full' -and $_.Version -eq $Version })) { throw "Source does not contain version $Version." }
  foreach ($a in $assets) {
    if (-not (Test-Path (Join-Path $Source $a.FileName))) { throw "Package missing in source: $($a.FileName)" }
  }
  if (-not (Test-Path (Join-Path $Source 'mySmartWorkSpaceApp-win-Setup.exe'))) { throw 'mySmartWorkSpaceApp-win-Setup.exe missing in source.' }

  if (-not (Test-Path $Share)) { throw "Share not reachable: $Share" }
  $shareIndex = Join-Path $Share 'releases.win.json'
  if ((Test-Path $shareIndex) -and -not $Force) {
    $latest = (Get-Content $shareIndex -Raw | ConvertFrom-Json).Assets | Where-Object { $_.Type -eq 'Full' } |
      ForEach-Object { [version]($_.Version -split '[-+]')[0] } | Sort-Object -Descending | Select-Object -First 1
    if ($latest -and [version]$Version -le $latest) { throw "Share already has version $latest (use -Force to publish $Version anyway)." }
  }

  function Copy-Safely([string]$name) {
    $target = Join-Path $Share $name
    $partial = "$target.partial"
    # The launcher is byte-identical between releases and may be running from the share right now: leave it alone then.
    if ($name -eq 'mySmartWorkSpace-Setup.exe' -and (Test-Path $target) -and
        (Get-FileHash $target -Algorithm SHA256).Hash -eq (Get-FileHash (Join-Path $Source $name) -Algorithm SHA256).Hash) {
      Write-Host "Unchanged $name"
      return
    }
    # Copy in chunks and hash the bytes that are sent. The file is NOT read back from the share: the first read of a freshly
    # written file stalls there (minutes for 160 MB, probably a scan on the file server). SMB is signed, so the transfer is
    # integrity-protected; the size check below catches a short copy. Never make a damaged copy visible: only after these
    # checks the file gets its final name.
    $sourceFile = Join-Path $Source $name
    $sha = [Security.Cryptography.SHA256]::Create()
    $in = New-Object IO.FileStream($sourceFile, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read, 4MB, [IO.FileOptions]::SequentialScan)
    try {
      $out = New-Object IO.FileStream($partial, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None, 4MB, [IO.FileOptions]::WriteThrough)
      try {
        $buffer = New-Object byte[] (4MB)
        while (($read = $in.Read($buffer, 0, $buffer.Length)) -gt 0) {
          [void]$sha.TransformBlock($buffer, 0, $read, $null, 0)
          $out.Write($buffer, 0, $read)
        }
        [void]$sha.TransformFinalBlock($buffer, 0, 0)
        $out.Flush()
      }
      finally { $out.Dispose() }
    }
    finally { $in.Dispose() }
    $sentHash = [BitConverter]::ToString($sha.Hash).Replace('-', '')
    $sourceHash = (Get-FileHash $sourceFile -Algorithm SHA256).Hash   # local read: the source did not change while copying
    if ($sentHash -ne $sourceHash -or (Get-Item -LiteralPath $partial).Length -ne (Get-Item -LiteralPath $sourceFile).Length) {
      Remove-Item $partial -Force -ErrorAction SilentlyContinue
      throw "Check failed after copying $name to the share (size or source changed during the copy)."
    }
    Move-Item $partial $target -Force
  }

  # 1) packages, 2) installer files, 3) index files (the clients' entry point) last.
  # The hash file of the setup is written right after the setup itself (the launcher compares them).
  $setupName = 'mySmartWorkSpaceApp-win-Setup.exe'
  $hashFile = "$setupName.sha256"
  if (-not (Test-Path (Join-Path $Source $hashFile))) {
    (Get-FileHash (Join-Path $Source $setupName) -Algorithm SHA256).Hash | Set-Content (Join-Path $Source $hashFile) -Encoding ascii
  }
  $packages = Get-ChildItem $Source -Filter *.nupkg | Select-Object -ExpandProperty Name
  $installers = $setupName, $hashFile, 'mySmartWorkSpaceApp-win-Portable.zip', 'mySmartWorkSpace-Setup.exe' | Where-Object { Test-Path (Join-Path $Source $_) }
  $indexes = 'RELEASES', 'assets.win.json', 'releases.win.json' | Where-Object { Test-Path (Join-Path $Source $_) }
  foreach ($name in @($packages) + @($installers) + @($indexes)) {
    Write-Host "Copy $name"
    Copy-Safely $name
  }
  Write-Host "Published mySmartWorkSpace $Version to $Share"
}
finally {
  if ($tempDir) { Remove-Item $tempDir -Recurse -Force -ErrorAction SilentlyContinue }
}
