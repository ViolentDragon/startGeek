# Build dependency only. End users receive both architectures and complete sources.
$ErrorActionPreference='Stop'
$revision='a0435a714804e553391f0d1aa25cfaed06e42820'
$cache=$env:QIGE_GENIE_CACHE
if (!$cache) { $cache=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\genie' }
$repo="https://raw.githubusercontent.com/HloongDev/Lumedesktop/$revision"
$files=@'
0d96a4ff68ad6d4b6f1f30f713b18d5184912ba8dd389f86aa7710db079abcb0  LICENSE
41b44250a7b4f61df613330fcb839839d7435adbd4cafac38b624e352f77ad7b  SOURCE-REVISION.txt
8bc80bb726ba6d17a4155ccdae5a9396eb50f9c4b8b1b6994d2fef6d6b11f8d8  native-rebuild/core/minimize_animation/minimize_animation.cpp
ecd51b02d1dfa9e5d9e3b0f77518d4ded1347c16210cf775f55601818dd8a462  native-rebuild/core/minimize_animation/minimize_animation.h
cc310a74a7175707c6cb6424e6195e57b169b9bc18b8a80f43aa19b420517ced  native-rebuild/platform/windows/lume_window_ids.h
0ec6d6537f7657573e024b4300d8001cb19468cb38d8a3d0aad2bfb12ec1d687  native-rebuild/platform/windows/dock/dock_animation_targets.h
c30f9647e66e9c1acea29a7f3e95fcf14283338e4d4f6830707d71d77547e2d3  native-rebuild/platform/windows/dock/dock_slots.h
092382f5b8fc348ffe2d4598782d2c176b230c72087e9ce3df2d82a66320a794  native-rebuild/platform/windows/minimize_animation/dock_genie_packet.h
951bac67f1774343ee2a72b8299ba963d1048d5235e7c504842565bbc2ab16ab  native-rebuild/platform/windows/minimize_animation/dock_genie_renderer.cpp
f59ad8c6769bb4e1b1f37f64063d7629ba9c10101d3c0423eebe77cef8aaf5ea  native-rebuild/platform/windows/minimize_animation/dock_genie_renderer.h
a8017665adf314e9ae9ef252bf88f485ed552447935addb7bcee1fe5d039318a  native-rebuild/platform/windows/minimize_animation/INTEGRATION.md
75dac1eda224db43bc20d6d132390f02bbbea76d7f2ed4e2725b1e082ce6b5b5  native-rebuild/platform/windows/minimize_animation/minimize_animation_hook.cpp
9425ef63d6fe121feccbda41ba34aec8f2705fb4e671bc5684eee989a049d3b4  native-rebuild/platform/windows/minimize_animation/minimize_animation_hook.def
6ab346cb84433a4529d110875f4ceca4c1b567063e9ba9def1ebb2123b2eac8a  native-rebuild/platform/windows/minimize_animation/minimize_animation_host.cpp
ad6896fbb4c5a3c13448e9febc34e9c142e40ed820e771539929cbe4b20283d6  native-rebuild/platform/windows/minimize_animation/minimize_animation_ipc.h
c3817d485326fdad7c1f8bf8445558033ace16d9d3448c6b9dd8a0d1a6e07597  native-rebuild/platform/windows/minimize_animation/minimize_animation_runtime.cpp
4d66697c9a962736caf0f7d6809c056d7f9247fc6d1aeac86782ead76b322bfd  native-rebuild/platform/windows/minimize_animation/minimize_animation_runtime.h
615a8deea389e3acd222e362cfe3e82615fa2d820f7093718a6ade8cde3aa438  native-rebuild/platform/windows/minimize_animation/NOTICE.md
57a021b1864da02506c83938b773a581e8e01de509b67146edece98f1fea1511  native-rebuild/platform/windows/minimize_animation/SOURCES.md
e6c893b3655037256998f57cc5234ab4fe179aede4979b0f624d00e5d10aeff9  native-rebuild/tests/unit/minimize_animation_runtime_test.cpp
'@
$recipe=@('genie-resources.ps1','genie-player.ps1','genie-build.ps1')
$key=($recipe | ForEach-Object {(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $_)).Hash.Substring(0,12)}) -join ''
$work=Join-Path $cache $key
$zip=Join-Path $work 'Genie.zip'
$receipt=Join-Path $work 'sha256.txt'
if (!(Test-Path -LiteralPath $zip) -or !(Test-Path -LiteralPath $receipt) -or
    (Get-FileHash -LiteralPath $zip).Hash -ne [IO.File]::ReadAllText($receipt)) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $dist=Join-Path $work ([Guid]::NewGuid().ToString('N'))
    $source=Join-Path $dist 'source'
    $utf8=[Text.UTF8Encoding]::new($false)
    foreach ($row in $files.Split([char]10)) {
        $hash,$path=$row.Trim() -split '  ',2
        $local=Join-Path $cache "source\$path"
        $copy=Join-Path $source $path
        if (!(Test-Path -LiteralPath $local) -or (Get-FileHash -LiteralPath $local).Hash -ne $hash) {
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($local))
            curl.exe --http1.1 -fsSL --retry 3 -o $local "$repo/$path"
            if ($LASTEXITCODE) { throw "Download failed for $path" }
        }
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($copy))
        Copy-Item -LiteralPath $local -Destination $copy
        if ((Get-FileHash -LiteralPath $copy).Hash -ne $hash) { throw "Unexpected source digest for $path" }
    }
    . (Join-Path $PSScriptRoot 'genie-player.ps1')
    Add-GenieLayout "$source\native-rebuild\platform\windows\dock\dock_animation_targets.h"
    $animation=Join-Path $source 'native-rebuild/platform/windows/minimize_animation/minimize_animation_hook.cpp'
    Add-GenieFirstPaintCheck $animation
    Add-GenieLaunchRules $animation
    Add-GenieHostRecovery (Join-Path (Split-Path $animation) 'minimize_animation_host.cpp')
    Add-GenieMinimizeHandoff (Join-Path (Split-Path $animation) 'dock_genie_renderer.cpp')
    [IO.File]::WriteAllText("$source\GeniePlayer.cpp",(Get-GeniePlayerSource),$utf8)
    Copy-Item "$PSScriptRoot\genie-build.ps1" "$source\genie-build.ps1"
    Copy-Item "$source\LICENSE" "$dist\LICENSE"
    Copy-Item "$source\native-rebuild\platform\windows\minimize_animation\NOTICE.md" "$dist\NOTICE.md"
    $notice=@"
