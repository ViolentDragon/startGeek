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
using Forms=System.Windows.Forms;

namespace Qige
{
    internal enum DockTransition { Minimize, Restore, Resize, Open, Close }

    internal sealed class DockWindowAnimations : IDisposable
    {
        private const uint CaptureStart=0x0008, CaptureEnd=0x0009, MinimizeStart=0x0016, MinimizeEnd=0x0017;
        private const uint Uncloaked=0x8018;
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
        private readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
        private readonly WinEvent callback;
        private readonly Func<Task> refresh;
        private readonly DockGenie[] effects={new DockGenie(),new DockGenie(),new DockGenie()};
        private DockSettings settings;
        private bool scheduled;
        private string launching;
        private uint launchTime;

        internal DockWindowAnimations(Window dock,Func<Task> refresh)
        {
            this.dock=dock;
            this.refresh=refresh;
            callback=OnEvent;
            if (dock==null) SystemParameters.StaticPropertyChanged+=SystemChanged;
        }

        private void SystemChanged(object sender,System.ComponentModel.PropertyChangedEventArgs args)
        {
            if ((args.PropertyName=="ClientAreaAnimation" || args.PropertyName=="HighContrast") && settings!=null)
                Configure(settings);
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
            Listen(Uncloaked,Uncloaked);
            if (dock==null) SeedWindows();
        }

        private async void SeedWindows()
        {
            var apps=await Task.Run(()=>DockWindows.Read());
            if (hooks.Count!=0) Sync(apps);
        }

        private void Listen(uint first,uint last)
        {
            const uint outOfContextSkipOwnProcess=2;
            var hook=SetWinEventHook(first,last,IntPtr.Zero,callback,0,0,outOfContextSkipOwnProcess);
            if (hook!=IntPtr.Zero) hooks.Add(hook);
        }

        internal void BeginLaunch(string path)
        {
            if (hooks.Count==0 || !Enabled(settings,DockTransition.Open)) return;
            launching=path;
            launchTime=unchecked((uint)Environment.TickCount);
            MoveIcon(path,-9);
        }

