using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Qige
{
    // Copy the work area at the time of the request. AppBar changes must
    // immediately affect a popup even if the monitor topology did not change.
    internal sealed class DesktopDisplay
    {
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct Monitor
        {
            public int Size,Left,Top,Right,Bottom,WorkLeft,WorkTop,WorkRight,WorkBottom,Flags;
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
        }
        private delegate int Locate(int mode,IntPtr owner,int x,int y,out Monitor result,int n);
        private delegate int Enumerate(int mode,IntPtr owner,int x,int y,[Out] Monitor[] results,int n);
        private static readonly Locate Lookup=NativeCore.Bind<Locate>("qige_displays");
        private static readonly Enumerate Query=NativeCore.Bind<Enumerate>("qige_displays");
        private static readonly int Size=Marshal.SizeOf(typeof(Monitor));
        internal static bool Native {get{return Lookup!=null && Query!=null;}}
        internal readonly Rectangle Bounds,WorkingArea;
        internal readonly string DeviceName;
        internal readonly bool Primary;

        private DesktopDisplay(Monitor m)
        {
            Bounds=Rectangle.FromLTRB(m.Left,m.Top,m.Right,m.Bottom);
            WorkingArea=Rectangle.FromLTRB(m.WorkLeft,m.WorkTop,m.WorkRight,m.WorkBottom);
            Primary=(m.Flags&1)!=0;
            DeviceName=m.Name ?? "";
        }

        private static DesktopDisplay Read(int mode,IntPtr hwnd,Point point)
        {
            Monitor info;
            if(Lookup!=null && Lookup(mode,hwnd,point.X,point.Y,out info,1)==1) return new DesktopDisplay(info);
            var handle=mode==1 ? MonitorFromWindow(hwnd,2) : MonitorFromPoint(point,mode==0 ? 1 : 2);
            info=new Monitor {Size=Size};
            if(!GetMonitorInfoW(handle,ref info))
            {
                info.Right=info.WorkRight=GetSystemMetrics(0);
                info.Bottom=info.WorkBottom=GetSystemMetrics(1);
                info.Flags=1;
            }
            return new DesktopDisplay(info);
        }

        internal static DesktopDisplay PrimaryScreen {get{return Read(0,IntPtr.Zero,Point.Empty);}}
        internal static DesktopDisplay FromHandle(IntPtr owner) {return Read(1,owner,Point.Empty);}
        internal static DesktopDisplay FromPoint(Point p) {return Read(2,IntPtr.Zero,p);}
        internal static DesktopDisplay[] AllScreens
        {
            get
            {
                if(Query!=null)
                {
                    int count=4;
                    for(int attempt=0;attempt<3 && count<=1024;attempt++)
                    {
                        var items=new Monitor[count];
                        count=Query(3,IntPtr.Zero,0,0,items,items.Length);
                        if(count<=0) break;
                        if(count>items.Length) continue;
                        var result=new DesktopDisplay[count];
                        for(int i=0;i<count;i++) result[i]=new DesktopDisplay(items[i]);
                        return result;
                    }
                }
                var all=new List<DesktopDisplay>();
                EnumDisplayMonitors(IntPtr.Zero,IntPtr.Zero,(h,dc,rect,state)=>{
                    var info=new Monitor {Size=Size};
                    if(GetMonitorInfoW(h,ref info)) all.Add(new DesktopDisplay(info));
                    return true;
                },IntPtr.Zero);
                if(all.Count==0) all.Add(PrimaryScreen);
                return all.ToArray();
            }
        }

        private delegate bool Visitor(IntPtr monitor,IntPtr dc,IntPtr rect,IntPtr state);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,int mode);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point p,int mode);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr h,ref Monitor data);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc,IntPtr rect,Visitor visit,IntPtr state);
        [DllImport("user32.dll")] private static extern int GetSystemMetrics(int id);
    }
}