Qige Genie player - 2026-12-18 - AGPL-3.0, no warranty. See LICENSE and NOTICE.md.
Based on Lume Desktop 1.1.7, https://github.com/HloongDev/Lumedesktop/tree/$revision
Independent distribution. No affiliation or Lume branding implied.
Complete corresponding source is in source/. Run source\genie-build.ps1 on x64 Windows to rebuild.
Added GeniePlayer.cpp, the build script and an external Dock destination adapter in
dock_animation_targets.h for Qige icons and the bottom center of each monitor.
minimize_animation_hook.cpp checks for blank client areas and accepts opening a main
window without a Dock click, including frameless applications and tray reopens.
minimize_animation_host.cpp and qige_animation_cache.h recover a verified animation module
path per architecture and pace frames if DwmFlush returns early. dock_genie_renderer.cpp
uses the original snapshot, starts maximized windows with square corners and presents
the first minimize frame before handoff.
Window events and transition durations are unmodified.
"@
    [IO.File]::WriteAllText("$dist\README.txt",$notice,$utf8)
    & "$source\genie-build.ps1" -ToolsRoot $cache -OutDir $dist
    $tmp=$dist+'.zip'
    [IO.Compression.ZipFile]::CreateFromDirectory($dist,$tmp)
    Move-Item -LiteralPath $tmp -Destination $zip -Force
    [IO.File]::WriteAllText($receipt,(Get-FileHash -LiteralPath $zip).Hash,$utf8)
}
"/resource:$zip,Genie.zip"
