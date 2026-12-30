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
        private const string GuardName=@"Local\Qige.TaskbarGuard.15B62A";
        private Process guard;

        private static string RecoveryFile
        {
            get
            {
                using(var process=Process.GetCurrentProcess())
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "QigeLauncher","taskbar-restore-"+process.SessionId+".json");
            }
        }

        internal static void Recover()
        {
            try
            {
                var file=RecoveryFile;
                if(!File.Exists(file)) return;
                using(var single=new Mutex(false,GuardName))
                {
                    try { if(!single.WaitOne(0)) return; } catch(AbandonedMutexException) { }
                    try { if(File.Exists(file)) TaskbarMask.OpenSession(file).Dispose(); }
                    finally { single.ReleaseMutex(); }
                }
            }
            catch(Exception error) { Trace.TraceError(error.Message); }
        }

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
            // The managed helper can reopen recovery files from every previous version.
            // Never let a new helper overwrite a pending recovery transaction.
            if(!File.Exists(RecoveryFile))
            using(var file=NativeCore.Open("Qige.Guard.exe"))
            {
                if(file!=null)
                {
                    try { StartGuard(file.Name); return; }
                    catch(System.ComponentModel.Win32Exception) { }
                    catch(InvalidOperationException) { }
                    catch(IOException) { }
                }
            }
            StartGuard(Assembly.GetExecutingAssembly().Location);
        }

        private void StartGuard(string path)
        {
            var info=new ProcessStartInfo(path,Argument) {
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true
            };
            guard=Process.Start(info);
            try
            {
                guard.Exited+=(sender,args)=>Recover();
                guard.EnableRaisingEvents=true;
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
                try
                {
                    using(var input=worker.StandardInput) input.WriteLine("restore");
                }
                catch(ObjectDisposedException) { } // The pipe may have closed first.
                catch(IOException) { }
                // Never terminate the helper in the middle of restoration.
                if(worker.WaitForExit(2000)) Recover();
            }
        }

        internal static int Serve()
        {
            try
            {
                using(var input=new StreamReader(Console.OpenStandardInput()))
                using(var output=new StreamWriter(Console.OpenStandardOutput()) { AutoFlush=true })
                using(var single=new Mutex(false,GuardName))
                {
                    if(input.ReadLine()!="hide") return 1;
                    try { if(!single.WaitOne(1800)) return 1; } catch(AbandonedMutexException) { }
                    try
                    {
                        using(var mask=TaskbarMask.OpenSession(RecoveryFile))
                        {
                            // At login Explorer may not yet have created any taskbars.
                            mask.Refresh(()=>output.WriteLine("ready"));
                            var closed=input.ReadLineAsync();
                            while(!closed.Wait(1000)) mask.Refresh();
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

        [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr window,IntPtr rect,IntPtr region,uint flags);

        private readonly TaskbarState saved;
        private readonly TaskbarAutoHide autoHide;
        private readonly TaskbarWorkAreas workAreas;

        internal TaskbarMask() : this(new TaskbarState()) { }

        internal TaskbarMask(TaskbarState state)
        {
            saved=state;
            autoHide=new TaskbarAutoHide(saved);
            workAreas=new TaskbarWorkAreas(saved);
        }

        internal static TaskbarMask OpenSession(string file)
        {
            var state=TaskbarState.Load(file);
            // A recovery file must never authorize changes to arbitrary windows.
            if(state.Windows.Count>0)
            {
                var allowed=Taskbars(Primary);
                foreach(long handle in new List<long>(state.Windows.Keys))
                    if(!allowed.Contains(new IntPtr(handle))) state.Windows.Remove(handle);
            }
            return new TaskbarMask(state);
        }

        internal static IntPtr Primary { get { return FindWindowEx(IntPtr.Zero,IntPtr.Zero,"Shell_TrayWnd",null); } }

        internal static HashSet<IntPtr> Taskbars(IntPtr primary)
        {
            var bars=new HashSet<IntPtr>();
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
            return bars;
        }

        internal static bool IsTransparent(IntPtr bar)
        {
            uint key,flags;
            byte opacity;
            return GetLayeredWindowAttributes(bar,out key,out opacity,out flags) && (flags&Alpha)!=0 && opacity==0;
        }

        internal void Refresh(Action covered=null)
        {
            var primary=Primary;
            var bars=Taskbars(primary);
            Cover(bars);
            if(covered!=null) covered();
            if(bars.Contains(primary) && IsTransparent(primary)) autoHide.DisableOnce(primary);
            workAreas.Refresh(bars);
        }

        private static bool Owns(IntPtr bar,TaskbarState.Appearance appearance)
        {
            uint process;
            uint thread=GetWindowThreadProcessId(bar,out process);
            return thread!=0 && thread==appearance.Thread && process==appearance.Process;
        }

        // Keep Explorer's windows alive and enabled for tray activation.
        internal void Cover(HashSet<IntPtr> bars)
        {
            foreach(long handle in new List<long>(saved.Windows.Keys))
            {
                var old=new IntPtr(handle);
                if(!bars.Contains(old)) Restore(old);
            }
            foreach(var bar in bars)
            {
                uint process;
                uint thread=GetWindowThreadProcessId(bar,out process);
                if(thread==0) continue;
                TaskbarState.Appearance original;
                var handle=bar.ToInt64();
                if(saved.Windows.TryGetValue(handle,out original) &&
                    (original.Thread!=thread || original.Process!=process))
                {
                    saved.Windows.Remove(handle);
                    original=null;
                }
                int style=GetWindowLongW(bar,ExtendedStyle);
                bool layered=(style & Layered)!=0;
                uint key=0,flags=0;
                byte opacity=255;
                if(layered)
                {
                    if(!GetLayeredWindowAttributes(bar,out key,out opacity,out flags))
                        throw new InvalidOperationException("无法读取任务栏原有的透明度。");
                    if((flags & Alpha)!=0 && opacity==0) continue;
                }
                if(original==null)
                {
                    original=new TaskbarState.Appearance { Process=process,Thread=thread,WasLayered=layered,
                        Key=key,Opacity=opacity,Flags=flags };
                    saved.Windows.Add(handle,original);
                    saved.Save();
                }
                if(!layered) SetWindowLongW(bar,ExtendedStyle,style|Layered);
                if(!SetLayeredWindowAttributes(bar,key,0,flags|Alpha) && Owns(bar,original))
                    throw new InvalidOperationException("无法隐藏任务栏。");
            }
        }

        private void Restore(IntPtr window)
        {
            var handle=window.ToInt64();
            var original=saved.Windows[handle];
            if(Owns(window,original))
            {
                int style=GetWindowLongW(window,ExtendedStyle);
                if((style & Layered)!=0)
                {
                    // Make an originally opaque bar visible even if Explorer rejects
                    // or defers removal of the layered style.
                    if(original.WasLayered)
                    {
                        if(!SetLayeredWindowAttributes(window,original.Key,original.Opacity,original.Flags)) return;
                    }
                    else
                    {
                        SetLayeredWindowAttributes(window,0,255,Alpha);
                        SetWindowLongW(window,ExtendedStyle,GetWindowLongW(window,ExtendedStyle) & ~Layered);
                        if((GetWindowLongW(window,ExtendedStyle) & Layered)!=0) return;
                    }
                    const uint invalidateFrameAndChildren=0x0481;
                    RedrawWindow(window,IntPtr.Zero,IntPtr.Zero,invalidateFrameAndChildren);
                }
            }
            saved.Windows.Remove(handle);
        }

        public void Dispose()
        {
            try
            {
                workAreas.Dispose();
                if(saved.RestoreAutoHide || saved.UndoAutoHide) autoHide.Restore(Primary);
            }
            finally
            {
                foreach(long handle in new List<long>(saved.Windows.Keys)) Restore(new IntPtr(handle));
                saved.Save();
            }
        }
    }
}
