<#
.SYNOPSIS
  Publishes mySmartWorkSpace as a self-contained win-x64 app and zips it. Used by CI and locally.
.EXAMPLE
  .\build\package.ps1 -Version 0.1.42
#>
param(
  [string]$Version = '0.1.0-local',
  [string]$OutDir = (Join-Path $PSScriptRoot '..\artifacts')
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$OutDir = [IO.Path]::GetFullPath($OutDir)
$publish = Join-Path $OutDir 'mySmartWorkSpace'
$zip = Join-Path $OutDir "mySmartWorkSpace-$Version-win-x64.zip"

Remove-Item $publish, $zip -Recurse -Force -ErrorAction SilentlyContinue
$numeric = ($Version -split '[-+]')[0]
dotnet publish (Join-Path $root 'src\MySmartWorkSpace.App\MySmartWorkSpace.App.csproj') -c Release -o $publish `
  -p:Version=$Version -p:AssemblyVersion=$numeric -p:FileVersion=$numeric --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

if (-not (Test-Path (Join-Path $publish 'mySmartWorkSpace.exe'))) { throw 'mySmartWorkSpace.exe missing in publish output' }
# The in-process Copilot runtime (copilot_runtime.dll) must be there; runtime.node is its duplicate and is left out on purpose (see App.csproj).
if (-not (Test-Path (Join-Path $publish 'runtimes\win-x64\native\copilot_runtime.dll'))) { throw 'copilot_runtime.dll missing in publish output' }

$readme = @"
mySmartWorkSpace $Version (portable)

Start: mySmartWorkSpace.exe (no installation, no admin rights needed).
This is the portable zip. The recommended way is the setup (mySmartWorkSpace-Setup.exe on the Rational share),
which also updates itself.
Data (projects, chats, knowledge, skills, browser login): %LOCALAPPDATA%\mySmartWorkSpace
Requirements: Windows 10/11 x64, Microsoft Edge WebView2 Runtime (part of Windows 11 / current Edge),
a GitHub account with Copilot (login on first start).
Update: close mySmartWorkSpace, replace this folder with the new version. Your data is kept.
"@
[IO.File]::WriteAllText((Join-Path $publish 'LIESMICH.txt'), $readme, [Text.UTF8Encoding]::new($false))

Compress-Archive -Path $publish -DestinationPath $zip -CompressionLevel Optimal
$mb = [math]::Round((Get-Item $zip).Length / 1MB)
Write-Host "Package: $zip ($mb MB)"
