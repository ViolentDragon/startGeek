using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Qige
{
    internal sealed class DesktopDock : IDisposable
    {
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        private const int TileWidth = 55, TileHeight = 63, HoverSpace = 23, PlateRadius = 30;
        private const double IconSize = 41;
        private static readonly Brush runningGreen = new SolidColorBrush(Color.FromRgb(34,221,105));
        private readonly Window window;
        internal Window HostWindow { get { return window; } }
        private IntPtr previewAfter;
        private readonly Grid layout = new Grid();
        private readonly Canvas plateLayer = new Canvas();
        private readonly DockPlate surface;
        private readonly DockBackdrop backdrop = new DockBackdrop();
        private readonly DockGlassEdge glassEdge = new DockGlassEdge();
        private readonly DockHover hoverEffect=new DockHover();
        internal const double ClearOutlineWidth=1.5;
        internal static readonly Brush ClearOutline=CreateClearOutline();
        // Lume dock_window.cpp (a0435a714804): retain the lowest nonzero
        // alpha inside the bar. Windows passes zero-alpha pixels to the desktop.
        private static readonly Brush clearHitSurface=new SolidColorBrush(Color.FromArgb(1,255,255,255));
        private static readonly Brush keyline=new SolidColorBrush(Color.FromArgb(145,14,26,44));
        private static readonly Brush lightKeyline=new SolidColorBrush(Color.FromArgb(211,239,248,255));
        private static readonly Brush solidPlate = GlassBrush(Color.FromRgb(47,67,93),Color.FromRgb(19,31,49));
        private static readonly Brush previewGlass = GlassBrush(Color.FromArgb(190,229,242,255),Color.FromArgb(203,110,135,172));
        private static readonly Brush glassPlate = GlassBrush(Color.FromArgb(116,55,76,106),Color.FromArgb(154,16,30,47));
        private static readonly Brush solidEdge = new SolidColorBrush(Color.FromArgb(130,202,219,241));
        private readonly System.Windows.Media.Effects.DropShadowEffect plateShadow = new System.Windows.Media.Effects.DropShadowEffect
            { Color=Color.FromRgb(9,17,33), BlurRadius=14, ShadowDepth=3, Opacity=0.32 };
        private readonly StackPanel items = new StackPanel { Name="DockItems", Orientation=Orientation.Horizontal };
        private readonly StackPanel body = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(8,0,8,0) };
        internal DockRunningGrid OpenApps { get; private set; }
        private DockWindowPreview previews;
        private readonly ScrollViewer scroll;
        private readonly DockWindowAnimations windowAnimations;
        private readonly DockWindows.WindowToggle windowToggle=new DockWindows.WindowToggle();
        private readonly Dictionary<uint,DockWindows.TrayOrigin> trayOrigins=new Dictionary<uint,DockWindows.TrayOrigin>();
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(1250) };
        private readonly DispatcherTimer desktopTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
        private readonly Action<AppEntry, IslandNotice> openApp;
        private readonly Action<string> openSystemPage;
        private readonly Action openDockSettings;
        private readonly Func<SystemTray> readTray;
        private readonly Func<Button,DockQuickSettings> createQuickSettings;
        private DockQuickSettings quickSettings;
        private readonly Action<List<string>> reorder;
        private readonly ControlTemplate tileTemplate;
        private readonly ControlTemplate nameTipTemplate;
        private readonly Border dropMarker = new Border { Width=5, Height=40, CornerRadius=new CornerRadius(2.5),
            BorderBrush=keyline, BorderThickness=new Thickness(1),
            IsHitTestVisible=false, Visibility=Visibility.Collapsed };
        private List<AppEntry> pins = new List<AppEntry>();
        private List<DockApplication> running = new List<DockApplication>();
        internal List<DockApplication> RunningSnapshot { get { return running; } }
        internal Action<List<DockApplication>> RunningChanged;
        private HashSet<string> backgroundApps = new HashSet<string>(Paths);
        private readonly HashSet<string> checkingPins=new HashSet<string>(Paths);
        private Task refreshTask;
        private SolidColorBrush accent = Brushes.SkyBlue;
        private readonly List<DockIconMotion> iconMotion = new List<DockIconMotion>();
        private double pointerX=Double.NaN, hoverX=Double.NaN;
        private double hoverPadding, expansionRatio;
        private readonly DockSpring plateShift=new DockSpring(0);
        private bool animating;
        private TimeSpan? lastFrame;
        private Dictionary<string,Point> releasedPositions;
        private int dragSource = -1, dropSlot = -1;
        private Point dragStart, dragPoint;
        private double grabOffset;
        private readonly DispatcherTimer dragTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(25) };
        private IntPtr handle;
        private int shellMessage;
        private bool windowRefreshQueued;
        private DockSettings settings = new DockSettings().Normalized();
        private Rect workArea;
        private bool dragging, disposed, positioningBackdrop,workAreaQueued;

        internal DesktopDock(Action<AppEntry,IslandNotice> openApp,Action<AppEntry,int> pinApp,Action<List<string>> reorder,
            DockWindowAnimations animations, string dataDirectory,Action<string> openSystemPage=null,
            Action openDockSettings=null,Func<SystemTray> readTray=null,Func<Button,DockQuickSettings> createQuickSettings=null)
        {
            windowAnimations=animations;
            this.openApp = openApp;
            this.openSystemPage = openSystemPage ?? OpenSystemPage;
            this.openDockSettings=openDockSettings;
            this.readTray=readTray ?? SystemTray.Read;
            this.createQuickSettings=createQuickSettings ?? (button=>new DockQuickSettings(button,openSettings:this.openSystemPage));
            this.reorder = reorder;
            tileTemplate = (ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
                    <Border x:Name=""Surface"" CornerRadius=""13"" Background=""Transparent"" BorderThickness=""1"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""Opacity"" Value=""0.72""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""BorderBrush"" Value=""#AFC6F0""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>");
            nameTipTemplate=(ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" TargetType=""ToolTip"">
                    <Border Name=""DockNameTipSurface"" Background=""#F7F8FBFF"" BorderBrush=""#A7B8D1"" BorderThickness=""1""
                        CornerRadius=""11"" Padding=""12,6"" SnapsToDevicePixels=""True"">
                        <ContentPresenter/>
                    </Border>
                  </ControlTemplate>");
            items.Margin = new Thickness(0,HoverSpace,0,0);
            items.MinHeight = TileHeight;
            scroll = new ScrollViewer { Content=items, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled, Focusable=false };
            // The overflow rail lives below the plate, with a wider transparent drag target.
            scroll.Resources[typeof(ScrollBar)]=XamlReader.Parse(
                @"<Style xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""ScrollBar"">
                    <Setter Property=""Height"" Value=""12""/>
                    <Setter Property=""Template""><Setter.Value><ControlTemplate TargetType=""ScrollBar"">
                      <Grid Background=""#01000000"" Margin=""12,0"">
                        <Border Height=""3"" CornerRadius=""1.5"" Background=""#5510233E""/>
                        <Track x:Name=""PART_Track"" Orientation=""Horizontal"">
                          <Track.DecreaseRepeatButton><RepeatButton Command=""ScrollBar.PageLeftCommand"" Focusable=""False"" Opacity=""0""/></Track.DecreaseRepeatButton>
                          <Track.Thumb><Thumb>
                            <Thumb.Template><ControlTemplate TargetType=""Thumb"">
                              <Grid Background=""Transparent"">
                                <Border x:Name=""DockScrollThumb"" Height=""5"" CornerRadius=""2.5"" Background=""#E4ECF5FF"" BorderBrush=""#8C132641"" BorderThickness=""1""/>
                              </Grid>
                              <ControlTemplate.Triggers>
                                <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""DockScrollThumb"" Property=""Height"" Value=""7""/></Trigger>
                                <Trigger Property=""IsDragging"" Value=""True""><Setter TargetName=""DockScrollThumb"" Property=""Background"" Value=""#84E9C2""/></Trigger>
                              </ControlTemplate.Triggers>
                            </ControlTemplate></Thumb.Template>
                          </Thumb></Track.Thumb>
                          <Track.IncreaseRepeatButton><RepeatButton Command=""ScrollBar.PageRightCommand"" Focusable=""False"" Opacity=""0""/></Track.IncreaseRepeatButton>
                        </Track>
                      </Grid>
                    </ControlTemplate></Setter.Value></Setter>
                  </Style>");
            dragTimer.Tick += (sender,args) => ScrollDuringDrag();
            scroll.ScrollChanged += (sender,args) =>
            {
                if (args.HorizontalChange==0) return;
                if(OpenApps!=null) OpenApps.Close();
                if (dragging) TrackPinDrag(dragPoint);
                windowAnimations.QueueLayout();
            };
            scroll.PreviewMouseWheel += (sender,args) =>
            {
                if (scroll.ScrollableWidth <= 0) return;
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - Math.Sign(args.Delta) * TileWidth);
                args.Handled = true;
            };
            body.Children.Add(scroll);
            surface = new DockPlate
            {
                Name="DockPlate",CornerRadius=new CornerRadius(PlateRadius),
                BorderThickness=new Thickness(1), BorderBrush=solidEdge,
                Background=solidPlate, Visibility=Visibility.Hidden,
                Effect=plateShadow
            };
            layout.Margin=new Thickness(9,0,9,10);
            plateLayer.Children.Add(surface);
            glassEdge.SetBinding(UIElement.VisibilityProperty,new Binding("Visibility") { Source=surface });
            plateLayer.Children.Add(glassEdge);
            plateLayer.Children.Add(hoverEffect);
            layout.Children.Add(plateLayer);
            layout.Children.Add(body);
            var overlay = new Canvas { IsHitTestVisible=false };
            Canvas.SetTop(dropMarker,HoverSpace+(TileHeight-dropMarker.Height)/2);
            overlay.Children.Add(dropMarker);
            layout.Children.Add(overlay);
            window = new Window
            {
                Title="启格 Dock", Content=layout, SizeToContent=SizeToContent.WidthAndHeight, ShowActivated=false,
                ShowInTaskbar=false, WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize,
                AllowsTransparency=true, Background=Brushes.Transparent, UseLayoutRounding=true, AllowDrop=true
            };
            window.SourceInitialized += (sender,args) =>
            {
                handle=new WindowInteropHelper(window).Handle;
                DockWindows.SetDesktopStyle(handle);
                HwndSource.FromHwnd(handle).AddHook(DesktopWindowMessage);
                shellMessage=DesktopShell.ListenForWindowEvents(handle);
            };
            window.SizeChanged += (sender,args) => Position();
            window.LocationChanged += (sender,args) => QueueBackdropPosition();
            window.DpiChanged += (sender,args) => QueueWorkArea();
            surface.SizeChanged += (sender,args) => QueueBackdropPosition();
            plateLayer.SizeChanged += (sender,args) => UpdateMagnifiedLayout();
            window.IsVisibleChanged += (sender,args) =>
            {
                if (window.IsVisible) QueueWorkArea();
                else { CancelPinDrag(); ResetHover(); backdrop.Hide(); glassEdge.Dispose(); }
            };
            window.MouseLeave += (sender,args) => SetHover(null);
            window.PreviewMouseDown += (sender,args) =>
            {
                ClosePreview();
                if(OpenApps!=null && OpenApps.IsOpen)
                    OpenApps.ObserveOutside(IntPtr.Zero,window.PointToScreen(args.GetPosition(window)));
                if(TrayPanel!=null && TrayPanel.IsOpen)
                    TrayPanel.ObserveOutside(IntPtr.Zero,window.PointToScreen(args.GetPosition(window)));
                if(quickSettings!=null && quickSettings.IsOpen)
                    quickSettings.ObserveOutside(IntPtr.Zero,window.PointToScreen(args.GetPosition(window)));
            };
            window.PreviewMouseMove += (sender,args) =>
            {
                if (args.LeftButton == MouseButtonState.Pressed && TrackPinDrag(args.GetPosition(layout)))
                { args.Handled=true; return; }
                // CaptureMouse also raises a synchronized move. The captured button owns the
                // press until button-up, capture loss, or the handoff to the drag surface.
                if (args.LeftButton==MouseButtonState.Released && !dragging && dragSource>=0 &&
                    !iconMotion[dragSource].Button.IsMouseCaptured) dragSource=-1;
                TrackHover(args.GetPosition(scroll));
            };
            window.PreviewMouseLeftButtonUp += (sender,args) =>
            {
                if (FinishPinDrag(args.GetPosition(layout))) args.Handled=true;
            };
            layout.LostMouseCapture += (sender,args) =>
            {
                if (args.OriginalSource == layout && dragging && !layout.IsMouseCaptured) CancelPinDrag();
            };
            window.PreviewKeyDown += (sender,args) =>
            {
                if(args.Key!=Key.Escape) return;
                if(dragging) CancelPinDrag();
                else if(OpenApps!=null && OpenApps.IsOpen) OpenApps.Close();
                else return;
                args.Handled=true;
            };
            windowAnimations.Attach(window);
            window.Closing += (sender,args) => args.Cancel=!disposed && !window.Dispatcher.HasShutdownStarted;
            window.Closed += (sender,args) =>
            {
                disposed=true;
                ClosePreview();
                if(OpenApps!=null) OpenApps.Close();
                if(quickSettings!=null) quickSettings.Close();
                if (shellMessage!=0) DesktopShell.DeregisterShellHookWindow(handle);
                timer.Stop();
                desktopTimer.Stop();
                dragTimer.Stop();
                windowAnimations.Attach(null);
                StopAnimation();
                backdrop.Dispose();
                glassEdge.Dispose();
                SystemParameters.StaticPropertyChanged -= WorkAreaChanged;
            };
            DragEventHandler drop = (sender,args) =>
            {
                args.Handled=true;
                var allowed=args.AllowedEffects & (DragDropEffects.Link | DragDropEffects.Copy);
                args.Effects=!args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None :
                    (allowed & DragDropEffects.Link)!=0 ? DragDropEffects.Link : allowed;
                if (args.RoutedEvent!=DragDrop.PreviewDropEvent || args.Effects==DragDropEffects.None) return;
                var files=args.Data.GetData(DataFormats.FileDrop) as string[];
                var captured=new List<AppEntry>();
                foreach (string file in files ?? new string[0])
                {
                    try
                    {
                        var entry=DockShortcuts.Capture(file,dataDirectory);
                        if (entry!=null) captured.Add(entry);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (captured.Count==0) { args.Effects=DragDropEffects.None; return; }
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (disposed) return;
                    foreach (var entry in captured) pinApp(entry,int.MaxValue);
                }));
            };
            window.PreviewDragEnter += drop;
            window.PreviewDragOver += drop;
            window.PreviewDrop += drop;
            timer.Tick += async (sender,args) => await Refresh();
            desktopTimer.Tick += (sender,args) =>
            {
                DockWindows.KeepOnDesktop(handle,backdrop.Handle,previewAfter);
                if (!animating) glassEdge.Refresh(handle);
            };
            ResizeForWorkArea();
            SystemParameters.StaticPropertyChanged += WorkAreaChanged;
            window.Show();
            DockWindows.KeepOnDesktop(handle,backdrop.Handle);
            timer.Start();
            desktopTimer.Start();
            window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(async ()=>{
                if (!disposed && (pins.Count>0 || !settings.HideOpenApps)) await Refresh();
            }));
        }

        // Float with the active settings page without covering its controls or taking focus.
        internal void PreviewBehind(Window editor)
        {
            var after=editor==null ? IntPtr.Zero : new WindowInteropHelper(editor).Handle;
            if(disposed || previewAfter==after) return;
            previewAfter=after;
            DockWindows.KeepOnDesktop(handle,backdrop.Handle,previewAfter);
        }

        private IntPtr DesktopWindowMessage(IntPtr window,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if(message==0x007E) QueueWorkArea(); // WM_DISPLAYCHANGE
            const int shellWindowCreated=1, shellWindowDestroyed=2;
            if (shellMessage!=0 && message==shellMessage && !disposed && !windowRefreshQueued &&
                (pins.Count>0 || !settings.HideOpenApps) &&
                (wParam.ToInt64()==shellWindowCreated ||
                 (wParam.ToInt64()==shellWindowDestroyed && running.Any(app=>app.Handles.Contains(lParam)))))
            {
                // Let the new window get its title or the closing process release its
                // hidden helpers. Coalesce bursts from multi-window apps into one refresh.
                windowRefreshQueued=true;
                this.window.Dispatcher.BeginInvoke(new Action(async ()=>{
                    await Task.Delay(180);
                    if (refreshTask!=null) await refreshTask;
                    windowRefreshQueued=false;
                    if (!disposed) await Refresh();
                }));
            }
            return DockWindows.DesktopWindowMessage(window,backdrop.Handle,message,lParam,ref handled,previewAfter);
        }

        private static LinearGradientBrush GlassBrush(Color upper, Color lower)
        {
            var brush=new LinearGradientBrush(upper,lower,new Point(0,0),new Point(0,1));
            brush.Freeze();
            return brush;
        }

        private static Brush CreateClearOutline()
        {
            // Keep the rounded ends bright and the long straight edges subtle, without a filled or blurred plate.
            var brush=new LinearGradientBrush { StartPoint=new Point(0,0.5), EndPoint=new Point(1,0.5) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(242,255,255,255),0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(161,221,242,255),0.06));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(81,146,177,211),0.2));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(58,127,164,201),0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(81,146,177,211),0.8));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(161,221,242,255),0.94));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(242,255,255,255),1));
            brush.Freeze();
            return brush;
        }

        internal static Brush PreviewBrush(DockMaterial material)
        {
            if (material==DockMaterial.Clear) return Brushes.Transparent;
            return material==DockMaterial.Solid ? solidPlate : previewGlass;
        }

        internal static bool IsDockFile(string path)
        {
            string extension=System.IO.Path.GetExtension(path);
            return Paths.Equals(extension,".exe") || Paths.Equals(extension,".lnk") || Paths.Equals(extension,".appref-ms");
        }

        internal void Apply(IEnumerable<AppEntry> entries,Color color,DockSettings preferences=null)
        {
            var next=entries.ToList();
            var updated=(preferences ?? new DockSettings()).Normalized();
            windowAnimations.Configure(updated);
            bool changed=!settings.Matches(updated);
            int count=next.Count+(updated.HideQuickSettings ? 0 : 1)+(updated.HideSystemTray ? 0 : 1)+(updated.HideOpenApps ? 0 : 1);
            bool rebuild=!pins.SequenceEqual(next) || accent.Color!=color || items.Children.Count!=count ||
                settings.HideQuickSettings!=updated.HideQuickSettings || settings.HideSystemTray!=updated.HideSystemTray ||
                settings.HideOpenApps!=updated.HideOpenApps;
            if (!changed && !rebuild) return;
            if(OpenApps!=null) OpenApps.Close();
            ClosePreview();
            bool stopHover=(!settings.DisableMagnification && updated.DisableMagnification) ||
                settings.HoverStyle!=updated.HoverStyle;
            settings=updated;
            if (changed)
            {
                double factor=settings.Scale/100.0;
                layout.LayoutTransform=new ScaleTransform(factor,factor);
                UpdatePlateVisibility();
                QueueWorkArea();
                if(quickSettings!=null && !rebuild) quickSettings.SetScale(settings.Scale);
                if(!rebuild) foreach(var motion in iconMotion) motion.SetReflection(settings);
            }
            if(stopHover && !dragging) ResetHover();
            if(rebuild)
            {
                pins=next;
                accent=new SolidColorBrush(color);
                // Pair the saved accent with a contrasting rim on transparent wallpaper.
                dropMarker.BorderBrush=0.2126*color.ScR+0.7152*color.ScG+0.0722*color.ScB < 0.3 ? lightKeyline : keyline;
                dropMarker.Background=accent;
                CancelPinDrag();
                Rebuild();
            }
        }

        internal bool CanTrimWorkingSet(Window candidate)
        {
            return window == candidate && !window.IsMouseOver && !window.IsMouseCaptureWithin &&
                !window.IsKeyboardFocusWithin && !animating && !dragging && dragSource < 0 &&
                (OpenApps==null || !OpenApps.IsOpen) && (quickSettings==null || !quickSettings.IsOpen) && (TrayPanel==null || !TrayPanel.IsOpen);
        }

        internal void BeginLaunch(AppEntry entry)
        {
            windowAnimations.Activate(entry.DockTarget,IntPtr.Zero);
        }

        private Task Refresh()
        {
            if (refreshTask==null || refreshTask.IsCompleted) refreshTask=ReadWindows();
            return refreshTask;
        }

        private async Task ReadWindows()
        {
            if (!window.IsVisible) return;
            var previous=running;
            var recent=windowToggle.Recent;
            var background=new HashSet<string>(Paths);
            var next=await Task.Run(()=>DockWindows.Read(previous,recent,background));
            if (disposed) return;
            bool changed=previous.Count!=next.Count;
            if(!changed)
                for(int i=0;i<previous.Count;i++)
                {
                    if(previous[i].Entry==next[i].Entry && previous[i].Handles.SequenceEqual(next[i].Handles)) continue;
                    changed=true;
                    break;
                }
            if(changed && TrayPanel!=null && !TrayPanel.IsOpen) TrayPanel.Warm();
            running=next;
            if(changed && RunningChanged!=null) RunningChanged(next);
            if(previews!=null && !previews.Matches(running)) ClosePreview();
            backgroundApps=background;
            if (trayOrigins.Count>0)
            {
                foreach (var pid in trayOrigins.Keys.ToArray())
                {
                    var app=next.FirstOrDefault(item=>item.Window.TargetProcess==pid);
                    if (!trayOrigins[pid].Observe(app==null ? null : app.Window)) trayOrigins.Remove(pid);
                }
            }
            if(changed || openAppsPending) UpdateRunningMarks();
            else UpdatePinIndicators();
            if(changed) windowAnimations.Sync(running);
        }

        private bool openAppsPending;
        private void UpdateOpenApps()
        {
            // Never change a hit target under a held button or move a pin during a drag.
            openAppsPending=dragging || dragSource>=0 || window.IsMouseCaptureWithin ||
                (OpenApps!=null && OpenApps.Card.IsMouseCaptureWithin);
            if(disposed || openAppsPending) return;
            var fixedPaths=new HashSet<string>(pins.Select(app=>app.DockTarget),Paths);
            // Keep animation destinations on the shared button even when its popup is closed.
            foreach(var key in windowAnimations.Icons.Keys.Where(key=>!fixedPaths.Contains(key)).ToArray())
                windowAnimations.Icons.Remove(key);
            if(OpenApps!=null)
            {
                var entries=running.Where(app=>!fixedPaths.Contains(app.Entry.Target) &&
                    (app.ShellTarget==null || !fixedPaths.Contains(app.ShellTarget)))
                    .Select(app=>app.Entry).ToList();
                OpenApps.Update(entries,settings);
                foreach(var entry in entries) windowAnimations.Icons[entry.Target]=OpenApps.Artwork;
            }
            windowAnimations.QueueLayout();
        }

        internal async void OpenRunningApp(AppEntry entry)
        {
            if(disposed || dragging) return;
            if(TrayPanel!=null && TrayPanel.IsOpen) TrayPanel.Close();
            if(quickSettings!=null && quickSettings.IsOpen) quickSettings.Close();
            // Never launch another instance from a transient icon after its window closes.
            var target=RunningWindow(entry.Target);
            if(target==null) { await Refresh();return; }
            ActivateWindow(entry,target);
        }

        // A window opening or closing must not move the pins or reset a hover or drag.
        private void UpdateRunningMarks()
        {
            UpdateOpenApps();
            UpdatePinIndicators();
        }

        private void UpdatePinIndicators()
        {
            foreach (var motion in iconMotion)
            {
                if (motion.Entry==null) continue;
                string path=motion.Entry.DockTarget;
                bool active=backgroundApps.Contains(path) || running.Any(app=>app.Matches(path));
                var content=(Grid)motion.Button.Content;
                var mark=content.Children.OfType<Ellipse>().FirstOrDefault();
                if (active && mark==null)
                    content.Children.Add(new Ellipse {
                        Name="DockRunningMark", Width=7, Height=7, Fill=runningGreen, Stroke=keyline, StrokeThickness=1,
                        IsHitTestVisible=false, Margin=new Thickness(0,0,0,1),
                        VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Center
                    });
                else if (!active && mark!=null) content.Children.Remove(mark);
                AutomationProperties.SetItemStatus(motion.Button,active ? "已固定，运行中" : "已固定");
            }
        }

        private IslandNotice RunningWindow(string path)
        {
            var app=running.FirstOrDefault(value=>value.Matches(path));
            return app!=null && DockWindows.IsWindowVisible(app.Window.TargetWindow) &&
                IslandNoticeActions.OwnsWindow(app.Window) ? app.Window : null;
        }

        private async void OpenTile(AppEntry entry)
        {
            string path=entry.DockTarget;
            var target=RunningWindow(path);
            DockWindows.TrayOrigin origin=null;
            // A launch or exit can happen between polls. Recheck a missing pin
            // before starting a new instance, sharing any in-flight refresh.
            if (target==null && (entry.IsShellApp || path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)))
            {
                if (!checkingPins.Add(path)) return;
                try
                {
                    var windows=Refresh();
                    if (!entry.IsShellApp)
                    {
                        var tray=Task.Run(()=>DockWindows.TrayOrigin.Find(path));
                        await Task.WhenAll(windows,tray);
                        origin=await tray;
                    }
                    else await windows;
                    if (disposed || !pins.Any(pin=>Paths.Equals(pin.Target,entry.Target))) return;
                    target=RunningWindow(path);
                    if (target==null && origin!=null)
                    {
                        windowToggle.Clear();
                        trayOrigins[origin.ProcessWindow.TargetProcess]=origin;
                        // Have WeChat restore its own Qt window, never its hidden callback.
                        if (await Task.Run(()=>IslandNoticeActions.RequestWeChatWake(origin.ProcessWindow))) return;
                        if (disposed || !pins.Any(pin=>Paths.Equals(pin.Target,entry.Target))) return;
                        target=RunningWindow(path);
                    }
                }
                finally { checkingPins.Remove(path); }
            }
            if(target!=null) ActivateWindow(entry,target);
            else { windowToggle.Clear(); openApp(entry,null); }
        }

        private void ActivateWindow(AppEntry entry,IslandNotice target)
        {
            DockWindows.TrayOrigin origin;
            if(trayOrigins.TryGetValue(target.TargetProcess,out origin))
            {
                if (!origin.Observe(target)) trayOrigins.Remove(target.TargetProcess);
                else if (origin.TryHide(target))
                {
                    trayOrigins.Remove(target.TargetProcess);
                    windowToggle.Clear();
                    return;
                }
            }
            if (windowToggle.TryMinimize(target)) return;
            if (DockWindows.IsIconic(target.TargetWindow)) windowAnimations.Activate(entry.DockTarget,target.TargetWindow);
            openApp(entry,target);
        }

        private void Rebuild()
        {
            if (disposed) return;
            if(OpenApps!=null) { OpenApps.Close();OpenApps=null; }
            if(quickSettings!=null) { quickSettings.Close();quickSettings=null; }
            if(TrayPanel!=null) { TrayPanel.Close();TrayPanel=null; }
            ResetHover();
            iconMotion.Clear();
            items.Children.Clear();
            var previousIcons=new Dictionary<string,Image>(windowAnimations.Icons,Paths);
            windowAnimations.Icons.Clear();
            for (int index=0;index<pins.Count;index++)
                items.Children.Add(AppTile(pins[index],index,previousIcons));
            if (!settings.HideSystemTray) items.Children.Add(SystemTrayTile());
            if (!settings.HideQuickSettings) items.Children.Add(QuickSettingsTile());
            if (!settings.HideOpenApps) items.Children.Add(RunningAppsTile());
            UpdateRunningMarks();
            UpdateHoverPadding();
            UpdatePlateVisibility();
            if (releasedPositions != null)
            {
                layout.UpdateLayout();
                foreach (var motion in iconMotion)
                {
                    Point previous;
                    if (motion.Entry!=null && releasedPositions.TryGetValue(motion.Path,out previous))
                        motion.ResumeFrom(previous.X-motion.RestCenter(layout),previous.Y);
                }
                releasedPositions=null;
                UpdateMagnifiedLayout();
                StartAnimation();
            }
            QueueBackdropPosition();
        }

        private Button AppTile(AppEntry entry,int index,Dictionary<string,Image> previous)
        {
            var content = new Grid { Width=43, Height=59 };
            var artwork = new Grid { Name="DockArtwork", Width=IconSize, Height=IconSize, Margin=new Thickness(0,1,0,0),
                VerticalAlignment=VerticalAlignment.Center };
            var placeholder = new TextBlock { Text="\uE756", FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Foreground=Brushes.White, FontSize=27, VerticalAlignment=VerticalAlignment.Center, TextAlignment=TextAlignment.Center };
            var icon = new Image { Width=IconSize, Height=IconSize, VerticalAlignment=VerticalAlignment.Top, Tag=entry };
            // Reuse loaded bitmaps when pins are reordered.
            Image old;
            if (previous.TryGetValue(entry.DockTarget,out old))
            {
                var prior=old.Tag as AppEntry;
                if (prior!=null && Paths.Equals(prior.Target,entry.Target) && prior.IconPng==entry.IconPng)
                {
                    icon.Source=old.Source;
                }
            }
            windowAnimations.Icons[entry.DockTarget]=icon;
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            artwork.Children.Add(placeholder);
            artwork.Children.Add(icon);
            content.Children.Add(artwork);
            if (icon.Source==null) LoadIcon(entry,icon,placeholder);
            else placeholder.Visibility=Visibility.Collapsed;
            var button = Tile(entry,content,()=>OpenTile(entry),artwork);
            AttachWindowPreview(button,entry);
            AutomationProperties.SetHelpText(button,"拖动调整固定顺序");
            button.PreviewMouseLeftButtonDown += (sender,args) =>
            {
                dragSource=index;
                dragStart=args.GetPosition(layout);
                grabOffset=dragStart.X-iconMotion[index].VisualCenter(layout);
            };
            button.LostMouseCapture += (sender,args) =>
            {
                if (!dragging && dragSource==index) dragSource=-1;
            };
            return button;
        }

        internal static async void LoadIcon(AppEntry entry,Image image,TextBlock placeholder)
        {
            try
            {
                var source=await Discovery.LoadIcon(entry,entry.IconPng);
                if (source == null) return;
                image.Source=source;
                placeholder.Visibility=Visibility.Collapsed;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        internal Action OpenLauncher { get; set; }
        internal Action QuitLauncher { get; set; }
        internal DockTrayPanel TrayPanel { get; private set; }

        // Runs on the popup's worker. Remember an app that was opened from the tray
        // so clicking its new running icon can put it back there.
        private bool OpenFromTray(SystemTray.Item item)
        {
            if(item.Activate==null) return false;
            var origin=item.Owner==0 || String.IsNullOrEmpty(item.Path) ? null : DockWindows.TrayOrigin.Find(item.Path);
            if(!item.Activate()) return false;
            window.Dispatcher.BeginInvoke(new Action(async ()=>{
                if(disposed) return;
                if(origin!=null && origin.ProcessWindow.TargetProcess==item.Owner)
                    trayOrigins[item.Owner]=origin;
                await Refresh();
            }));
            return true;
        }

        internal static Border TrayArtwork()
        {
            return new Border {
                Width=IconSize,Height=IconSize,CornerRadius=new CornerRadius(12),Margin=new Thickness(0,1,0,0),
                Background=GlassBrush(Color.FromRgb(91,118,156),Color.FromRgb(39,57,89)),
                Child=new System.Windows.Shapes.Path {
                    Data=Geometry.Parse("M2,12 L12,2 L22,12"), Stroke=Brushes.White,StrokeThickness=3,
                    StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round,StrokeLineJoin=PenLineJoin.Round,
                    Width=23,Height=13,Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Center,
                    VerticalAlignment=VerticalAlignment.Center
                }
            };
        }

        private Button SystemTrayTile()
        {
            var content=new Grid { Width=43, Height=59 };
            var artwork=TrayArtwork();
            content.Children.Add(artwork);
            DockTrayPanel panel=null;
            var button=Tile(null,content,()=>panel.Toggle(),artwork,"系统托盘");
            panel=new DockTrayPanel(button,readTray,OpenLauncher,
                openDockSettings ?? (()=>openSystemPage("ms-settings:taskbar")),QuitLauncher);
            panel.OpenFromTray=OpenFromTray;
            TrayPanel=panel;
            button.MouseEnter+=(s,e)=>panel.Warm();
            button.Name="DockSystemTray";
            AutomationProperties.SetHelpText(button,"查看运行中的应用和托盘图标，右键管理窗口或退出程序");
            button.Unloaded+=(s,e)=>{ panel.Close();if(TrayPanel==panel) TrayPanel=null; };
            return button;
        }

        private Button QuickSettingsTile()
        {
            var content=new Grid { Width=43,Height=59 };
            var artwork=new Image { Width=IconSize,Height=IconSize,Margin=new Thickness(0,1,0,0),Source=DockQuickSettings.Icon() };
            content.Children.Add(artwork);
            Button button=null;
            Action toggle=()=>{
                if(TrayPanel!=null && TrayPanel.IsOpen) TrayPanel.Close();
                if(quickSettings==null)
                {
                    quickSettings=createQuickSettings(button);
                    quickSettings.SetScale(settings.Scale);
                }
                quickSettings.Toggle();
            };
            button=Tile(null,content,toggle,artwork,"快捷设置");
            button.Name="DockQuickSettings";
            AutomationProperties.SetHelpText(button,"展开或收起启格的 Wi-Fi、蓝牙、输入法、亮度和音量控制面板");
            button.MouseRightButtonUp+=(s,e)=>{ e.Handled=true;toggle(); };
            return button;
        }

        private Button RunningAppsTile()
        {
            var content=new Grid { Width=43,Height=59 };
            var artwork=new Image { Width=IconSize,Height=IconSize,Margin=new Thickness(0,1,0,0),Source=DockRunningGrid.Icon() };
            content.Children.Add(artwork);
            DockRunningGrid panel=null;
            var button=Tile(null,content,()=>panel.Toggle(),artwork,"运行中的软件");
            button.Name="DockRunningApps";
            AutomationProperties.SetHelpText(button,"点击或悬停展开未固定的运行软件，悬停软件预览窗口，右键管理窗口");
            panel=new DockRunningGrid(button,artwork,OpenRunningApp,AttachWindowPreview,()=>{
                if(panel!=OpenApps || !CanPreviewApps()) return false;
                ClosePreview();
                SetHover(null);
                return true;
            },()=>{
                if(!disposed && panel==OpenApps && window.IsVisible) StartAnimation();
            });
            OpenApps=panel;
            return button;
        }

        private static async void OpenSystemPage(string uri)
        {
            try { await DesktopShell.RunAsync(()=>DesktopShell.Open(uri)); }
            catch(Exception ex) { MessageBox.Show("无法打开系统设置。\n"+ex.Message,"启格 Dock"); }
        }

        internal Image MessageIcon(string app,IslandNotice notice)
        {
            if(disposed || !window.IsVisible) return null;
            Image icon;
            string target=notice.IconTarget;
            if(target!=null && windowAnimations.Icons.TryGetValue(target,out icon)) return icon;
            foreach(var pair in windowAnimations.Icons)
            {
                var entry=pair.Value.Tag as AppEntry;
                if(MessageReminders.AppName(pair.Key)==app ||
                    (entry!=null && MessageReminders.AppName(entry.Name)==app)) return pair.Value;
            }
            return null;
        }

        private void ClosePreview()
        {
            if(previews!=null) previews.Close();
            previews=null;
        }

        internal void SelectPreview(string path,IslandNotice target)
        {
            if(disposed) return;
            windowToggle.Clear();
            if(DockWindows.IsIconic(target.TargetWindow)) windowAnimations.Activate(path,target.TargetWindow);
            // Selecting a preview must never toggle, minimize, or launch a replacement process.
            IslandNoticeActions.Open(target);
        }

        private bool CanPreviewApps()
        {
            return !disposed && !dragging && dragSource<0 && (TrayPanel==null || !TrayPanel.IsOpen) &&
                (quickSettings==null || !quickSettings.IsOpen);
        }

        private void AttachWindowPreview(Button button,AppEntry entry)
        {
            button.MouseRightButtonUp+=(s,e)=>{
                e.Handled=true;
                if(!CanPreviewApps()) return;
                var app=running.FirstOrDefault(x=>x.Matches(entry.DockTarget));
                if(app==null) return;
                // DockWindows enumerates in Z order. The frontmost window is current for an app icon.
                var targets=DockWindowPreview.Resolve(app.Entry.Target,app.Handles);
                if(targets.Count==0) return;
                ClosePreview();
                if(OpenApps!=null) OpenApps.Close();
                DockWindowPreview.WindowMenu(targets,targets[0]).IsOpen=true;
            };
            button.ToolTipOpening+=(s,e)=>{
                if(!CanPreviewApps()) { e.Handled=true;return; }
                ClosePreview();
                string path=entry.DockTarget;
                var app=running.FirstOrDefault(x=>x.Matches(path));
                if(app==null) return;
                var grid=OpenApps!=null && OpenApps.Owns(button) ? OpenApps : null;
                Image icon;
                if(grid!=null) icon=((DockAppButton)button).Icon;
                else windowAnimations.Icons.TryGetValue(path,out icon);
                previews=DockWindowPreview.Show(button,app.Entry.Target,app.Handles,icon==null ? null : icon.Source,target=>{
                    if(grid!=null) grid.Close();
                    SelectPreview(path,target);
                },()=>{
                    previews=null;
                    if(grid!=null) grid.SetPreview(null);
                });
                if(previews!=null)
                {
                    if(grid!=null) grid.SetPreview(previews);
                    e.Handled=true;
                }
            };
        }

        private Button Tile(AppEntry entry,Grid content,Action action,FrameworkElement artwork,string label=null)
        {
            string name=label ?? entry.Name;
            artwork.IsHitTestVisible=false;
            var button=new Button { Content=content, Width=TileWidth, Height=TileHeight, Margin=new Thickness(1,0,1,0),
                Cursor=Cursors.Hand, Template=tileTemplate };
            var motion=new DockIconMotion(button,content,artwork,entry);
            motion.SetReflection(settings);
            iconMotion.Add(motion);
            button.Tag=motion.Scale;
            AutomationProperties.SetName(button,name);
            var nameTip=new ToolTip
            {
                OverridesDefaultStyle=true, Template=nameTipTemplate, Focusable=false, IsHitTestVisible=false,
                PlacementTarget=items, Placement=PlacementMode.Custom,
                CustomPopupPlacementCallback=(popup,target,offset)=>new[]
                {
                    new CustomPopupPlacement(new Point((target.Width-popup.Width)/2,-popup.Height-7),PopupPrimaryAxis.Horizontal)
                },
                Content=new TextBlock { Text=name, FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI"),
                    FontSize=13, FontWeight=FontWeights.Normal, Foreground=new SolidColorBrush(Color.FromRgb(20,42,69)),
                    MaxWidth=260, TextWrapping=TextWrapping.Wrap, TextAlignment=TextAlignment.Center,
                    LineHeight=19, LineStackingStrategy=LineStackingStrategy.BlockLineHeight,
                    MaxHeight=40, TextTrimming=TextTrimming.CharacterEllipsis }
            };
            button.ToolTip=nameTip;
            ToolTipService.SetInitialShowDelay(button,120);
            ToolTipService.SetBetweenShowDelay(button,250);
            ToolTipService.SetShowDuration(button,Int32.MaxValue);
            button.ToolTipOpening += (sender,args) =>
            {
                if (dragging || (OpenApps!=null && OpenApps.IsOpen)) { args.Handled=true;return; }
                motion.UpdateNamePosition(nameTip);
            };
            nameTip.Opened += (sender,args) => motion.UpdateNamePosition(nameTip);
            button.Click += (sender,args) =>
            {
                if(dragging) return;
                if(OpenApps!=null && OpenApps.Anchor!=button) OpenApps.Close();
                if(TrayPanel!=null && TrayPanel.IsOpen && !TrayPanel.IsAnchor(button)) TrayPanel.Close();
                if(quickSettings!=null && quickSettings.IsOpen && !quickSettings.IsAnchor(button)) quickSettings.Close();
                action();
            };
            return button;
        }

        private void SetHover(Button button)
        {
            MoveHover(button == null ? Double.NaN : button.TranslatePoint(new Point(button.ActualWidth/2,0),items).X);
        }

        private void TrackHover(Point viewport)
        {
            bool inside=viewport.X >= 0 && viewport.X <= scroll.ActualWidth && viewport.Y >= 0 &&
                viewport.Y <= HoverSpace+TileHeight;
            MoveHover(inside ? viewport.X+scroll.HorizontalOffset-items.Margin.Left : Double.NaN);
        }

        private void MoveHover(double pointer)
        {
            if (dragging || settings.DisableMagnification || (OpenApps!=null && OpenApps.IsOpen)) pointer=Double.NaN;
            if (Double.IsNaN(pointer) ? Double.IsNaN(pointerX) : Math.Abs(pointer-pointerX)<0.05) return;
            pointerX=pointer;
            // Consume only the latest coordinate at the next render, even for
            // high polling-rate mice. Never restart a spring on a mouse event.
            StartAnimation();
        }

        private void UpdateHoverTargets()
        {
            if (dragging) { hoverX=Double.NaN; return; }
            double pointer=RestPointer();
            if (Double.IsNaN(pointer) ? Double.IsNaN(hoverX) : Math.Abs(pointer-hoverX)<0.05) return;
            hoverX=pointer;
            foreach (var motion in iconMotion)
            {
                double distance=Double.IsNaN(pointer) ? 3 : (motion.SlotCenter-pointer)/(TileWidth+2);
                DockHover.Target(motion,settings.HoverStyle,distance,hoverPadding<=0,scroll.HorizontalOffset,scroll.ViewportWidth);
            }
        }

        private double RestPointer()
        {
            // At screen edges the slots only slide apart. Reading that slide
            // back into the pointer would introduce a jump between neighbors.
            if (Double.IsNaN(pointerX) || hoverPadding<=0 || settings.HoverStyle==DockHoverStyle.Magnet) return pointerX;
            // Map each animated slot (including its trailing spacing) back
            // to its full resting pitch, as in Lume's RestOf.
            const double pitch=TileWidth+2;
            for (int i=0;i<iconMotion.Count;i++)
            {
                var icon=iconMotion[i];
                double extra=icon.Expansion*expansionRatio;
                double rest=icon.SlotCenter-pitch/2;
                double delta=pointerX-(rest+icon.SlotOffset-extra/2);
                if (delta<0) return rest+delta;
                if (delta<pitch+extra || i==iconMotion.Count-1) return rest+delta*pitch/(pitch+extra);
            }
            return pointerX;
        }

        private bool StepIcons(double seconds)
        {
            bool moving=OpenApps!=null && OpenApps.Step(seconds);
            double rise=OpenApps==null ? 0 : OpenApps.Lift;
            surface.SetLift(rise,glassEdge);
            foreach(var motion in iconMotion)
                moving|=motion.Step(seconds,seconds<=0,OpenApps!=null && motion.Button==OpenApps.Anchor ? rise : 0);
            return moving;
        }

        private void StartAnimation()
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                UpdateHoverTargets();
                StepIcons(0);
                UpdateMagnifiedLayout();
                StopAnimation();
                return;
            }
            if (animating) return;
            lastFrame=null;
            animating=true;
            CompositionTarget.Rendering+=AnimationFrame;
        }

        private void AnimationFrame(object sender,EventArgs args)
        {
            var now=((RenderingEventArgs)args).RenderingTime;
            double seconds=lastFrame.HasValue ? (now-lastFrame.Value).TotalSeconds : 1.0/60;
            lastFrame=now;
            if (seconds <= 0) return;
            UpdateHoverTargets();
            seconds=SystemParameters.ClientAreaAnimation ? Math.Min(seconds,0.05) : 0;
            bool moving=StepIcons(seconds);
            moving|=UpdateMagnifiedLayout(seconds);
            if (!moving) StopAnimation();
        }

        private void StopAnimation()
        {
            if (!animating) return;
            CompositionTarget.Rendering-=AnimationFrame;
            animating=false;
            lastFrame=null;
            QueueBackdropPosition();
        }

        private void ResetHover()
        {
            pointerX=hoverX=Double.NaN;
            StopAnimation();
            surface.SetLift(0,glassEdge);
            foreach (var motion in iconMotion)
            {
                motion.Target(1);
                motion.Step(0,true);
                motion.Place(0);
            }
            UpdateMagnifiedLayout();
        }

        private void UpdateHoverPadding()
        {
            // Reserve transparent space in the viewport so the dock can widen
            // without resizing its WPF icon window on every animation frame.
            double spare=scroll.MaxWidth-iconMotion.Count*(TileWidth+2)-2;
            hoverPadding=settings.Alignment==DockAlignment.Center && iconMotion.Count!=0 ? Math.Max(0,Math.Min(70,spare/2)) : 0;
            items.Margin=new Thickness(hoverPadding,HoverSpace,hoverPadding,0);
            UpdateMagnifiedLayout();
        }

        private bool UpdateMagnifiedLayout(double seconds=0)
        {
            double restWidth=plateLayer.ActualWidth-2*hoverPadding;
            double height=items.ActualHeight-3;
            if (restWidth <= 0 || height <= 0) return false;
            double total=0;
            foreach (var motion in iconMotion) total+=motion.Expansion;
            double growth=Math.Min(total,2*hoverPadding);
            expansionRatio=total > 0 ? growth/total : 0;
            // Spring the plate's origin separately from the icon widths. Clamp
            // to the reserved viewport at both edges, especially on a fast reversal.
            if (seconds<=0) plateShift.Reset(-growth/2);
            bool moving=seconds>0 && plateShift.Advance(-growth/2,seconds,32,0.85,0.05);
            double shift=Math.Max(-hoverPadding,Math.Min(hoverPadding-growth,plateShift.Value));
            double x=shift,weightedX=0,weight=0;
            bool decorate=DockHover.NeedsArt(settings.HoverStyle) && !dragging && !settings.DisableMagnification &&
                (!Double.IsNaN(pointerX) || hoverEffect.Opacity>0);
            for (int index=0;index<iconMotion.Count;index++)
            {
                var motion=iconMotion[index];
                double extra=motion.Expansion*expansionRatio;
                motion.SetHitWidth(TileWidth+2+extra);
                motion.Place(dragging && motion==iconMotion[dragSource] ? 0 : x+extra/2);
                if(decorate && motion.Expansion>0)
                {
                    weightedX+=(motion.SlotCenter+motion.SlotOffset)*motion.Expansion;
                    weight+=motion.Expansion;
                }
                x+=extra;
            }
            double left=hoverPadding+shift, width=restWidth+growth;
            double focus=weight>0 ? weightedX/weight+body.Margin.Left-scroll.HorizontalOffset-shift : 0;
            moving|=hoverEffect.Follow(settings.HoverStyle,focus,weight/(IconSize*DockHover.Zoom(settings.HoverStyle)),width,seconds);
            foreach (FrameworkElement layer in plateLayer.Children)
            {
                if (Canvas.GetLeft(layer)!=left) Canvas.SetLeft(layer,left);
                if (Canvas.GetTop(layer)!=HoverSpace+2) Canvas.SetTop(layer,HoverSpace+2);
                if (layer.Width!=width) layer.Width=width;
                if (layer.Height!=height) layer.Height=height;
            }
            QueueBackdropPosition();
            return moving;
        }

        private bool TrackPinDrag(Point point)
        {
            if (dragSource < 0 || dragSource>=iconMotion.Count) return false;
            if (!dragging)
            {
                if (Math.Abs(point.X-dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(point.Y-dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return false;
                dragging=true;
                if (!layout.CaptureMouse()) { CancelPinDrag(); return false; }
                ((ToolTip)iconMotion[dragSource].Button.ToolTip).IsOpen=false;
                SetHover(null);
                if (scroll.ScrollableWidth>0) dragTimer.Start();
            }
            dragPoint=point;
            MarkPinDrop(point);
            PreviewPinDrag(point);
            return true;
        }

        private void ScrollDuringDrag()
        {
            if (!dragging || dropSlot<0) return;
            double x=layout.TranslatePoint(dragPoint,scroll).X;
            double step=x<24 ? -12 : x>scroll.ViewportWidth-24 ? 12 : 0;
            if (step!=0) scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset+step);
        }

        private void PreviewPinDrag(Point point)
        {
            int destination=dropSlot < 0 ? dragSource : dropSlot;
            for (int index=0;index<iconMotion.Count;index++)
            {
                var motion=iconMotion[index];
                bool source=index==dragSource;
                Panel.SetZIndex(motion.Button,source?10:0);
                if (source)
                {
                    double x=dropSlot<0 ? motion.RestCenter(layout) :
                        Math.Max(iconMotion[0].RestCenter(layout),Math.Min(point.X-grabOffset,iconMotion[pins.Count-1].RestCenter(layout)));
                    motion.FollowPointer(x-motion.RestCenter(layout));
                }
                else
                {
                    double shift=0;
                    if (index>dragSource && index<=destination) shift=-(TileWidth+2);
                    else if (index<dragSource && index>=destination) shift=TileWidth+2;
                    motion.Target(1,shift);
                }
            }
            StartAnimation();
        }

        private void MarkPinDrop(Point point)
        {
            dropSlot=-1;
            dropMarker.Visibility=Visibility.Collapsed;
            double left=scroll.TranslatePoint(new Point(),layout).X;
            double right=left+scroll.ActualWidth;
            // Transparent margins reserved for magnification are outside the drop area.
            if (point.Y<HoverSpace || point.Y>HoverSpace+TileHeight ||
                point.X<left+hoverPadding-6 || point.X>right-hoverPadding+6) return;
            // Use resting positions, so the moving neighbors cannot change the hit test mid-drag.
            dropSlot=0;
            double center=iconMotion[0].RestCenter(layout);
            for (int i=1;i<pins.Count;i++)
            {
                double next=iconMotion[i].RestCenter(layout);
                if (point.X<(center+next)/2) break;
                dropSlot=i;
                center=next;
            }
            if (dropSlot==dragSource) return;
            double edge=center+Math.Sign(dropSlot-dragSource)*(TileWidth+2)/2.0;
            Canvas.SetLeft(dropMarker,Math.Max(left,Math.Min(right-dropMarker.Width,edge-dropMarker.Width/2)));
            dropMarker.Visibility=Visibility.Visible;
        }

        private bool FinishPinDrag(Point point)
        {
            if (!dragging) { dragSource=-1; return false; }
            MarkPinDrop(point);
            List<string> visible=null;
            if (dropSlot>=0 && dropSlot!=dragSource)
            {
                visible=pins.Select(pin=>pin.Target).ToList();
                visible.RemoveAt(dragSource);
                visible.Insert(dropSlot,iconMotion[dragSource].Path);
                releasedPositions=iconMotion.Take(pins.Count).ToDictionary(motion=>motion.Path,
                    motion=>new Point(motion.VisualCenter(layout),motion.Scale.ScaleX),Paths);
            }
            CancelPinDrag();
            if (visible!=null) reorder(visible);
            releasedPositions=null;
            return true;
        }

        private void CancelPinDrag()
        {
            bool wasDragging=dragging;
            dragTimer.Stop();
            dragging=false;
            dragSource=-1;
            dropSlot=-1;
            dropMarker.Visibility=Visibility.Collapsed;
            if (layout.IsMouseCaptured) layout.ReleaseMouseCapture();
            if (wasDragging)
            {
                foreach (var motion in iconMotion)
                {
                    Panel.SetZIndex(motion.Button,0);
                    motion.Target(1);
                }
                StartAnimation();
            }
        }

        private void WorkAreaChanged(object sender,System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName != "WorkArea" && args.PropertyName != "HighContrast" &&
                args.PropertyName != "VirtualScreenWidth" && args.PropertyName != "VirtualScreenHeight" &&
                args.PropertyName != "VirtualScreenLeft" && args.PropertyName != "VirtualScreenTop") return;
            QueueWorkArea();
        }

        private void QueueWorkArea()
        {
            if(disposed || workAreaQueued) return;
            workAreaQueued=true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(() =>
            {
                workAreaQueued=false;
                if (!disposed && window.IsVisible) ResizeForWorkArea();
            }));
        }

        private void ResizeForWorkArea()
        {
            var screen=String.IsNullOrEmpty(settings.Monitor) ? Forms.Screen.PrimaryScreen :
                Forms.Screen.AllScreens.FirstOrDefault(candidate=>Paths.Equals(candidate.DeviceName,settings.Monitor)) ?? Forms.Screen.PrimaryScreen;
            workArea=screen==null || screen.Primary ? SystemParameters.WorkArea :
                ToWorkArea(screen.WorkingArea,VisualTreeHelper.GetDpi(window));
            scroll.MaxWidth=Math.Max(64,workArea.Width/(settings.Scale/100.0)-55);
            UpdateHoverPadding();
            UpdateOpenApps();
            Position();
        }

        private static Rect ToWorkArea(System.Drawing.Rectangle bounds,DpiScale dpi)
        {
            return new Rect(bounds.Left/dpi.DpiScaleX,bounds.Top/dpi.DpiScaleY,
                bounds.Width/dpi.DpiScaleX,bounds.Height/dpi.DpiScaleY);
        }

        private double DockFootprint
        {
            get { return Math.Max((TileHeight+HoverSpace+10)*settings.Scale/100.0,window.ActualHeight)+2+settings.BottomOffset; }
        }

        private void Position()
        {
            double free=Math.Max(0,workArea.Width-window.ActualWidth);
            double distance=settings.Alignment==DockAlignment.Left ? 0 : settings.Alignment==DockAlignment.Right ? free : free/2;
            window.Left=workArea.Left+distance;
            window.Top=Math.Max(workArea.Top,workArea.Bottom-DockFootprint);
            QueueBackdropPosition();
        }

        internal static void StylePlate(Border plate,DockMaterial material,bool glassReady)
        {
            bool clear=material==DockMaterial.Clear;
            bool glass=material==DockMaterial.Glass && glassReady;
            plate.BorderThickness=new Thickness(clear ? ClearOutlineWidth : 1);
            plate.Background=clear ? clearHitSurface : glass ? glassPlate : solidPlate;
            plate.BorderBrush=clear ? ClearOutline : glass ? Brushes.Transparent : solidEdge;
        }

        private void UpdatePlateVisibility()
        {
            bool clear=settings.Material==DockMaterial.Clear;
            surface.Visibility=items.Children.Count>0 ? Visibility.Visible : Visibility.Hidden;
            surface.BorderThickness=new Thickness(clear ? ClearOutlineWidth : 1);
            surface.Effect=clear ? null : plateShadow;
            if (surface.Visibility==Visibility.Visible && settings.Material==DockMaterial.Glass) return;
            backdrop.Hide();
            glassEdge.Dispose();
            StylePlate(surface,settings.Material,false);
        }

        private void QueueBackdropPosition()
        {
            if (!animating) windowAnimations.QueueLayout();
            if (disposed || positioningBackdrop || !window.IsVisible ||
                surface.Visibility!=Visibility.Visible || settings.Material!=DockMaterial.Glass) return;
            positioningBackdrop=true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(() =>
            {
                positioningBackdrop=false;
                if (disposed || !window.IsVisible) return;
                if (!surface.IsVisible || settings.Material!=DockMaterial.Glass) return;
                var topLeft=surface.PointToScreen(new Point());
                var bottomRight=surface.PointToScreen(new Point(surface.ActualWidth,surface.ActualHeight));
                int left=(int)Math.Round(topLeft.X), top=(int)Math.Round(topLeft.Y);
                var bounds=new Int32Rect(left,top,(int)Math.Round(bottomRight.X)-left,(int)Math.Round(bottomRight.Y)-top);
                var dpi=VisualTreeHelper.GetDpi(surface);
                double scale=dpi.DpiScaleX*settings.Scale/100;
                int radius=(int)Math.Round(PlateRadius*scale);
                bool applied=backdrop.Show(new WindowInteropHelper(window).Handle,bounds,radius);
                StylePlate(surface,settings.Material,applied);
                if (applied)
                {
                    if (!animating || glassEdge.Source==null) glassEdge.SetPlate(bounds,radius,scale);
                }
                else glassEdge.Dispose();
            }));
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            window.Close();
        }
    }
}
