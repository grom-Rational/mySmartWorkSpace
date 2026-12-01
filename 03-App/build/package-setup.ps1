<#
.SYNOPSIS
  Builds the Velopack setup (Setup.exe + release packages) for mySmartWorkSpace. Used by CI and locally.
  Runs package.ps1 first (self-contained publish + portable zip), then packs the publish folder.
.PARAMETER Feed
  Optional folder with earlier releases (the share). They are copied into the output first so that
  delta packages can be generated. CI has no access to the share and builds full packages only.
.PARAMETER SignParams
  Optional signtool parameters (e.g. '/a /fd sha256 /tr http://timestamp.digicert.com /td sha256').
  Without it the files are not signed.
.EXAMPLE
  .\build\package-setup.ps1 -Version 1.2.0
#>
param(
  [string]$Version = '0.1.0-local',
  [string]$OutDir = (Join-Path $PSScriptRoot '..\artifacts'),
  [string]$Feed,
  [string]$SignParams
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$OutDir = [IO.Path]::GetFullPath($OutDir)
$publish = Join-Path $OutDir 'mySmartWorkSpace'
$releases = Join-Path $OutDir 'releases'

& (Join-Path $PSScriptRoot 'package.ps1') -Version $Version -OutDir $OutDir
if ($LASTEXITCODE -ne 0) { throw "package.ps1 failed ($LASTEXITCODE)" }

Push-Location $root
try {
  dotnet tool restore | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed ($LASTEXITCODE)" }

  Remove-Item $releases -Recurse -Force -ErrorAction SilentlyContinue
  if ($Feed -and (Test-Path $Feed)) {
    dotnet vpk download local --path $Feed -o $releases
    if ($LASTEXITCODE -ne 0) { throw "vpk download local failed ($LASTEXITCODE)" }
  }

  # PackId is not the data folder name: the uninstaller removes the install folder, user data stays separate.
  $packArgs = @(
    'pack', '-u', 'mySmartWorkSpaceApp', '-v', $Version, '-p', $publish, '-e', 'mySmartWorkSpace.exe', '-o', $releases, '-r', 'win-x64',
    '--packTitle', 'mySmartWorkSpace', '--packAuthors', 'Rational AG',
    '--icon', (Join-Path $root 'src\MySmartWorkSpace.App\Sparky\Sparky.ico'),
    '--framework', 'webview2', '--exclude', '.*\.pdb|LIESMICH\.txt'
  )
  if ($SignParams) { $packArgs += @('--signParams', $SignParams) }
  dotnet vpk @packArgs
  if ($LASTEXITCODE -ne 0) { throw "vpk pack failed ($LASTEXITCODE)" }
}
finally { Pop-Location }

$setup = Join-Path $releases 'mySmartWorkSpaceApp-win-Setup.exe'
if (-not (Test-Path $setup)) { throw "Setup missing: $setup" }
$mb = [math]::Round((Get-Item $setup).Length / 1MB)
Write-Host "Setup: $setup ($mb MB)"
