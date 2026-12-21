# Builds the two install files into dist\.
param([string]$ProgramDir = "$env:LOCALAPPDATA\Playnite")
$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\QuietMotion\build.ps1" -ProgramDir $ProgramDir
if ($LASTEXITCODE) { throw 'Build failed' }
$dist = "$PSScriptRoot\dist"
if (Test-Path $dist) { Remove-Item "$dist\*.pthm", "$dist\*.pext" }
New-Item $dist -ItemType Directory -Force | Out-Null
& "$ProgramDir\Toolbox.exe" pack "$PSScriptRoot\QuietConsole" $dist | Out-Host
& "$ProgramDir\Toolbox.exe" pack "$PSScriptRoot\QuietMotion\bin" $dist | Out-Host
Get-ChildItem $dist | Select-Object Name, Length
