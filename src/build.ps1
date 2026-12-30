param([string]$OutDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build-native.cmd') $OutDir
if ($LASTEXITCODE -ne 0) { throw 'Native launcher compilation failed.' }
return (Join-Path $OutDir 'Qige.exe')

