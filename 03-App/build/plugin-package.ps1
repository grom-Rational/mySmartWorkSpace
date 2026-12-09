<#
.SYNOPSIS
  Shared helpers to build, package and publish a mySmartWorkSpace plugin.
.DESCRIPTION
  IDENTICAL COPY in mySmartWorkSpace\03-App\build and in the FreigabeHub repository root (next to build-plugin.ps1). Change both together.

  Share layout (read by the app, no index file):
    <Share>\<id>\<id>-<version>.zip          plugin.json and the plugin files at the ZIP root
    <Share>\<id>\<id>-<version>.zip.sha256   SHA-256 of the ZIP ("<hash>  <file name>")
  The app offers the highest valid version of every <id>. The checksum file is written before the ZIP
  becomes visible, so the app never offers a half-copied package.
#>

$script:DefaultPluginShare = '\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest\plugins'

# "1.2" and "1.2.0" are the same version (same rule as the app).
function ConvertTo-PluginVersion([string]$Text) {
  $parsed = $null
  if (-not [version]::TryParse($Text, [ref]$parsed)) { throw "Invalid version '$Text' (expected X.Y or X.Y.Z)." }
  New-Object System.Version -ArgumentList $parsed.Major, $parsed.Minor, ([math]::Max($parsed.Build, 0)), ([math]::Max($parsed.Revision, 0))
}

function Read-PluginManifest([string]$File) {
  if (-not (Test-Path -LiteralPath $File)) { throw "plugin.json is missing: $File" }
  Get-Content -LiteralPath $File -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Set-PluginManifestVersion([string]$File, [string]$Version) {
  $json = Get-Content -LiteralPath $File -Raw -Encoding UTF8
  $pattern = '("version"\s*:\s*")[^"]*(")'
  if ($json -notmatch $pattern) { throw "plugin.json has no 'version' entry: $File" }
  $updated = [regex]::Replace($json, $pattern, ('${1}' + $Version + '${2}'), 1)
  [IO.File]::WriteAllText($File, $updated, (New-Object System.Text.UTF8Encoding($false)))
}

# Checks what the app would reject anyway, so the author finds out before publishing.
function Test-PluginFolder([string]$Folder) {
  $manifest = Read-PluginManifest (Join-Path $Folder 'plugin.json')
  if ($manifest.id -notmatch '^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$' -or $manifest.id.Length -gt 32) { throw "plugin.json: invalid 'id' '$($manifest.id)'." }
  if ($manifest.id -in 'knowledge', 'browser', 'skill', 'site', 'excel', 'plugin', 'plugins', 'scripts', 'memory') { throw "plugin.json: the id '$($manifest.id)' is reserved." }
  [void](ConvertTo-PluginVersion ([string]$manifest.version))
  if (-not $manifest.assembly -or -not (Test-Path -LiteralPath (Join-Path $Folder $manifest.assembly))) { throw "plugin.json: assembly '$($manifest.assembly)' is missing in the folder." }
  $deps = [IO.Path]::ChangeExtension((Join-Path $Folder $manifest.assembly), '.deps.json')
  if (-not (Test-Path -LiteralPath $deps)) { throw "$([IO.Path]::GetFileName($deps)) is missing (set EnableDynamicLoading=true in the plugin project)." }
  if (-not $manifest.abstractionsVersion) { throw "plugin.json: 'abstractionsVersion' is missing." }
  if (Get-ChildItem -LiteralPath $Folder -Filter 'MySmartWorkSpace.Plugin.Abstractions.dll' -Recurse) { throw 'The folder contains MySmartWorkSpace.Plugin.Abstractions.dll (the app provides it).' }
  $manifest
}

<#
  Publishes the plugin project into $Folder, removes what the host provides, writes $Version into plugin.json
  (when given) and checks the result. Returns the manifest.
  $Exclude: more file name patterns to remove from the top level (e.g. 'Microsoft.Web.WebView2.*').
  $AfterPublish: script block run with the folder path before the check (plugin-specific clean-up).
#>
function Build-PluginFolder {
  param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$Folder,
    [string]$Version,
    [string]$Configuration = 'Release',
    [string[]]$Exclude = @(),
    [scriptblock]$AfterPublish
  )
  if (Test-Path -LiteralPath $Folder) { Remove-Item -LiteralPath $Folder -Recurse -Force }
  $arguments = @('publish', $Project, '-c', $Configuration, '-o', $Folder, '--nologo')
  if ($Version) { $arguments += "-p:Version=$Version" }
  & dotnet @arguments
  if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

  foreach ($pattern in @('MySmartWorkSpace.Plugin.Abstractions.*') + $Exclude) {
    Get-ChildItem -LiteralPath $Folder -Filter $pattern -File | Remove-Item -Force
  }
  if ($AfterPublish) { & $AfterPublish $Folder }

  $manifestFile = Join-Path $Folder 'plugin.json'
  if (-not (Test-Path -LiteralPath $manifestFile)) {
    $projectDir = if (Test-Path -LiteralPath $Project -PathType Container) { $Project } else { Split-Path -Parent $Project }
    $source = Join-Path $projectDir 'plugin.json'
    if (-not (Test-Path -LiteralPath $source)) { throw "plugin.json not found in the output or in '$projectDir'." }
    Copy-Item -LiteralPath $source $manifestFile
  }
  if ($Version) { Set-PluginManifestVersion $manifestFile $Version }
  Test-PluginFolder $Folder
}

