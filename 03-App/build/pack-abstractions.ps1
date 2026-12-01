<#
.SYNOPSIS
  Packs the plugin contract (MySmartWorkSpace.Plugin.Abstractions) as NuGet package into a local feed folder.
.EXAMPLE
  .\build\pack-abstractions.ps1
  dotnet nuget add source (Resolve-Path .\artifacts\nuget) -n msws-local
#>
param(
  [string]$OutDir = (Join-Path $PSScriptRoot '..\artifacts\nuget')
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$OutDir = [IO.Path]::GetFullPath($OutDir)
New-Item -ItemType Directory -Force $OutDir | Out-Null
dotnet pack (Join-Path $root 'src\MySmartWorkSpace.Plugin.Abstractions\MySmartWorkSpace.Plugin.Abstractions.csproj') -c Release -o $OutDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet pack failed ($LASTEXITCODE)" }
Write-Host "Package written to $OutDir"
