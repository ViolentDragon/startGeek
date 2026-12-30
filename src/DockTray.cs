using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Qige
{
    internal static partial class DockWindows
    {
        // A tray return is armed only for an already running process with a
        // notification icon and no taskbar window when its pin was clicked.
        internal sealed class TrayOrigin
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct IconIdentifier
            {
                internal uint Size;
                internal IntPtr Owner;
                internal uint Id;
                internal Guid Guid;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct IconBounds { internal int Left,Top,Right,Bottom; }

            [DllImport("shell32.dll")]
            private static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon,out IconBounds bounds);

            // Windows looks up tray icons by (owner, id). Probe common IDs only
            // on a pin miss. Unknown IDs and GUID-only icons keep normal toggling.
            private static readonly uint[] IconIds={0,1,2,3,4,5,6,7,8,100,101,1000,1024};
            private IconIdentifier icon;
            private IntPtr main;
            private readonly int requested=Environment.TickCount;
            internal readonly IslandNotice ProcessWindow;

            private TrayOrigin(string path,uint pid,DateTime started)
            {
                ProcessWindow=new IslandNotice { TargetProcess=pid,TargetProcessStarted=started,
                    TargetProcessName=Path.GetFileNameWithoutExtension(path) };
            }

            internal static TrayOrigin Find(string path)
            {
                // SW_HIDE would leave v2rayN's managed visibility out of sync with its HWND.
                if(IsV2rayN(Path.GetFileNameWithoutExtension(path))) return null;
                var processes=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
                try
                {
                    int currentId,session;
                    using (var current=Process.GetCurrentProcess())
                    {
                        currentId=current.Id;
                        session=current.SessionId;
                    }
                    foreach (var process in processes)
                    {
                        try
                        {
                            if (currentId==process.Id || session!=process.SessionId) continue;
                            DateTime started;
                            string shellTarget;
                            var entry=ReadEntry((uint)process.Id,null,out started,out shellTarget);
                            if (entry==null || !String.Equals(path,entry.Target,StringComparison.OrdinalIgnoreCase)) continue;
                            var origin=new TrayOrigin(path,(uint)process.Id,started);
                            if (origin.HasTrayIcon()) return origin;
                        }
                        catch (Win32Exception) { }
                        catch (InvalidOperationException) { }
                        catch (ArgumentException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    return null;
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }

            private bool HasTrayIcon()
            {
                bool visible=false;
                EnumWindows((window,state)=>{
                    uint pid;
                    GetWindowThreadProcessId(window,out pid);
                    if (pid!=ProcessWindow.TargetProcess) return true;
                    if (IsIsolatedAppWindow(window)) { visible=true; return false; }
                    if (icon.Owner!=IntPtr.Zero || IsWindowVisible(window)) return true;
                    var candidate=new IconIdentifier { Size=(uint)Marshal.SizeOf(typeof(IconIdentifier)), Owner=window };
                    foreach (uint id in IconIds)
                    {
                        candidate.Id=id;
                        IconBounds bounds;
                        if (Shell_NotifyIconGetRect(ref candidate,out bounds)<0) continue;
                        icon=candidate;
                        ProcessWindow.TargetWindow=window;
                        break;
                    }
                    return true;
                },IntPtr.Zero);
                return !visible && icon.Owner!=IntPtr.Zero && IslandNoticeActions.OwnsWindow(ProcessWindow);
            }

            private bool Matches(IslandNotice app)
            {
                return app.TargetProcess==ProcessWindow.TargetProcess &&
                    app.TargetProcessStarted==ProcessWindow.TargetProcessStarted;
            }

            internal bool Observe(IslandNotice app)
            {
                if (main==IntPtr.Zero && unchecked((uint)(Environment.TickCount-requested))>10000) return false;
                if (app==null) return main==IntPtr.Zero;
                if (!Matches(app) || IsIconic(app.TargetWindow)) return false;
                if (main==IntPtr.Zero) main=app.TargetWindow;
                return main==app.TargetWindow;
            }

            internal bool TryHide(IslandNotice app)
            {
                IconBounds bounds;
                if (!Matches(app) || app.TargetWindow!=main || GetForegroundWindow()!=main || IslandNoticeActions.InputWindow(app)!=main ||
                    !IslandNoticeActions.OwnsWindow(ProcessWindow) || Shell_NotifyIconGetRect(ref icon,out bounds)<0)
                    return false;
                // Do not send WM_CLOSE. A user's close preference may quit the client.
                const int hide=0;
                return ShowWindowAsync(main,hide);
            }
        }
    }
}
