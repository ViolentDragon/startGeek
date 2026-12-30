param([string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) '.publish\upgrade-assistant'))
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build-native.cmd') $OutDir assistant
if ($LASTEXITCODE -ne 0) { throw 'Native upgrade assistant compilation failed.' }
return (Join-Path $OutDir 'Qige-Upgrade.exe')
