# SPDX-License-Identifier: AGPL-3.0-only
# Source of the separate Qige Genie player. Part of the corresponding-source bundle.
function Get-GeniePlayerSource {
@'
/* Qige Genie player, 2026-12-18. AGPL-3.0.
   The Dock supplies settings and physical icon rectangles over standard input.
   No window polling or second animation timeline in the launcher. */
#include "platform/windows/minimize_animation/minimize_animation_runtime.h"
#include "platform/windows/dock/dock_animation_targets.h"
#include <iostream>
#include <sstream>
#include <map>
#include <set>

using namespace lume::platform::windows;
using namespace lume::minimize_animation;

namespace {
struct Layout {
    LONG bar = 0;
    std::vector<dock_slots::Slot> icons;
    std::map<HMONITOR, dock_animation::Publisher> screens;
    std::set<HMONITOR> current;

    static BOOL CALLBACK Publish(HMONITOR monitor, HDC, LPRECT, LPARAM data) {
        auto& layout=*reinterpret_cast<Layout*>(data);
        MONITORINFO info{sizeof(info)};
        if (!GetMonitorInfoW(monitor,&info)) return TRUE;
        layout.current.insert(monitor);
        const RECT area=info.rcWork;
        const LONG x=area.left+(area.right-area.left)/2;
        const LONG y=area.bottom;
        dock_animation::Targets table{};
        table.bar=table.icons=layout.bar;
        table.slots[table.count++]={dock_animation::QigeWorkArea,0,0,x-22,y-44,x+22,y};
        for (const auto& icon:layout.icons) {
            POINT center{(icon.left+icon.right)/2,(icon.top+icon.bottom)/2};
            if (PtInRect(&info.rcMonitor,center) && table.count<dock_animation::Capacity)
                table.slots[table.count++]=icon;
        }
        layout.screens[monitor].Publish(monitor,table);
        return TRUE;
    }
    void Update(std::istream& line) {
        LONG handle;
        if (!(line>>handle)) return;
        std::vector<dock_slots::Slot> next;
        dock_slots::Slot slot{};
        while (line>>slot.kind>>slot.key>>slot.left>>slot.top>>slot.right>>slot.bottom) {
            if ((slot.kind==dock_slots::WindowSlot || slot.kind==dock_slots::ProgramSlot) &&
                slot.key && slot.left<slot.right && slot.top<slot.bottom) next.push_back(slot);
            if (next.size()>=dock_animation::Capacity-1) break;
        }
        bar=handle;
        icons.swap(next);
        current.clear();
        EnumDisplayMonitors(nullptr,nullptr,Publish,reinterpret_cast<LPARAM>(this));
        for (auto i=screens.begin();i!=screens.end();)
            if (current.count(i->first)) ++i;
            else i=screens.erase(i);
    }
    void Click(std::istream& line) {
        ULONGLONG program,window;
        RECT rect{};
        if (!(line>>program>>window>>rect.left>>rect.top>>rect.right>>rect.bottom)) return;
        auto i=screens.find(MonitorFromRect(&rect,MONITOR_DEFAULTTONULL));
        if (i!=screens.end() && i->second.RecordClick(program,window,rect) && window) {
            HWND app=reinterpret_cast<HWND>(static_cast<UINT_PTR>(window));
            if (IsWindowVisible(app) && !IsIconic(app))
                PostMessageW(app,dock_animation::ActivatedMessage(),0,0);
        }
    }
};
}
int wmain() {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    Layout layout;
    auto animation=std::make_unique<MinimizeAnimationRuntime>();
    for (std::string input; std::getline(std::cin,input); ) {
        std::istringstream line(input);
        char op;
        if (!(line>>op)) continue;
        if (op=='D') layout.Update(line);
        if (op=='A') layout.Click(line);
        if (op=='C') {
            Preferences p;
            p.enabled=p.dockOnly=true;
            p.unhideTaskbar=false;
            if (!(line>>p.durationMs>>p.restore>>p.launch>>p.close) || !Valid(p)) return 2;
            if (!animation->Configure(p)) {
                // The default runtime rolls both hosts back if either module
                // cannot be loaded. Allow the native host to continue on its
                // own in that case. The next startup tries both again.
                const auto status=animation->Snapshot();
                if (status.error!=MinimizeAnimationError::HookInstall ||
                    status.systemError!=ERROR_MOD_NOT_FOUND || status.pendingCleanup) return 3;
                MinimizeAnimationScope native;
                native.requireBothArchitectures=false;
                animation=std::make_unique<MinimizeAnimationRuntime>(native);
                if (!animation->Configure(p)) return 3;
            }
        }
    }
    return animation->Stop() ? 0 : 4;
}
'@
}

