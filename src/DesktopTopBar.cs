using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DesktopTopBar : IDisposable
    {
        private readonly Window window;
        private Window island;
        private FrameworkElement islandSurface;
        private readonly TopBarView bar=new TopBarView();
        private readonly DockBackdrop glass=new DockBackdrop();
        private readonly TopBarSpace space;
        private readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Background)
            { Interval=TimeSpan.FromSeconds(1) };
        private readonly Func<TopBarItem,TopBarStatus> readStatus;
        private readonly TopBarPerformance performance=new TopBarPerformance();
        private readonly TopBarFeeds feeds;
        private readonly Action<string> open;
        private DockQuickSettings quick;
        private DockInputList inputList;
        private Popup inputPopup;
        private DockPopup inputBehavior;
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

        internal DesktopTopBar(Action launcher,Action<string> openSettings=null,Func<TopBarItem,TopBarStatus> readStatus=null,
            TopBarSpace space=null)
        {
            this.space=space ?? new TopBarSpace();
            this.readStatus=readStatus ?? TopBarStatus.Read;
            open=openSettings ?? OpenSettings;
            feeds=new TopBarFeeds(ShowFeeds);
            window=new Window {
                Title="启格桌面顶栏",Content=bar.Root,Height=bar.Root.Height,Width=SystemParameters.WorkArea.Width,
                Left=SystemParameters.WorkArea.Left,Top=SystemParameters.WorkArea.Top,
                ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None,
                ResizeMode=ResizeMode.NoResize,AllowsTransparency=true,Background=Brushes.Transparent,UseLayoutRounding=true
            };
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
            bar.Apps.Click+=(s,e)=>{ CloseQuick();launcher(); };
            bar.Clock.Click+=(s,e)=>{ CloseQuick();open("ms-settings:dateandtime"); };
            bar.Performance.Click+=(s,e)=>{ CloseQuick();open(System.IO.Path.Combine(Environment.SystemDirectory,"Taskmgr.exe")); };
            bar.Weather.Click+=(s,e)=>{ CloseQuick();feeds.RefreshWeather(); };
            bar.News.Click+=(s,e)=>{
                CloseQuick();
                if(feeds.Link!=null) open(feeds.Link.AbsoluteUri);
                else feeds.RefreshNews();
            };
            bar.Input.Click+=(s,e)=>ToggleInput();
            DockInputList.BindSettings(bar.Input,()=>{ CloseQuick();open(DockInputMethod.Read().Settings); });
            bar.Status.Click+=(s,e)=>{
                if((settings.BarItems & TopBarItem.Quick)==0) return;
                if(inputPopup!=null) inputPopup.IsOpen=false;
                if(quick==null) quick=new DockQuickSettings(bar.Status,openSettings:open,fromTopBar:true);
                quick.Toggle();
            };
            timer.Tick+=(s,e)=>{
                Tick();
                feeds.Tick(DateTime.UtcNow,bar.News.IsMouseOver);
            };
            SystemParameters.StaticPropertyChanged+=ParametersChanged;
        }

        private static void OpenSettings(string uri)
        {
            try { DesktopShell.Open(uri); }
            catch(Exception ex) { MessageBox.Show("无法打开该项目。\n"+ex.Message,"启格桌面顶栏"); }
        }

        private void CloseQuick()
        {
            if(quick!=null && quick.IsOpen) quick.Close();
            if(inputPopup!=null) inputPopup.IsOpen=false;
        }

        private void ToggleInput()
        {
            if(quick!=null) quick.Close();
            if(inputPopup==null)
            {
                inputList=new DockInputList(choice=>{ inputPopup.IsOpen=false;language=-1;Tick(); },
                    uri=>{ inputPopup.IsOpen=false;open(uri); });
                inputPopup=new Popup { Child=inputList.Card,PlacementTarget=bar.Input,StaysOpen=false,AllowsTransparency=true,
                    Placement=PlacementMode.Custom,CustomPopupPlacementCallback=(size,target,offset)=>new[]{
                        new CustomPopupPlacement(new Point(target.Width-size.Width,target.Height+6),PopupPrimaryAxis.Horizontal)
                    } };
                inputBehavior=new DockPopup(inputPopup,inputList.Card);
            }
            if(!inputBehavior.BeginToggle()) return;
            inputList.Populate(DockInputMethod.Read());
            inputPopup.IsOpen=true;
        }

        internal void Apply(Preferences prefs,ContentControl previewTarget)
        {
            if(settings==null || ((settings.BarItems^prefs.BarItems) & TopBarItem.Devices)!=0)
                refreshIn=0;
            settings=prefs;
            if(!settings.ShowTopBar || settings.OverlayTopBar) space.Release();
            if((settings.BarItems & TopBarItem.Quick)==0 && quick!=null) quick.Close();
            if((settings.BarItems & TopBarItem.Input)==0 && inputPopup!=null) inputPopup.IsOpen=false;
            if(previewHost!=previewTarget)
            {
                DetachPreview();
                if(previewTarget!=null)
                {
                    previewHost=previewTarget;
                    preview=new TopBarView();
                    previewHost.Content=preview.Root;
                }
            }
            bar.Configure(settings);
            if(preview!=null) preview.Configure(settings);
            feeds.Configure(settings);
            minute=-1;
            language=-1;
            if(status!=null) ShowStatus();
            if(!window.IsVisible) window.Show();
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
            if(!bar.Status.IsHitTestVisible && quick!=null) quick.Close();
            if(!bar.Input.IsHitTestVisible && inputPopup!=null) inputPopup.IsOpen=false;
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
                uint thread=GetWindowThreadProcessId(GetForegroundWindow(),IntPtr.Zero);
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
            if((items & TopBarItem.Devices)!=0 && !reading && --refreshIn<=0)
            {
                refreshIn=quick!=null && quick.IsOpen ? 1 : 5;
                // Start on the WPF dispatcher even on login, before Application.Run has started.
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(RefreshStatus));
            }
        }

        private void ShowFeeds()
        {
            bar.SetFeeds(feeds.Forecast,feeds.Headline);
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
            if(preview!=null) preview.SetStatus(status);
        }

        private void ParametersChanged(object sender,PropertyChangedEventArgs e)
        {
            if(e.PropertyName=="WorkArea" || e.PropertyName=="PrimaryScreenWidth" ||
                e.PropertyName=="PrimaryScreenHeight" || e.PropertyName=="HighContrast") QueuePosition();
        }

        private void QueuePosition()
        {
            if(disposed || positionPending) return;
            positionPending=true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                positionPending=false;
                if(disposed || !window.IsVisible) return;
                var area=Placement();
                window.Left=area.Left;
                window.Top=area.Top;
                window.Width=area.Width;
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
                var monitor=System.Windows.Forms.Screen.PrimaryScreen;
                var source=PresentationSource.FromVisual(window);
                if(monitor!=null && source!=null && source.CompositionTarget!=null)
                {
                    var scale=source.CompositionTarget.TransformToDevice;
                    var bounds=space.Reserve(handle,monitor.Bounds,(int)Math.Ceiling(bar.Root.Height*scale.M22));
                    if(!bounds.IsEmpty)
                        return new Rect(bounds.Left/scale.M11,bounds.Top/scale.M22,bounds.Width/scale.M11,bounds.Height/scale.M22);
                }
            }
            return SystemParameters.WorkArea;
        }

        private IntPtr OnWindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if(!disposed && space.OnMessage(message,wParam)) QueuePosition();
            if(message==0x0084 && !disposed) // Let unoccupied parts of the strip pass desktop clicks.
            {
                long position=lParam.ToInt64();
                var point=bar.Root.PointFromScreen(new Point(unchecked((short)position),unchecked((short)(position>>16))));
                if(bar.Root.InputHitTest(point)==bar.Root)
                {
                    handled=true;
                    return new IntPtr(-1);
                }
            }
            return DockWindows.DesktopWindowMessage(hwnd,glass.Handle,message,lParam,ref handled);
        }

        internal bool CanTrimWorkingSet(Window candidate)
        {
            return candidate==window && !window.IsMouseOver && (quick==null || !quick.IsOpen) &&
                (inputPopup==null || !inputPopup.IsOpen);
        }

        public void Dispose()
        {
            if(disposed) return;
            disposed=true;
            space.Release();
            timer.Stop();
            feeds.Dispose();
            ObserveIsland(null);
            SystemParameters.StaticPropertyChanged-=ParametersChanged;
            CloseQuick();
            DetachPreview();
            glass.Dispose();
            window.Close();
        }
    }
}
