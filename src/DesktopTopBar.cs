using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DesktopTopBar : IDisposable
    {
        private readonly Window window;
        internal Window HostWindow { get { return window; } }
        private readonly Func<DesktopDock> dock;
        private readonly DockWindows.WindowToggle toggle=new DockWindows.WindowToggle();
        private List<DockApplication> snapshot;
        private AppEntry[] watched=new AppEntry[0];
        private DockWindows.TopBarProcesses processes;
        private List<DockApplication> background=new List<DockApplication>();
        private List<DockApplication> trayApps;
        private bool checkingTray;
        private int lastTrayCheck;
        private bool checkingProcesses;
        private int lastProcessCheck;
        private bool readingWindows;
        private Window island;
        private FrameworkElement islandSurface;
        private readonly TopBarView bar=new TopBarView();
        internal TopBarView MessageHost { get { return !disposed && window.IsVisible ? bar : null; } }
        private readonly DockBackdrop glass=new DockBackdrop();
        private readonly AppBarSpace space;
        private readonly TopBarDrag drag;
        private readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Background)
            { Interval=TimeSpan.FromSeconds(1) };
        private readonly Func<TopBarItem,TopBarStatus> readStatus;
        private readonly TopBarPerformance performance=new TopBarPerformance();
        private readonly TopBarFeeds feeds;
        private readonly TopBarFlyouts flyouts;
        private ContentControl previewHost;
        private TopBarView preview;
        private TopBarStatus status;
        private Preferences settings;
        private IntPtr handle;
        private long minute=-1;
        private int language=-1, refreshIn;
        private bool reading,disposed,positionPending;

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,IntPtr process);
        [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);

        internal DesktopTopBar(Action toggleLauncher,Action<string> openSettings=null,Func<TopBarItem,TopBarStatus> readStatus=null,
            AppBarSpace space=null,Action<AppBarEdge> move=null,CalendarSchedules schedules=null,
            Func<DesktopDock> dock=null,Action<TopBarAppOrder> reorder=null,Action<AppEntry> launchPin=null,
            Action<AppEntry> revealFile=null,Action<AppEntry> launchNew=null,Action<AppEntry,bool> setPinned=null,
            Action<AppEntry> properties=null,Action<AppEntry> runAsAdmin=null,Action<List<string>> reorderPins=null)
        {
            this.dock=dock ?? (()=>null);
            bar.Running.Reorder=reorder;
            bar.Running.ReorderPins=reorderPins;
            bar.Running.RevealFile=revealFile;
            bar.Running.LaunchNew=launchNew;
            bar.Running.SetPinned=setPinned;
            bar.Running.Properties=properties;
            bar.Running.RunAsAdmin=runAsAdmin;
            bar.Running.Activate=ActivateApp;
            this.space=space ?? new AppBarSpace(AppBarEdge.Top);
            this.readStatus=readStatus ?? TopBarStatus.Read;
            Action<string> open=openSettings ?? OpenSettings;
            feeds=new TopBarFeeds(ShowFeeds);
            window=new Window {
                Title="启格桌面顶栏",Content=bar.Root,Height=bar.Root.Height,Width=SystemParameters.WorkArea.Width,
                Left=SystemParameters.WorkArea.Left,Top=SystemParameters.WorkArea.Top,
                ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
                // Even transparent gaps are draggable and accept the desktop strip menu.
                ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Background=new SolidColorBrush(Color.FromArgb(1,255,255,255)),UseLayoutRounding=true
            };
            drag=new TopBarDrag(window,edge=>{
                if(!disposed && settings!=null && settings.BarEdge!=edge && move!=null) move(edge);
            },bar.Running);
            bar.Root.Cursor=System.Windows.Input.Cursors.SizeAll;
            window.SourceInitialized+=(s,e)=>{
                handle=new WindowInteropHelper(window).Handle;
                DockWindows.SetDesktopStyle(handle);
                HwndSource.FromHwnd(handle).AddHook(OnWindowMessage);
            };
            window.DpiChanged+=(s,e)=>QueuePosition();
            window.SizeChanged+=(s,e)=>QueuePosition();
            window.LocationChanged+=(s,e)=>QueuePosition();
            window.IsVisibleChanged+=(s,e)=>{ if(window.IsVisible) QueuePosition(); else this.space.Release(); };
            window.Closing+=(s,e)=>e.Cancel=!disposed && !window.Dispatcher.HasShutdownStarted;
            flyouts=new TopBarFlyouts(bar,open) { Schedules=schedules };
            bar.Running.OpenPin=entry=>{
                if(disposed || !bar.Running.Enabled) return;
                flyouts.Close();
                toggle.Clear();
                var desktop=this.dock();
                if(desktop!=null) desktop.OpenTile(entry);
                else if(launchPin!=null) launchPin(entry);
            };
            bar.Running.SelectWindow=(path,target)=>{
                if(disposed) return;
                flyouts.Close();
                toggle.Clear();
                var desktop=this.dock();
                if(desktop!=null) desktop.SelectPreview(path,target);
                else IslandNoticeActions.Open(target);
            };
            window.PreviewMouseDown+=(s,e)=>bar.Running.ClosePreview();
            bar.Apps.Click+=(s,e)=>{
                if(!bar.Apps.IsVisible || !bar.Apps.IsHitTestVisible) return;
                flyouts.Close();
                toggleLauncher();
            };
            new TopBarMenus(bar,open,launch:flyouts.Launch);
            timer.Tick+=(s,e)=>{
                Tick();
                feeds.Tick(DateTime.UtcNow,bar.News.IsMouseOver || flyouts.Anchor==bar.News);
            };
            SystemParameters.StaticPropertyChanged+=ParametersChanged;
        }

        private static async void OpenSettings(string uri)
        {
            if(uri==null)
            {
                MessageBox.Show("未找到对应的系统应用或 Windows 小组件。","启格桌面顶栏");
                return;
            }
            try { await DesktopShell.RunAsync(()=>DesktopShell.Open(uri)); }
            catch(Exception ex) { MessageBox.Show("无法打开该项目。\n"+ex.Message,"启格桌面顶栏"); }
        }

        internal static string SystemPage(string fallback,params string[] protocols)
        {
            foreach(string protocol in protocols)
            {
                try
                {
                    using(var key=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(protocol))
                        if(key!=null && key.GetValue("URL Protocol")!=null) return protocol+":";
                }
                catch(UnauthorizedAccessException) { }
                catch(System.Security.SecurityException) { }
            }
            return fallback;
        }

        internal void Apply(Preferences prefs,ContentControl previewTarget)
        {
            if(settings==null || ((settings.BarItems^prefs.BarItems) & TopBarItem.Devices)!=0)
                refreshIn=0;
            flyouts.Close();
            settings=prefs;
            space.SetEdge(settings.BarEdge);
            if(!settings.ShowTopBar || settings.OverlayTopBar) space.Release();
            if(previewHost!=previewTarget)
            {
                DetachPreview();
                if(previewTarget!=null)
                {
                    previewHost=previewTarget;
                    preview=new TopBarView();
                    preview.Running.Strip.IsHitTestVisible=false;
                    previewHost.Content=preview.Root;
                }
            }
            bar.Configure(settings);
            if(preview!=null) preview.Configure(settings,true);
            if(!bar.Running.Enabled || !settings.TopBarSplitApps) trayApps=null;
            if(!bar.Running.Enabled)
            {
                snapshot=null;
                watched=new AppEntry[0];
                processes=null;
                background=new List<DockApplication>();
            }
            else if(snapshot!=null) ShowRunning(snapshot);
            feeds.Configure(settings);
            minute=-1;
            language=-1;
            if(status!=null) ShowStatus();
            if(!window.IsVisible)
            {
                Position(TopBarPlacement.Bounds(SystemParameters.WorkArea,settings.BarEdge));
                window.Show();
            }
            QueuePosition();
            Tick();
            timer.Start();
        }

        internal void ObserveIsland(Window next)
        {
            if(island==next) return;
            if(islandSurface!=null) islandSurface.SizeChanged-=IslandMoved;
            if(island!=null)
            {
                island.LocationChanged-=IslandMoved;
                island.SizeChanged-=IslandMoved;
                island.IsVisibleChanged-=IslandVisibility;
            }
            island=next;
            islandSurface=next==null ? null : next.FindName("IslandSurface") as FrameworkElement;
            if(islandSurface!=null) islandSurface.SizeChanged+=IslandMoved;
            if(island!=null)
            {
                island.LocationChanged+=IslandMoved;
                island.SizeChanged+=IslandMoved;
                island.IsVisibleChanged+=IslandVisibility;
            }
            UpdateOverlap();
        }

        private void IslandMoved(object sender,EventArgs args) { UpdateOverlap(); }
        private void IslandVisibility(object sender,DependencyPropertyChangedEventArgs args) { UpdateOverlap(); }

        private void UpdateOverlap()
        {
            if(disposed || !window.IsVisible) return;
            if(island==null || !island.IsVisible || PresentationSource.FromVisual(island)==null)
            {
                bar.Cover(Rect.Empty);
                return;
            }
            // Use screen pixels between windows, including when the island crosses a DPI boundary.
            // The shoulders extend beyond the body only in the first few pixels of the top edge.
            FrameworkElement body=islandSurface!=null && islandSurface.IsVisible ? islandSurface : island;
            var start=bar.Root.PointFromScreen(body.PointToScreen(new Point()));
            var end=bar.Root.PointFromScreen(body.PointToScreen(new Point(body.ActualWidth,body.ActualHeight)));
            bar.Cover(new Rect(start,end));
        }

        private void DetachPreview()
        {
            if(previewHost!=null) previewHost.Content=null;
            previewHost=null;
            preview=null;
        }

        private void Tick()
        {
            if(disposed) return;
            DockWindows.KeepOnDesktop(handle,glass.Handle);
            var foreground=GetForegroundWindow();
            if(bar.Running.Enabled)
            {
                bar.Running.SetForeground(foreground);
                if(preview!=null) preview.Running.SetForeground(foreground);
                if(!readingWindows) window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(RefreshWindows));
            }
            var now=DateTime.Now;
            var items=settings.BarItems;
            if((items & (TopBarItem.Date|TopBarItem.Time))!=0 && minute!=now.Ticks/TimeSpan.TicksPerMinute)
            {
                minute=now.Ticks/TimeSpan.TicksPerMinute;
                bar.SetTime(now);
                if(preview!=null) preview.SetTime(now);
            }
            if((items & TopBarItem.Input)!=0)
            {
                uint thread=GetWindowThreadProcessId(foreground,IntPtr.Zero);
                int id=unchecked((ushort)GetKeyboardLayout(thread).ToInt64());
                if(language!=id)
                {
                    language=id;
                    bar.SetLanguage(id);
                    if(preview!=null) preview.SetLanguage(id);
                }
            }
            performance.Sample(items);
            if((items & (TopBarItem.Cpu|TopBarItem.Memory))!=0)
            {
                bar.SetPerformance(performance.Cpu,performance.Memory);
                if(preview!=null) preview.SetPerformance(performance.Cpu,performance.Memory);
            }
            flyouts.RefreshClockAndLoad(now);
            if((items & TopBarItem.Devices)!=0 && !reading && --refreshIn<=0)
            {
                refreshIn=5;
                // Start on the WPF dispatcher even on login, before Application.Run has started.
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(RefreshStatus));
            }
        }

        internal void SetLibrary(List<AppEntry> entries,Preferences prefs,IList<AppEntry> dockPins)
        {
            if(disposed || !bar.Running.Enabled) return;
            // Reordering pins need not change the set of processes we watch.
            if(dockPins!=null)
            {
                bar.Running.SetPins(dockPins);
                if(preview!=null) preview.Running.SetPins(dockPins);
            }
            var pins=new HashSet<string>(prefs.DockPins ?? new List<string>(),TopBarAppOrder.Keys);
            var next=entries.Where(e=>!String.IsNullOrEmpty(e.Target) && (e.KeepOnPanel || pins.Contains(e.Target))).ToArray();
            if(watched.SequenceEqual(next)) return;
            watched=next;
            processes=null;
            RefreshProcesses(true);
        }

        private async void RefreshProcesses(bool force=false)
        {
            if(checkingProcesses || disposed || !bar.Running.Enabled) return;
            var entries=watched;
            var prior=background;
            if(entries.Length==0 && prior.Count==0) return;
            if(!force && processes!=null && unchecked((uint)(Environment.TickCount-lastProcessCheck))<1800) return;
            lastProcessCheck=Environment.TickCount;
            checkingProcesses=true;
            try
            {
                var index=processes;
                var apps=await Task.Run(()=>{
                    if(index==null) index=new DockWindows.TopBarProcesses(entries);
                    return index.ReadBackground(prior);
                });
                if(disposed || !bar.Running.Enabled || entries!=watched) return;
                processes=index;
                background=apps;
                ShowRunning(snapshot ?? new List<DockApplication>());
            }
            catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            finally { checkingProcesses=false; }
        }

        private async void RefreshTrayApps()
        {
            if(!settings.TopBarSplitApps || checkingTray) return;
            if(trayApps!=null && unchecked((uint)(Environment.TickCount-lastTrayCheck))<5000) return;
            lastTrayCheck=Environment.TickCount;
            checkingTray=true;
            try
            {
                if(trayApps==null) trayApps=new List<DockApplication>();
                var previous=trayApps;
                var apps=await Task.Run(()=>DockWindows.TopBarProcesses.ReadTray(previous));
                if(disposed || trayApps!=previous) return;
                trayApps=apps;
                ShowRunning(snapshot ?? new List<DockApplication>());
            }
            catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            finally { checkingTray=false; }
        }

        internal void ShowRunning(List<DockApplication> apps)
        {
            if(disposed || !bar.Running.Enabled) return;
            snapshot=apps;
            // Prefer a real window, then the registered tray owner over a renderer process.
            if(trayApps!=null) apps=DockWindows.TopBarProcesses.Merge(apps,trayApps);
            apps=DockWindows.TopBarProcesses.Merge(apps,background);
            bar.Running.SetWindows(apps);
            if(preview!=null) preview.Running.SetWindows(apps);
        }

        private async void RefreshWindows()
        {
            if(disposed || !bar.Running.Enabled) return;
            RefreshProcesses();
            RefreshTrayApps();
            var desktop=dock();
            if(desktop!=null) { ShowRunning(desktop.RunningSnapshot);return; }
            if(readingWindows) return;
            readingWindows=true;
            try
            {
                // With Dock hidden, enumerate independently without blocking input.
                var previous=snapshot;
                var recent=toggle.Recent;
                var apps=await Task.Run(()=>DockWindows.Read(previous,recent));
                if(!disposed && dock()==null) ShowRunning(apps);
            }
            catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            finally { readingWindows=false; }
        }

        private async void ActivateApp(DockApplication app)
        {
            flyouts.Close();
            if(app.Handles.Count==0)
            {
                var owner=app.Window;
                try { await Task.Run(()=>DockWindows.ActivateTrayOwner(owner.TargetProcess,owner.TargetProcessStarted,owner.TargetProcessName)); }
                catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
                RefreshProcesses(true);
                RefreshWindows();
                return;
            }
            var desktop=dock();
            if(desktop!=null) { desktop.OpenRunningApp(app.Entry);return; }
            var target=app.Window;
            if(!IslandNoticeActions.OwnsWindow(target) || !DockWindows.IsWindowVisible(target.TargetWindow))
            { RefreshWindows();return; }
            if(!toggle.TryMinimize(target)) IslandNoticeActions.Open(target);
        }

        private void ShowFeeds()
        {
            bar.SetFeeds(feeds.Forecast,feeds.Headline);
            flyouts.RefreshFeeds();
            if(preview!=null) preview.SetFeeds(feeds.Forecast,feeds.Headline);
        }

        private async void RefreshStatus()
        {
            var devices=settings.BarItems & TopBarItem.Devices;
            if(disposed || reading || devices==0) return;
            reading=true;
            try
            {
                var snapshot=await Task.Run(()=>readStatus(devices));
                if(disposed || (settings.BarItems & TopBarItem.Devices)!=devices) return;
                status=snapshot;
                ShowStatus();
            }
            catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            finally { reading=false; }
        }

        private void ShowStatus()
        {
            bar.SetStatus(status);
            flyouts.RefreshDevices();
            if(preview!=null) preview.SetStatus(status);
        }

        private void ParametersChanged(object sender,PropertyChangedEventArgs e)
        {
            if(e.PropertyName=="WorkArea" || e.PropertyName=="PrimaryScreenWidth" ||
                e.PropertyName=="PrimaryScreenHeight" || e.PropertyName=="HighContrast") QueuePosition();
        }

        private void Position(Rect area)
        {
            window.Width=area.Width;
            window.Height=area.Height;
            window.Left=area.Left;
            window.Top=area.Top;
        }

        private void QueuePosition()
        {
            if(disposed || positionPending) return;
            flyouts.CloseForReposition();
            positionPending=true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                positionPending=false;
                if(disposed || !window.IsVisible) return;
                Position(Placement());
                bar.Configure(settings);
                UpdateOverlap();
                if(settings.ClearTopBar || SystemParameters.HighContrast) glass.Hide();
                else
                {
                    var start=bar.Root.PointToScreen(new Point());
                    var end=bar.Root.PointToScreen(new Point(bar.Root.ActualWidth,bar.Root.ActualHeight));
                    glass.Show(handle,new Int32Rect((int)Math.Round(start.X),(int)Math.Round(start.Y),
                        (int)Math.Round(end.X-start.X),(int)Math.Round(end.Y-start.Y)),0);
                }
                DockWindows.KeepOnDesktop(handle,glass.Handle);
            }));
        }

        private Rect Placement()
        {
            if(settings.ShowTopBar && !settings.OverlayTopBar)
            {
                var monitor=DesktopDisplay.PrimaryScreen;
                var source=PresentationSource.FromVisual(window);
                if(monitor!=null && source!=null && source.CompositionTarget!=null)
                {
                    var scale=source.CompositionTarget.TransformToDevice;
                    double thickness=TopBarPlacement.IsSide(settings.BarEdge) ?
                        TopBarPlacement.RailWidth*scale.M11 : TopBarPlacement.StripHeight*scale.M22;
                    var bounds=space.Reserve(handle,monitor.Bounds,(int)Math.Ceiling(thickness));
                    if(!bounds.IsEmpty)
                        return new Rect(bounds.Left/scale.M11,bounds.Top/scale.M22,bounds.Width/scale.M11,bounds.Height/scale.M22);
                }
            }
            return TopBarPlacement.Bounds(SystemParameters.WorkArea,settings.BarEdge);
        }

        private IntPtr OnWindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if(!disposed && space.OnMessage(message,wParam)) QueuePosition();
            return DockWindows.DesktopWindowMessage(hwnd,glass.Handle,message,lParam,ref handled);
        }

        internal bool CanTrimWorkingSet(Window candidate)
        {
            return candidate==window && !window.IsMouseOver && !flyouts.IsOpen && bar.Running.Preview==null;
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            bar.Running.ClosePreview();
            drag.Cancel();
            flyouts.Close();
            space.Release();
            timer.Stop();
            feeds.Dispose();
            ObserveIsland(null);
            SystemParameters.StaticPropertyChanged-=ParametersChanged;
            DetachPreview();
            glass.Dispose();
            window.Close();
        }
    }
}