        internal void Activate(string path,IntPtr handle)
        {
            if (hooks.Count==0) return;
            bool minimized=IsIconic(handle);
            if (!Enabled(settings,minimized ? DockTransition.Restore : DockTransition.Open)) return;
            MoveIcon(path,-6);
            TrackedWindow state;
            if (!windows.TryGetValue(handle,out state) || state.Bounds.IsEmpty) return;
            if (!minimized)
            {
                if (GetForegroundWindow()!=handle && IsWindowVisible(handle))
                    Play(handle,state,DockTransition.Open,Rect.Empty,unchecked((uint)Environment.TickCount));
                return;
            }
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
            if (scheduled || refresh==null) return;
            scheduled=true;
            dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(async ()=>{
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
            if (hwnd==IntPtr.Zero || hooks.Count==0 || dispatcher.HasShutdownStarted) return;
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
            // A foreground change alone also fires when an unrelated window
            // closes. Never mistake the newly exposed window for a new launch.
            if (kind==Create || kind==Show || kind==Uncloaked)
            {
                if (state!=null)
                {
                    if (kind!=Create && state.AwaitingShow && IsWindowVisible(hwnd))
                    {
                        state.AwaitingShow=false;
                        state.Bounds=WindowBounds(hwnd);
                        var current=Current(hwnd);
                        if (current!=null && !state.Bounds.IsEmpty) current.Follow(hwnd,state.Bounds);
                        else if (fresh) Play(hwnd,state,DockTransition.Open,Rect.Empty,time);
                        ScheduleRefresh();
                    }
                    return;
                }
                if (!fresh && kind==Create) return;
                bool pending=launching!=null && unchecked(now-launchTime)<5000;
                if (kind==Create && !pending) return;
                if (GetAncestor(hwnd,2)!=hwnd || !DockWindows.IsAnimationWindow(hwnd,kind==Create || pending)) return;
                Rect bounds=WindowBounds(hwnd);
                if (bounds.IsEmpty || bounds.Width<80 || bounds.Height<50 || IsIconic(hwnd)) return;
                string path=DockWindows.ApplicationPath(hwnd);
                if (path==null) path=String.Empty;
                if (DockWindows.IsShellSurface(path)) return;
                bool expected=pending && String.Equals(path,launching,StringComparison.OrdinalIgnoreCase);
                if (kind==Create && !expected) return;
                if (kind!=Create && !IsWindowVisible(hwnd)) return;
                if (expected) launching=null;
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
                var current=Current(hwnd);
                if (current!=null) current.WindowGone();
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
                    var current=Current(hwnd);
                    if (state.ClosePressed.HasValue && current!=null) current.EndPress();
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
                Stop(hwnd);
                if (fresh) Play(hwnd,state,DockTransition.Restore,Rect.Empty,time);
                state.Minimized=false;
            }
            else if (!state.Minimized && !state.AwaitingShow && fresh && maximized!=state.Maximized && !previous.IsEmpty)
                Play(hwnd,state,DockTransition.Resize,previous,time);
            else
            {
                var current=Current(hwnd);
                if (current!=null) current.Follow(hwnd,box);
            }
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
                if (DockWindows.IsShellSurface(app.Entry.Target)) continue;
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
                if (!windows[handle].AwaitingShow && !IsWindowVisible(handle)) windows.Remove(handle);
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
            if (!Enabled(settings,kind) || state.Bounds.IsEmpty) return;
            // Each active window owns its transition. Do not interrupt a second
            // application's animation or build a backlog during a launch burst.
            var effect=Current(handle) ?? Array.Find(effects,item=>!item.Active);
            if (effect==null) return;
            Rect slot=kind==DockTransition.Resize ? previous : Destination(state.Path,state.Bounds);
            if (!slot.IsEmpty) effect.Start(handle,kind,state.Bounds,slot,settings.AnimationDuration,time);
        }

        private DockGenie Current(IntPtr handle)
        {
            foreach (var effect in effects) if (effect.For(handle)) return effect;
            return null;
        }

        private void Stop(IntPtr handle)
        {
            var effect=Current(handle);
            if (effect!=null) effect.Stop();
        }

        private Rect Destination(string path,Rect window)
        {
            var monitor=Forms.Screen.FromRectangle(new System.Drawing.Rectangle((int)window.X,(int)window.Y,
                (int)window.Width,(int)window.Height)).WorkingArea;
            var work=new Rect(monitor.Left,monitor.Top,monitor.Width,monitor.Height);
            if (dock!=null && dock.IsVisible)
            {
                var area=new Rect(dock.PointToScreen(new Point()),dock.PointToScreen(new Point(dock.ActualWidth,dock.ActualHeight)));
                Image icon;
                if (Icons.TryGetValue(path,out icon) && icon.IsVisible)
                {
                    // An Image with a pending asynchronous source has zero render
                    // width. The artwork grid already occupies the correct slot.
                    FrameworkElement artwork=icon.Parent as Grid ?? (FrameworkElement)icon;
                    if (artwork.ActualWidth>0 && artwork.ActualHeight>0)
                    {
                        var slot=new Rect(artwork.PointToScreen(new Point()),artwork.PointToScreen(new Point(artwork.ActualWidth,artwork.ActualHeight)));
                        if (area.IntersectsWith(slot) && work.IntersectsWith(slot)) return slot;
                    }
                }
                if (area.IntersectsWith(work) && area.Width>0 && area.Height>0) return FallbackAnchor(area);
            }
            return FallbackAnchor(work);
        }

        internal static Rect FallbackAnchor(Rect area)
        {
            double side=Math.Min(44,Math.Min(area.Height,area.Width));
            return new Rect(area.Left+(area.Width-side)/2,area.Bottom-side,side,side);
        }

        private void CancelMotion()
        {
            foreach (var effect in effects) effect.Stop();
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

        public void Dispose()
        {
            if (dock==null) SystemParameters.StaticPropertyChanged-=SystemChanged;
            StopListening();
            Icons.Clear();
        }

        [StructLayout(LayoutKind.Sequential)] private struct Bounds { internal int Left,Top,Right,Bottom; }
        private delegate void WinEvent(IntPtr hook,uint kind,IntPtr window,int objectId,int child,uint thread,uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,WinEvent callback,uint process,uint thread,uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out Bounds bounds);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window,uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    }
}
