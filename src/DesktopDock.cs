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
        private readonly Window window;
        private readonly Grid layout = new Grid();
        private readonly Canvas plateLayer = new Canvas();
        private readonly Border surface;
        private readonly DockBackdrop backdrop = new DockBackdrop();
        private readonly DockGlassEdge glassEdge = new DockGlassEdge();
        internal const double ClearOutlineWidth=1.35;
        internal static readonly Brush ClearOutline=CreateClearOutline();
        private static readonly Brush solidPlate = GlassBrush(Color.FromRgb(69,81,102),Color.FromRgb(29,37,53));
        private static readonly Brush previewGlass = GlassBrush(Color.FromArgb(190,229,242,255),Color.FromArgb(203,110,135,172));
        private readonly Brush glassPlate = GlassBrush(Color.FromArgb(130,62,70,84),Color.FromArgb(157,19,25,39));
        private readonly Brush solidEdge = new SolidColorBrush(Color.FromArgb(130,202,219,241));
        private readonly System.Windows.Media.Effects.DropShadowEffect plateShadow = new System.Windows.Media.Effects.DropShadowEffect
            { Color=Colors.Black, BlurRadius=16, ShadowDepth=4, Opacity=0.40 };
        private readonly StackPanel items = new StackPanel { Name="DockItems", Orientation=Orientation.Horizontal };
        private readonly ScrollViewer scroll;
        private readonly DockWindowAnimations windowAnimations;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(1250) };
        private readonly DispatcherTimer desktopTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
        private readonly Action<AppEntry, IslandNotice> openApp;
        private readonly Action<AppEntry> pinApp;
        private readonly Action<string,int> editPin;
        private readonly ControlTemplate tileTemplate;
        private readonly ControlTemplate nameTipTemplate;
        private readonly Border dropMarker = new Border { Width=3, Height=34, CornerRadius=new CornerRadius(2),
            IsHitTestVisible=false, Visibility=Visibility.Collapsed };
        private List<AppEntry> pins = new List<AppEntry>();
        private List<DockApplication> running = new List<DockApplication>();
        private SolidColorBrush accent = Brushes.SkyBlue;
        private readonly List<DockIconMotion> iconMotion = new List<DockIconMotion>();
        private double pointerX=Double.NaN, hoverX=Double.NaN;
        private double hoverPadding;
        private bool animating;
        private TimeSpan? lastFrame;
        private Dictionary<string,Point> releasedPositions;
        private int dragSource = -1, dropSlot = -1;
        private Point dragStart;
        private IntPtr handle;
        private DockSettings settings = new DockSettings().Normalized();
        private Rect workArea;
        private bool dragging, dirty, busy, disposed, positioningBackdrop;

        internal DesktopDock(Action<AppEntry,IslandNotice> openApp,Action<AppEntry> pinApp,Action<string,int> editPin)
        {
            this.openApp = openApp;
            this.pinApp = pinApp;
            this.editPin = editPin;
            tileTemplate = (ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
                    <Border x:Name=""Surface"" CornerRadius=""13"" Background=""Transparent"" BorderThickness=""1"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""BorderBrush"" Value=""#AFC6F0""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>");
            nameTipTemplate=(ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" TargetType=""ToolTip"">
                    <Border Name=""DockNameTipSurface"" Background=""#F4F7FB"" BorderBrush=""#D9E1EB"" BorderThickness=""1""
                        CornerRadius=""9"" Padding=""11,6"" SnapsToDevicePixels=""True"">
                        <ContentPresenter/>
                    </Border>
                  </ControlTemplate>");
            var body = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(8,0,8,0) };
            items.Margin = new Thickness(0,HoverSpace,0,0);
            items.MinHeight = TileHeight;
            scroll = new ScrollViewer { Content=items, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled, Focusable=false };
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
            Canvas.SetTop(dropMarker,HoverSpace+14);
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
            };
            window.SizeChanged += (sender,args) => Position();
            window.LocationChanged += (sender,args) => QueueBackdropPosition();
            window.DpiChanged += (sender,args) => QueueBackdropPosition();
            surface.SizeChanged += (sender,args) => QueueBackdropPosition();
            plateLayer.SizeChanged += (sender,args) => UpdateMagnifiedLayout();
            window.IsVisibleChanged += (sender,args) =>
            {
                if (window.IsVisible) QueueBackdropPosition();
                else { ResetHover(); backdrop.Hide(); glassEdge.Dispose(); }
            };
            window.MouseLeave += (sender,args) => SetHover(null);
            window.PreviewMouseMove += (sender,args) =>
            {
                if (args.LeftButton == MouseButtonState.Pressed && TrackPinDrag(args.GetPosition(layout)))
                { args.Handled=true; return; }
                if (args.LeftButton == MouseButtonState.Released && !dragging) dragSource=-1;
                TrackHover(args.GetPosition(scroll),args.GetPosition(items).X);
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
            windowAnimations=new DockWindowAnimations(window,Refresh);
            window.Closing += (sender,args) => args.Cancel=!disposed && !window.Dispatcher.HasShutdownStarted;
            window.Closed += (sender,args) =>
            {
                disposed=true;
                timer.Stop();
                desktopTimer.Stop();
                windowAnimations.Dispose();
                StopAnimation();
                backdrop.Dispose();
                glassEdge.Dispose();
                SystemParameters.StaticPropertyChanged -= WorkAreaChanged;
            };
            window.PreviewDragOver += (sender,args) =>
            {
                args.Effects=args.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                args.Handled=true;
            };
            window.PreviewDrop += (sender,args) =>
            {
                args.Handled=true;
                var files=args.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null) return;
                window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (disposed) return;
                    foreach (string file in files)
                        if (File.Exists(file) && IsDockFile(file)) pinApp(AppEntry.FromFile(file,""));
                }));
            };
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
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(235,255,255,255),0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(145,235,247,255),0.055));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(54,199,221,247),0.16));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(40,207,229,252),0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(54,199,221,247),0.84));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(145,235,247,255),0.945));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(235,255,255,255),1));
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
            bool rebuild=!pins.SequenceEqual(next) || accent.Color!=color || settings.HideRunningApps!=updated.HideRunningApps;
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
            accent=new SolidColorBrush(color);
            dropMarker.Background=accent;
            CancelPinDrag();
            dirty=true;
            Rebuild();
        }

        internal void BeginLaunch(AppEntry entry)
        {
            windowAnimations.BeginLaunch(entry.ComparisonTarget);
        }

        private async Task Refresh()
        {
            if (busy || !window.IsVisible) return;
            busy=true;
            try
            {
                var next=await Task.Run(()=>DockWindows.Read());
                if (disposed) return;
                dirty |= !running.Select(app => app.Entry.Target).SequenceEqual(next.Select(app => app.Entry.Target),Paths);
                running=next;
                Rebuild();
                windowAnimations.Sync(running);
            }
            finally { busy=false; }
        }

        private void Rebuild()
        {
            if (disposed || !dirty || dragging) return;
            ResetHover();
            dirty=false;
            iconMotion.Clear();
            items.Children.Clear();
            var previousIcons=new Dictionary<string,Image>(windowAnimations.Icons,Paths);
            windowAnimations.Icons.Clear();
            var pinnedPrograms = new HashSet<string>(pins.Select(entry=>entry.ComparisonTarget),Paths);
            for (int index=0;index<pins.Count;index++)
                items.Children.Add(AppTile(pins[index],running.Any(app=>Paths.Equals(app.Entry.Target,pins[index].ComparisonTarget)),index,previousIcons));
            var unpinned=settings.HideRunningApps ? new List<DockApplication>() :
                running.Where(app=>!pinnedPrograms.Contains(app.Entry.Target)).ToList();
            if (pins.Count > 0 && unpinned.Count > 0)
            {
                var divider=new Canvas { Width=0, Height=TileHeight, IsHitTestVisible=false };
                var line=new Border { Width=1, Height=27, Background=new SolidColorBrush(Color.FromArgb(110,195,216,248)) };
                Canvas.SetTop(line,(TileHeight-line.Height)/2);
                divider.Children.Add(line);
                items.Children.Add(divider);
            }
            foreach (var app in unpinned) items.Children.Add(AppTile(app.Entry,true,-1,previousIcons));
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
            var artwork = new Grid { Name="DockArtwork", Width=39, Height=39, Margin=new Thickness(0,1,0,0),
                VerticalAlignment=VerticalAlignment.Center };
            var placeholder = new TextBlock { Text="\uE756", FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Foreground=Brushes.White, FontSize=27, VerticalAlignment=VerticalAlignment.Center, TextAlignment=TextAlignment.Center };
            var icon = new Image { Width=39, Height=39, VerticalAlignment=VerticalAlignment.Top, Tag=entry };
            // Keep the loaded bitmap and any launch motion across running-dot changes.
            Image old;
            if (previous.TryGetValue(entry.ComparisonTarget,out old))
            {
                var prior=old.Tag as AppEntry;
                if (prior!=null && Paths.Equals(prior.Target,entry.Target) && prior.IconPng==entry.IconPng)
                {
                    icon.Source=old.Source;
                    icon.RenderTransform=old.RenderTransform;
                }
            }
            windowAnimations.Icons[entry.ComparisonTarget]=icon;
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            artwork.Children.Add(placeholder);
            artwork.Children.Add(icon);
            content.Children.Add(artwork);
            if (active) content.Children.Add(new Ellipse
            {
                Width=4, Height=4, Fill=accent, Margin=new Thickness(0,0,0,2),
                VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Center
            });
            if (icon.Source==null) LoadIcon(entry,icon,placeholder);
            else placeholder.Visibility=Visibility.Collapsed;
            Action open = () =>
            {
                var app=running.FirstOrDefault(value=>Paths.Equals(value.Entry.Target,entry.ComparisonTarget));
                if (app!=null) windowAnimations.Activate(entry.ComparisonTarget,app.Window.TargetWindow);
                openApp(entry,app == null ? null : app.Window);
            };
            var button = Tile(entry.Name,entry.Target,content,open,artwork);
            if (index >= 0)
            {
                button.PreviewMouseLeftButtonDown += (sender,args) =>
                {
                    dragSource=index;
                    dragStart=args.GetPosition(layout);
                };
            }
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

        private Button Tile(string name,string path,FrameworkElement content,Action action,FrameworkElement artwork)
        {
            artwork.IsHitTestVisible=false;
            var button=new Button { Content=content, Width=TileWidth, Height=TileHeight, Margin=new Thickness(1,0,1,0),
                Cursor=Cursors.Hand, Template=tileTemplate };
            var motion=new DockIconMotion(button,artwork,path);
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
                    FontSize=14, FontWeight=FontWeights.Normal, Foreground=new SolidColorBrush(Color.FromRgb(35,47,63)),
                    MaxWidth=260, TextWrapping=TextWrapping.Wrap, TextAlignment=TextAlignment.Center }
            };
            button.ToolTip=nameTip;
            ToolTipService.SetInitialShowDelay(button,240);
            ToolTipService.SetBetweenShowDelay(button,0);
            ToolTipService.SetShowDuration(button,Int32.MaxValue);
            button.ToolTipOpening += (sender,args) =>
            {
                if (dragging) { args.Handled=true; return; }
                motion.UpdateNamePosition(nameTip);
            };
            nameTip.Opened += (sender,args) => motion.UpdateNamePosition(nameTip);
            button.Click += (sender,args) => action();
            button.MouseEnter += (sender,args) => TrackHover(args.GetPosition(scroll),args.GetPosition(items).X);
            return button;
        }

        private void SetHover(Button button)
        {
            MoveHover(button == null ? Double.NaN : button.TranslatePoint(new Point(button.ActualWidth/2,0),items).X);
        }

        private void TrackHover(Point viewport,double x)
        {
            bool inside=viewport.X >= 0 && viewport.X <= scroll.ActualWidth && viewport.Y >= 0 &&
                viewport.Y <= HoverSpace+TileHeight;
            MoveHover(inside ? x : Double.NaN);
        }

        private void MoveHover(double pointer)
        {
            if (dragging || settings.DisableMagnification) pointer=Double.NaN;
            if (Double.IsNaN(pointer) ? Double.IsNaN(pointerX) : Math.Abs(pointer-pointerX)<0.05) return;
            pointerX=pointer;
            UpdateHoverTargets();
            StartAnimation();
        }

        private void UpdateHoverTargets()
        {
            double pointer=RestPointer();
            if (Double.IsNaN(pointer) ? Double.IsNaN(hoverX) : Math.Abs(pointer-hoverX)<0.05) return;
            hoverX=pointer;
            foreach (var motion in iconMotion)
            {
                double center=motion.RestCenter(items);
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
            if (Double.IsNaN(pointerX) || iconMotion.Count == 0) return pointerX;
            var previous=iconMotion[0];
            double first=previous.VisualCenter(items);
            if (pointerX <= first) return previous.RestCenter(items)+pointerX-first;
            for (int i=1;i<iconMotion.Count;i++)
            {
                var next=iconMotion[i];
                double second=next.VisualCenter(items);
                if (pointerX <= second && second > first)
                {
                    double fraction=(pointerX-first)/(second-first);
                    double rest=previous.RestCenter(items);
                    return rest+(next.RestCenter(items)-rest)*fraction;
                }
                previous=next;
                first=second;
            }
            return previous.RestCenter(items)+pointerX-first;
        }

        private void StartAnimation()
        {
            if (!SystemParameters.ClientAreaAnimation)
            {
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
            UpdateMagnifiedLayout();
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
            double spare=scroll.MaxWidth-iconMotion.Count*(TileWidth+2)-2;
            hoverPadding=settings.Alignment==DockAlignment.Center ? Math.Max(0,Math.Min(70,spare/2)) : 0;
            items.Margin=new Thickness(hoverPadding,HoverSpace,hoverPadding,0);
            UpdateMagnifiedLayout();
        }

        private void UpdateMagnifiedLayout()
        {
            double restWidth=plateLayer.ActualWidth-2*hoverPadding;
            double height=plateLayer.ActualHeight-HoverSpace-3;
            if (restWidth <= 0 || height <= 0) return;
            double total=iconMotion.Sum(item=>Math.Max(0,item.Scale.ScaleX-1)*item.Artwork.Width);
            double growth=Math.Min(total,2*hoverPadding);
            double ratio=total > 0 ? growth/total : 0;
            double x=-growth/2;
            foreach (var motion in iconMotion)
            {
                double extra=Math.Max(0,motion.Scale.ScaleX-1)*motion.Artwork.Width*ratio;
                motion.Place(x+extra/2);
                x+=extra;
            }
            double left=hoverPadding-growth/2, width=restWidth+growth;
            foreach (FrameworkElement layer in plateLayer.Children)
            {
                Canvas.SetLeft(layer,left);
                Canvas.SetTop(layer,HoverSpace+2);
                layer.Width=width;
                layer.Height=height;
            }
            if (animating) plateLayer.UpdateLayout();
            QueueBackdropPosition();
        }

        private bool TrackPinDrag(Point point)
        {
            if (dragSource < 0) return false;
            if (!dragging)
            {
                if (Math.Abs(point.X-dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(point.Y-dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return false;
                dragging=true;
                if (!layout.CaptureMouse()) { CancelPinDrag(); return false; }
                SetHover(null);
            }
            MarkPinDrop(point);
            PreviewPinDrag(point);
            return true;
        }

        private void PreviewPinDrag(Point point)
        {
            int destination=dropSlot < 0 ? dragSource : dropSlot > dragSource ? dropSlot-1 : dropSlot;
            for (int index=0;index<iconMotion.Count;index++)
            {
                var motion=iconMotion[index];
                bool source=index==dragSource;
                Panel.SetZIndex(motion.Button,source?10:0);
                if (source) motion.Target(1.12,point.X-dragStart.X,-6);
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
            if (point.Y < HoverSpace-6 || point.Y > layout.ActualHeight || point.X < left-6 || point.X > right+6) return;
            double edge=left;
            for (int i=0;i<pins.Count;i++)
            {
                var button=(Button)items.Children[i];
                double start=iconMotion[i].RestCenter(layout)-button.ActualWidth/2;
                dropSlot=i;
                if (point.X < start+button.ActualWidth/2) { edge=start; break; }
                dropSlot=i+1;
                edge=start+button.ActualWidth;
            }
            if (dropSlot == dragSource || dropSlot == dragSource+1) return;
            Canvas.SetLeft(dropMarker,Math.Max(left,Math.Min(right-3,edge-2)));
            dropMarker.Visibility=Visibility.Visible;
        }

        private bool FinishPinDrag(Point point)
        {
            if (!dragging) { dragSource=-1; return false; }
            MarkPinDrop(point);
            int from=dragSource, slot=dropSlot;
            int to=from;
            if (slot >= 0 && from >= 0 && from < pins.Count)
            {
                to=slot > from ? slot-1 : slot;
                if (from != to)
                    releasedPositions=iconMotion.ToDictionary(motion=>motion.Path,
                        motion=>new Point(motion.VisualCenter(layout),motion.Scale.ScaleX),Paths);
            }
            CancelPinDrag();
            if (from != to) editPin(pins[from].Target,to-from);
            Rebuild();
            releasedPositions=null;
            return true;
        }

        private void CancelPinDrag()
        {
            bool wasDragging=dragging;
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
            if (args.PropertyName=="ClientAreaAnimation" || args.PropertyName=="HighContrast")
                window.Dispatcher.BeginInvoke(new Action(()=>{ if(!disposed) windowAnimations.Configure(settings); }));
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
            surface.Background=clear ? Brushes.Transparent : solidPlate;
            surface.BorderBrush=clear ? ClearOutline : solidEdge;
        }

        private void QueueBackdropPosition()
        {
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
