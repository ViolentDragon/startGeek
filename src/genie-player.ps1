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
