using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Qige
{
    internal static class LauncherEngine
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int StartInstance(string name,int startup,out IntPtr handle);
        internal delegate int CheckShortcut(uint modifiers,uint key);
        internal delegate void Navigate(ref GridState grid,int action,int step);
        internal delegate int Drop([In] Tile[] tiles,int count,double x,double y,out int after);
        internal delegate int EdgeScroll(double x,double y,double width,double height);

        internal static readonly StartInstance Start=NativeCore.Bind<StartInstance>("qige_start");
        internal static readonly CheckShortcut Shortcut=NativeCore.Bind<CheckShortcut>("qige_shortcut");
        internal static readonly Navigate Move=NativeCore.Bind<Navigate>("qige_navigate");
        internal static readonly Drop HitTest=NativeCore.Bind<Drop>("qige_drop");
        internal static readonly EdgeScroll Scroll=NativeCore.Bind<EdgeScroll>("qige_scroll");

        internal struct GridState { internal int Count,Columns,Rows,Top,Selection; }
        internal struct Tile { internal double X,Y,Width,Height; }

        private sealed class WakeHandle : WaitHandle
        {
            internal WakeHandle(IntPtr handle) { SafeWaitHandle=new SafeWaitHandle(handle,true); }
        }

        internal static WaitHandle Acquire(string name,bool startup)
        {
            if(Start!=null)
            {
                IntPtr handle;
                int status=Start(name,startup?1:0,out handle);
                if(status==1) return new WakeHandle(handle);
                if(status==0) return null;
            }
            bool first;
            var wake=new EventWaitHandle(false,EventResetMode.AutoReset,name,out first);
            if(first) return wake;
            using(wake) { if(!startup) wake.Set(); }
            return null;
        }
    }
}