# The upstream publisher normally lives inside the Dock process. Here the Dock and
# player are separate. Supply only destinations for our own marked layout, leaving
# the regular Lume tables, click-only rules and all window eligibility checks alone.
function Add-GenieLayout([string]$Header) {
    $marker = 'inline bool Find(HWND source, DWORD owner, Destination& result, bool consumeClick = false, bool clickOnly = false,'
    $original = 'if (!matched && !clickOnly) matched = VisibleTarget(*table, monitor, owner, source, program, result, minimizing);'
    $adapter = @'
// Modified for Qige, 2026-12-18. External Dock coordinates and work-area fallback.
constexpr LONG QigeWorkArea = 5;
inline bool QigeTarget(const Targets& table, HMONITOR monitor, HWND source,
                       ULONGLONG program, Destination& result) {
    const auto window = reinterpret_cast<UINT_PTR>(source);
    for (int attempt=0; attempt<3; ++attempt) {
        LONG serial=table.sequence;
        if (serial & 1) { Sleep(1); continue; }
        const LONG count=std::clamp(table.count,0L,Capacity);
        auto match=table.slots[0];
        if (!count || match.kind!=QigeWorkArea) return false;
        for (LONG i=1; i<count; ++i) {
            const auto slot=table.slots[i];
            if (slot.kind==dock_slots::WindowSlot && window && slot.key==window) { match=slot; break; }
            if (slot.kind==dock_slots::ProgramSlot && program && slot.key==program) match=slot;
        }
        MemoryBarrier();
        if (serial!=table.sequence) continue;
        RECT rect{match.left,match.top,match.right,match.bottom};
        if (IsRectEmpty(&rect) || MonitorFromRect(&rect,MONITOR_DEFAULTTONULL)!=monitor) return false;
        result={rect,0};
        return true;
    }
    return false;
}
'@
    $text = [IO.File]::ReadAllText($Header)
    if (!$text.Contains($marker) -or !$text.Contains($original)) { throw 'Unexpected Lume layout interface' }
    $text = $text.Replace($marker, $adapter + [char]10 + $marker)
    $text = $text.Replace($original, 'if (!matched && !clickOnly) matched = QigeTarget(*table, monitor, source, program, result) || VisibleTarget(*table, monitor, owner, source, program, result, minimizing);')
    [IO.File]::WriteAllText($Header, $text, [Text.UTF8Encoding]::new($false))
}

# The original blank-frame test includes the title bar. A painted caption does
# not mean that the application's client area has delivered its first frame.
function Add-GenieFirstPaintCheck([string]$Source) {
    $marker='// Some accelerated windows acknowledge PrintWindow before painting their first frame.'
    $check=@'
        // Qige, 2026-12-18. Reuse the normal bounded first-show retries when
        // only the non-client frame is drawn. Leave restores and closes alone.
        if (a.captureAfterShow && a.kind==Kind::Launch) {
            RECT client{};
            if (GetClientRect(a.target,&client)) {
                MapWindowPoints(a.target,nullptr,reinterpret_cast<POINT*>(&client),2);
                RECT visible{};
                if (IntersectRect(&visible,&client,&a.rect) && !EqualRect(&visible,&a.rect) &&
                    visible.right-visible.left>=40 && visible.bottom-visible.top>=40) {
                    OffsetRect(&visible,-a.rect.left,-a.rect.top);
                    InflateRect(&visible,-2,-2);
                    const auto* data=static_cast<const DWORD*>(a.image.bits);
                    const DWORD first=data[visible.top*w+visible.left];
                    bool solid=true;
                    for (LONG y=visible.top; solid && y<visible.bottom; ++y)
                        solid=std::all_of(data+y*w+visible.left,data+y*w+visible.right,
                            [first](DWORD value){return value==first;});
                    if (solid) return false;
                }
            }
        }
'@
    $text=[IO.File]::ReadAllText($Source)
    if (!$text.Contains($marker)) { throw 'Unexpected first-frame interface' }
    [IO.File]::WriteAllText($Source,$text.Replace($marker,$marker+[char]10+$check),[Text.UTF8Encoding]::new($false))
}

