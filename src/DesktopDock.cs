using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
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
        private const int TileWidth = 55, TileHeight = 63, HoverSpace = 23;
        private readonly Window window;
        private readonly Grid layout = new Grid();
        private readonly StackPanel items = new StackPanel { Name="DockItems", Orientation=Orientation.Horizontal };
        private readonly ScrollViewer scroll;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(1250) };
        private readonly DispatcherTimer visibilityTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(75) };
        private readonly Action<AppEntry, IslandNotice> openApp;
        private readonly Action<AppEntry> pinApp;
        private readonly Action<string,int> editPin;
        private readonly ControlTemplate tileTemplate;
        private readonly Button launcher;
        private readonly Border dropMarker = new Border { Width=3, Height=34, CornerRadius=new CornerRadius(2),
            IsHitTestVisible=false, Visibility=Visibility.Collapsed };
        private List<AppEntry> pins = new List<AppEntry>();
        private List<DockApplication> running = new List<DockApplication>();
        private ContextMenu menu;
        private SolidColorBrush accent = Brushes.SkyBlue;
        private Button hovered;
        private int dragSource = -1, dropSlot = -1;
        private Point dragStart;
        private DateTime keepVisibleUntil;
        private bool autoHide, dragging, dirty, busy, disposed;

        internal DesktopDock(Action showPanel,Action<AppEntry,IslandNotice> openApp,Action<AppEntry> pinApp,
            Action<string,int> editPin,Action hideDock,Action<bool> setAutoHide,bool hideWhenIdle)
        {
            this.openApp = openApp;
            this.pinApp = pinApp;
            this.editPin = editPin;
            autoHide=hideWhenIdle;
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
            var launcherIcon = new Border
            {
                Width=38, Height=38, CornerRadius=new CornerRadius(11), Background=new SolidColorBrush(Color.FromRgb(56,79,118)),
                BorderBrush=new SolidColorBrush(Color.FromArgb(176,177,206,249)), BorderThickness=new Thickness(1),
                Child=new TextBlock { Text="\uE80A", FontFamily=new FontFamily("Segoe MDL2 Assets"), Foreground=Brushes.White,
                    FontSize=21, HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center }
            };
            launcher = Tile("打开启格",launcherIcon,showPanel);
            launcher.Margin = new Thickness(1,HoverSpace,1,0);
            var body = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(8,0,8,0) };
            body.Children.Add(launcher);
            items.Margin = new Thickness(0,HoverSpace,0,0);
            scroll = new ScrollViewer { Content=items, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled, Focusable=false };
            scroll.PreviewMouseWheel += (sender,args) =>
            {
                if (scroll.ScrollableWidth <= 0) return;
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - Math.Sign(args.Delta) * TileWidth);
                args.Handled = true;
            };
            body.Children.Add(scroll);
            var surface = new Border
            {
                CornerRadius=new CornerRadius(21), Margin=new Thickness(0,HoverSpace+2,0,1),
                BorderThickness=new Thickness(1), BorderBrush=GlassBrush(Color.FromArgb(206,220,234,252),Color.FromArgb(112,125,155,195)),
                Background=GlassBrush(Color.FromArgb(154,87,115,151),Color.FromArgb(217,20,31,52)),
                Effect=new System.Windows.Media.Effects.DropShadowEffect { Color=Colors.Black, BlurRadius=14, ShadowDepth=3, Opacity=0.43 }
            };
            layout.Margin=new Thickness(9,0,9,10);
            layout.Children.Add(surface);
            layout.Children.Add(body);
            var overlay = new Canvas { IsHitTestVisible=false };
            Canvas.SetTop(dropMarker,HoverSpace+14);
            overlay.Children.Add(dropMarker);
            layout.Children.Add(overlay);
            var context = new ContextMenu();
            context.Items.Add(MenuItem("打开启格",showPanel));
            var edge = new MenuItem { Header="移开鼠标时隐藏", IsCheckable=true };
            edge.Click += (sender,args) => setAutoHide(edge.IsChecked);
            context.Opened += (sender,args) => { menu=context; edge.IsChecked=autoHide; SetHover(null); };
            context.Closed += (sender,args) => { menu=null; Rebuild(); };
            context.Items.Add(edge);
            context.Items.Add(MenuItem("关闭 Dock",hideDock));
            layout.ContextMenu=context;
            window = new Window
            {
                Title="启格 Dock", Content=layout, SizeToContent=SizeToContent.WidthAndHeight, ShowActivated=false,
                ShowInTaskbar=false, Topmost=true, WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize,
                AllowsTransparency=true, Background=Brushes.Transparent, UseLayoutRounding=true, AllowDrop=true
            };
            window.SizeChanged += (sender,args) => Position();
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
            window.Closing += (sender,args) =>
            {
                if (disposed || window.Dispatcher.HasShutdownStarted) return;
                args.Cancel=true;
                window.Dispatcher.BeginInvoke(new Action(hideDock));
            };
            window.Closed += (sender,args) =>
            {
                disposed=true;
                timer.Stop();
                visibilityTimer.Stop();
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
            visibilityTimer.Tick += (sender,args) => UpdateVisibility();
            ResizeForWorkArea();
            SystemParameters.StaticPropertyChanged += WorkAreaChanged;
            UpdateVisibility();
            timer.Start();
            visibilityTimer.Start();
        }

        private static LinearGradientBrush GlassBrush(Color upper, Color lower)
        {
            return new LinearGradientBrush(upper,lower,new Point(0,0),new Point(0,1));
        }

        internal static bool IsDockFile(string path)
        {
            string extension=System.IO.Path.GetExtension(path);
            return Paths.Equals(extension,".exe") || Paths.Equals(extension,".lnk") || Paths.Equals(extension,".appref-ms");
        }

        internal void Apply(IEnumerable<AppEntry> entries,Color color,bool hideWhenIdle)
        {
            if (autoHide != hideWhenIdle)
            {
                autoHide=hideWhenIdle;
                keepVisibleUntil=DateTime.UtcNow.AddSeconds(1);
                UpdateVisibility();
            }
            var next=entries.ToList();
            if (pins.SequenceEqual(next) && accent.Color == color) return;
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
            if (disposed || !dirty || dragging || (menu != null && menu.IsOpen)) return;
            SetHover(null);
            dirty=false;
            items.Children.Clear();
            var pinnedPrograms = new HashSet<string>(pins.Select(entry=>entry.ComparisonTarget),Paths);
            for (int index=0;index<pins.Count;index++)
                items.Children.Add(AppTile(pins[index],running.Any(app=>Paths.Equals(app.Entry.Target,pins[index].ComparisonTarget)),index));
            var unpinned=running.Where(app=>!pinnedPrograms.Contains(app.Entry.Target)).ToList();
            if (unpinned.Count == 0) return;
            items.Children.Add(new Border
            {
                Width=1, Height=29, Background=new SolidColorBrush(Color.FromArgb(140,195,216,248)),
                Margin=new Thickness(7,0,7,0), VerticalAlignment=VerticalAlignment.Center
            });
            foreach (var app in unpinned) items.Children.Add(AppTile(app.Entry,true,-1));
        }

        private Button AppTile(AppEntry entry,bool active,int index)
        {
            var content = new Grid { Width=43, Height=51 };
            var artwork = new Grid { Width=39, Height=39, Margin=new Thickness(0,1,0,0), VerticalAlignment=VerticalAlignment.Top };
            var placeholder = new TextBlock { Text="\uE756", FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Foreground=Brushes.White, FontSize=27, VerticalAlignment=VerticalAlignment.Center, TextAlignment=TextAlignment.Center };
            var icon = new Image { Width=39, Height=39, VerticalAlignment=VerticalAlignment.Top };
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            artwork.Children.Add(placeholder);
            artwork.Children.Add(icon);
            content.Children.Add(artwork);
            if (active) content.Children.Add(new Ellipse
            {
                Width=5, Height=5, Fill=accent, VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Center
            });
            LoadIcon(entry,icon,placeholder);
            Action open = () =>
            {
                var app=running.FirstOrDefault(value=>Paths.Equals(value.Entry.Target,entry.ComparisonTarget));
                openApp(entry,app == null ? null : app.Window);
            };
            var button = Tile(entry.Name,content,open,artwork);
            var actions = new ContextMenu();
            actions.Items.Add(MenuItem(active ? "切换到窗口" : "打开",open));
            if (index < 0) actions.Items.Add(MenuItem("固定到 Dock",()=>pinApp(entry)));
            else
            {
                button.PreviewMouseLeftButtonDown += (sender,args) =>
                {
                    dragSource=index;
                    dragStart=args.GetPosition(layout);
                };
                actions.Items.Add(MenuItem("向左移动",()=>editPin(entry.Target,-1),index > 0));
                actions.Items.Add(MenuItem("向右移动",()=>editPin(entry.Target,1),index < pins.Count-1));
                actions.Items.Add(MenuItem("从 Dock 取消固定",()=>editPin(entry.Target,0)));
            }
            actions.Opened += (sender,args) => { menu=actions; SetHover(null); };
            actions.Closed += (sender,args) => { menu=null; Rebuild(); };
            button.ContextMenu=actions;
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

        private Button Tile(string name,FrameworkElement content,Action action,FrameworkElement artwork=null)
        {
            artwork=artwork ?? content;
            artwork.IsHitTestVisible=false;
            artwork.RenderTransformOrigin=new Point(0.5,1);
            artwork.RenderTransform=new ScaleTransform(1,1);
            var button=new Button { Content=content, Width=TileWidth, Height=TileHeight, Margin=new Thickness(1,0,1,0),
                Cursor=Cursors.Hand, Template=tileTemplate, ToolTip=name };
            button.Tag=artwork.RenderTransform;
            ToolTipService.SetPlacement(button,PlacementMode.Top);
            ToolTipService.SetVerticalOffset(button,-18);
            ToolTipService.SetInitialShowDelay(button,380);
            AutomationProperties.SetName(button,name);
            button.Click += (sender,args) => action();
            button.MouseEnter += (sender,args) => SetHover(button);
            button.MouseLeave += (sender,args) => { if (hovered == button) SetHover(null); };
            return button;
        }

        private void SetHover(Button button)
        {
            if (button != null && (dragging || (menu != null && menu.IsOpen))) return;
            if (hovered == button) return;
            hovered=button;
            var buttons=new[]{launcher}.Concat(items.Children.OfType<Button>()).ToArray();
            int center=Array.IndexOf(buttons,button);
            for (int i=0;i<buttons.Length;i++)
            {
                var scale=(ScaleTransform)buttons[i].Tag;
                int distance=center < 0 ? 3 : Math.Abs(center-i);
                double size=distance == 0 ? 1.43 : distance == 1 ? 1.19 : distance == 2 ? 1.06 : 1;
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

        private static MenuItem MenuItem(string name,Action action,bool enabled=true)
        {
            var item = new MenuItem { Header=name, IsEnabled=enabled };
            item.Click += (sender,args) => action();
            return item;
        }

        private void WorkAreaChanged(object sender,System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName != "WorkArea") return;
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!disposed) ResizeForWorkArea();
            }));
        }

        private void ResizeForWorkArea()
        {
            scroll.MaxWidth=Math.Max(64,SystemParameters.WorkArea.Width-TileWidth-55);
            Position();
        }

        private void UpdateVisibility()
        {
            bool show=!DockWindows.Fullscreen();
            if (show && autoHide)
            {
                var cursor=Forms.Cursor.Position;
                var work=Forms.Screen.PrimaryScreen.WorkingArea;
                var now=DateTime.UtcNow;
                if (AtDockEdge(cursor,work) || window.IsMouseOver || dragging || (menu != null && menu.IsOpen))
                    keepVisibleUntil=now.AddMilliseconds(800);
                show=now < keepVisibleUntil;
            }
            if (!show && window.IsVisible) window.Hide();
            if (show && !window.IsVisible)
            {
                Position();
                window.Show();
                layout.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0.55,1,TimeSpan.FromMilliseconds(145)));
            }
        }

        internal static bool AtDockEdge(System.Drawing.Point pointer,System.Drawing.Rectangle work)
        {
            int halfWidth=Math.Min(130,work.Width/4);
            return pointer.Y >= work.Bottom-6 && pointer.Y < work.Bottom &&
                Math.Abs(pointer.X-(work.Left+work.Width/2)) < halfWidth;
        }

        private void Position()
        {
            Rect work=SystemParameters.WorkArea;
            window.Left=work.Left+Math.Max(0,(work.Width-window.ActualWidth)/2);
            window.Top=work.Bottom-Math.Max(TileHeight+HoverSpace+10,window.ActualHeight)-2;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            window.Close();
        }
    }
}
