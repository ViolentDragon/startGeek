using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Qige
{
    internal sealed class DockApplication
    {
        internal AppEntry Entry;
        internal IslandNotice Window;
        internal readonly List<IntPtr> Handles=new List<IntPtr>();
    }

    internal static class DockWindows
    {
        private const int ExtendedStyle=-20, Topmost=0x8, ToolWindow=0x80, NoActivate=0x08000000;
        private const uint PreviousWindow=3, NoZOrder=0x4;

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

        internal static List<DockApplication> Read()
        {
            var apps = new Dictionary<string,DockApplication>(StringComparer.OrdinalIgnoreCase);
            using (var me = Process.GetCurrentProcess())
            {
                var visited = new Dictionary<uint,DockApplication>();
                EnumWindows((window,state) =>
                {
                    if (!IsIsolatedAppWindow(window)) return true;
                    uint pid;
                    GetWindowThreadProcessId(window,out pid);
                    if (pid == 0 || pid == me.Id) return true;
                    DockApplication app;
                    if (visited.TryGetValue(pid,out app))
                    {
                        if (app != null) app.Handles.Add(window);
                        return true;
                    }
                    visited.Add(pid,null);
                    try
                    {
                        using (var process = Process.GetProcessById((int)pid))
                        {
                            if (process.SessionId != me.SessionId) return true;
                            string path = process.MainModule.FileName;
                            if (String.Equals(process.ProcessName,"ApplicationFrameHost",StringComparison.OrdinalIgnoreCase) ||
                                String.Equals(process.ProcessName,"ShellExperienceHost",StringComparison.OrdinalIgnoreCase)) return true;
                            if (!apps.TryGetValue(path,out app))
                            {
                                app=new DockApplication
                                {
                                    Entry = AppEntry.FromFile(path,""),
                                    Window = new IslandNotice
                                    {
                                        TargetWindow = window, TargetProcess = pid,
                                        TargetProcessName = process.ProcessName, TargetProcessStarted = process.StartTime
                                    }
                                };
                                apps.Add(path,app);
                            }
                            visited[pid]=app;
                            app.Handles.Add(window);
                        }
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

        internal static bool IsIsolatedAppWindow(IntPtr window)
        {
            if (!IsWindowVisible(window) || window == GetShellWindow() || GetWindowTextLength(window) == 0) return false;
            return IsApplicationFrame(window);
        }

        internal static bool IsAnimationWindow(IntPtr window,bool launching)
        {
            if (window==GetShellWindow() || !IsApplicationFrame(window)) return false;
            int style=GetWindowLong(window,ExtendedStyle);
            if ((style & NoActivate)!=0 && (style & 0x40000)==0) return false;
            if (!launching && GetWindowTextLength(window)==0 && (style & 0x40000)==0 &&
                (GetWindowLong(window,-16) & 0x00C00000)==0 && GetForegroundWindow()!=window)
                return false;
            var name=new StringBuilder(64);
            GetClassName(window,name,name.Capacity);
            switch (name.ToString())
            {
                case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd": case "WorkerW": case "Progman":
                case "Windows.UI.Core.CoreWindow.Tooltip": case "#32768": case "tooltips_class32":
                case "XamlExplorerHostIslandWindow": case "TaskListThumbnailWnd": return false;
                default: return true;
            }
        }

        internal static bool IsShellSurface(string path)
        {
            switch (System.IO.Path.GetFileName(path).ToUpperInvariant())
            {
                case "STARTMENUEXPERIENCEHOST.EXE": case "SHELLEXPERIENCEHOST.EXE":
                case "SEARCHHOST.EXE": case "TEXTINPUTHOST.EXE": return true;
                default: return false;
            }
        }

        // The first frame of a launched app can precede its caption and WS_VISIBLE.
        internal static bool IsApplicationFrame(IntPtr window)
        {
            const int extendedStyle = -20, toolWindow = 0x80, appWindow = 0x40000;
            int style = GetWindowLong(window,extendedStyle);
            if ((style & appWindow) == 0 && ((style & toolWindow) != 0 || GetWindow(window,4) != IntPtr.Zero))
                return false;
            int cloaked;
            return DwmGetWindowAttribute(window,14,out cloaked,sizeof(int)) != 0 || cloaked == 0;
        }

        // Resolve just the HWND that raised the event. Enumerating all processes
        // and extracting their icons belongs to the asynchronous Dock refresh.
        internal static string ApplicationPath(IntPtr window)
        {
            uint pid;
            if (GetWindowThreadProcessId(window,out pid)==0 || pid==0) return null;
            var process=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (process==IntPtr.Zero) return null;
            try
            {
                int length=1024;
                var path=new StringBuilder(length);
                return QueryFullProcessImageName(process,0,path,ref length) ? path.ToString() : null;
            }
            finally { CloseHandle(process); }
        }

        private delegate bool VisitWindow(IntPtr window,IntPtr state);
        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPosition
        {
            public IntPtr Window,InsertAfter;
            public int X,Y,Width,Height;
            public uint Flags;
        }
        [DllImport("user32.dll")] private static extern bool EnumWindows(VisitWindow visit,IntPtr state);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window,uint command);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr window,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongW")] private static extern int SetWindowLong(IntPtr window,int index,int style);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr child,string kind,string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int size);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder path,ref int length);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    }
}