# Upstream only accepts a new captioned window or a matching physical Dock click.
# Qige's panel, Explorer and tray launches do not come from a visible Dock button.
function Add-GenieLaunchRules([string]$Source) {
    $marker='const bool caption=(GetWindowLongPtrW(target,GWL_STYLE)&WS_CAPTION)==WS_CAPTION;'
    $rule='clickOnly=!caption || seen.count(target)!=0 || seen.size()>=4096;'
    $eligibility=@'
        // Qige, 2026-12-18. A genuine hidden-to-visible transition can come
        // from outside the Dock. Do not treat focus changes as launches.
        const LONG_PTR style=GetWindowLongPtrW(target,GWL_STYLE);
        const LONG_PTR extended=GetWindowLongPtrW(target,GWL_EXSTYLE);
        const bool caption=(style&WS_CAPTION)==WS_CAPTION;
        RECT bounds{};
        const bool mainSurface=(extended&WS_EX_APPWINDOW) || (style&WS_THICKFRAME) ||
            (GetWindowRect(target,&bounds) && bounds.right-bounds.left>=240 &&
             bounds.bottom-bounds.top>=140 && GetWindowTextLengthW(target)>0);
        const bool openingApp=preferences.dockOnly && origin==Origin::BeforeShow &&
            !(extended&(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE)) && (caption || mainSurface);
'@
    $text=[IO.File]::ReadAllText($Source)
    if (!$text.Contains($marker) -or !$text.Contains($rule)) { throw 'Unexpected Lume opening rules' }
    $text=$text.Replace('        '+$marker,$eligibility)
    $text=$text.Replace($rule,'clickOnly=!openingApp && (!caption || seen.count(target)!=0 || seen.size()>=4096);')
    [IO.File]::WriteAllText($Source,$text,[Text.UTF8Encoding]::new($false))
}

