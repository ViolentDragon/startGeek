using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    internal static partial class DockWindows
    {
        // A grouped task can span several processes. Resolve the actual owner of each HWND on demand.
        internal static IslandNotice PreviewTarget(IntPtr window,string path)
        {
            uint pid;
            if(GetWindowThreadProcessId(window,out pid)==0 || pid==CurrentPid || !IsIsolatedAppWindow(window)) return null;
            using(var process=OpenProcess(0x1000,false,pid))
            {
                long created,exit,kernel,user;
                uint content=ContentProcess(window,pid);
                if(process.IsInvalid || !GetProcessTimes(process,out created,out exit,out kernel,out user) ||
                    !String.Equals(path,ProcessImage(content),StringComparison.OrdinalIgnoreCase)) return null;
                string owner=content==pid ? path : ProcessImage(pid);
                if(owner==null) return null;
                var title=new StringBuilder(512);
                if(GetWindowText(window,title,title.Capacity)==0) return null;
                return new IslandNotice { Title=title.ToString(),TargetWindow=window,TargetProcess=pid,
                    TargetProcessStarted=DateTime.FromFileTime(created),TargetProcessName=Path.GetFileNameWithoutExtension(owner) };
            }
        }

        internal static void ClosePreviewWindow(IslandNotice target)
        {
            // Use the tray's ownership, visibility and modal-dialog checks before WM_CLOSE.
            RunWindowCommand(target,TrayCommand.Close);
        }
    }

    internal sealed class DockWindowPreview
    {
        private readonly bool topBar;
        private readonly int tileWidth;
        private readonly Button anchor;
        internal Action<IList<IslandNotice>,IslandNotice> OpenWindowOptions;
        internal bool IsAnchoredTo(Button button) { return anchor==button; }
        private readonly string path;
        private readonly List<IslandNotice> targets;
        private readonly ImageSource icon;
        private readonly Action<IslandNotice> select;
        private readonly Action dismissed;
        private readonly Popup popup;
        internal FrameworkElement Surface { get { return (FrameworkElement)popup.Child; } }
        private readonly StackPanel row=new StackPanel { Orientation=Orientation.Horizontal };
        private readonly DispatcherTimer leave=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(260) };
        private readonly List<IntPtr> thumbnails=new List<IntPtr>();
        private readonly int capacity;
        private int page;
        private bool closed;
        private static readonly ControlTemplate Template=(ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""Tile"" Background=""Transparent"" CornerRadius=""10"" Padding=""7"" BorderThickness=""1"" BorderBrush=""Transparent"">
    <ContentPresenter VerticalAlignment=""Center"" HorizontalAlignment=""Center""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Tile"" Property=""Background"" Value=""#304D85C0""/>
      <Setter TargetName=""Tile"" Property=""BorderBrush"" Value=""#899EDBFF""/></Trigger>
    <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""Tile"" Property=""Background"" Value=""#506DAAFF""/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
        private static readonly ControlTemplate CloseTemplate=(ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                 xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"" TargetType=""Button"">
  <Border x:Name=""Surface"" Background=""#26FFFFFF"" CornerRadius=""5"">
    <Path Data=""M1 1 L9 9 M9 1 L1 9"" Stroke=""White"" StrokeThickness=""1.4"" StrokeStartLineCap=""Round""
          StrokeEndLineCap=""Round"" HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Surface"" Property=""Background"" Value=""#D93848""/></Trigger>
    <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""Surface"" Property=""Background"" Value=""#B52739""/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");

        internal static List<IslandNotice> Resolve(string path,IEnumerable<IntPtr> windows)
        {
            return windows.Distinct().Select(h=>DockWindows.PreviewTarget(h,path)).Where(t=>t!=null).ToList();
        }

        internal static void CloseOthers(IList<IslandNotice> group,IslandNotice current)
        {
            // Use only the windows present when the menu opened, across all preview pages.
            if(!IslandNoticeActions.OwnsWindow(current) || !DockWindows.IsIsolatedAppWindow(current.TargetWindow)) return;
            foreach(var target in group)
                if(target.TargetWindow!=current.TargetWindow) DockWindows.ClosePreviewWindow(target);
        }

        internal static ContextMenu WindowMenu(IList<IslandNotice> group,IslandNotice current)
        {
            var menu=new ContextMenu { Placement=PlacementMode.MousePoint };
            PopupUi.ApplyMenu(menu);
            Action<string,string,Action> add=(label,glyph,action)=>{
                var item=new MenuItem { Header=label,Tag=glyph };
                item.Click+=(s,e)=>action();
                menu.Items.Add(item);
            };
            add("关闭当前窗口","\uE8BB",()=>DockWindows.ClosePreviewWindow(current));
            if(group.Count>1)
            {
                add("关闭其他窗口","\uE923",()=>CloseOthers(group,current));
                add("关闭全部窗口","\uE894",()=>{
                    foreach(var target in group) DockWindows.ClosePreviewWindow(target);
                });
            }
            return menu;
        }

        internal static DockWindowPreview Show(Button button,string path,IEnumerable<IntPtr> windows,ImageSource icon,
            Action<IslandNotice> select,Action dismissed,PlacementMode placement=PlacementMode.Custom)
        {
            if(!button.IsVisible || String.IsNullOrEmpty(path)) return null;
            var targets=Resolve(path,windows);
            return targets.Count==0 ? null : new DockWindowPreview(button,path,targets,icon,select,dismissed,placement);
        }

        internal static CustomPopupPlacement Position(PlacementMode placement,Size size,Size target)
        {
            if(placement==PlacementMode.Left || placement==PlacementMode.Right)
                return new CustomPopupPlacement(new Point(placement==PlacementMode.Left ? -size.Width-4 : target.Width+4,
                    (target.Height-size.Height)/2),PopupPrimaryAxis.Vertical);
            double y=placement==PlacementMode.Bottom ? target.Height+4 : -size.Height-(placement==PlacementMode.Top ? 4 : 20);
            return new CustomPopupPlacement(new Point((target.Width-size.Width)/2,y),PopupPrimaryAxis.Horizontal);
        }

        private DockWindowPreview(Button button,string path,List<IslandNotice> targets,ImageSource icon,
            Action<IslandNotice> select,Action dismissed,PlacementMode placement)
        {
            anchor=button;
            this.path=path;
            this.targets=targets;
            this.icon=icon;
            this.select=select;
            this.dismissed=dismissed;
            var origin=anchor.PointToScreen(new Point(anchor.ActualWidth/2,0));
            var screen=DesktopDisplay.FromPoint(new System.Drawing.Point((int)origin.X,(int)origin.Y));
            double available=screen.WorkingArea.Width/VisualTreeHelper.GetDpi(anchor).DpiScaleX;
            if(placement==PlacementMode.Left || placement==PlacementMode.Right) available-=anchor.ActualWidth+4;
            topBar=placement!=PlacementMode.Custom;
            tileWidth=topBar ? 200 : 218;
            capacity=Math.Max(1,Math.Min(5,(int)((available-112)/tileWidth)));
            var strip=new StackPanel { Orientation=Orientation.Horizontal };
            if(targets.Count>capacity) strip.Children.Add(Arrow(-1));
            strip.Children.Add(row);
            if(targets.Count>capacity) strip.Children.Add(Arrow(1));
            var card=new Border { Child=strip,Padding=new Thickness(6),UseLayoutRounding=true };
            // Popup resources flow through the anchor. The bar's implicit Button style
            // fixes every button at 34 DIPs, clipping the entire preview below its title.
            card.Resources[typeof(Button)]=new Style(typeof(Button));
            if(topBar)
            {
                card.Padding=new Thickness(0);
                card.Background=new SolidColorBrush(Color.FromRgb(38,40,49));
                card.BorderBrush=new SolidColorBrush(Color.FromRgb(28,30,38));
                card.BorderThickness=new Thickness(1);
            }
            else DesktopDock.StylePlate(card,DockMaterial.Solid,false);
            // A non-layered top-level popup lets DWM compose live surfaces without copying pixels into WPF.
            popup=new Popup { Child=card,PlacementTarget=anchor,StaysOpen=true,AllowsTransparency=false,
                Placement=PlacementMode.Custom,CustomPopupPlacementCallback=(size,target,offset)=>new[]{Position(placement,size,target)} };
            leave.Tick+=(s,e)=>Close();
            card.MouseEnter+=Enter;
            card.MouseLeave+=Leave;
            card.PreviewMouseWheel+=(s,e)=>{ if(targets.Count>capacity) { Turn(e.Delta<0 ? 1 : -1);e.Handled=true; } };
            anchor.MouseEnter+=Enter;
            anchor.MouseLeave+=Leave;
            anchor.Unloaded+=Unloaded;
            popup.Opened+=(s,e)=>BindThumbnails();
            popup.Closed+=(s,e)=>Close();
            BuildPage();
            popup.IsOpen=true;
        }

        internal bool Matches(List<DockApplication> running)
        {
            var app=running.FirstOrDefault(a=>String.Equals(a.Entry.Target,path,StringComparison.OrdinalIgnoreCase));
            return app!=null && app.Handles.Count==targets.Count && targets.All(t=>app.Handles.Contains(t.TargetWindow));
        }

        private void Enter(object sender,MouseEventArgs e) { leave.Stop(); }
        private void Leave(object sender,MouseEventArgs e) { if(!closed) leave.Start(); }
        private void Unloaded(object sender,RoutedEventArgs e) { Close(); }
        internal void Close()
        {
            if(closed) return;
            closed=true;
            leave.Stop();
            anchor.MouseEnter-=Enter;
            anchor.MouseLeave-=Leave;
            anchor.Unloaded-=Unloaded;
            ReleaseThumbnails();
            popup.IsOpen=false;
            dismissed();
        }

        private Button Arrow(int direction)
        {
            var arrow=new Button { Template=Template,Cursor=Cursors.Hand,Width=34,
                FontFamily=new FontFamily("Segoe MDL2 Assets"),Foreground=Brushes.White,
                Content=direction<0 ? "\uE76B" : "\uE76C" };
            AutomationProperties.SetName(arrow,direction<0 ? "上一页窗口" : "下一页窗口");
            arrow.Click+=(s,e)=>Turn(direction);
            return arrow;
        }

        private void Turn(int direction)
        {
            int pages=(targets.Count+capacity-1)/capacity;
            page=(page+direction+pages)%pages;
            ReleaseThumbnails();
            BuildPage();
            row.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(BindThumbnails));
        }

        private void BuildPage()
        {
            row.Children.Clear();
            // Keep both arrows under the pointer even when the final page would be shorter.
            int start=Math.Min(page*capacity,Math.Max(0,targets.Count-capacity));
            foreach(var target in targets.Skip(start).Take(capacity))
            {
                var body=new StackPanel();
                var tile=new Button { Template=Template,Width=tileWidth,Cursor=Cursors.Hand,Content=body,Tag=target };
                var header=new DockPanel { Height=22,Margin=new Thickness(1,0,1,topBar ? 10 : 5) };
                var close=new Button { Name="CloseWindow",Width=24,Height=22,Template=CloseTemplate,
                    Visibility=Visibility.Collapsed,Margin=new Thickness(5,0,0,0),ToolTip="关闭当前窗口" };
                AutomationProperties.SetName(close,"关闭当前窗口 · "+target.Title);
                DockPanel.SetDock(close,Dock.Right);
                header.Children.Add(close);
                Action reveal=()=>close.Visibility=tile.IsMouseOver || tile.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Collapsed;
                tile.MouseEnter+=(s,e)=>close.Visibility=Visibility.Visible;
                tile.MouseLeave+=(s,e)=>reveal();
                tile.IsKeyboardFocusWithinChanged+=(s,e)=>reveal();
                Action closeTarget=()=>{
                    if(closed || !row.Children.Contains(tile)) return;
                    Close();
                    DockWindows.ClosePreviewWindow(target);
                };
                close.Click+=(s,e)=>{ e.Handled=true;closeTarget(); };
                tile.MouseUp+=(s,e)=>{
                    if(e.ChangedButton!=MouseButton.Middle) return;
                    e.Handled=true;
                    closeTarget();
                };
                tile.PreviewMouseRightButtonDown+=(s,e)=>{
                    if(OpenWindowOptions==null || closed || !row.Children.Contains(tile)) return;
                    e.Handled=true;
                    Close();
                    OpenWindowOptions(targets,target);
                };
                tile.MouseRightButtonUp+=(s,e)=>{
                    e.Handled=true;
                    if(closed || !row.Children.Contains(tile)) return;
                    var menu=WindowMenu(targets,target);
                    Close();
                    menu.IsOpen=true;
                };
                if(icon!=null) header.Children.Add(new Image { Width=16,Height=16,Source=icon,Margin=new Thickness(0,0,7,0) });
                header.Children.Add(new TextBlock { Text=target.Title,TextTrimming=TextTrimming.CharacterEllipsis,
                    VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.White,
                    FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI"),FontWeight=FontWeights.Normal,FontSize=topBar ? 14 : 12 });
                body.Children.Add(header);
                var slot=new Border { Width=tileWidth-16,Height=topBar ? 110 : 114,
                    Background=topBar ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(17,29,46)),
                    Child=new Image { Width=40,Height=40,Source=icon },CornerRadius=new CornerRadius(5) };
                body.Children.Add(slot);
                AutomationProperties.SetName(tile,target.Title);
                tile.Click+=(s,e)=>{
                    if(e.OriginalSource!=tile || closed || !row.Children.Contains(tile)) return;
                    Close();
                    if(IslandNoticeActions.OwnsWindow(target) && DockWindows.IsIsolatedAppWindow(target.TargetWindow))
                        select(target);
                };
                row.Children.Add(tile);
            }
        }

        private void BindThumbnails()
        {
            if(closed || !popup.IsOpen) return;
            var host=PresentationSource.FromVisual(row) as HwndSource;
            if(host==null) return;
            int round=2;
            DwmSetWindowAttribute(host.Handle,33,ref round,sizeof(int));
            ReleaseThumbnails();
            row.UpdateLayout();
            var matrix=host.CompositionTarget.TransformToDevice;
            foreach(Button tile in row.Children)
            {
                var target=(IslandNotice)tile.Tag;
                var slot=(Border)((StackPanel)tile.Content).Children[1];
                var bounds=slot.TransformToAncestor(host.RootVisual).TransformBounds(new Rect(slot.RenderSize));
                bounds.Transform(matrix);
                IntPtr thumb;
                if(!IslandNoticeActions.OwnsWindow(target) ||
                    DwmRegisterThumbnail(host.Handle,target.TargetWindow,out thumb)!=0) continue;
                NativeSize size;
                if(DwmQueryThumbnailSourceSize(thumb,out size)==0 && size.Width>0 && size.Height>0)
                {
                    double scale=Math.Min(bounds.Width/size.Width,bounds.Height/size.Height);
                    int width=(int)(size.Width*scale),height=(int)(size.Height*scale);
                    int left=(int)Math.Round(bounds.Left+(bounds.Width-width)/2);
                    int top=(int)Math.Round(bounds.Top+(bounds.Height-height)/2);
                    var props=new Properties { Flags=1|4|8,Opacity=255,Visible=1,Left=left,Top=top,Right=left+width,Bottom=top+height };
                    if(DwmUpdateThumbnailProperties(thumb,ref props)==0)
                    {
                        thumbnails.Add(thumb);
                        slot.Child=null;
                        continue;
                    }
                }
                DwmUnregisterThumbnail(thumb);
            }
        }

        private void ReleaseThumbnails()
        {
            foreach(var thumb in thumbnails) DwmUnregisterThumbnail(thumb);
            thumbnails.Clear();
        }

        [StructLayout(LayoutKind.Sequential)] private struct NativeSize { internal int Width,Height; }
        // dwmapi.h packs the two BOOLs directly after the opacity byte.
        [StructLayout(LayoutKind.Sequential,Pack=1)] private struct Properties
        {
            internal uint Flags;
            internal int Left,Top,Right,Bottom,SourceLeft,SourceTop,SourceRight,SourceBottom;
            internal byte Opacity;
            internal int Visible,ClientOnly;
        }
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination,IntPtr source,out IntPtr thumbnail);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail,out NativeSize size);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail,ref Properties properties);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    }
}
