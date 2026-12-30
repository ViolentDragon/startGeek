# Standalone compatibility entry point. The publisher starts the native
# worker directly, so its timeout still owns the process running MSDelta.
param(
    [Parameter(Mandatory)][string]$Target,
    [Parameter(Mandatory)][string]$Cache,
    [Parameter(Mandatory)][string]$Tag,
    [Parameter(ValueFromRemainingArguments)][string[]]$Versions
)
$ErrorActionPreference='Stop'
if (!$Versions.Count) {return}
& (Join-Path $PSScriptRoot 'build-delta-tool.cmd') $Cache
if ($LASTEXITCODE) {throw 'Could not build the native delta tool.'}
& (Join-Path $Cache 'Qige-Delta.exe') batch $Target $Cache $Tag @Versions
if ($LASTEXITCODE) {throw "Delta worker failed with exit code $LASTEXITCODE."}