# TaskbarEdge mirrors the bottom rows in a separate DWM window. PrintWindow
# captures only the application. Carry that edge in the outgoing mesh as well.
function Add-GenieMinimizeEdge([string]$Source) {
    $helper=@'
// Qige, 2026-12-30. Match TaskbarEdge.Gap in physical monitor coordinates.
LONG QigeEdgeRows(const MONITORINFO& info, RECT client, RECT frame, RECT bar, bool maximized, bool borderless) {
    const RECT& screen=info.rcMonitor;
    if (info.rcWork.bottom!=screen.bottom || bar.left>screen.left || bar.right<screen.right ||
        bar.top<screen.top+(screen.bottom-screen.top)/2 || bar.top>screen.bottom || bar.bottom<screen.bottom ||
        frame.left>client.left || frame.right<client.right || frame.top>client.top) return 0;
    // The extended frame can end at either the client or the monitor edge.
    client.bottom=std::min(client.bottom,frame.bottom);
    const LONG rows=screen.bottom-client.bottom;
    if ((rows!=1 && rows!=2) || client.bottom<=client.top) return 0;
    client.bottom=screen.bottom;
    return (maximized && EqualRect(&client,&info.rcWork)) || (borderless && EqualRect(&client,&screen)) ? rows : 0;
}
LONG QigeMinimizeEdge(HWND source, Packet& packet) {
    if (packet.motion!=Motion::Minimize) return 0;
    MONITORINFO info{sizeof(info)};
    RECT client{},bar{};
    if (!GetMonitorInfoW(MonitorFromRect(&packet.window,MONITOR_DEFAULTTONULL),&info) ||
        !GetClientRect(source,&client)) return 0;
    MapWindowPoints(source,nullptr,reinterpret_cast<POINT*>(&client),2);
    const LONG gap=info.rcMonitor.bottom-std::min(client.bottom,packet.window.bottom);
    if (gap!=1 && gap!=2) return 0;
    const auto style=GetWindowLongPtrW(source,GWL_STYLE);
    const bool borderless=!(style&WS_CAPTION) && ((style&WS_POPUP) || !(style&WS_THICKFRAME));
    const bool maximized=IsZoomed(source);
    HWND tray=FindWindowW(L"Shell_TrayWnd",nullptr), secondary=nullptr;
    for (;;) {
        BYTE alpha=255;
        DWORD flags=0;
        if (tray && GetWindowRect(tray,&bar) && GetLayeredWindowAttributes(tray,nullptr,&alpha,&flags) &&
            (flags&LWA_ALPHA) && !alpha) {
            const LONG rows=QigeEdgeRows(info,client,packet.window,bar,maximized,borderless);
            if (rows) {
                packet.window.bottom=info.rcMonitor.bottom;
                return rows;
            }
        }
        tray=secondary=FindWindowExW(nullptr,secondary,L"Shell_SecondaryTrayWnd",nullptr);
        if (!tray) return 0;
    }
}
'@
    $sampling=@'
    float2 sampleUV=v.uv;
    if (edgeRows>0) {
        // Preserve 1:1 texels on the first frame. Only repeat the last
        // client rows, even if the texture includes a non-client border.
        float y=v.uv.y*windowRect.w;
        if (y>=windowRect.w-edgeRows) y-=edgeRows;
        sampleUV.y=y/textureHeight;
        radius*=ease(progress/.12);
    }
'@
    $text=[IO.File]::ReadAllText($Source)
    $edits=[ordered]@{
        'struct Playback {'=$helper+[char]10+'struct Playback {'
        '    float zoom;'='    float zoom, edgeRows, textureHeight;'
        'zoom, pad[3];'='zoom, edgeRows, textureHeight, pad;'
        '    float2 q=abs'=$sampling+[char]10+'    float2 q=abs'
        'picture.Sample(linearClamp,v.uv)'='picture.Sample(linearClamp,sampleUV)'
        # Validate the original packet and keep the original texture pitch/height.
        '        RECT canvas{};'='        const LONG edgeRows=QigeMinimizeEdge(source,packet);'+[char]10+'        RECT canvas{};'
        '        relative(packet.window,'='        a->constants.edgeRows=float(edgeRows); a->constants.textureHeight=float(h);'+[char]10+'        relative(packet.window,'
        # Compose the visible first frame before allowing the application to hide.
        '        a->start=Clock::now();'='        if (edgeRows) DwmFlush();'+[char]10+'        a->start=Clock::now();'
    }
    foreach ($anchor in $edits.Keys) {
        if (!$text.Contains($anchor)) { throw "Unexpected Genie renderer interface: $anchor" }
        $text=$text.Replace($anchor,$edits[$anchor])
    }
    [IO.File]::WriteAllText($Source,$text,[Text.UTF8Encoding]::new($false))
}

