using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Qige
{
    internal enum TrayCommand { Activate, Minimize, Maximize, Restore, Close }

    internal sealed class TrayWindow
    {
        internal string Title;
        internal IntPtr Handle;
        internal uint Process;
        internal bool Minimized,Maximized;
        internal Func<TrayCommand,bool> Run;
    }

    internal static partial class DockWindows
    {
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr handle,StringBuilder text,int length);
        [DllImport("user32.dll")] internal static extern bool IsZoomed(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr handle,uint message,IntPtr wParam,IntPtr lParam);

        internal static bool RunWindowCommand(IslandNotice target,TrayCommand command)
        {
            var handle=target.TargetWindow;
            if(!IslandNoticeActions.OwnsWindow(target) || !IsIsolatedAppWindow(handle)) return false;
            if(command==TrayCommand.Activate) return IslandNoticeActions.Open(target)==IslandNoticeOpen.Application;
            if(IslandNoticeActions.InputWindow(target)!=handle) return false;
            switch(command)
            {
                case TrayCommand.Minimize: return ShowWindowAsync(handle,6);
                case TrayCommand.Maximize: return ShowWindowAsync(handle,3);
                case TrayCommand.Restore: return ShowWindowAsync(handle,9);
                // Let the program ask about unsaved work, or return itself to its tray.
                case TrayCommand.Close: return PostMessage(handle,0x0010,IntPtr.Zero,IntPtr.Zero);
                default: return false;
            }
        }

        internal static List<SystemTray.Item> RunningTrayApps()
        {
            var result=new Dictionary<string,SystemTray.Item>(StringComparer.OrdinalIgnoreCase);
            var processes=new Dictionary<uint,Tuple<string,string,DateTime>>();
            EnumWindows((handle,state)=>{
                uint pid;
                GetWindowThreadProcessId(handle,out pid);
                if(pid==0 || pid==CurrentPid || !IsIsolatedAppWindow(handle)) return true;
                try
                {
                    Tuple<string,string,DateTime> info;
                    if(!processes.TryGetValue(pid,out info))
                    {
                        using(var process=Process.GetProcessById((int)pid))
                        {
                            var name=process.ProcessName;
                            var path=ProcessImage(pid);
                            info=Tuple.Create(name,path,process.StartTime);
                            processes[pid]=info;
                        }
                    }
                    var title=new StringBuilder(512);
                    if(GetWindowText(handle,title,title.Capacity)==0) return true;
                    var target=new IslandNotice { TargetWindow=handle,TargetProcess=pid,TargetProcessStarted=info.Item3,
                        TargetProcessName=info.Item1 };
                    bool hosted=String.Equals(info.Item1,"ApplicationFrameHost",StringComparison.OrdinalIgnoreCase);
                    string key=hosted ? "host:"+handle : info.Item2 ?? "pid:"+pid;
                    SystemTray.Item app;
                    if(!result.TryGetValue(key,out app))
                    {
                        string name=hosted ? title.ToString() : info.Item1;
                        if(!hosted && info.Item2!=null)
                        {
                            try { name=AppEntry.FromFile(info.Item2,"").Name; }
                            catch(ArgumentException) { }
                        }
                        app=new SystemTray.Item { Name=name,ProcessName=info.Item1,Owner=pid,
                            Path=hosted ? null : info.Item2, Icon=TrayIcon(pid,null),
                            Exit=hosted ? null : TrayExit(pid,info.Item3,info.Item2) };
                        result.Add(key,app);
                    }
                    // One tile can group different instances. Offer only per-window controls then.
                    if(app.Owner!=pid) app.Exit=null;
                    app.Windows.Add(new TrayWindow {
                        Title=title.ToString(),Handle=handle,Process=pid,Minimized=IsIconic(handle),Maximized=IsZoomed(handle),
                        Run=command=>RunWindowCommand(target,command)
                    });
                }
                catch(Win32Exception) { }
                catch(InvalidOperationException) { }
                catch(ArgumentException) { }
                catch(IOException) { }
                catch(UnauthorizedAccessException) { }
                return true;
            },IntPtr.Zero);
            return result.Values.ToList();
        }

        internal static string ProcessImage(uint pid)
        {
            using(var process=OpenProcess(0x1000,false,pid))
            {
                if(process.IsInvalid) return null;
                var path=new StringBuilder(512);
                int length=path.Capacity;
                if(!QueryFullProcessImageName(process,0,path,ref length))
                {
                    if(Marshal.GetLastWin32Error()!=122) return null;
                    path.EnsureCapacity(32768);
                    length=path.Capacity;
                    if(!QueryFullProcessImageName(process,0,path,ref length)) return null;
                }
                var file=path.ToString();
                return file.StartsWith(@"\\") || !file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ? null : file;
            }
        }
    }
}
