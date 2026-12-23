using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Qige
{
    internal sealed class DockApplication
    {
        internal AppEntry Entry;
        internal IslandNotice Window;
        internal string ShellTarget;
        internal readonly List<IntPtr> Handles=new List<IntPtr>();

        internal bool Matches(string target)
        {
            return String.Equals(Entry.Target,target,StringComparison.OrdinalIgnoreCase) ||
                (ShellTarget!=null && String.Equals(ShellTarget,target,StringComparison.OrdinalIgnoreCase));
        }
    }

    internal static partial class DockWindows
    {
        private const int ExtendedStyle=-20, Topmost=0x8, ToolWindow=0x80, NoActivate=0x08000000;
        private const uint PreviousWindow=3, NoZOrder=0x4;

        // Only a visible background window needs a return destination. A minimized
        // window can use the normal Windows minimize/restore cycle, including maximized apps.
        internal sealed class WindowToggle
        {
            private struct WindowRef
            {
                internal readonly IntPtr Handle;
                private readonly uint process,thread;

                internal WindowRef(IntPtr handle)
                {
                    Handle=handle;
                    thread=GetWindowThreadProcessId(handle,out process);
                }

                internal bool Available
                {
                    get
                    {
                        uint pid;
                        return thread!=0 && GetWindowThreadProcessId(Handle,out pid)==thread && pid==process &&
                            IsWindowVisible(Handle) && !IsIconic(Handle) && IsWindowEnabled(Handle);
                    }
                }
            }

            private IslandNotice raised,recent;
            private int clickedAt;
            private WindowRef previous,above;

            internal void Clear() { raised=recent=null; }

            internal IslandNotice Recent
            {
                get
                {
                    if (unchecked((uint)(Environment.TickCount-clickedAt))>DockSettings.MaxDuration) recent=null;
                    return recent;
                }
            }

            internal void OnRefresh()
            {
                if (recent!=null && !IsWindowVisible(recent.TargetWindow)) recent=null;
                if (raised!=null && (GetForegroundWindow()!=raised.TargetWindow || IsIconic(raised.TargetWindow))) raised=null;
            }

            internal bool TryReturn(IslandNotice app)
            {
                var last=raised;
                raised=null;
                recent=app;
                clickedAt=Environment.TickCount;
                // Leave modal dialogs to the activation path instead of hiding their owner.
                var window=app.TargetWindow;
                if (!IsWindowVisible(window) || IsIconic(window) || IslandNoticeActions.InputWindow(app)!=window) return false;
                var foreground=GetForegroundWindow();
                if (foreground!=window)
                {
                    // The foreground can be an owned dialog, or temporarily cloaked
                    // by the open animation. It need not qualify for its own Dock tile.
                    if (foreground!=IntPtr.Zero && foreground!=DesktopSurface() &&
                        (GetWindowLong(foreground,ExtendedStyle)&NoActivate)==0)
                    {
                        previous=new WindowRef(foreground);
                        above=new WindowRef(GetWindow(window,PreviousWindow));
                        raised=app;
                    }
                    return false;
                }

                if (last!=null && last.TargetWindow==window && last.TargetProcess==app.TargetProcess &&
                    last.TargetProcessStarted==app.TargetProcessStarted && previous.Available &&
                    SetForegroundWindow(previous.Handle))
                {
                    // Return behind intervening windows as well, without moving,
                    // resizing or changing the always-on-top status of either window.
                    const uint keepBoundsAndFocus=0x1|0x2|0x10|0x200|0x4000;
                    if (above.Handle!=previous.Handle && above.Available &&
                        ((GetWindowLong(window,ExtendedStyle)^GetWindowLong(above.Handle,ExtendedStyle)) & Topmost)==0)
                        SetWindowPos(window,above.Handle,0,0,0,0,keepBoundsAndFocus);
                    return true;
                }

                const int minimize=6;
                ShowWindowAsync(window,minimize);
                return true;
            }
        }

        internal static void SetDesktopStyle(IntPtr window)
        {
            SetWindowLong(window,ExtendedStyle,GetWindowLong(window,ExtendedStyle) | ToolWindow | NoActivate);
        }

        internal static void KeepOnDesktop(IntPtr window,IntPtr backdrop)
        {
            var desktop = DesktopSurface();
            var previous = GetWindow(desktop,PreviousWindow);
            if (backdrop == IntPtr.Zero ? previous == window :
                previous == backdrop && GetWindow(backdrop,PreviousWindow) == window) return;
            const uint noMove=0x2, noSize=0x1, noActivate=0x10, noOwnerZOrder=0x200;
            const uint flags=noMove | noSize | noActivate | noOwnerZOrder;
            if (SetWindowPos(window,InsertionPoint(desktop,window,backdrop),0,0,0,0,flags) && backdrop != IntPtr.Zero)
                SetWindowPos(backdrop,window,0,0,0,0,flags);
        }

        internal static IntPtr DesktopWindowMessage(IntPtr window,IntPtr backdrop,int message,IntPtr lParam,ref bool handled)
        {
            if (message == 0x0021) // WM_MOUSEACTIVATE
            {
                handled=true;
                return new IntPtr(3); // MA_NOACTIVATE, still deliver the click.
            }
            if (message == 0x0046) // WM_WINDOWPOSCHANGING
            {
                var position = (WindowPosition)Marshal.PtrToStructure(lParam,typeof(WindowPosition));
                if ((position.Flags & NoZOrder) == 0)
                {
                    position.InsertAfter=InsertionPoint(DesktopSurface(),window,backdrop);
                    Marshal.StructureToPtr(position,lParam,false);
                }
            }
            return IntPtr.Zero;
        }

        private static IntPtr InsertionPoint(IntPtr desktop,IntPtr window,IntPtr backdrop)
        {
            // Follow Explorer when Show Desktop moves the shell up in the window order.
            if (desktop == IntPtr.Zero) return new IntPtr(1); // HWND_BOTTOM
            var previous=GetWindow(desktop,PreviousWindow);
            while (previous != IntPtr.Zero && (previous == window || previous == backdrop))
                previous=GetWindow(previous,PreviousWindow);
            if (previous == IntPtr.Zero || (GetWindowLong(previous,ExtendedStyle) & Topmost) != 0)
                return IntPtr.Zero; // HWND_TOP within the ordinary window group.
            return previous;
        }

        private static IntPtr DesktopSurface()
        {
            var shell = GetShellWindow();
            var foreground = GetForegroundWindow();
            if (shell == IntPtr.Zero || foreground == IntPtr.Zero || foreground == shell) return shell;
            uint owner, shellOwner;
            GetWindowThreadProcessId(foreground,out owner);
            GetWindowThreadProcessId(shell,out shellOwner);
            if (owner != shellOwner || FindWindowEx(foreground,IntPtr.Zero,"SHELLDLL_DefView",null) == IntPtr.Zero)
                return shell;
            var name = new StringBuilder(16);
            GetClassName(foreground,name,name.Capacity);
            return name.ToString() == "WorkerW" ? foreground : shell;
        }

        private static AppEntry ReadEntry(uint id,List<DockApplication> previous,out DateTime started,out string shellTarget)
        {
            shellTarget=null;
            started=default(DateTime);
            const uint QueryLimitedInformation=0x1000;
            using (var process=OpenProcess(QueryLimitedInformation,false,id))
            {
                long created,exit,kernel,user;
                if (process.IsInvalid || !GetProcessTimes(process,out created,out exit,out kernel,out user)) return null;
                started=DateTime.FromFileTime(created);
                // Reuse only the last snapshot, and only for the same process lifetime.
                // Window handles and running indicators are always enumerated afresh.
                if (previous!=null)
                    foreach (var app in previous)
                        if (app.Window.TargetProcess==id && app.Window.TargetProcessStarted==started)
                        {
                            shellTarget=app.ShellTarget;
                            return app.Entry;
                        }

                int size=512;
                var path=new StringBuilder(size);
                if (!QueryFullProcessImageName(process,0,path,ref size))
                {
                    if (Marshal.GetLastWin32Error()!=122) return null;
                    size=32768;
                    path=new StringBuilder(size);
                    if (!QueryFullProcessImageName(process,0,path,ref size)) return null;
                }
                string file=path.ToString();
                string name=System.IO.Path.GetFileNameWithoutExtension(file);
                if (String.Equals(name,"ApplicationFrameHost",StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(name,"ShellExperienceHost",StringComparison.OrdinalIgnoreCase)) return null;
                // AppsFolder pins keep the same application ID across package version changes.
                var appId=new StringBuilder(256);
                int length=appId.Capacity;
                if (GetApplicationUserModelId(process,ref length,appId)==0 && appId.Length>0)
                    shellTarget=AppEntry.ShellPrefix+appId;
                // Only identity is needed. Icon names always come from the saved pins.
                return AppEntry.FromFile(file,"",false);
            }
        }

        internal static List<DockApplication> Read(List<DockApplication> previous=null,IslandNotice recent=null,
            ISet<string> background=null)
        {
            var apps = new Dictionary<string,DockApplication>(StringComparer.OrdinalIgnoreCase);
            using (var me = Process.GetCurrentProcess())
            {
                uint session;
                if (!ProcessIdToSessionId((uint)me.Id,out session)) return new List<DockApplication>();
                var visited = new Dictionary<uint,DockApplication>();
                var hidden = new HashSet<uint>();
                EnumWindows((window,state) =>
                {
                    // Skip our own HWNDs before a title query can synchronously call the UI thread.
                    uint pid;
                    GetWindowThreadProcessId(window,out pid);
                    if (pid == 0 || pid == me.Id) return true;
                    // A client sent to the tray can still own its hidden main window.
                    // Its dot stays on, but never offer a hidden window as a click target.
                    bool visible=IsWindowVisible(window);
                    if (visible)
                    {
                        if (!IsIsolatedAppWindow(window,recent)) return true;
                    }
                    else
                    {
                        if (background==null || visited.ContainsKey(pid) || hidden.Contains(pid) ||
                            GetWindowTextLength(window)==0) return true;
                        hidden.Add(pid);
                    }
                    DockApplication app;
                    if (visited.TryGetValue(pid,out app))
                    {
                        if (app != null) app.Handles.Add(window);
                        return true;
                    }
                    if (visible) visited.Add(pid,null);
                    try
                    {
                        uint ownerSession;
                        if (!ProcessIdToSessionId(pid,out ownerSession) || session!=ownerSession) return true;
                        DateTime started;
                        string shellTarget;
                        var entry=ReadEntry(pid,previous,out started,out shellTarget);
                        if (entry==null) return true;
                        if (!visible)
                        {
                            background.Add(entry.Target);
                            if (shellTarget!=null) background.Add(shellTarget);
                            return true;
                        }
                        if (!apps.TryGetValue(entry.Target,out app))
                        {
                            app=new DockApplication
                            {
                                Entry = entry,
                                ShellTarget = shellTarget,
                                Window = new IslandNotice
                                {
                                    TargetWindow = window, TargetProcess = pid, TargetProcessStarted = started,
                                    TargetProcessName = System.IO.Path.GetFileNameWithoutExtension(entry.Target)
                                }
                            };
                            apps.Add(entry.Target,app);
                        }
                        visited[pid]=app;
                        app.Handles.Add(window);
                    }
                    catch (Win32Exception) { }
                    catch (InvalidOperationException) { }
                    catch (ArgumentException) { }
                    catch (NotSupportedException) { }
                    catch (UnauthorizedAccessException) { }
                    return true;
                },IntPtr.Zero);
            }
            return apps.Values.OrderBy(app => app.Entry.Name,StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(app => app.Entry.Target,StringComparer.OrdinalIgnoreCase).ToList();
        }

        internal static bool IsIsolatedAppWindow(IntPtr window,IslandNotice recent=null)
        {
            if (!IsWindowVisible(window) || window == GetShellWindow() || GetWindowTextLength(window) == 0) return false;
            return IsApplicationFrame(window,recent);
        }

        internal static bool IsApplicationFrame(IntPtr window,IslandNotice recent=null)
        {
            const int extendedStyle = -20, toolWindow = 0x80, appWindow = 0x40000;
            int style = GetWindowLong(window,extendedStyle);
            if ((style & appWindow) == 0 && ((style & toolWindow) != 0 || GetWindow(window,4) != IntPtr.Zero))
                return false;
            int cloaked;
            if (DwmGetWindowAttribute(window,14,out cloaked,sizeof(int)) != 0 || cloaked==0) return true;
            // Restore animations briefly cloak the real window. Keep only the foreground
            // or the exact recently clicked window, never a shell-cloaked virtual desktop.
            const int appCloaked=1;
            return cloaked==appCloaked && (window==GetForegroundWindow() ||
                (recent!=null && window==recent.TargetWindow && IslandNoticeActions.OwnsWindow(recent)));
        }

        private delegate bool VisitWindow(IntPtr window,IntPtr state);
        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPosition
        {
            public IntPtr Window,InsertAfter;
            public int X,Y,Width,Height;
            public uint Flags;
        }
        [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint process,out uint session);
        [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access,bool inherit,uint process);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int GetApplicationUserModelId(SafeProcessHandle process,ref int length,StringBuilder id);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exit,out long kernel,out long user);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder path,ref int size);
        [DllImport("user32.dll")] private static extern bool EnumWindows(VisitWindow visit,IntPtr state);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window,int command);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window,uint command);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr window,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongW")] private static extern int SetWindowLong(IntPtr window,int index,int style);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr child,string kind,string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int size);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    }
}