# A Windows desktop can reject a new animation module path with error 126
# even though the file loaded correctly. Keep the normal player and renderer,
# and retry only a byte-identical, previously working copy for this login.
function Add-GenieHostRecovery([string]$Source) {
    $helpers=@'
// Qige, 2026-12-22. One last successful directory per login and architecture.
#pragma once
#include <windows.h>
#include <filesystem>
#include <fstream>
#include <array>
#include <cstring>
namespace qige_animation {
namespace fs=std::filesystem;
std::string LoginId() {
    TOKEN_STATISTICS stats{};
    DWORD size=0;
    if (!GetTokenInformation(GetCurrentProcessToken(),TokenStatistics,&stats,sizeof(stats),&size))
        return {};
    return std::to_string(stats.AuthenticationId.HighPart)+"-"+std::to_string(stats.AuthenticationId.LowPart);
}
fs::path Previous(const fs::path& record,const std::string& login) {
    std::error_code ec;
    const auto flags=GetFileAttributesW(record.c_str());
    if (login.empty() || flags==INVALID_FILE_ATTRIBUTES || (flags&FILE_ATTRIBUTE_REPARSE_POINT) ||
        fs::file_size(record,ec)>4096 || ec) return {};
    std::ifstream in(record,std::ios::binary);
    std::string id,dir;
    if (!std::getline(in,id) || id!=login || !std::getline(in,dir) ||
        dir.size()<3 || dir[1]!=':' || dir[2]!='\\' || dir.find('\0')!=std::string::npos) return {};
    auto path=fs::u8path(dir);
    return path.is_absolute() && GetDriveTypeW(path.root_path().c_str())==DRIVE_FIXED ? path : fs::path{};
}
void Remember(const fs::path& record,const std::string& login,const fs::path& dir) {
    if (login.empty() || Previous(record,login)==dir) return;
    const auto data=login+"\n"+dir.u8string()+"\n";
    const auto temp=record.wstring()+L"."+std::to_wstring(GetCurrentProcessId());
    HANDLE file=CreateFileW(temp.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr);
    if (file==INVALID_HANDLE_VALUE) return;
    DWORD written=0;
    const auto ok=WriteFile(file,data.data(),static_cast<DWORD>(data.size()),&written,nullptr);
    CloseHandle(file);
    if (!ok || written!=data.size() || !MoveFileExW(temp.c_str(),record.c_str(),MOVEFILE_REPLACE_EXISTING))
        DeleteFileW(temp.c_str());
}
struct VerifiedCopy {
    HANDLE file=INVALID_HANDLE_VALUE;
    ~VerifiedCopy() { if (file!=INVALID_HANDLE_VALUE) CloseHandle(file); }
    bool Matches(const fs::path& original,const fs::path& copy) {
        if (file!=INVALID_HANDLE_VALUE) { CloseHandle(file); file=INVALID_HANDLE_VALUE; }
        // Never trust a saved path. Exclude links and retain the read-only
        // share until the host stops, including while Windows uses this DLL.
        file=CreateFileW(copy.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,
                         FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
        if (file==INVALID_HANDLE_VALUE) return false;
        BY_HANDLE_FILE_INFORMATION info{};
        if (!GetFileInformationByHandle(file,&info) || (info.dwFileAttributes&
                (FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY))) return false;
        std::wstring finalPath(32768,L'\0');
        auto length=GetFinalPathNameByHandleW(file,finalPath.data(),static_cast<DWORD>(finalPath.size()),0);
        if (!length || length>=finalPath.size() || _wcsicmp(finalPath.c_str(),(L"\\\\?\\"+copy.wstring()).c_str())) return false;
        std::ifstream source(original,std::ios::binary);
        std::array<char,16384> a,b;
        DWORD count=0;
        while (source) {
            source.read(a.data(),a.size());
            if (!ReadFile(file,b.data(),static_cast<DWORD>(b.size()),&count,nullptr) ||
                source.gcount()!=count || std::memcmp(a.data(),b.data(),count)!=0) return false;
        }
        return source.eof() && !source.bad();
    }
};
}
'@
    $start='        hookModule=LoadLibraryExW(path.c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);'
    $end='        } else error=GetLastError();'
    $recovery=@'
        };
        const fs::path primary(path);
        auto active=primary.parent_path();
        const auto root=active.parent_path();
        const auto record=root/("last-"+std::to_string(NativeBits)+".txt");
        install(primary);
        try {
            const auto login=LoginId();
            if (error==ERROR_MOD_NOT_FOUND && hookModule && !cbt && !shown) {
                auto retry=[&](const fs::path& dir) {
                    if (dir.empty() || dir==active || !previous.Matches(primary,dir/primary.filename())) return;
                    active=dir;
                    FreeLibrary(hookModule);
                    install(dir/primary.filename());
                };
                retry(Previous(record,login));
                // Releases predating the per-architecture records used 24 hex
                // digits for their installations. Look only inside this cache.
                if (error==ERROR_MOD_NOT_FOUND && !state->targetThread) {
                    unsigned tried=0;
                    for (const auto& item:fs::directory_iterator(root)) {
                        if (error!=ERROR_MOD_NOT_FOUND || !hookModule || cbt || shown || tried>=4) break;
                        const auto name=item.path().filename().wstring();
                        if (name.size()!=24 || name.find_first_not_of(L"0123456789ABCDEF")!=std::wstring::npos ||
                            item.path()==primary.parent_path() || (GetFileAttributesW(item.path().c_str())&FILE_ATTRIBUTE_REPARSE_POINT)) continue;
                        ++tried;
                        retry(item.path());
                    }
                }
            }
            // Scoped fixtures never change the desktop's recovery record.
            if (!error && !state->targetThread) Remember(record,login,active);
        } catch (const std::exception&) { /* A missing cache cannot disable a working renderer. */ }
'@
    $pacing=@'
// Qige, 2026-12-22. Some drivers return from DwmFlush immediately. Keep
// the renderer on its normal clock, with a delay only for early returns.
#include <chrono>
struct FramePacer {
    using Clock=std::chrono::steady_clock;
    HANDLE timer=CreateWaitableTimerExW(nullptr,nullptr,CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,TIMER_ALL_ACCESS);
    Clock::time_point last{};
    long long period=166666;
    ~FramePacer() { if (timer) CloseHandle(timer); }
    void Wait(Clock::time_point start) {
        if (start-last>std::chrono::milliseconds(100)) {
            DWM_TIMING_INFO timing{sizeof(timing)};
            const auto& rate=timing.rateRefresh;
            if (SUCCEEDED(DwmGetCompositionTimingInfo(nullptr,&timing)) && rate.uiNumerator && rate.uiDenominator) {
                const auto interval=10000000LL*rate.uiDenominator/rate.uiNumerator;
                if (interval>=16000 && interval<=420000) period=interval;
            }
        }
        last=start;
        DwmFlush();
        const auto elapsed=std::chrono::duration_cast<std::chrono::nanoseconds>(Clock::now()-start).count()/100;
        if (elapsed*4>=period*3) return;
        LARGE_INTEGER due{};
        due.QuadPart=elapsed-period;
        if (timer && SetWaitableTimer(timer,&due,0,nullptr,nullptr,FALSE))
            WaitForSingleObject(timer,50);
        else Sleep(static_cast<DWORD>((period-elapsed+9999)/10000));
    }
};
'@
    $frame='if (renderer->Playing() && FAILED(DwmFlush())) Sleep(8);'
    $text=[IO.File]::ReadAllText($Source)
    $first=$text.IndexOf($start)
    if ($first -lt 0 -or !$text.Contains('    HMODULE hookModule=nullptr;')) { throw 'Unexpected Lume host startup' }
    $last=$text.IndexOf($end,$first)+$end.Length
    if ($last -le $first) { throw 'Unexpected Lume host error handling' }
    $install=$text.Substring($first,$last-$first).Replace('path.c_str()','module.c_str()') -replace '(?m)^','    '
    # The packaged animation DLL is statically linked except for Windows libraries.
    $install=$install.Replace('LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32','LOAD_LIBRARY_SEARCH_SYSTEM32')
    $text=$text.Substring(0,$first)+"        auto install=[&](const fs::path& module) {"+[char]10+$install+[char]10+$recovery+$text.Substring($last)
    $text=$text.Replace('    HMODULE hookModule=nullptr;', '    VerifiedCopy previous;'+[char]10+'    HMODULE hookModule=nullptr;')
    $text=$text.Replace('#include <filesystem>', '#include "qige_animation_cache.h"'+[char]10+'using namespace qige_animation;')
    if (!$text.Contains($frame) -or !$text.Contains('renderer->Frame();')) { throw 'Unexpected Lume frame loop' }
    $text=$text.Replace('int WINAPI wWinMain(', $pacing+[char]10+'int WINAPI wWinMain(')
    $text=$text.Replace('        HANDLE waits[]={stop,owner};','        FramePacer pacer;'+[char]10+'        HANDLE waits[]={stop,owner};')
    $text=$text.Replace('renderer->Frame();','const auto start=FramePacer::Clock::now();'+[char]10+'                renderer->Frame();')
    $text=$text.Replace($frame,'if (renderer->Playing()) pacer.Wait(start);')
    [IO.File]::WriteAllText((Join-Path (Split-Path $Source) 'qige_animation_cache.h'),$helpers,[Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($Source,$text,[Text.UTF8Encoding]::new($false))
}
