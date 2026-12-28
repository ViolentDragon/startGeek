using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace Qige
{
    // Only a saved, explicit opt-in starts the helper. Closing the pipe (including
    // unexpected launcher termination) lets it restore Explorer independently.
    internal sealed class WindowsTaskbar : IDisposable
    {
        internal const string Argument="--taskbar-guard";
        private Process guard;

        internal static bool Save(bool previous,bool desired,Action<bool> apply,Func<bool> save)
        {
            if(previous==desired) return save();
            apply(desired);
            bool saved=false;
            try { saved=save(); return saved; }
            finally { if(!saved) apply(previous); }
        }

        internal void Apply(bool hide)
        {
            if(!hide) { Dispose(); return; }
            if(guard!=null && !guard.HasExited) return;
            Dispose();
            var info=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,Argument) {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
            };
            guard=Process.Start(info);
            try
            {
                guard.StandardInput.WriteLine("hide");
                guard.StandardInput.Flush();
                var ready=guard.StandardOutput.ReadLineAsync();
                if(!ready.Wait(3500) || ready.Result!="ready")
                    throw new InvalidOperationException("无法完全隐藏任务栏，请检查 Windows 资源管理器后重试。");
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            if(guard==null) return;
            using(var worker=guard)
            {
                guard=null;
                try { worker.StandardInput.Close(); } catch(IOException) { }
                // Never terminate the helper in the middle of restoration.
                worker.WaitForExit(2000);
            }
        }

        internal static int Serve()
        {
            try
            {
                using(var input=new StreamReader(Console.OpenStandardInput()))
                using(var output=new StreamWriter(Console.OpenStandardOutput()) { AutoFlush=true })
                using(var single=new Mutex(false,@"Local\Qige.TaskbarGuard.15B62A"))
                {
                    if(input.ReadLine()!="hide") return 1;
                    try { if(!single.WaitOne(1800)) return 1; } catch(AbandonedMutexException) { }
                    try
                    {
                        using(var mask=new TaskbarMask())
                        {
                            // At login Explorer may not yet have created any taskbars.
                            mask.Refresh();
                            output.WriteLine("ready");
                            var closed=input.ReadLineAsync();
                            while(!closed.Wait(300)) mask.Refresh();
                        }
                    }
                    finally { single.ReleaseMutex(); }
                }
                return 0;
            }
            catch(Exception error) { Trace.TraceError(error.Message); return 1; }
        }
    }

    internal sealed class TaskbarMask : IDisposable
    {
        private const uint GetState=4, SetState=10, AutoHide=1;
        private const int EmptyRegion=1;
        [StructLayout(LayoutKind.Sequential)]
        private struct AppBarData
        {
            internal uint Size;
            internal IntPtr Window;
            internal uint Callback, Edge;
            internal int Left, Top, Right, Bottom;
            internal IntPtr Param;
        }

        [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint message,ref AppBarData data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);
        [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr window,IntPtr region);
        [DllImport("user32.dll")] private static extern int GetWindowRgnBox(IntPtr window,out System.Drawing.Rectangle bounds);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window,IntPtr region,bool redraw);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr region);

        private readonly Dictionary<IntPtr,IntPtr> original=new Dictionary<IntPtr,IntPtr>();
        private bool restoreAlwaysVisible;
        private IntPtr lastPrimary;

        // The shell's auto-hide setting only releases the work area. An empty
        // window region removes both painting and hit testing at the screen edge,
        // while keeping the notification area alive for accessibility actions.
        private static bool SetAutoHide(IntPtr primary,bool hide)
        {
            var data=new AppBarData { Size=(uint)Marshal.SizeOf(typeof(AppBarData)),Window=primary };
            uint state=SHAppBarMessage(GetState,ref data).ToUInt32();
            if(((state & AutoHide)!=0)==hide) return false;
            data.Param=new IntPtr((int)(hide ? state|AutoHide : state & ~AutoHide));
            return SHAppBarMessage(SetState,ref data)!=UIntPtr.Zero;
        }

        internal static IntPtr Primary { get { return FindWindowEx(IntPtr.Zero,IntPtr.Zero,"Shell_TrayWnd",null); } }

        private static HashSet<IntPtr> Taskbars(IntPtr primary)
        {
            var bars=new HashSet<IntPtr>();
            uint pid;
            if(primary==IntPtr.Zero || GetWindowThreadProcessId(primary,out pid)==0) return bars;
            bars.Add(primary);
            IntPtr bar=IntPtr.Zero;
            while((bar=FindWindowEx(IntPtr.Zero,bar,"Shell_SecondaryTrayWnd",null))!=IntPtr.Zero)
            {
                uint owner;
                if(GetWindowThreadProcessId(bar,out owner)!=0 && owner==pid) bars.Add(bar);
            }
            return bars;
        }

        internal void Refresh()
        {
            var primary=Primary;
            if(primary==IntPtr.Zero) { lastPrimary=IntPtr.Zero; return; }
            if(primary!=lastPrimary)
                restoreAlwaysVisible |= SetAutoHide(primary,true);
            lastPrimary=primary;
            Cover(Taskbars(primary));
        }

        internal void Cover(HashSet<IntPtr> bars)
        {
            foreach(var old in new List<IntPtr>(original.Keys))
            {
                if(bars.Contains(old)) continue;
                if(original[old]!=IntPtr.Zero) DeleteObject(original[old]);
                original.Remove(old);
            }
            foreach(var bar in bars)
            {
                System.Drawing.Rectangle bounds;
                if(GetWindowRgnBox(bar,out bounds)==EmptyRegion) continue;
                if(!original.ContainsKey(bar))
                {
                    var region=CreateRectRgn(0,0,0,0);
                    if(region==IntPtr.Zero) throw new InvalidOperationException("无法创建任务栏区域。");
                    if(GetWindowRgn(bar,region)==0) { DeleteObject(region); region=IntPtr.Zero; }
                    original.Add(bar,region);
                }
                var empty=CreateRectRgn(0,0,0,0);
                if(empty==IntPtr.Zero || SetWindowRgn(bar,empty,true)==0)
                {
                    if(empty!=IntPtr.Zero) DeleteObject(empty);
                    uint owner;
                    if(GetWindowThreadProcessId(bar,out owner)==0) continue;
                    throw new InvalidOperationException("无法隐藏任务栏。");
                }
            }
        }

        internal void Release(HashSet<IntPtr> bars)
        {
            foreach(var pair in original)
            {
                if(bars.Contains(pair.Key) && SetWindowRgn(pair.Key,pair.Value,true)!=0) continue;
                if(pair.Value!=IntPtr.Zero) DeleteObject(pair.Value);
            }
            original.Clear();
        }

        public void Dispose()
        {
            var primary=Primary;
            Release(Taskbars(primary));
            if(restoreAlwaysVisible && primary!=IntPtr.Zero) SetAutoHide(primary,false);
        }
    }
}
