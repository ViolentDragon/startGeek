using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Qige
{
    internal enum DockTransition { Minimize, Restore, Resize, Open, Close }

    internal sealed class DockWindowAnimations : IDisposable
    {
        private const uint CaptureStart=0x0008, CaptureEnd=0x0009, MinimizeStart=0x0016, MinimizeEnd=0x0017;
        private const uint Create=0x8000, Destroy=0x8001, Show=0x8002, Hide=0x8003, StateChange=0x800A, Location=0x800B;
        private sealed class TrackedWindow
        {
            internal string Path;
            internal Rect Bounds;
            internal bool Minimized,Maximized,AwaitingShow;
            internal uint? CloseButtonChanged,ClosePressed;
        }

        internal readonly Dictionary<string,Image> Icons=new Dictionary<string,Image>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<IntPtr,TrackedWindow> windows=new Dictionary<IntPtr,TrackedWindow>();
        private readonly List<IntPtr> hooks=new List<IntPtr>();
        private readonly Window dock;
        private readonly WinEvent callback;
        private readonly Func<Task> refresh;
        private readonly DockGenie genie=new DockGenie();
        private DockSettings settings;
        private bool scheduled;
        private string launching;
        private uint launchTime;

        internal DockWindowAnimations(Window dock,Func<Task> refresh)
        {
            this.dock=dock;
            this.refresh=refresh;
            callback=OnEvent;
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
            if (settings!=null && !settings.Matches(options)) CancelMotion();
            settings=options;
            if (settings.DisableGenie || !SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
            {
                StopListening();
                return;
            }
            if (hooks.Count!=0) return;
            Listen(MinimizeStart,MinimizeEnd);
            Listen(Create,Hide);
            Listen(CaptureStart,CaptureEnd);
            Listen(StateChange,Location);
        }

        private void Listen(uint first,uint last)
        {
            const uint outOfContextSkipOwnProcess=2;
            var hook=SetWinEventHook(first,last,IntPtr.Zero,callback,0,0,outOfContextSkipOwnProcess);
            if (hook!=IntPtr.Zero) hooks.Add(hook);
        }

        internal void BeginLaunch(string path)
        {
            if (hooks.Count==0 || !Enabled(settings,DockTransition.Open) || !dock.IsVisible) return;
            launching=path;
            launchTime=unchecked((uint)Environment.TickCount);
            MoveIcon(path,-9);
        }

        internal void Activate(string path,IntPtr handle)
        {
            if (hooks.Count==0 || !dock.IsVisible) return;
            bool minimized=IsIconic(handle);
            if (!Enabled(settings,minimized ? DockTransition.Restore : DockTransition.Open)) return;
            MoveIcon(path,-6);
            TrackedWindow state;
            if (!minimized || !windows.TryGetValue(handle,out state) || state.Bounds.IsEmpty) return;
            // Use the last normal bounds while Windows is restoring. The native
            // event will correct the destination, never restart this animation.
            state.Minimized=false;
            Play(handle,state,DockTransition.Restore,Rect.Empty,unchecked((uint)Environment.TickCount));
        }

        // Animate the image inside the hover transform. Never block Process.Start
        // waiting for a window, or require a second click when an app starts slowly.
        private void MoveIcon(string path,double offset)
        {
            Image icon;
            if (!Icons.TryGetValue(path,out icon) || !icon.IsVisible) return;
            var lift=icon.RenderTransform as TranslateTransform;
            if (lift==null || lift.IsFrozen) icon.RenderTransform=lift=new TranslateTransform();
            lift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(lift.Y,offset,
                TimeSpan.FromMilliseconds(settings.AnimationDuration/2.0)) {
                AutoReverse=true, FillBehavior=FillBehavior.Stop, EasingFunction=new SineEase()
            });
        }

        private void ScheduleRefresh()
        {
            if (scheduled) return;
            scheduled=true;
            dock.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(async ()=>{
                scheduled=false;
                if (hooks.Count!=0) await refresh();
            }));
        }

        // Out-of-context events can queue while Windows or the UI thread is busy.
        // A delayed notification is useful for bookkeeping, never for a replay.
        internal static bool Timely(uint time,uint now)
        {
            return unchecked(now-time)<=48;
        }

        private void OnEvent(IntPtr hook,uint kind,IntPtr hwnd,int objectId,int child,uint thread,uint time)
        {
            if (hwnd==IntPtr.Zero || hooks.Count==0 || dock.Dispatcher.HasShutdownStarted) return;
            TrackedWindow state;
            // A standard title-bar close press reports both the button state
            // (OBJID_TITLEBAR, child 5) and mouse capture on the same HWND.
            // Neither a hover nor an ordinary click alone should start a close.
            if (kind==StateChange)
            {
                if (objectId==-2 && child==5 && windows.TryGetValue(hwnd,out state))
                    state.CloseButtonChanged=time;
                return;
            }
            bool capture=kind==CaptureStart || kind==CaptureEnd;
            if (!capture && (objectId!=0 || child!=0)) return;
            uint now=unchecked((uint)Environment.TickCount);
            bool fresh=Timely(time,now);
            windows.TryGetValue(hwnd,out state);
            if (kind==Create || kind==Show)
            {
                if (state!=null)
                {
                    if (kind==Show && state.AwaitingShow)
                    {
                        state.AwaitingShow=false;
                        state.Bounds=WindowBounds(hwnd);
                        if (!state.Bounds.IsEmpty) genie.Follow(hwnd,state.Bounds);
                        ScheduleRefresh();
                    }
                    return;
                }
                if (!fresh && kind==Create) return;
                bool pending=launching!=null && unchecked(now-launchTime)<5000;
                if (kind==Create && !pending) return;
                if (GetAncestor(hwnd,2)!=hwnd || !DockWindows.IsApplicationFrame(hwnd)) return;
                Rect bounds=WindowBounds(hwnd);
                if (bounds.IsEmpty || bounds.Width<80 || bounds.Height<50 || IsIconic(hwnd)) return;
                string path=DockWindows.ApplicationPath(hwnd);
                if (path==null) return;
                bool expected=pending && String.Equals(path,launching,StringComparison.OrdinalIgnoreCase);
                if (kind==Create && !expected) return;
                if (kind==Show && !IsWindowVisible(hwnd)) return;
                if (!expected && !DockWindows.IsIsolatedAppWindow(hwnd)) return;
                if (expected) launching=null;
                if (!Icons.ContainsKey(path) && settings.HideRunningApps) return;
                state=new TrackedWindow { Path=path, Bounds=bounds, Maximized=IsZoomed(hwnd), AwaitingShow=kind==Create };
                windows[hwnd]=state;
                if (fresh) Play(hwnd,state,DockTransition.Open,Rect.Empty,time);
                if (!state.AwaitingShow) ScheduleRefresh();
                return;
            }
            if (state==null) return;
            if (kind==Hide || kind==Destroy)
            {
                windows.Remove(hwnd);
                genie.Stop(hwnd);
                // Custom chrome, keyboard closes and exits may give no advance
                // notice. Only acknowledge a live HIDE on the Dock itself.
                bool pressHandled=state.ClosePressed.HasValue && unchecked(time-state.ClosePressed.Value)<2000;
                if (kind==Hide && fresh && !state.AwaitingShow && !pressHandled && !state.Minimized && Enabled(settings,DockTransition.Close))
                    MoveIcon(state.Path,4);
                ScheduleRefresh();
                return;
            }
            if (capture)
            {
                if (kind==CaptureEnd)
                {
                    if (state.ClosePressed.HasValue) genie.Stop(hwnd);
                }
                else
                {
                    state.ClosePressed=null;
                    if (fresh && !state.Minimized && state.CloseButtonChanged.HasValue && IsWindowVisible(hwnd) &&
                        Timely(state.CloseButtonChanged.Value,time) && Enabled(settings,DockTransition.Close))
                    {
                        state.ClosePressed=time;
                        Play(hwnd,state,DockTransition.Close,Rect.Empty,time);
                    }
                }
                state.CloseButtonChanged=null;
                return;
            }
            if (kind==MinimizeStart)
            {
                if (fresh && !state.Minimized) Play(hwnd,state,DockTransition.Minimize,Rect.Empty,time);
                state.Minimized=true;
                return;
            }
            if (IsIconic(hwnd)) return;
            var box=WindowBounds(hwnd);
            if (box.IsEmpty) return;
            bool maximized=IsZoomed(hwnd);
            var previous=state.Bounds;
            state.Bounds=box;
            if (state.Minimized && kind==MinimizeEnd)
            {
                genie.Stop(hwnd);
                if (fresh) Play(hwnd,state,DockTransition.Restore,Rect.Empty,time);
                state.Minimized=false;
            }
            else if (!state.Minimized && !state.AwaitingShow && fresh && maximized!=state.Maximized && !previous.IsEmpty)
                Play(hwnd,state,DockTransition.Resize,previous,time);
            else genie.Follow(hwnd,box);
            state.Maximized=maximized;
        }

        // A snapshot may arrive well after the actual transition. It only seeds
        // tracking, so startup/refresh never replays open, close or restore.
        internal void Sync(IEnumerable<DockApplication> apps)
        {
            if (hooks.Count==0) return;
            var seen=new HashSet<IntPtr>();
            foreach (var app in apps)
            {
                if (!Icons.ContainsKey(app.Entry.Target)) continue;
                foreach (var handle in app.Handles)
                {
                    if (!IsWindowVisible(handle)) continue;
                    seen.Add(handle);
                    TrackedWindow state;
                    if (!windows.TryGetValue(handle,out state) || state.Path!=app.Entry.Target)
                    {
                        state=new TrackedWindow { Path=app.Entry.Target, Bounds=Rect.Empty };
                        windows[handle]=state;
                    }
                    state.Minimized=IsIconic(handle);
                    if (state.Minimized) continue;
                    state.Bounds=WindowBounds(handle);
                    state.Maximized=IsZoomed(handle);
                }
            }
            foreach (var handle in windows.Keys.Where(h=>!seen.Contains(h)).ToArray())
                if (!windows[handle].AwaitingShow && (!IsWindowVisible(handle) || !Icons.ContainsKey(windows[handle].Path))) windows.Remove(handle);
        }

        private static Rect WindowBounds(IntPtr handle)
        {
            Bounds box;
            if (!GetWindowRect(handle,out box) || box.Right<=box.Left || box.Bottom<=box.Top || box.Left<=-30000)
                return Rect.Empty;
            return new Rect(box.Left,box.Top,box.Right-box.Left,box.Bottom-box.Top);
        }

        private void Play(IntPtr handle,TrackedWindow state,DockTransition kind,Rect previous,uint time)
        {
            if (!Enabled(settings,kind) || !dock.IsVisible || state.Bounds.IsEmpty) return;
            var area=new Rect(dock.PointToScreen(new Point()),dock.PointToScreen(new Point(dock.ActualWidth,dock.ActualHeight)));
            var slot=previous;
            if (kind!=DockTransition.Resize)
            {
                Image icon;
                if (Icons.TryGetValue(state.Path,out icon) && icon.IsVisible)
                {
                    // An Image with a pending asynchronous source has zero render
                    // width. The artwork grid already occupies the correct slot.
                    FrameworkElement artwork=icon.Parent as Grid ?? (FrameworkElement)icon;
                    if (artwork.ActualWidth<=0 || artwork.ActualHeight<=0) return;
                    slot=new Rect(artwork.PointToScreen(new Point()),artwork.PointToScreen(new Point(artwork.ActualWidth,artwork.ActualHeight)));
                    if (!area.IntersectsWith(slot)) return;
                }
                else if (kind==DockTransition.Open && !settings.HideRunningApps)
                {
                    // The first unpinned app arrives before its tile is populated.
                    double size=Math.Min(48,area.Height);
                    slot=new Rect(area.Right-size,area.Bottom-size,size,size);
                }
                else return;
            }
            genie.Start(handle,kind,state.Bounds,slot,settings.AnimationDuration,time);
        }

        private void CancelMotion()
        {
            genie.Stop();
            launching=null;
            foreach (var icon in Icons.Values)
            {
                var lift=icon.RenderTransform as TranslateTransform;
                if (lift!=null && !lift.IsFrozen) lift.BeginAnimation(TranslateTransform.YProperty,null);
            }
        }

        private void StopListening()
        {
            foreach(var hook in hooks) UnhookWinEvent(hook);
            hooks.Clear();
            windows.Clear();
            CancelMotion();
        }

        public void Dispose() { StopListening(); Icons.Clear(); }

        [StructLayout(LayoutKind.Sequential)] private struct Bounds { internal int Left,Top,Right,Bottom; }
        private delegate void WinEvent(IntPtr hook,uint kind,IntPtr window,int objectId,int child,uint thread,uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEvent callback,uint process,uint thread,uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out Bounds bounds);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window,uint flags);
    }
}
