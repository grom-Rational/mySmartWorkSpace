<#
.SYNOPSIS
  Self-test of publish-plugin.ps1 against a temporary share (builds samples\SamplePlugin, takes a minute).
.EXAMPLE
  .\build\test-publish-plugin.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$temp = Join-Path ([IO.Path]::GetTempPath()) ("msws-publish-test-" + [guid]::NewGuid().ToString('N'))
$share = Join-Path $temp 'share\plugins'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $share) | Out-Null
$publish = Join-Path $PSScriptRoot 'publish-plugin.ps1'
$project = Join-Path $root 'samples\SamplePlugin'
$failures = New-Object System.Collections.Generic.List[string]

function Check([string]$Name, [bool]$Ok) {
  if ($Ok) { Write-Host "  ok    $Name" } else { Write-Host "  FAIL  $Name"; $failures.Add($Name) }
}

function Publish([string]$Version, [switch]$Force) {
  & $publish -Project $project -Version $Version -Share $share -OutDir (Join-Path $temp 'out') -Force:$Force | Out-Null
}

try {
  Write-Host 'Publish 1.0.0'
  Publish '1.0.0'
  $zip = Join-Path $share 'sample\sample-1.0.0.zip'
  Check 'zip exists' (Test-Path $zip)
  Check 'checksum file exists' (Test-Path "$zip.sha256")
  $expected = (Get-Content "$zip.sha256" -Raw).Split(' ')[0].Trim()
  Check 'checksum matches' ($expected -eq (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant())
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $archive = [IO.Compression.ZipFile]::OpenRead($zip)
  try {
    $names = $archive.Entries | ForEach-Object { $_.FullName }
    Check 'plugin.json at the zip root' ($names -contains 'plugin.json')
    Check 'plugin dll and deps.json packed' (($names -contains 'SamplePlugin.dll') -and ($names -contains 'SamplePlugin.deps.json'))
    Check 'contract dll not packed' (-not ($names | Where-Object { $_ -like 'MySmartWorkSpace.Plugin.Abstractions*' }))
    Check 'no backslashes in entry names' (-not ($names | Where-Object { $_ -like '*\*' }))
    $reader = New-Object IO.StreamReader($archive.GetEntry('plugin.json').Open())
    $packed = ($reader.ReadToEnd() | ConvertFrom-Json); $reader.Dispose()
    Check 'version written into plugin.json' ($packed.version -eq '1.0.0')
  }
  finally { $archive.Dispose() }

  Write-Host 'Same version again is refused'
  $refused = $false
  try { Publish '1.0.0' } catch { $refused = $true }
  Check 'refused without -Force' $refused

  Write-Host 'Lower version is refused, higher accepted'
  Publish '1.1.0'
  Check '1.1.0 published' (Test-Path (Join-Path $share 'sample\sample-1.1.0.zip'))
  $refused = $false
  try { Publish '1.0.5' } catch { $refused = $true }
  Check 'lower version refused' $refused
  Check 'no partial files left' (-not (Get-ChildItem (Join-Path $share 'sample') -Filter '*.partial'))

  Write-Host '-Force republishes'
  Publish '1.1.0' -Force
  Check 'forced republish works' (Test-Path (Join-Path $share 'sample\sample-1.1.0.zip.sha256'))
}
finally {
  Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

if ($failures.Count -gt 0) { throw "$($failures.Count) check(s) failed: $($failures -join '; ')" }
Write-Host 'All checks passed.'
