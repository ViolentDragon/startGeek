# Build only dedicated, fixture-scoped tests from the exact embedded distribution.
# Must run on an interactive, unlocked desktop. Never starts a desktop-wide player.
param([string]$Package,[string]$Work,[switch]$BuildOnly,[switch]$DesktopClicks,[string]$RuntimeDirectory)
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
$cacheChecks=@'
        if (QigeOnly) {
            using namespace qige_animation;
            // Test only files beside the isolated fixture, never the desktop registry or cache.
            const auto dir=executable.parent_path();
            const auto record=dir/("fixture-cache-"+std::to_string(NativeBits)+".txt");
            const auto login=LoginId();
            Check(!login.empty(),"retrieve session identity");
            Remember(record,login,dir);
            Check(Previous(record,login)==dir && Previous(record,login+"-old").empty(),
                  "only accept paths for the same logon");
            const auto dll=dir/(L"LumeMinimizeHook"+std::to_wstring(NativeBits)+L".dll");
            const auto other=dir/(NativeBits==32 ? L"LumeMinimizeHook64.dll" : L"LumeMinimizeHook32.dll");
            VerifiedCopy copy;
            Check(copy.Matches(dll,dll) && !copy.Matches(dll,other) && !copy.Matches(dll,record),
                  "only accept byte-identical animation modules of the correct architecture");
        }
