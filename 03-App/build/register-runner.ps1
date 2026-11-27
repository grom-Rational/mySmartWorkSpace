<#
.SYNOPSIS
  Sets up a GitLab Runner for the mySmartWorkSpace pipeline on this PC – as the current user, no admin rights.
  The runner runs whenever you are logged in (autostart via the Startup folder).
.EXAMPLE
  .\build\register-runner.ps1 -Token glrt-xxxxxxxx
#>
param(
    [Parameter(Mandatory)][string]$Token,
    [string]$Url = 'https://sdelangit01.org.rational-ag.com'
)
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:LOCALAPPDATA 'GitLab-Runner'
$exe = Join-Path $dir 'gitlab-runner.exe'
$config = Join-Path $dir 'config.toml'
New-Item -ItemType Directory -Force $dir | Out-Null

if (-not (Test-Path $exe)) {
    Invoke-WebRequest 'https://s3.dualstack.us-east-1.amazonaws.com/gitlab-runner-downloads/latest/binaries/gitlab-runner-windows-amd64.exe' `
        -OutFile $exe -UseBasicParsing
}

# Tags/description are set in GitLab when creating the runner (tag: windows).
& $exe register --non-interactive --config $config --url $Url --token $Token `
    --executor shell --shell powershell `
    --builds-dir (Join-Path $dir 'builds') --cache-dir (Join-Path $dir 'cache')
if ($LASTEXITCODE -ne 0) { throw "Registration failed ($LASTEXITCODE)" }

# Autostart at logon (hidden window), then start now.
$startup = [Environment]::GetFolderPath('Startup')
$cmd = "@start `"`" /min powershell.exe -WindowStyle Hidden -NoProfile -Command `"& '$exe' run --config '$config' *> '$dir\runner.log'`""
[IO.File]::WriteAllText((Join-Path $startup 'GitLab-Runner-mySmartWorkSpace.cmd'), $cmd)

Get-Process gitlab-runner -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Process powershell.exe -WindowStyle Hidden -ArgumentList '-NoProfile', '-Command', "& '$exe' run --config '$config' *> '$dir\runner.log'"
Write-Host "Runner läuft. Log: $dir\runner.log"
