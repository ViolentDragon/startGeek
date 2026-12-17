using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

namespace Qige
{
    internal sealed class DockApplication
    {
        internal AppEntry Entry;
        internal IslandNotice Window;
    }

    internal static class DockWindows
    {
        internal static bool Fullscreen()
        {
            var foreground = GetForegroundWindow();
            return foreground != IntPtr.Zero && foreground != GetShellWindow() &&
                DesktopIsland.ShouldTuckOnPrimaryScreen(foreground,includeMaximized:false);
        }

        internal static List<DockApplication> Read()
        {
            var apps = new Dictionary<string,DockApplication>(StringComparer.OrdinalIgnoreCase);
            using (var me = Process.GetCurrentProcess())
            {
                var visited = new HashSet<uint>();
                EnumWindows((window,state) =>
                {
                    if (!IsIsolatedAppWindow(window)) return true;
                    uint pid;
                    GetWindowThreadProcessId(window,out pid);
                    if (pid == 0 || pid == me.Id || !visited.Add(pid)) return true;
                    try
                    {
                        using (var process = Process.GetProcessById((int)pid))
                        {
                            if (process.SessionId != me.SessionId) return true;
                            string path = process.MainModule.FileName;
                            if (String.Equals(process.ProcessName,"ApplicationFrameHost",StringComparison.OrdinalIgnoreCase) ||
                                String.Equals(process.ProcessName,"ShellExperienceHost",StringComparison.OrdinalIgnoreCase) ||
                                apps.ContainsKey(path)) return true;
                            apps.Add(path,new DockApplication
                            {
                                Entry = AppEntry.FromFile(path,""),
                                Window = new IslandNotice
                                {
                                    TargetWindow = window, TargetProcess = pid,
                                    TargetProcessName = process.ProcessName, TargetProcessStarted = process.StartTime
                                }
                            });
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

        private static bool IsIsolatedAppWindow(IntPtr window)
        {
            if (!IsWindowVisible(window) || window == GetShellWindow() || GetWindowTextLength(window) == 0) return false;
            const int extendedStyle = -20, toolWindow = 0x80, appWindow = 0x40000;
            int style = GetWindowLong(window,extendedStyle);
            if ((style & appWindow) == 0 && ((style & toolWindow) != 0 || GetWindow(window,4) != IntPtr.Zero))
                return false;
            int cloaked;
            return DwmGetWindowAttribute(window,14,out cloaked,sizeof(int)) != 0 || cloaked == 0;
        }

        private delegate bool VisitWindow(IntPtr window,IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumWindows(VisitWindow visit,IntPtr state);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window,uint command);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr window,int index);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    }
}
