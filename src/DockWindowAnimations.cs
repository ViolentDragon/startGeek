using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Qige
{
    internal enum DockTransition { Minimize, Restore, Resize, Open, Close }

    internal sealed class DockWindowAnimations : IDisposable
    {
        private const uint MinimizeStart=0x0016, MinimizeEnd=0x0017, Destroy=0x8001, Show=0x8002, Location=0x800B;
        private sealed class TrackedWindow
        {
            internal string Path;
            internal Rect Bounds;
            internal bool Minimized,Maximized;
        }

        internal readonly Dictionary<string,Image> Icons=new Dictionary<string,Image>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<IntPtr,TrackedWindow> windows=new Dictionary<IntPtr,TrackedWindow>();
        private readonly HashSet<IntPtr> opening=new HashSet<IntPtr>(), changed=new HashSet<IntPtr>();
        private readonly List<IntPtr> hooks=new List<IntPtr>();
        private readonly DispatcherTimer discover=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(65) };
        private readonly Window dock;
        private readonly WinEvent callback;
        private readonly DockGenie genie=new DockGenie();
        private DockSettings settings;
        private bool scheduled;

        internal DockWindowAnimations(Window dock,Func<Task> refresh)
        {
            this.dock=dock;
            callback=OnEvent;
            discover.Tick+=async (s,e)=>{ discover.Stop(); await refresh(); };
        }

        internal static bool Enabled(DockSettings options,DockTransition transition)
        {
            if (options.DisableGenie) return false;
            switch (transition)
            {
                case DockTransition.Restore:
                case DockTransition.Resize: return !options.DisableRestoreAnimation;
                case DockTransition.Close: return !options.DisableCloseAnimation;
                case DockTransition.Open: return !options.DisableOpenAnimation;
                default: return true;
            }
        }

        internal void Configure(DockSettings options)
        {
            if (settings!=null && !settings.Matches(options)) genie.Stop();
            settings=options;
            if (settings.DisableGenie || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            {
                StopListening();
                return;
            }
            if (hooks.Count!=0) return;
            Listen(MinimizeStart,MinimizeEnd);
            Listen(Destroy,Show);
            Listen(Location,Location);
        }

        private void Listen(uint first,uint last)
        {
            const uint outOfContextSkipOwnProcess=2;
            var hook=SetWinEventHook(first,last,IntPtr.Zero,callback,0,0,outOfContextSkipOwnProcess);
            if (hook!=IntPtr.Zero) hooks.Add(hook);
        }

        // WinEvents arrive on the registering UI thread. Defer rendering until the
        // window has settled and coalesce rapid location changes into a single read.
        private void OnEvent(IntPtr hook,uint kind,IntPtr hwnd,int objectId,int child,uint thread,uint time)
        {
            if (objectId!=0 || child!=0 || hwnd==IntPtr.Zero || hooks.Count==0 || dock.Dispatcher.HasShutdownStarted) return;
            if (kind==Show)
            {
                if (!windows.ContainsKey(hwnd) && GetAncestor(hwnd,2)==hwnd && DockWindows.IsIsolatedAppWindow(hwnd))
                {
                    opening.Add(hwnd);
                    discover.Start();
                }
                return;
            }
            if (kind==Destroy) opening.Remove(hwnd);
            if (!windows.ContainsKey(hwnd)) return;
            changed.Add(hwnd);
            if (scheduled) return;
            scheduled=true;
            dock.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                scheduled=false;
                var handles=changed.ToArray();
                changed.Clear();
                foreach (var handle in handles)
                {
                    TrackedWindow state;
                    if (windows.TryGetValue(handle,out state)) Update(handle,state,false);
                }
            }));
        }

        internal void Sync(IEnumerable<DockApplication> apps)
        {
            if (hooks.Count==0) return;
            var seen=new HashSet<IntPtr>();
            foreach (var app in apps)
            {
                if (!Icons.ContainsKey(app.Entry.Target)) continue;
                foreach (var handle in app.Handles)
                {
                    seen.Add(handle);
                    TrackedWindow state;
                    if (!windows.TryGetValue(handle,out state) || state.Path!=app.Entry.Target)
                    {
                        state=new TrackedWindow { Path=app.Entry.Target, Bounds=Rect.Empty };
                        windows[handle]=state;
                    }
                    Update(handle,state,opening.Remove(handle));
                }
            }
            foreach (var handle in windows.Keys.Where(h=>!seen.Contains(h)).ToArray())
                windows.Remove(handle);
            if (!discover.IsEnabled) opening.Clear();
        }

        private void Update(IntPtr handle,TrackedWindow state,bool justOpened)
        {
            if (!IsWindow(handle))
            {
                windows.Remove(handle);
                if (!state.Minimized) Play(handle,state.Path,DockTransition.Close,state.Bounds,Rect.Empty);
                return;
            }
            if (IsIconic(handle))
            {
                if (!state.Minimized) Play(handle,state.Path,DockTransition.Minimize,state.Bounds,Rect.Empty);
                state.Minimized=true;
                return;
            }
            Bounds box;
            if (!GetWindowRect(handle,out box) || box.Right<=box.Left || box.Bottom<=box.Top || box.Left<=-30000) return;
            var bounds=new Rect(box.Left,box.Top,box.Right-box.Left,box.Bottom-box.Top);
            bool maximized=IsZoomed(handle);
            if (justOpened || state.Minimized)
                Play(handle,state.Path,justOpened?DockTransition.Open:DockTransition.Restore,bounds,Rect.Empty);
            else if (!state.Bounds.IsEmpty && maximized!=state.Maximized)
                Play(handle,state.Path,DockTransition.Resize,bounds,state.Bounds);
            state.Minimized=false;
            state.Maximized=maximized;
            state.Bounds=bounds;
        }

        private void Play(IntPtr handle,string path,DockTransition kind,Rect bounds,Rect previous)
        {
            Image icon;
            if (!Enabled(settings,kind) || !dock.IsVisible || bounds.IsEmpty || !Icons.TryGetValue(path,out icon)) return;
            if (!icon.IsArrangeValid) dock.UpdateLayout();
            if (!icon.IsVisible || icon.ActualWidth<=0 || icon.ActualHeight<=0) return;
            var slot=new Rect(icon.PointToScreen(new Point()),icon.PointToScreen(new Point(icon.ActualWidth,icon.ActualHeight)));
            var area=new Rect(dock.PointToScreen(new Point()),dock.PointToScreen(new Point(dock.ActualWidth,dock.ActualHeight)));
            if (!area.IntersectsWith(slot)) return;
            genie.Start(handle,kind,bounds,kind==DockTransition.Resize?previous:slot,icon.Source,settings.AnimationDuration);
        }

        private void StopListening()
        {
            foreach(var hook in hooks) UnhookWinEvent(hook);
            hooks.Clear();
            discover.Stop();
            opening.Clear();
            changed.Clear();
            windows.Clear();
            genie.Stop();
        }

        public void Dispose() { StopListening(); Icons.Clear(); }

        [StructLayout(LayoutKind.Sequential)] private struct Bounds { internal int Left,Top,Right,Bottom; }
        private delegate void WinEvent(IntPtr hook,uint kind,IntPtr window,int objectId,int child,uint thread,uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEvent callback,uint process,uint thread,uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out Bounds bounds);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window,uint flags);
    }
}
