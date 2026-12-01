<#
.SYNOPSIS
  Builds a mySmartWorkSpace plugin and publishes it to the plugin share, where users install it with one click.
.DESCRIPTION
  Publishes the project, removes the contract DLL, checks plugin.json, packs <id>-<version>.zip with a SHA-256
  file and copies both to <Share>\<id>\. The app lists the highest version per plugin. A version that is not
  higher than the one on the share is refused. Rollback: publish the old build with a NEW, higher version.
.PARAMETER Project
  The plugin project (.csproj or its folder).
.PARAMETER Version
  Version to publish (X.Y.Z). Written into plugin.json of the package. Default: the version in plugin.json.
.PARAMETER Share
  Plugin share. Default: the "plugins" folder next to the app releases on the Rational share.
.PARAMETER Exclude
  More file name patterns to leave out of the package (the host provides them), e.g. 'Microsoft.Web.WebView2.*'.
.PARAMETER NoPublish
  Only build the ZIP (in -OutDir), do not copy to the share.
.PARAMETER Force
  Allows publishing a version that is not higher than the latest one on the share.
.EXAMPLE
  .\build\publish-plugin.ps1 -Project .\samples\SamplePlugin -Version 1.1.0
#>
param(
  [Parameter(Mandatory)][string]$Project,
  [string]$Version,
  [string]$Share = '\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest\plugins',
  [string]$Configuration = 'Release',
  [string]$OutDir = (Join-Path ([IO.Path]::GetTempPath()) 'msws-plugin-publish'),
  [string[]]$Exclude = @(),
  [switch]$NoPublish,
  [switch]$Force
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'plugin-package.ps1')

if ($Version -and $Version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid version '$Version' (expected X.Y.Z)" }
$Project = (Resolve-Path -LiteralPath $Project).Path
$OutDir = [IO.Path]::GetFullPath($OutDir)
$folder = Join-Path $OutDir 'staging'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

$manifest = Build-PluginFolder -Project $Project -Folder $folder -Version $Version -Configuration $Configuration -Exclude $Exclude
$zip = Join-Path $OutDir "$($manifest.id)-$($manifest.version).zip"
New-PluginZip -Folder $folder -Zip $zip
Write-Host ("Package: {0} ({1} MB)" -f $zip, [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1))

if ($NoPublish) { return }
$target = Publish-PluginZip -Zip $zip -Manifest $manifest -Share $Share -Force:$Force
Write-Host "Published $($manifest.id) $($manifest.version) to $target"