# ZIP with plugin.json at the root and forward slashes in the entry names (Compress-Archive in Windows PowerShell 5.1 writes backslashes).
function New-PluginZip([string]$Folder, [string]$Zip) {
  Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
  if (Test-Path -LiteralPath $Zip) { Remove-Item -LiteralPath $Zip -Force }
  $root = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\')
  $archive = [System.IO.Compression.ZipFile]::Open($Zip, [System.IO.Compression.ZipArchiveMode]::Create)
  try {
    foreach ($file in Get-ChildItem -LiteralPath $root -Recurse -File) {
      $name = $file.FullName.Substring($root.Length + 1).Replace('\', '/')
      [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $name, [System.IO.Compression.CompressionLevel]::Optimal)
    }
  }
  finally { $archive.Dispose() }
}

<#
  Copies a file in chunks and hashes the bytes that are sent. The destination is NOT read back (the first read of a freshly written
  file on the share stalls for minutes, probably a scan on the file server); SMB is signed, so the transfer is integrity-protected,
  and the size check catches a short copy. Returns the SHA-256 (upper-case hex); removes the destination and throws on a failed check.
#>
function Copy-FileHashed([string]$Source, [string]$Destination) {
  $Source = (Resolve-Path -LiteralPath $Source).Path
  $sha = [Security.Cryptography.SHA256]::Create()
  $in = New-Object IO.FileStream($Source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read, 4MB, [IO.FileOptions]::SequentialScan)
  try {
    $out = New-Object IO.FileStream($Destination, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None, 4MB, [IO.FileOptions]::WriteThrough)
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
  $sent = [BitConverter]::ToString($sha.Hash).Replace('-', '')
  $local = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash   # local read: shows whether the source changed while copying
  if ($sent -ne $local -or (Get-Item -LiteralPath $Destination).Length -ne (Get-Item -LiteralPath $Source).Length) {
    Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
    throw "Check failed after copying '$Source' (size, or the source changed during the copy)."
  }
  $sent
}

<#
  Copies the ZIP and its checksum file to <Share>\<id>\. Refuses a version that is not higher than the
  highest one already there (rollback = publish the old build with a NEW, higher version) unless -Force.
  Returns the target ZIP path.
#>
function Publish-PluginZip {
  param(
    [Parameter(Mandatory)][string]$Zip,
    [Parameter(Mandatory)]$Manifest,
    [string]$Share = $script:DefaultPluginShare,
    [switch]$Force
  )
  $id = [string]$Manifest.id
  $version = ConvertTo-PluginVersion ([string]$Manifest.version)
  $parent = Split-Path -Parent $Share
  if (-not (Test-Path -LiteralPath $parent)) { throw "Share not reachable: $parent" }

  $directory = Join-Path $Share $id
  $fileName = "$id-$($Manifest.version).zip"
  $latest = $null
  if (Test-Path -LiteralPath $directory) {
    $latest = Get-ChildItem -LiteralPath $directory -Filter "$id-*.zip" |
      ForEach-Object { if ($_.Name -match '^(?<id>.+)-(?<ver>\d+(?:\.\d+){1,3})\.zip$' -and $Matches['id'] -eq $id) { ConvertTo-PluginVersion $Matches['ver'] } } |
      Sort-Object -Descending | Select-Object -First 1
  }
  if ($latest -and $version -le $latest -and -not $Force) {
    throw "The share already has $id $latest (use -Force to publish $($Manifest.version) anyway)."
  }

  New-Item -ItemType Directory -Force -Path $directory | Out-Null
  $target = Join-Path $directory $fileName
  $partial = "$target.partial"
  # The checksum is taken from the bytes sent (not read back from the share: the first read of a freshly written file stalls there for minutes).
  $hash = (Copy-FileHashed -Source $Zip -Destination $partial).ToLowerInvariant()
  [IO.File]::WriteAllText("$target.sha256", "$hash  $fileName`n", (New-Object System.Text.UTF8Encoding($false)))
  Move-Item -LiteralPath $partial $target -Force
  $target
}
