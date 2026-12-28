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
                        TaskbarWorkAreas.UseMonitorPixels();
                        using(var mask=new TaskbarMask())
                        {
                            // At login Explorer may not yet have created any taskbars.
                            mask.Refresh(()=>output.WriteLine("ready"));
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
        private const int ExtendedStyle=-20, Layered=0x80000;
        private const uint Alpha=2;

        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window,int index);
        [DllImport("user32.dll")] private static extern int SetWindowLongW(IntPtr window,int index,int value);
        [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr window,out uint key,out byte opacity,out uint flags);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window,uint key,byte opacity,uint flags);

        private sealed class Appearance
        {
            internal uint Process,Thread,Key,Flags;
            internal byte Opacity;
            internal bool WasLayered;

            internal bool Owns(IntPtr window)
            {
                uint process;
                return GetWindowThreadProcessId(window,out process)==Thread && process==Process;
            }
        }

        private readonly Dictionary<IntPtr,Appearance> original=new Dictionary<IntPtr,Appearance>();
        private readonly TaskbarWorkAreas workAreas=new TaskbarWorkAreas();

        internal static IntPtr Primary { get { return FindWindowEx(IntPtr.Zero,IntPtr.Zero,"Shell_TrayWnd",null); } }

        internal void Refresh(Action covered=null)
        {
            var bars=new HashSet<IntPtr>();
            var primary=Primary;
            uint shell,pid;
            if(primary!=IntPtr.Zero && GetWindowThreadProcessId(GetShellWindow(),out shell)!=0 &&
                GetWindowThreadProcessId(primary,out pid)!=0 && pid==shell)
            {
                bars.Add(primary);
                IntPtr bar=IntPtr.Zero;
                while((bar=FindWindowEx(IntPtr.Zero,bar,"Shell_SecondaryTrayWnd",null))!=IntPtr.Zero)
                {
                    uint owner;
                    if(GetWindowThreadProcessId(bar,out owner)!=0 && owner==pid) bars.Add(bar);
                }
            }
            Cover(bars);
            // Release the launcher's UI thread before Windows broadcasts the
            // work-area change to it and other already maximized applications.
            if(covered!=null) covered();
            workAreas.Refresh(bars);
        }

        // Leave Explorer's auto-hide preference, window region and window
        // visibility intact. Tray controls must stay available for activation.
        internal void Cover(HashSet<IntPtr> bars)
        {
            foreach(var old in new List<IntPtr>(original.Keys))
                if(!bars.Contains(old)) Restore(old);

            foreach(var bar in bars)
            {
                uint process;
                uint thread=GetWindowThreadProcessId(bar,out process);
                if(thread==0) continue;
                Appearance saved;
                if(original.TryGetValue(bar,out saved) && (saved.Thread!=thread || saved.Process!=process))
                {
                    original.Remove(bar);
                    saved=null;
                }
                int style=GetWindowLongW(bar,ExtendedStyle);
                bool layered=(style & Layered)!=0;
                uint key=0,flags=0;
                byte opacity=255;
                if(layered)
                {
                    // Per-pixel layered surfaces cannot be safely converted and restored.
                    if(!GetLayeredWindowAttributes(bar,out key,out opacity,out flags))
                        throw new InvalidOperationException("无法读取任务栏原有的透明度。");
                    if((flags & Alpha)!=0 && opacity==0) continue;
                }
                if(saved==null)
                {
                    saved=new Appearance { Process=process,Thread=thread,WasLayered=layered,
                        Key=key,Opacity=opacity,Flags=flags };
                    original.Add(bar,saved);
                }
                if(!layered) SetWindowLongW(bar,ExtendedStyle,style|Layered);
                if(!SetLayeredWindowAttributes(bar,key,0,flags|Alpha) && saved.Owns(bar))
                    throw new InvalidOperationException("无法隐藏任务栏。");
            }
        }

        private void Restore(IntPtr window)
        {
            var saved=original[window];
            original.Remove(window);
            if(!saved.Owns(window)) return;
            int style=GetWindowLongW(window,ExtendedStyle);
            if((style & Layered)==0) return;
            if(saved.WasLayered)
                SetLayeredWindowAttributes(window,saved.Key,saved.Opacity,saved.Flags);
            else
                SetWindowLongW(window,ExtendedStyle,style & ~Layered);
        }

        public void Dispose()
        {
            try { foreach(var bar in new List<IntPtr>(original.Keys)) Restore(bar); }
            finally { workAreas.Dispose(); }
        }
    }
}
