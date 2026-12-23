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
        private const double DividerWidth = 20, IconSize = 41;
        private readonly Window window;
        private readonly Grid layout = new Grid();
        private readonly Canvas plateLayer = new Canvas();
        private readonly Border surface;
        private readonly DockBackdrop backdrop = new DockBackdrop();
        private readonly DockGlassEdge glassEdge = new DockGlassEdge();
        internal const double ClearOutlineWidth=1.5;
        internal static readonly Brush ClearOutline=CreateClearOutline();
        // Lume dock_window.cpp (a0435a714804): retain the lowest nonzero
        // alpha inside the bar. Windows passes zero-alpha pixels to the desktop.
        private static readonly Brush clearHitSurface=new SolidColorBrush(Color.FromArgb(1,255,255,255));
        private static readonly Brush keyline=new SolidColorBrush(Color.FromArgb(145,14,26,44));
        private static readonly Brush lightKeyline=new SolidColorBrush(Color.FromArgb(211,239,248,255));
        private static readonly Brush solidPlate = GlassBrush(Color.FromRgb(47,67,93),Color.FromRgb(19,31,49));
        private static readonly Brush previewGlass = GlassBrush(Color.FromArgb(190,229,242,255),Color.FromArgb(203,110,135,172));
        private readonly Brush glassPlate = GlassBrush(Color.FromArgb(116,55,76,106),Color.FromArgb(154,16,30,47));
        private readonly Brush solidEdge = new SolidColorBrush(Color.FromArgb(130,202,219,241));
        private readonly System.Windows.Media.Effects.DropShadowEffect plateShadow = new System.Windows.Media.Effects.DropShadowEffect
            { Color=Color.FromRgb(9,17,33), BlurRadius=14, ShadowDepth=3, Opacity=0.32 };
        private readonly StackPanel items = new StackPanel { Name="DockItems", Orientation=Orientation.Horizontal };
        private readonly Grid divider = new Grid { Name="DockDivider", Width=DividerWidth, Height=TileHeight, IsHitTestVisible=false };
        private readonly TranslateTransform dividerOffset = new TranslateTransform();
        private readonly ScrollViewer scroll;
        private readonly DockWindowAnimations windowAnimations;
        private readonly DockWindows.WindowToggle windowToggle=new DockWindows.WindowToggle();
        private readonly Dictionary<uint,DockWindows.TrayOrigin> trayOrigins=new Dictionary<uint,DockWindows.TrayOrigin>();
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(1250) };
        private readonly DispatcherTimer desktopTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
        private readonly Action<AppEntry, IslandNotice> openApp;
        private readonly Action<AppEntry,int> pinApp;
        private readonly Action<List<string>> reorder;
        private readonly ControlTemplate tileTemplate;
        private readonly ControlTemplate nameTipTemplate;
        private readonly Border dropMarker = new Border { Width=5, Height=40, CornerRadius=new CornerRadius(2.5),
            BorderBrush=keyline, BorderThickness=new Thickness(1),
            IsHitTestVisible=false, Visibility=Visibility.Collapsed };
        private List<AppEntry> pins = new List<AppEntry>();
        private List<string> order = new List<string>();
        private List<DockApplication> running = new List<DockApplication>();
        private readonly HashSet<string> checkingPins=new HashSet<string>(Paths);
        private Task refreshTask;
        private SolidColorBrush accent = Brushes.SkyBlue;
        private Brush markerEdge=keyline;
        private readonly List<DockIconMotion> iconMotion = new List<DockIconMotion>();
        private double pointerX=Double.NaN, hoverX=Double.NaN;
        private double hoverPadding, expansionRatio;
        private readonly DockSpring plateShift=new DockSpring(0);
        private bool animating;
        private TimeSpan? lastFrame;
        private Dictionary<string,Point> releasedPositions;
        private int dragSource = -1, dropSlot = -1;
        private bool pinOnDrop;
        private Point dragStart, dragPoint;
        private double grabOffset;
        private readonly DispatcherTimer dragTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(25) };
        private IntPtr handle;
        private int shellMessage;
        private bool closeRefreshQueued;
        private DockSettings settings = new DockSettings().Normalized();
        private Rect workArea;
        private bool dragging, dirty, disposed, positioningBackdrop;

        internal DesktopDock(Action<AppEntry,IslandNotice> openApp,Action<AppEntry,int> pinApp,Action<List<string>> reorder,
            DockWindowAnimations animations, string dataDirectory)
        {
            windowAnimations=animations;
            this.openApp = openApp;
            this.pinApp = pinApp;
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
            var body = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(8,0,8,0) };
            // A light core with a dark keyline stays visible over both light and dark wallpaper.
            divider.RenderTransform=dividerOffset;
            divider.Children.Add(new Border { Name="DockDividerLine", Width=4,Height=42,CornerRadius=new CornerRadius(2),
                Background=GlassBrush(Color.FromArgb(240,255,255,255),Color.FromArgb(193,213,234,251)),
                BorderBrush=keyline,BorderThickness=new Thickness(1),
                SnapsToDevicePixels=true });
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
            surface = new Border
            {
                CornerRadius=new CornerRadius(PlateRadius),
                BorderThickness=new Thickness(1), BorderBrush=solidEdge,
                Background=solidPlate, Visibility=Visibility.Hidden,
                Effect=plateShadow
            };
            layout.Margin=new Thickness(9,0,9,10);
            plateLayer.Children.Add(surface);
            glassEdge.SetBinding(UIElement.VisibilityProperty,new Binding("Visibility") { Source=surface });
            plateLayer.Children.Add(glassEdge);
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
            window.DpiChanged += (sender,args) => QueueBackdropPosition();
            surface.SizeChanged += (sender,args) => QueueBackdropPosition();
            plateLayer.SizeChanged += (sender,args) => UpdateMagnifiedLayout();
            window.IsVisibleChanged += (sender,args) =>
            {
                if (window.IsVisible) QueueBackdropPosition();
                else { CancelPinDrag(); ResetHover(); backdrop.Hide(); glassEdge.Dispose(); }
            };
            window.MouseLeave += (sender,args) => SetHover(null);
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
                if (args.Key != Key.Escape || !dragging) return;
                CancelPinDrag();
                args.Handled=true;
            };
            windowAnimations.Attach(window);
            window.Closing += (sender,args) => args.Cancel=!disposed && !window.Dispatcher.HasShutdownStarted;
            window.Closed += (sender,args) =>
            {
                disposed=true;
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
                DockWindows.KeepOnDesktop(handle,backdrop.Handle);
                if (!animating) glassEdge.Refresh(handle);
            };
            ResizeForWorkArea();
            SystemParameters.StaticPropertyChanged += WorkAreaChanged;
            window.Show();
            DockWindows.KeepOnDesktop(handle,backdrop.Handle);
            timer.Start();
            desktopTimer.Start();
        }

        private IntPtr DesktopWindowMessage(IntPtr window,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            const int shellWindowDestroyed=2;
            if (shellMessage!=0 && message==shellMessage && wParam.ToInt64()==shellWindowDestroyed &&
                !disposed && !closeRefreshQueued && running.Any(app=>app.Handles.Contains(lParam)))
            {
                // The app owns the close decision. Refresh after Explorer removes a window,
                // coalescing multi-window exits and waiting out any pre-close snapshot.
                closeRefreshQueued=true;
                this.window.Dispatcher.BeginInvoke(new Action(async ()=>{
                    if (refreshTask!=null) await refreshTask;
                    closeRefreshQueued=false;
                    if (!disposed) await Refresh();
                }));
            }
            return DockWindows.DesktopWindowMessage(window,backdrop.Handle,message,lParam,ref handled);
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

        internal void Apply(IEnumerable<AppEntry> entries,Color color,DockSettings preferences=null,IEnumerable<string> savedOrder=null)
        {
            var next=entries.ToList();
            var nextOrder=(savedOrder ?? Enumerable.Empty<string>()).Where(path=>!String.IsNullOrWhiteSpace(path)).Distinct(Paths).ToList();
            var updated=(preferences ?? new DockSettings()).Normalized();
            windowAnimations.Configure(updated);
            bool changed=!settings.Matches(updated);
            bool rebuild=!pins.SequenceEqual(next) || !order.SequenceEqual(nextOrder,Paths) ||
                accent.Color!=color || settings.HideRunningApps!=updated.HideRunningApps;
            if (!changed && !rebuild) return;
            bool stopHover=!settings.DisableMagnification && updated.DisableMagnification;
            settings=updated;
            if (changed)
            {
                double factor=settings.Scale/100.0;
                layout.LayoutTransform=new ScaleTransform(factor,factor);
                UpdatePlateVisibility();
                ResizeForWorkArea();
            }
            if(stopHover) SetHover(null);
            if(!rebuild) return;
            pins=next;
            order=nextOrder;
            accent=new SolidColorBrush(color);
            // Pair the saved accent with a contrasting rim on transparent wallpaper.
            markerEdge=0.2126*color.ScR+0.7152*color.ScG+0.0722*color.ScB < 0.3 ? lightKeyline : keyline;
            dropMarker.BorderBrush=markerEdge;
            dropMarker.Background=accent;
            CancelPinDrag();
            dirty=true;
            Rebuild();
        }

        internal bool CanTrimWorkingSet(Window candidate)
        {
            return window == candidate && !window.IsMouseOver && !window.IsMouseCaptureWithin &&
                !window.IsKeyboardFocusWithin && !animating && !dragging && dragSource < 0;
        }

        internal void BeginLaunch(AppEntry entry)
        {
            windowAnimations.Activate(entry.ComparisonTarget,IntPtr.Zero);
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
            var next=await Task.Run(()=>DockWindows.Read(previous,recent));
            if (disposed) return;
            dirty |= !running.Select(app => app.Entry.Target).SequenceEqual(next.Select(app => app.Entry.Target),Paths);
            running=next;
            windowToggle.OnRefresh();
            if (trayOrigins.Count>0)
            {
                foreach (var pid in trayOrigins.Keys.ToArray())
                {
                    var app=next.FirstOrDefault(item=>item.Window.TargetProcess==pid);
                    if (!trayOrigins[pid].Observe(app==null ? null : app.Window)) trayOrigins.Remove(pid);
                }
            }
            Rebuild();
            windowAnimations.Sync(running);
        }

        private IslandNotice RunningWindow(string path)
        {
            var app=running.FirstOrDefault(value=>Paths.Equals(value.Entry.Target,path));
            return app!=null && DockWindows.IsWindowVisible(app.Window.TargetWindow) &&
                IslandNoticeActions.OwnsWindow(app.Window) ? app.Window : null;
        }

        private async void OpenTile(AppEntry entry,bool pinned)
        {
            string path=entry.ComparisonTarget;
            var target=RunningWindow(path);
            DockWindows.TrayOrigin origin=null;
            // A launch or exit can happen between polls. Recheck a missing pin
            // before starting a new instance, sharing any in-flight refresh.
            if (pinned && target==null && path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            {
                if (!checkingPins.Add(path)) return;
                try
                {
                    await Refresh();
                    if (!disposed && RunningWindow(path)==null)
                        origin=await Task.Run(()=>DockWindows.TrayOrigin.Find(path));
                }
                finally { checkingPins.Remove(path); }
                if (disposed || !pins.Any(pin=>Paths.Equals(pin.Target,entry.Target))) return;
                target=RunningWindow(path);
            }
            if (target==null)
            {
                // A stale running-only tile must never relaunch a closed app.
                if (!pinned) return;
                windowToggle.Clear();
                if (origin!=null)
                {
                    trayOrigins[origin.ProcessWindow.TargetProcess]=origin;
                    // Have WeChat restore its own Qt window, never its hidden callback.
                    if (IslandNoticeActions.RequestWeChatWake(origin.ProcessWindow)) return;
                }
            }
            else
            {
                if (trayOrigins.TryGetValue(target.TargetProcess,out origin))
                {
                    if (!origin.Observe(target)) trayOrigins.Remove(target.TargetProcess);
                    else if (origin.TryHide(target))
                    {
                        trayOrigins.Remove(target.TargetProcess);
                        windowToggle.Clear();
                        return;
                    }
                }
                if (windowToggle.TryReturn(target)) return;
                if (DockWindows.IsIconic(target.TargetWindow)) windowAnimations.Activate(path,target.TargetWindow);
            }
            openApp(entry,target);
        }

        private void Rebuild()
        {
            if (disposed || !dirty || dragSource>=0) return;
            ResetHover();
            dirty=false;
            iconMotion.Clear();
            items.Children.Clear();
            var previousIcons=new Dictionary<string,Image>(windowAnimations.Icons,Paths);
            windowAnimations.Icons.Clear();
            var pinnedPrograms = new HashSet<string>(pins.Select(entry=>entry.ComparisonTarget),Paths);
            var active=new HashSet<string>(running.Select(app=>app.Entry.Target),Paths);
            var unpinned=settings.HideRunningApps ? new List<AppEntry>() :
                running.Select(app=>app.Entry).Where(entry=>!pinnedPrograms.Contains(entry.Target)).ToList();
            var visible=DockItemOrder.Arrange(pins,unpinned,order);
            // Keep a destination for the first pin, and keep the boundary when
            // the last running app moves across it.
            divider.Margin=new Thickness(pins.Count==0 ? DividerWidth : 0,0,0,0);
            for (int index=0;index<visible.Count;index++)
            {
                var entry=visible[index];
                items.Children.Add(AppTile(entry,active.Contains(entry.ComparisonTarget),index,previousIcons));
            }
            if (!settings.HideRunningApps && visible.Count!=0) items.Children.Insert(pins.Count,divider);
            UpdateHoverPadding();
            UpdatePlateVisibility();
            if (releasedPositions != null)
            {
                layout.UpdateLayout();
                foreach (var motion in iconMotion)
                {
                    Point previous;
                    if (releasedPositions.TryGetValue(motion.Path,out previous))
                        motion.ResumeFrom(previous.X-motion.RestCenter(layout),previous.Y);
                }
                releasedPositions=null;
                UpdateMagnifiedLayout();
                StartAnimation();
            }
            QueueBackdropPosition();
        }

        private Button AppTile(AppEntry entry,bool active,int index,Dictionary<string,Image> previous)
        {
            var content = new Grid { Width=43, Height=59 };
            var artwork = new Grid { Name="DockArtwork", Width=IconSize, Height=IconSize, Margin=new Thickness(0,1,0,0),
                VerticalAlignment=VerticalAlignment.Center };
            var placeholder = new TextBlock { Text="\uE756", FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Foreground=Brushes.White, FontSize=27, VerticalAlignment=VerticalAlignment.Center, TextAlignment=TextAlignment.Center };
            var icon = new Image { Width=IconSize, Height=IconSize, VerticalAlignment=VerticalAlignment.Top, Tag=entry };
            // Keep the loaded bitmap across running-dot changes.
            Image old;
            if (previous.TryGetValue(entry.ComparisonTarget,out old))
            {
                var prior=old.Tag as AppEntry;
                if (prior!=null && Paths.Equals(prior.Target,entry.Target) && prior.IconPng==entry.IconPng)
                {
                    icon.Source=old.Source;
                }
            }
            windowAnimations.Icons[entry.ComparisonTarget]=icon;
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            artwork.Children.Add(placeholder);
            artwork.Children.Add(icon);
            content.Children.Add(artwork);
            if (active) content.Children.Add(new Ellipse
            {
                Name="DockRunningMark", Width=6, Height=6, Fill=accent, Stroke=markerEdge, StrokeThickness=1,
                IsHitTestVisible=false, Margin=new Thickness(0,0,0,1),
                VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Center
            });
            if (icon.Source==null) LoadIcon(entry,icon,placeholder);
            else placeholder.Visibility=Visibility.Collapsed;
            bool pinned=index<pins.Count;
            var button = Tile(entry,content,()=>OpenTile(entry,pinned),artwork);
            AutomationProperties.SetItemStatus(button,pinned ? (active ? "已固定，运行中" : "已固定") : "运行中");
            AutomationProperties.SetHelpText(button,pinned ? "拖动调整固定顺序" : "拖到分隔线左侧固定");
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

        private static async void LoadIcon(AppEntry entry,Image image,TextBlock placeholder)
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

        private Button Tile(AppEntry entry,Grid content,Action action,FrameworkElement artwork)
        {
            artwork.IsHitTestVisible=false;
            var button=new Button { Content=content, Width=TileWidth, Height=TileHeight, Margin=new Thickness(1,0,1,0),
                Cursor=Cursors.Hand, Template=tileTemplate };
            var motion=new DockIconMotion(button,content,artwork,entry);
            iconMotion.Add(motion);
            button.Tag=motion.Scale;
            AutomationProperties.SetName(button,entry.Name);
            var nameTip=new ToolTip
            {
                OverridesDefaultStyle=true, Template=nameTipTemplate, Focusable=false, IsHitTestVisible=false,
                PlacementTarget=items, Placement=PlacementMode.Custom,
                CustomPopupPlacementCallback=(popup,target,offset)=>new[]
                {
                    new CustomPopupPlacement(new Point((target.Width-popup.Width)/2,-popup.Height-7),PopupPrimaryAxis.Horizontal)
                },
                Content=new TextBlock { Text=entry.Name, FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI"),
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
                if (dragging) { args.Handled=true; return; }
                motion.UpdateNamePosition(nameTip);
            };
            nameTip.Opened += (sender,args) => motion.UpdateNamePosition(nameTip);
            button.Click += (sender,args) => { if (!dragging) action(); };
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
            if (dragging || settings.DisableMagnification) pointer=Double.NaN;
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
                double center=motion.SlotCenter;
                double distance=Double.IsNaN(pointer) ? 3 : (center-pointer)/(TileWidth+2);
                double size=DockIconMotion.Magnification(distance);
                double influence=(size-1)*2;
                double slide=hoverPadding > 0 ? 0 : 7.5*distance*influence;
                if (hoverPadding <= 0 && influence > 0 && scroll.ViewportWidth > 0)
                {
                    double half=motion.Artwork.Width*size/2;
                    double left=scroll.HorizontalOffset+half-center;
                    double right=scroll.HorizontalOffset+scroll.ViewportWidth-half-center;
                    if (left <= right) slide=Math.Max(left,Math.Min(right,slide));
                }
                motion.Target(size,slide,-2*influence);
            }
        }

        private double RestPointer()
        {
            if (Double.IsNaN(pointerX)) return pointerX;
            // Map each animated slot (including its trailing spacing) back
            // to its full resting pitch, as in Lume's RestOf.
            const double pitch=TileWidth+2;
            for (int i=0;i<iconMotion.Count;i++)
            {
                var icon=iconMotion[i];
                double extra=icon.Expansion*expansionRatio;
                double rest=icon.SlotCenter-icon.Artwork.Width/2;
                double delta=pointerX-(rest+icon.SlotOffset-extra/2);
                if (delta<0) return rest+delta;
                if (delta<pitch+extra || i==iconMotion.Count-1) return rest+delta*pitch/(pitch+extra);
            }
            return pointerX;
        }

        private void StartAnimation()
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
                UpdateHoverTargets();
                foreach (var motion in iconMotion) motion.Step(0,true);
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
            bool moving=false;
            bool reducedMotion=!SystemParameters.ClientAreaAnimation;
            foreach (var motion in iconMotion) moving|=motion.Step(Math.Min(seconds,0.05),reducedMotion);
            moving|=UpdateMagnifiedLayout(reducedMotion ? 0 : Math.Min(seconds,0.05));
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
            double gap=divider.Parent==items ? DividerWidth+divider.Margin.Left : 0;
            double spare=scroll.MaxWidth-iconMotion.Count*(TileWidth+2)-gap-2;
            hoverPadding=settings.Alignment==DockAlignment.Center ? Math.Max(0,Math.Min(70,spare/2)) : 0;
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
            bool moving=seconds>0 && plateShift.Advance(-growth/2,seconds,26,0.78,0.05);
            double shift=Math.Max(-hoverPadding,Math.Min(hoverPadding-growth,plateShift.Value));
            double x=shift;
            for (int index=0;index<iconMotion.Count;index++)
            {
                var motion=iconMotion[index];
                if (index==pins.Count) dividerOffset.X=x+(pinOnDrop ? TileWidth+2 : 0);
                double extra=motion.Expansion*expansionRatio;
                motion.SetHitWidth(TileWidth+2+extra);
                motion.Place(dragging && motion==iconMotion[dragSource] ? 0 : x+extra/2);
                x+=extra;
            }
            if (pins.Count==iconMotion.Count) dividerOffset.X=x;
            double left=hoverPadding+shift, width=restWidth+growth;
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
                    double x=point.X-grabOffset;
                    if (dragSource<pins.Count)
                    {
                        // Pinned artwork stays on its side even while the pointer is outside.
                        x=dropSlot<0 ? motion.RestCenter(layout) :
                            Math.Max(iconMotion[0].RestCenter(layout),Math.Min(x,iconMotion[pins.Count-1].RestCenter(layout)));
                    }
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
            pinOnDrop=false;
            dropMarker.Visibility=Visibility.Collapsed;
            double left=scroll.TranslatePoint(new Point(),layout).X;
            double right=left+scroll.ActualWidth;
            // Transparent margins reserved for magnification are outside the drop area.
            if (point.Y<HoverSpace || point.Y>HoverSpace+TileHeight ||
                point.X<left+hoverPadding-6 || point.X>right-hoverPadding+6) return;
            // Use resting positions, so the moving neighbors cannot change the hit test mid-drag.
            bool pinned=dragSource<pins.Count;
            double split=divider.Parent==items ?
                divider.TranslatePoint(new Point(divider.ActualWidth/2,0),layout).X-dividerOffset.X : Double.PositiveInfinity;
            if (pinned && point.X>=split) return;
            pinOnDrop=!pinned && point.X<=split+DividerWidth/2;
            double edge;
            if (pinOnDrop)
            {
                // Insertion slots include the gap after the last pin, even if the
                // first running app keeps its numeric position or there are no pins.
                dropSlot=0;
                while (dropSlot<pins.Count && point.X>iconMotion[dropSlot].RestCenter(layout)+1) dropSlot++;
                edge=dropSlot==pins.Count ? split-DividerWidth/2 :
                    iconMotion[dropSlot].RestCenter(layout)-(TileWidth+2)/2.0;
            }
            else
            {
                dropSlot=pinned ? 0 : pins.Count;
                int limit=pinned ? pins.Count : iconMotion.Count;
                double center=iconMotion[dropSlot].RestCenter(layout);
                for (int i=dropSlot+1;i<limit;i++)
                {
                    double next=iconMotion[i].RestCenter(layout);
                    if (point.X<(center+next)/2) break;
                    dropSlot=i;
                    center=next;
                }
                if (dropSlot == dragSource) return;
                edge=center+Math.Sign(dropSlot-dragSource)*(TileWidth+2)/2.0;
            }
            Canvas.SetLeft(dropMarker,Math.Max(left,Math.Min(right-dropMarker.Width,edge-dropMarker.Width/2)));
            dropMarker.Visibility=Visibility.Visible;
        }

        private bool FinishPinDrag(Point point)
        {
            if (!dragging) { dragSource=-1; return false; }
            MarkPinDrop(point);
            List<string> visible=null;
            AppEntry pin=pinOnDrop ? iconMotion[dragSource].Entry : null;
            int destination=dropSlot;
            if (pin!=null || (dropSlot>=0 && dropSlot!=dragSource))
            {
                if (pin==null)
                {
                    // Reorder only the displayed group. Running polls may have changed
                    // since the drag began, so use the entries held by these tiles.
                    int start=dragSource<pins.Count ? 0 : pins.Count;
                    int count=dragSource<pins.Count ? pins.Count : iconMotion.Count-pins.Count;
                    visible=iconMotion.Skip(start).Take(count).Select(motion=>motion.Path).ToList();
                    visible.RemoveAt(dragSource-start);
                    visible.Insert(dropSlot-start,iconMotion[dragSource].Path);
                }
                releasedPositions=iconMotion.ToDictionary(motion=>motion.Path,
                    motion=>new Point(motion.VisualCenter(layout),motion.Scale.ScaleX),Paths);
            }
            CancelPinDrag();
            if (pin!=null) pinApp(pin,destination);
            else if (visible!=null) reorder(visible);
            Rebuild();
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
            pinOnDrop=false;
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
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!disposed) ResizeForWorkArea();
            }));
        }

        private void ResizeForWorkArea()
        {
            workArea=SystemParameters.WorkArea;
            if (!String.IsNullOrEmpty(settings.Monitor))
            {
                var screen=Forms.Screen.AllScreens.FirstOrDefault(candidate=>String.Equals(candidate.DeviceName,settings.Monitor,StringComparison.OrdinalIgnoreCase));
                if(screen!=null && !screen.Primary)
                {
                    var bounds=screen.WorkingArea;
                    var dpi=VisualTreeHelper.GetDpi(window);
                    workArea=new Rect(bounds.Left/dpi.DpiScaleX,bounds.Top/dpi.DpiScaleY,
                        bounds.Width/dpi.DpiScaleX,bounds.Height/dpi.DpiScaleY);
                }
            }
            scroll.MaxWidth=Math.Max(64,workArea.Width/(settings.Scale/100.0)-55);
            UpdateHoverPadding();
            Position();
        }

        private void Position()
        {
            double free=Math.Max(0,workArea.Width-window.ActualWidth);
            double distance=settings.Alignment==DockAlignment.Left ? 0 : settings.Alignment==DockAlignment.Right ? free : free/2;
            window.Left=workArea.Left+distance;
            double height=Math.Max((TileHeight+HoverSpace+10)*settings.Scale/100,window.ActualHeight);
            window.Top=Math.Max(workArea.Top,workArea.Bottom-height-2-settings.BottomOffset);
            QueueBackdropPosition();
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
            surface.Background=clear ? clearHitSurface : solidPlate;
            surface.BorderBrush=clear ? ClearOutline : solidEdge;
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
                surface.Background=applied ? glassPlate : solidPlate;
                surface.BorderBrush=applied ? Brushes.Transparent : solidEdge;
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