'@
# A terminal or fullscreen runner may cover the simulated desktop tile. Keep only
# our own fixture on top for this assertion. Preserve the actual hit test.
$test=$test.Replace('SetForegroundWindow(target);'+[char]10+'        table.slots[0]', 'SetWindowPos(target,HWND_TOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE); SetForegroundWindow(target); DwmFlush();'+[char]10+'        table.slots[0]')
$actions=@'
        case 20: case 21: case 22: case 23: case 24: case 25: case 26: case 27: {
            wchar_t base[256]{};GetWindowTextW(hwnd,base,256);
            const auto name=std::wstring(base)+L" test "+std::to_wstring(w);
            const DWORD style=(w==21 || w==24 || w==27 ? WS_POPUP : WS_OVERLAPPEDWINDOW) |
                (w==22 ? WS_VISIBLE : 0);
            HWND next=CreateWindowExW(w==24 ? WS_EX_TOOLWINDOW : 0,L"LumeMinimizeFixture",name.c_str(),
                style,180,160,w==27 ? 100 : 640,w==27 ? 60 : 400,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
            if(w!=22) ShowWindow(next,w==23 ? SW_SHOWMAXIMIZED : w==25 ? SW_SHOW : SW_SHOWNORMAL);
            UpdateWindow(next);
            break;
        }
'@
$openings=@'
        // Opening and restoring are separate preferences. Exercise real startup
        // while restoring is off, including a hidden window seen previously.
        settings.restore=false; settings.durationMs=260;
        Check(runtime.Configure(settings),"independent launch setting");
        auto showCase=[&](int id, const char* label, bool expect, bool reopen=false) {
            const auto name=title+L" test "+std::to_wstring(id);
            auto sample=FindWindowW(L"LumeMinimizeFixture",name.c_str());
            if (reopen) {
                Check(sample && SendMessageTimeoutW(sample,Action,6,0,SMTO_ABORTIFHUNG,500,nullptr),
                    "hide fixture like a tray app");
                RemovePropW(sample,FirstShowCloaked);
            }
            const auto launches=Read(shared->launched),done=Read(shared->dockCompleted);
            const auto baseline=Read(shared->dockFrames),fail=Read(shared->failed);
            if (reopen) PostMessageW(sample,Action,7,0);
            else PostMessageW(target,Action,id,0);
            Check(Until([&]{
                sample=FindWindowW(L"LumeMinimizeFixture",name.c_str());
                return sample && IsWindowVisible(sample);
            }),"fixture is visible");
            bool covered=false;
            const auto began=GetTickCount64();
            Until([&]{
                DWORD cloak=0;
                if (Read(shared->dockFrames)>baseline+2 && Read(shared->dockCompleted)==done &&
                    SUCCEEDED(DwmGetWindowAttribute(sample,DWMWA_CLOAKED,&cloak,sizeof(cloak))) && cloak)
                    covered=true;
                return !ActiveWorkers(*shared) && (Read(shared->dockCompleted)>done || GetTickCount64()-began>360);
            },2400);
            DWORD cloak=99;
            DwmGetWindowAttribute(sample,DWMWA_CLOAKED,&cloak,sizeof(cloak));
            std::cout<<"show "<<label<<" launched="<<Read(shared->launched)-launches<<" frames="<<Read(shared->dockFrames)-baseline
                     <<" completed="<<Read(shared->dockCompleted)-done<<" failed="<<Read(shared->failed)-fail
                     <<" firstCovered="<<(GetPropW(sample,FirstShowCloaked)==LongToHandle(1))<<" covered="<<covered
                     <<" finalCloak="<<cloak<<std::endl;
            const LONG count=expect ? 1 : 0;
            const bool ok=Read(shared->launched)==launches+count && Read(shared->dockCompleted)==done+count &&
                Read(shared->failed)==fail && !cloak && covered==expect && IsWindowVisible(sample) &&
                (GetPropW(sample,FirstShowCloaked)==LongToHandle(1))==expect;
            Check(ok,label);
        };
        showCase(20,"show-normal",true);
        showCase(20,"tray-reopen",true,true);
        showCase(21,"frameless",true);
        showCase(22,"created-visible",true);
        showCase(23,"maximized",true);
        showCase(24,"tool-window",false);
        showCase(25,"show",true);
        showCase(27,"small transient popup",false);
        settings.launch=false;
        Check(runtime.Configure(settings),"opening disabled");
        showCase(26,"launch disabled",false);
        showCase(20,"tray reopen disabled",false,true);
        settings.launch=settings.restore=true; settings.durationMs=400;
        Check(runtime.Configure(settings),"restore fixture settings");
'@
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
            settings.close=false;
            Check(runtime.Configure(settings),"Qige disables the close effect independently of minimize");
            auto roundTrip=[&](const char* outgoing, const char* incoming, bool maximized=false) {
                RECT start{}, end{};
                const auto minimized=Read(shared->minimized),restored=Read(shared->restored);
                const auto done=Read(shared->dockCompleted);
                Check(GetWindowRect(target,&start) && !IsIconic(target) && !!IsZoomed(target)==maximized,
                      "expected source window state");
                play(0,outgoing);
                Check(IsIconic(target) && Read(shared->minimized)==minimized+1 &&
                      Read(shared->dockCompleted)==done+1,"one minimize animation");
                play(5,incoming);
                DWORD cloak=1;
                Check(!IsIconic(target) && !!IsZoomed(target)==maximized && GetWindowRect(target,&end) &&
                      EqualRect(&start,&end) && Read(shared->restored)==restored+1 &&
                      Read(shared->dockCompleted)==done+2 && IsWindowEnabled(target) &&
                      SUCCEEDED(DwmGetWindowAttribute(target,DWMWA_CLOAKED,&cloak,sizeof(cloak))) && !cloak &&
                      SendMessageTimeoutW(target,WM_NULL,0,0,SMTO_ABORTIFHUNG,500,nullptr),
                      "one restore, same bounds and responsive window");
            };
            roundTrip("Qige minimize to physical icon","Qige restore from physical icon");
            play(10,"Qige maximize");
            settings.durationMs=260;
            Check(runtime.Configure(settings),"change animation duration while running");
            roundTrip("Qige minimize maximized","Qige restore maximized",true);
            settings.durationMs=400;
            Check(runtime.Configure(settings),"reset animation duration while running");
            play(5,"Qige unmaximize");
            std::stringstream off("0");
            layout.Update(off);
            Check(dock_animation::Find(target,GetCurrentProcessId(),result) && result.rect.bottom==info.rcWork.bottom &&
                  result.rect.left==info.rcWork.left+(info.rcWork.right-info.rcWork.left)/2-22,
                  "Qige: hidden Dock or unpinned app uses this monitor");
            roundTrip("Qige minimize without icon","Qige restore without icon");
            const auto opens=Read(shared->launched);
            play(9,"Qige external app first content");
            auto launch=FindWindowW(L"LumeMinimizeFixture",(title+L" launch").c_str());
            DWORD finalCloak=99;
            Check(launch && GetPropW(launch,FirstShowCloaked)==LongToHandle(1) &&
                  SUCCEEDED(DwmGetWindowAttribute(launch,DWMWA_CLOAKED,&finalCloak,sizeof(finalCloak))) &&
                  !finalCloak && Read(shared->launched)==opens+1,"Qige single launch and handoff");
            SendMessageW(target,Action,11,0);
            const auto beforeExit=Read(shared->dockFrames), beforeMinimize=Read(shared->minimized);
            Check(PostMessageW(target,WM_SYSCOMMAND,SC_CLOSE,0) &&
                  Until([&]{return !IsWindow(target) && !ActiveWorkers(*shared);}),
                  "Qige leaves title-bar close to the fixture");
            Check(!Read(shared->dockClosed) && Read(shared->dockFrames)==beforeExit &&
                  Read(shared->minimized)==beforeMinimize && Read(shared->dockZoomed)>=2 && !Read(shared->failed),
                  "Qige exits without a close animation or minimize command");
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
$verify=$cacheChecks+[char]10+$verify
$marker='const auto beforeFocus = Read(shared->dockCompleted);'
if (!$test.Contains($marker)) { throw 'Unexpected animation fixture layout' }
$test=$test.Replace($marker,$verify+[char]10+'        '+$marker)
if ($DesktopClicks) {
    # Sample the incoming shape on the actual desktop too. Counters alone cannot
    # detect a ghost that was rendered underneath the real window.
    $test=$test.Replace('const bool sample=action==1;', 'const bool sample=action==1 || action==7;')
} else {
    $test=$test.Replace('case 16: {',$actions+[char]10+'            case 16: {')
    $withoutIcon='roundTrip("Qige minimize without icon","Qige restore without icon");'
    $test=$test.Replace($withoutIcon,$openings+[char]10+'            '+$withoutIcon)
    # A captioned window with a delayed first paint models a launch outside the Dock.
    $test=$test.Replace('l ? WS_POPUP : WS_OVERLAPPEDWINDOW','WS_OVERLAPPEDWINDOW')
}
$test=$test.Replace('if (QigeOnly)',('if ('+(!$DesktopClicks).ToString().ToLowerInvariant()+')'))
$driver=[IO.File]::ReadAllText("$source\GeniePlayer.cpp")
$test='#include "platform/windows/minimize_animation/qige_animation_cache.h"'+[char]10+$driver.Substring(0,$driver.IndexOf('int wmain()'))+[char]10+$test
[IO.File]::WriteAllText($fixture,$test,[Text.UTF8Encoding]::new($false))
& "$source\genie-build.ps1" -ToolsRoot $cache -OutDir $Work -TestFixture
if (!$BuildOnly) {
    # Build folders are disposable. Keep a stable runtime path even across fixture
    # rebuilds. An explicit installed payload must match and is never overwritten.
    $installed=!!$RuntimeDirectory
    if (!$installed) {
        $RuntimeDirectory=Join-Path $cache 'fixture-runtime'
        [void][IO.Directory]::CreateDirectory($RuntimeDirectory)
    }
    foreach ($name in 'LumeMinimizeHost32.exe','LumeMinimizeHost64.exe','LumeMinimizeHook32.dll','LumeMinimizeHook64.dll') {
        $file=Join-Path $RuntimeDirectory $name
        $built=Join-Path $Work $name
        $hash=(Get-FileHash -LiteralPath $built).Hash
        if (!$installed -and (!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $hash)) {
            Copy-Item -LiteralPath $built -Destination $file -Force
        }
        if ((Get-FileHash -LiteralPath $file).Hash -ne $hash) { throw "Unexpected runtime file $name" }
    }
    foreach ($bits in 64,32) {
        & "$Work\fixture$bits.exe" --dock --payload-directory $RuntimeDirectory
        if ($LASTEXITCODE) { throw "Genie fixture $bits failed" }
    }
}
