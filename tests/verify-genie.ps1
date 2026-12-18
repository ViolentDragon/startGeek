# Build only dedicated, fixture-scoped tests from the exact embedded distribution.
# Must run on an interactive, unlocked desktop. Never starts a desktop-wide player.
param([string]$Package,[string]$Work,[switch]$BuildOnly,[switch]$DesktopClicks)
$ErrorActionPreference='Stop'
if (!$Package) {
    $resource=& "$PSScriptRoot\..\src\genie-resources.ps1"
    $Package=$resource.Substring('/resource:'.Length).Split(',')[0]
}
if (!$Work) { $Work=Join-Path $PSScriptRoot ('verify\genie-'+[Guid]::NewGuid().ToString('N')) }
$cache=$env:QIGE_GENIE_CACHE
if (!$cache) { $cache=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\genie' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($Package,$Work)
$source=Join-Path $Work 'source'
$fixture=Join-Path $source 'native-rebuild\tests\unit\minimize_animation_runtime_test.cpp'
$test=[IO.File]::ReadAllText($fixture)
# A terminal or fullscreen runner may cover the simulated desktop tile. Keep only
# our own fixture on top for this assertion. Preserve the actual hit test.
$test=$test.Replace('SetForegroundWindow(target);'+[char]10+'        table.slots[0]', 'SetWindowPos(target,HWND_TOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE); SetForegroundWindow(target); DwmFlush();'+[char]10+'        table.slots[0]')
$verify=@'
        // Check Qige's real published coordinates before running the upstream cases.
        Layout layout;
        std::stringstream positions;
        positions << HandleToLong(icon) << " 2 " << clickProgram << " " << anchor.left << " " << anchor.top << " " << anchor.right << " " << anchor.bottom;
        layout.Update(positions);
        dock_animation::Destination result{};
        Check(dock_animation::Find(target,GetCurrentProcessId(),result) && EqualRect(&result.rect,&anchor),
              "Qige: visible program icon owns the destination");
        if (QigeOnly) {
            play(0,"Qige minimize to physical icon");
            play(5,"Qige restore from physical icon");
            play(10,"Qige maximize");
            play(5,"Qige unmaximize");
            std::stringstream off("0");
            layout.Update(off);
            Check(dock_animation::Find(target,GetCurrentProcessId(),result) && result.rect.bottom==info.rcWork.bottom &&
                  result.rect.left==info.rcWork.left+(info.rcWork.right-info.rcWork.left)/2-22,
                  "Qige: hidden Dock or unpinned app uses this monitor");
            play(0,"Qige minimize without icon");
            play(5,"Qige restore without icon");
            const auto opens=Read(shared->launched);
            play(9,"Qige external app first content");
            auto launch=FindWindowW(L"LumeMinimizeFixture",(title+L" launch").c_str());
            DWORD finalCloak=99;
            Check(launch && GetPropW(launch,FirstShowCloaked)==LongToHandle(1) &&
                  SUCCEEDED(DwmGetWindowAttribute(launch,DWMWA_CLOAKED,&finalCloak,sizeof(finalCloak))) &&
                  !finalCloak && Read(shared->launched)==opens+1,"Qige single launch and handoff");
            SendMessageW(target,Action,11,0);
            play(8,"Qige close without icon");
            Check(Read(shared->dockClosed)==1 && Read(shared->dockZoomed)>=2 && !Read(shared->failed),
                  "Qige close/zoom/launch completed without a fallback");
            UnmapViewOfFile(shared); CloseHandle(mapping);
            Check(runtime.Stop(),"stop fixture host");
            DestroyWindow(icon); CloseHandle(pi.hProcess);
            return 0;
        }
        std::stringstream hidden("0");
        layout.Update(hidden);
        Check(dock_animation::Find(target,GetCurrentProcessId(),result) && result.rect.bottom==info.rcWork.bottom &&
              result.rect.left==info.rcWork.left+(info.rcWork.right-info.rcWork.left)/2-22,
              "Qige: hidden Dock or unpinned app uses this monitor");
        layout.screens.clear();
        publisher.Publish(monitor,table);
'@
$test=$test.Replace('const auto beforeFocus = Read(shared->dockCompleted);',$verify+[char]10+'        const auto beforeFocus = Read(shared->dockCompleted);')
if (!$DesktopClicks) {
    # A captioned window with a delayed first paint models a launch outside the Dock.
    $test=$test.Replace('l ? WS_POPUP : WS_OVERLAPPEDWINDOW','WS_OVERLAPPEDWINDOW')
}
$test=$test.Replace('if (QigeOnly)',('if ('+(!$DesktopClicks).ToString().ToLowerInvariant()+')'))
$driver=[IO.File]::ReadAllText("$source\GeniePlayer.cpp")
$test=$driver.Substring(0,$driver.IndexOf('int wmain()'))+[char]10+$test
[IO.File]::WriteAllText($fixture,$test,[Text.UTF8Encoding]::new($false))
& "$source\genie-build.ps1" -ToolsRoot $cache -OutDir $Work -TestFixture
if (!$BuildOnly) {
    foreach ($bits in 64,32) {
        & "$Work\fixture$bits.exe" --dock --payload-directory $Work
        if ($LASTEXITCODE) { throw "Genie fixture $bits failed" }
    }
}
