using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        private readonly Border surface;
        private readonly DockBackdrop backdrop = new DockBackdrop();
        private readonly DockGlassEdge glassEdge = new DockGlassEdge();
        private static readonly Brush solidPlate = GlassBrush(Color.FromRgb(69,81,102),Color.FromRgb(29,37,53));
        private static readonly Brush previewGlass = GlassBrush(Color.FromArgb(190,229,242,255),Color.FromArgb(203,110,135,172));
        private readonly Brush glassPlate = GlassBrush(Color.FromArgb(130,62,70,84),Color.FromArgb(157,19,25,39));
        private readonly Brush solidEdge = new SolidColorBrush(Color.FromArgb(130,202,219,241));
        private readonly StackPanel items = new StackPanel { Name="DockItems", Orientation=Orientation.Horizontal };
        private readonly ScrollViewer scroll;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(1250) };
        private readonly DispatcherTimer desktopTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
        private readonly Action<AppEntry, IslandNotice> openApp;
        private readonly Action<AppEntry> pinApp;
        private readonly Action<string,int> editPin;
        private readonly ControlTemplate tileTemplate;
        private readonly Border dropMarker = new Border { Width=3, Height=34, CornerRadius=new CornerRadius(2),
            IsHitTestVisible=false, Visibility=Visibility.Collapsed };
        private List<AppEntry> pins = new List<AppEntry>();
        private List<DockApplication> running = new List<DockApplication>();
        private SolidColorBrush accent = Brushes.SkyBlue;
        private Button hovered;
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
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""Background"" Value=""#20D4E8FF""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""BorderBrush"" Value=""#AFC6F0""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""Background"" Value=""#45D4E8FF""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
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
                CornerRadius=new CornerRadius(PlateRadius), Margin=new Thickness(0,HoverSpace+2,0,1),
                BorderThickness=new Thickness(1), BorderBrush=solidEdge,
                Background=solidPlate, Visibility=Visibility.Hidden,
                Effect=new System.Windows.Media.Effects.DropShadowEffect { Color=Colors.Black, BlurRadius=16, ShadowDepth=4, Opacity=0.40 }
            };
            layout.Margin=new Thickness(9,0,9,10);
            layout.Children.Add(surface);
            glassEdge.Margin=surface.Margin;
            glassEdge.SetBinding(UIElement.VisibilityProperty,new Binding("Visibility") { Source=surface });
            layout.Children.Add(glassEdge);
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
            window.IsVisibleChanged += (sender,args) =>
            {
                if (window.IsVisible) QueueBackdropPosition();
                else { backdrop.Hide(); glassEdge.Dispose(); }
            };
            window.MouseLeave += (sender,args) => SetHover(null);
            window.PreviewMouseMove += (sender,args) =>
            {
                if (args.LeftButton == MouseButtonState.Pressed && TrackPinDrag(args.GetPosition(layout))) args.Handled=true;
                if (args.LeftButton == MouseButtonState.Released && !dragging) dragSource=-1;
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
            window.Closing += (sender,args) => args.Cancel=!disposed && !window.Dispatcher.HasShutdownStarted;
            window.Closed += (sender,args) =>
            {
                disposed=true;
                timer.Stop();
                desktopTimer.Stop();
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
                glassEdge.Refresh(handle);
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
            bool changed=!settings.Matches(updated);
            if (!changed && pins.SequenceEqual(next) && accent.Color == color) return;
            settings=updated;
            if (changed)
            {
                double factor=settings.Scale/100.0;
                layout.LayoutTransform=new ScaleTransform(factor,factor);
                bool showPlate=settings.Material!=DockMaterial.Clear;
                surface.Opacity=showPlate?1:0;
                glassEdge.Opacity=showPlate?1:0;
                ResizeForWorkArea();
            }
            pins=next;
            accent=new SolidColorBrush(color);
            dropMarker.Background=accent;
            CancelPinDrag();
            dirty=true;
            Rebuild();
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
            }
            finally { busy=false; }
        }

        private void Rebuild()
        {
            if (disposed || !dirty || dragging) return;
            SetHover(null);
            dirty=false;
            items.Children.Clear();
            var pinnedPrograms = new HashSet<string>(pins.Select(entry=>entry.ComparisonTarget),Paths);
            for (int index=0;index<pins.Count;index++)
                items.Children.Add(AppTile(pins[index],running.Any(app=>Paths.Equals(app.Entry.Target,pins[index].ComparisonTarget)),index));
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
            foreach (var app in unpinned) items.Children.Add(AppTile(app.Entry,true,-1));
            surface.Visibility=items.Children.Count == 0 ? Visibility.Hidden : Visibility.Visible;
            QueueBackdropPosition();
        }

        private Button AppTile(AppEntry entry,bool active,int index)
        {
            var content = new Grid { Width=43, Height=59 };
            var artwork = new Grid { Name="DockArtwork", Width=39, Height=39, Margin=new Thickness(0,1,0,0),
                VerticalAlignment=VerticalAlignment.Center };
            var placeholder = new TextBlock { Text="\uE756", FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Foreground=Brushes.White, FontSize=27, VerticalAlignment=VerticalAlignment.Center, TextAlignment=TextAlignment.Center };
            var icon = new Image { Width=39, Height=39, VerticalAlignment=VerticalAlignment.Top };
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            artwork.Children.Add(placeholder);
            artwork.Children.Add(icon);
            content.Children.Add(artwork);
            if (active) content.Children.Add(new Ellipse
            {
                Width=4, Height=4, Fill=accent, Margin=new Thickness(0,0,0,2),
                VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Center
            });
            LoadIcon(entry,icon,placeholder);
            Action open = () =>
            {
                var app=running.FirstOrDefault(value=>Paths.Equals(value.Entry.Target,entry.ComparisonTarget));
                openApp(entry,app == null ? null : app.Window);
            };
            var button = Tile(entry.Name,content,open,artwork);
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

        private Button Tile(string name,FrameworkElement content,Action action,FrameworkElement artwork)
        {
            artwork.IsHitTestVisible=false;
            artwork.RenderTransformOrigin=new Point(0.5,1);
            artwork.RenderTransform=new ScaleTransform(1,1);
            var button=new Button { Content=content, Width=TileWidth, Height=TileHeight, Margin=new Thickness(1,0,1,0),
                Cursor=Cursors.Hand, Template=tileTemplate };
            button.Tag=artwork.RenderTransform;
            AutomationProperties.SetName(button,name);
            button.Click += (sender,args) => action();
            button.MouseEnter += (sender,args) => SetHover(button);
            button.MouseLeave += (sender,args) => { if (hovered == button) SetHover(null); };
            return button;
        }

        private void SetHover(Button button)
        {
            if (button != null && (dragging || settings.DisableMagnification)) return;
            if (hovered == button) return;
            hovered=button;
            var buttons=items.Children.OfType<Button>().ToArray();
            int center=Array.IndexOf(buttons,button);
            for (int i=0;i<buttons.Length;i++)
            {
                var scale=(ScaleTransform)buttons[i].Tag;
                int distance=center < 0 ? 3 : Math.Abs(center-i);
                double size=distance == 0 ? 1.43 : distance == 1 ? 1.19 : distance == 2 ? 1.06 : 1;
                if (!SystemParameters.ClientAreaAnimation)
                {
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty,null);
                    scale.ScaleX=scale.ScaleY=size;
                    continue;
                }
                var animation=new DoubleAnimation(size,TimeSpan.FromMilliseconds(145))
                {
                    EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut }
                };
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,animation);
                scale.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
            }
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
            return true;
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
                double start=button.TranslatePoint(new Point(),layout).X;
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
            CancelPinDrag();
            if (slot >= 0 && from >= 0 && from < pins.Count)
            {
                int to=slot > from ? slot-1 : slot;
                if (from != to) editPin(pins[from].Target,to-from);
            }
            Rebuild();
            return true;
        }

        private void CancelPinDrag()
        {
            dragging=false;
            dragSource=-1;
            dropSlot=-1;
            dropMarker.Visibility=Visibility.Collapsed;
            if (layout.IsMouseCaptured) layout.ReleaseMouseCapture();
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

        private void QueueBackdropPosition()
        {
            if (disposed || positioningBackdrop || !window.IsVisible) return;
            positioningBackdrop=true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(() =>
            {
                positioningBackdrop=false;
                if (disposed || !window.IsVisible) return;
                if (!surface.IsVisible || settings.Material!=DockMaterial.Glass)
                {
                    backdrop.Hide();
                    glassEdge.Dispose();
                    surface.Background=solidPlate;
                    surface.BorderBrush=solidEdge;
                    return;
                }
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
                if (applied) glassEdge.SetPlate(bounds,radius,scale);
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
