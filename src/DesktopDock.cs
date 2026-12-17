using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DesktopDock : IDisposable
    {
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        private readonly Window window;
        private readonly StackPanel items = new StackPanel { Name="DockItems", Orientation=Orientation.Horizontal };
        private readonly ScrollViewer scroll;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(1250) };
        private readonly Action<AppEntry, IslandNotice> openApp;
        private readonly Action<AppEntry> pinApp;
        private readonly Action<string,int> editPin;
        private readonly ControlTemplate tileTemplate;
        private List<AppEntry> pins = new List<AppEntry>();
        private List<DockApplication> running = new List<DockApplication>();
        private ContextMenu menu;
        private SolidColorBrush accent = Brushes.SkyBlue;
        private bool dirty, busy, disposed;

        internal DesktopDock(Action showPanel,Action<AppEntry,IslandNotice> openApp,Action<AppEntry> pinApp,
            Action<string,int> editPin,Action hideDock)
        {
            this.openApp = openApp;
            this.pinApp = pinApp;
            this.editPin = editPin;
            tileTemplate = (ControlTemplate)XamlReader.Parse(
                @"<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
                    <Border x:Name=""Surface"" CornerRadius=""9"" Background=""Transparent"" BorderThickness=""1"">
                        <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
                    </Border>
                    <ControlTemplate.Triggers>
                        <Trigger Property=""IsMouseOver"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""Background"" Value=""#344460""/>
                        </Trigger>
                        <Trigger Property=""IsKeyboardFocused"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""BorderBrush"" Value=""#AFC6F0""/>
                        </Trigger>
                        <Trigger Property=""IsPressed"" Value=""True"">
                            <Setter TargetName=""Surface"" Property=""Background"" Value=""#465A7A""/>
                        </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>");
            var launcher = Tile("打开启格",new TextBlock
            {
                Text="\uE80A", FontFamily=new FontFamily("Segoe MDL2 Assets"), Foreground=Brushes.White, FontSize=21
            },showPanel);
            var body = new StackPanel { Orientation=Orientation.Horizontal };
            body.Children.Add(launcher);
            scroll = new ScrollViewer { Content=items, HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled, Focusable=false };
            scroll.PreviewMouseWheel += (sender,args) =>
            {
                if (scroll.ScrollableWidth <= 0) return;
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - Math.Sign(args.Delta) * 48);
                args.Handled = true;
            };
            body.Children.Add(scroll);
            var surface = new Border
            {
                CornerRadius=new CornerRadius(15), Padding=new Thickness(6,4,6,4), BorderThickness=new Thickness(1),
                BorderBrush=new SolidColorBrush(Color.FromRgb(77,94,123)),
                Background=new SolidColorBrush(Color.FromArgb(248,27,38,57)), Child=body
            };
            surface.ContextMenu = new ContextMenu();
            surface.ContextMenu.Items.Add(MenuItem("打开启格",showPanel));
            surface.ContextMenu.Items.Add(MenuItem("隐藏 Dock",hideDock));
            window = new Window
            {
                Title="启格 Dock", Content=surface, SizeToContent=SizeToContent.WidthAndHeight, ShowActivated=false,
                ShowInTaskbar=false, Topmost=true, WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize,
                AllowsTransparency=true, Background=Brushes.Transparent, UseLayoutRounding=true, AllowDrop=true
            };
            window.SizeChanged += (sender,args) => Position();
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
            ResizeForWorkArea();
            SystemParameters.StaticPropertyChanged += WorkAreaChanged;
            UpdateVisibility();
            timer.Start();
        }

        private static bool IsDockFile(string path)
        {
            string extension=System.IO.Path.GetExtension(path);
            return Paths.Equals(extension,".exe") || Paths.Equals(extension,".lnk") || Paths.Equals(extension,".appref-ms");
        }

        internal void Apply(IEnumerable<AppEntry> entries,Color color)
        {
            var next=entries.ToList();
            if (pins.SequenceEqual(next) && accent.Color == color) return;
            pins=next;
            accent=new SolidColorBrush(color);
            dirty=true;
            Rebuild();
        }

        private async Task Refresh()
        {
            UpdateVisibility();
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
            if (disposed || !dirty || (menu != null && menu.IsOpen)) return;
            dirty=false;
            items.Children.Clear();
            var pinnedPrograms = new HashSet<string>(pins.Select(entry=>entry.ComparisonTarget),Paths);
            for (int index=0;index<pins.Count;index++)
                items.Children.Add(AppTile(pins[index],running.Any(app=>Paths.Equals(app.Entry.Target,pins[index].ComparisonTarget)),index));
            var unpinned=running.Where(app=>!pinnedPrograms.Contains(app.Entry.Target)).ToList();
            if (unpinned.Count == 0) return;
            items.Children.Add(new Border
            {
                Width=1, Height=27, Background=new SolidColorBrush(Color.FromRgb(100,118,146)),
                Margin=new Thickness(5,0,5,0), VerticalAlignment=VerticalAlignment.Center
            });
            foreach (var app in unpinned) items.Children.Add(AppTile(app.Entry,true,-1));
        }

        private Button AppTile(AppEntry entry,bool active,int index)
        {
            var content = new Grid { Width=32, Height=39 };
            var placeholder = new TextBlock { Text="\uE756", FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Foreground=Brushes.White, FontSize=21, Margin=new Thickness(0,4,0,0), TextAlignment=TextAlignment.Center };
            var icon = new Image { Width=29, Height=29, VerticalAlignment=VerticalAlignment.Top, Margin=new Thickness(0,1,0,0) };
            content.Children.Add(placeholder);
            content.Children.Add(icon);
            if (active) content.Children.Add(new Ellipse
            {
                Width=4, Height=4, Fill=accent, VerticalAlignment=VerticalAlignment.Bottom, HorizontalAlignment=HorizontalAlignment.Center
            });
            LoadIcon(entry,icon,placeholder);
            Action open = () =>
            {
                var app=running.FirstOrDefault(value=>Paths.Equals(value.Entry.Target,entry.ComparisonTarget));
                openApp(entry,app == null ? null : app.Window);
            };
            var button = Tile(entry.Name,content,open);
            var actions = new ContextMenu();
            actions.Items.Add(MenuItem(active ? "切换到窗口" : "打开",open));
            if (index < 0) actions.Items.Add(MenuItem("固定到 Dock",()=>pinApp(entry)));
            else
            {
                actions.Items.Add(MenuItem("向左移动",()=>editPin(entry.Target,-1),index > 0));
                actions.Items.Add(MenuItem("向右移动",()=>editPin(entry.Target,1),index < pins.Count-1));
                actions.Items.Add(MenuItem("从 Dock 取消固定",()=>editPin(entry.Target,0)));
            }
            actions.Opened += (sender,args) => menu=actions;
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

        private Button Tile(string name,FrameworkElement content,Action action)
        {
            var button=new Button { Content=content, Width=45, Height=47, Margin=new Thickness(1,0,1,0),
                Cursor=Cursors.Hand, Template=tileTemplate, ToolTip=name };
            AutomationProperties.SetName(button,name);
            button.Click += (sender,args) => action();
            return button;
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
            scroll.MaxWidth=Math.Max(64,SystemParameters.WorkArea.Width-78);
            Position();
        }

        private void UpdateVisibility()
        {
            bool show=!DockWindows.Fullscreen();
            if (!show && window.IsVisible) window.Hide();
            if (show && !window.IsVisible) { Position(); window.Show(); }
        }

        private void Position()
        {
            Rect work=SystemParameters.WorkArea;
            window.Left=work.Left+Math.Max(0,(work.Width-window.ActualWidth)/2);
            window.Top=work.Bottom-Math.Max(57,window.ActualHeight)-8;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            window.Close();
        }
    }
}
