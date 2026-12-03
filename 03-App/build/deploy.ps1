<#
.SYNOPSIS
  Release in one step: run the tests, build the Velopack setup and publish it to the share, then verify the share.
.DESCRIPTION
  1. Checks the version (X.Y.Z) and the share: reachable and writable (up to 5 attempts with 5 s pause, see -ReachAttempts / -ReachDelaySeconds)
     and that the version is higher than the latest one on the share (-Force skips that).
  2. Runs all tests (-SkipTests skips them).
  3. Builds the setup with package-setup.ps1 (without earlier releases, so the index lists only this version); -SkipBuild uses the existing artifacts\releases.
  4. Checks the share again, then publishes with publish-to-share.ps1 (every file is copied in chunks, hashed while copying and size-checked before it becomes visible; it is not read back from the share; the index files come last).
  5. Checks the share a third time and checks that this version's files and the index files are there with the local size.
  6. Only then removes everything of older versions from the share (packages mySmartWorkSpaceApp-*.nupkg not in the new index, *.partial leftovers)
     and checks the share a fourth time. Other files (plugins folder, other installers) are never touched. -KeepOldVersions skips the cleanup
     and uses the share as feed for delta packages instead.
  Nothing is installed. If the repository path is long, a temporary short drive letter is mapped for build and tests
  (known problem: paths > 260 characters in the Copilot project's obj folder); -NoShortPath turns that off.
.PARAMETER Version
  Version to release (X.Y.Z), written into the app and the packages.
.EXAMPLE
  .\build\deploy.ps1 -Version 1.3.2
  .\build\deploy.ps1 -Version 1.3.2 -SkipBuild      # only publish, e.g. after an interrupted copy
  .\build\deploy.ps1 -Version 1.3.2 -Share C:\Temp\FakeShare   # dry run against a local folder
#>
[CmdletBinding()]
param(
  [Parameter(Mandatory)][string]$Version,
  [string]$Share = '\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest',
  [switch]$SkipTests,
  [switch]$SkipBuild,
  [switch]$Force,
  [switch]$NoShortPath,
  [switch]$KeepOldVersions,
  [int]$ReachAttempts = 5,
  [int]$ReachDelaySeconds = 5
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version '$Version' (expected X.Y.Z)" }

$appRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path   # ...\03-App
$repoRoot = (Resolve-Path (Join-Path $appRoot '..')).Path
$drive = $null

function Step($text) { Write-Host "`n=== $text ===" -ForegroundColor Cyan }

# Network shares are sometimes unreachable for a moment: check several times with a pause. Also proves that we can write there.
function Wait-ShareReady([string]$When) {
  $last = ''
  for ($attempt = 1; $attempt -le $ReachAttempts; $attempt++) {
    if (Test-Path -LiteralPath $Share -PathType Container) {
      $probe = Join-Path $Share ('.deploy-probe-' + [guid]::NewGuid().ToString('N') + '.tmp')
      try {
        Set-Content -LiteralPath $probe -Value 'probe' -ErrorAction Stop
        Remove-Item -LiteralPath $probe -Force -ErrorAction Stop
        Write-Host "Share reachable and writable ($When)."
        return
      }
      catch { $last = $_.Exception.Message }
    }
    else { $last = 'folder not found' }
    if ($attempt -lt $ReachAttempts) {
      Write-Host "Share not ready ($When, attempt $attempt/${ReachAttempts}: $last), retrying in $ReachDelaySeconds s ..." -ForegroundColor Yellow
      Start-Sleep -Seconds $ReachDelaySeconds
    }
  }
  throw "Share not ready after $ReachAttempts attempts ($When): $Share ($last)"
}

function Get-ShareLatestVersion {
  $index = Join-Path $Share 'releases.win.json'
  if (-not (Test-Path -LiteralPath $index)) { return $null }
  $assets = (Get-Content -LiteralPath $index -Raw | ConvertFrom-Json).Assets
  return $assets | Where-Object { $_.Type -eq 'Full' } | ForEach-Object { [version]($_.Version -split '[-+]')[0] } |
    Sort-Object -Descending | Select-Object -First 1
}

function Use-ShortDrive {
  if ($NoShortPath -or $repoRoot.Length -le 40) { return $null }
  foreach ($letter in 'X', 'Y', 'W', 'V', 'U') {
    if (-not (Test-Path "${letter}:\")) {
      subst "${letter}:" $repoRoot
      if ($LASTEXITCODE -ne 0) { throw "subst ${letter}: failed" }
      return $letter
    }
  }
  Write-Host 'No free drive letter for a short path, building with the full path.' -ForegroundColor Yellow
  return $null
}

try {
  Step 'Pre-check'
  Wait-ShareReady 'pre-check'
  $latest = Get-ShareLatestVersion
  if ($latest -and [version]$Version -le $latest -and -not $Force) {
    throw "The share already has version $latest; the new version must be higher (-Force publishes anyway)."
  }
  Write-Host "Version $Version is free (latest on the share: $(if ($latest) { $latest } else { 'none' }))."

  $drive = Use-ShortDrive
  $work = if ($drive) { Join-Path "${drive}:\" (Split-Path $appRoot -Leaf) } else { $appRoot }
  if ($drive) { Write-Host "Short path: ${drive}: -> $repoRoot" }
  $releases = Join-Path $work 'artifacts\releases'

  if (-not $SkipBuild) {
    if (-not $SkipTests) {
      Step 'Tests'
      & dotnet test (Join-Path $work 'MySmartWorkSpace.slnx') --nologo -v q
      if ($LASTEXITCODE -ne 0) { throw 'Tests failed, aborting.' }
    }
    Step 'Build setup'
    $feed = @{}
    # With cleanup (default) the index lists only this version, so no earlier packages are needed (no delta packages, clients download the full package).
    if ($KeepOldVersions -and (Test-Path -LiteralPath (Join-Path $Share 'releases.win.json'))) { $feed.Feed = $Share }   # earlier releases -> delta packages
    & (Join-Path $work 'build\package-setup.ps1') -Version $Version @feed
  }

  $indexFile = Join-Path $releases 'releases.win.json'
  if (-not (Test-Path $indexFile)) { throw "releases.win.json missing in $releases" }
  $assets = (Get-Content $indexFile -Raw | ConvertFrom-Json).Assets
  if (-not ($assets | Where-Object { $_.Type -eq 'Full' -and $_.Version -eq $Version })) { throw "$releases does not contain version $Version (built with another version?)" }
  $mine = @($assets | Where-Object { $_.Version -eq $Version } | ForEach-Object { $_.FileName })
  $verify = @($mine) + @('mySmartWorkSpaceApp-win-Setup.exe', 'mySmartWorkSpaceApp-win-Setup.exe.sha256', 'mySmartWorkSpace-Setup.exe', 'mySmartWorkSpaceApp-win-Portable.zip', 'RELEASES', 'assets.win.json', 'releases.win.json') |
    Where-Object { Test-Path (Join-Path $releases $_) } | Select-Object -Unique
  foreach ($f in $mine + 'mySmartWorkSpaceApp-win-Setup.exe' + 'mySmartWorkSpace-Setup.exe') { if (-not (Test-Path (Join-Path $releases $f))) { throw "Missing: $(Join-Path $releases $f)" } }

  Step 'Publish'
  Wait-ShareReady 'before publishing'
  $publishArgs = @{ Version = $Version; Source = $releases; Share = $Share }
  if ($Force) { $publishArgs.Force = $true }
  & (Join-Path $work 'build\publish-to-share.ps1') @publishArgs

  Step 'Verify the share'
  Wait-ShareReady 'after publishing'
  # publish-to-share.ps1 hashes the bytes while copying and checks the size before each file gets its final name. The files are
  # not read back from the share (the first read of a freshly written file stalls there for minutes), so this only checks
  # that they are there with the right size.
  $bad = @()
  foreach ($name in $verify) {
    $local = (Get-Item -LiteralPath (Join-Path $releases $name)).Length
    $target = Join-Path $Share $name
    $remote = if (Test-Path -LiteralPath $target) { (Get-Item -LiteralPath $target).Length } else { 'MISSING' }
    if ($local -ne $remote) { $bad += "$name (local $local bytes, share $remote)" } else { Write-Host "OK  $name" }
  }
  if ($bad) { throw "Check failed on the share:`n  " + ($bad -join "`n  ") }
  $now = Get-ShareLatestVersion
  if (-not $now -or $now -ne [version]$Version) { throw "The share's index says latest = '$now', expected $Version." }

  if (-not $KeepOldVersions) {
    Step 'Clean up old versions'
    # Only after the new version is published and verified. Only the app's release packages and leftovers of aborted copies are removed;
    # everything else in the folder (e.g. the plugins folder, other installers) stays untouched.
    $keep = @($assets | ForEach-Object { $_.FileName })
    $stale = @(Get-ChildItem -LiteralPath $Share -File -ErrorAction Stop | Where-Object {
        ($_.Name -like 'mySmartWorkSpaceApp-*.nupkg' -and $_.Name -notin $keep) -or $_.Name -like 'mySmartWorkSpaceApp-*.partial' -or $_.Name -like '.deploy-probe-*.tmp'
      })
    if (-not $stale) { Write-Host 'Nothing to remove.' }
    foreach ($f in $stale) {
      Remove-Item -LiteralPath $f.FullName -Force -ErrorAction Stop
      Write-Host "Removed $($f.Name)"
    }
    Wait-ShareReady 'after cleanup'
    foreach ($name in $keep + 'mySmartWorkSpaceApp-win-Setup.exe' + 'mySmartWorkSpace-Setup.exe' + 'releases.win.json') {
      if (-not (Test-Path -LiteralPath (Join-Path $Share $name))) { throw "Missing on the share after cleanup: $name" }
    }
    $left = @(Get-ChildItem -LiteralPath $Share -File -Filter 'mySmartWorkSpaceApp-*.nupkg' | Where-Object { $_.Name -notin $keep })
    if ($left) { throw "Old packages still on the share: $($left.Name -join ', ')" }
  }

  Write-Host "`nRelease $Version published and verified$(if (-not $KeepOldVersions) { ', old versions removed' }). Nothing was installed." -ForegroundColor Green
}
finally {
  if ($drive) { Set-Location $env:SystemDrive\; subst "${drive}:" /D | Out-Null }
}
