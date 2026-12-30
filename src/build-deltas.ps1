# One background worker per release. Publish only closed, complete files.
param([string]$Target,[string]$Cache,[string]$Tag)
$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'UpdateDelta.cs')
$part=Join-Path $Cache "$Tag-$PID.delta.part"
foreach ($version in $args) {
    $source=Join-Path $Cache "download-v$version.exe"
    $patch=Join-Path $Cache "$Tag-$([Qige.UpdateDelta]::AssetName([version]$version))"
    if (Test-Path -LiteralPath $patch) { continue }
    try {
        if (Test-Path -LiteralPath $part) { [IO.File]::Delete($part) }
        [Qige.UpdateDelta]::Create($source,$Target,$part)
        [IO.File]::Move($part,$patch)
    } catch { Write-Verbose "Skipping $version delta: $_" }
}
