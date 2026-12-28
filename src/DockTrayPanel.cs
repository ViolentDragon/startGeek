using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DockTrayPanel
    {
        private readonly Popup popup;
        private readonly Border card;
        private readonly WrapPanel icons;
        private readonly TextBlock caption,count,status;
        private readonly Button refresh;
        private readonly Func<SystemTray> read;
        private readonly Action launcher;
        private readonly DispatcherTimer outside=new DispatcherTimer(DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(16) };
        private IntPtr foreground;
        private int buttons;
        private readonly Button anchor;
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point point);
        private DockBackdrop glass;
        private int generation;
        private bool dismissing;
        internal bool IsOpen { get { return popup.IsOpen; } }
        internal bool IsAnchor(Button button) { return button==anchor; }
        internal Border Card { get { return card; } }

        internal DockTrayPanel(Button anchor,Func<SystemTray> read,Action launcher,Action settings)
        {
            this.read=read;
            this.anchor=anchor;
            this.launcher=launcher;
            card=(Border)XamlReader.Parse(Layout);
            icons=(WrapPanel)card.FindName("Icons");
            caption=(TextBlock)card.FindName("Caption");
            count=(TextBlock)card.FindName("Count");
            status=(TextBlock)card.FindName("Status");
            refresh=(Button)card.FindName("Refresh");
            refresh.Click+=(s,e)=>Refresh();
            ((Button)card.FindName("Settings")).Click+=(s,e)=>{ Close();settings(); };
            popup=new Popup {
                PlacementTarget=anchor,Child=card,StaysOpen=false,AllowsTransparency=true,
                PopupAnimation=SystemParameters.ClientAreaAnimation ? PopupAnimation.Fade : PopupAnimation.None,
                Placement=PlacementMode.Custom,CustomPopupPlacementCallback=(size,target,offset)=>new[]{
                    new CustomPopupPlacement(new Point((target.Width-size.Width)/2,-size.Height-14),PopupPrimaryAxis.Horizontal)
                }
            };
            card.PreviewKeyDown+=(s,e)=>{ if(e.Key==Key.Escape) { e.Handled=true;Close(); } };
            anchor.Unloaded+=(s,e)=>Close();
            anchor.IsVisibleChanged+=(s,e)=>{if(!anchor.IsVisible) Close();};
            outside.Tick+=(s,e)=>CheckOutside();
            popup.Opened+=(s,e)=>{
                PositionGlass();
                card.Focus();
                foreground=GetForegroundWindow();
                buttons=MouseButtons();
                outside.Start();
            };
            card.SizeChanged+=(s,e)=>card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(PositionGlass));
            popup.Closed+=(s,e)=>{
                outside.Stop();
                generation++;
                if(glass!=null) { glass.Dispose();glass=null; }
                dismissing=true;
                anchor.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>dismissing=false));
            };
        }

        // The Dock does not activate. If WPF loses mouse capture, clicks in
        // another process (even the existing foreground window) can be missed.
        private static int MouseButtons()
        {
            return (GetAsyncKeyState(1)<0 ? 1 : 0) | (GetAsyncKeyState(2)<0 ? 2 : 0) | (GetAsyncKeyState(4)<0 ? 4 : 0);
        }

        private void CheckOutside()
        {
            if(!IsOpen || !card.IsVisible) return;
            int current=MouseButtons();
            bool pressed=(current & ~buttons)!=0;
            buttons=current;
            System.Drawing.Point cursor;
            Point? screen=null;
            if(pressed && GetCursorPos(out cursor)) screen=new Point(cursor.X,cursor.Y);
            ObserveOutside(GetForegroundWindow(),screen);
        }

        internal void ObserveOutside(IntPtr active,Point? press)
        {
            if(!IsOpen) return;
            if(active!=IntPtr.Zero && active!=foreground)
            {
                var source=PresentationSource.FromVisual(card) as HwndSource;
                if(source!=null && active!=source.Handle) { Close();return; }
                foreground=active;
            }
            if(!press.HasValue || !card.IsVisible || !anchor.IsVisible) return;
            // The anchor handles the second click itself. Do not close on a
            // mouse move, a drag starting inside, or a click on Refresh.
            if(!new Rect(card.RenderSize).Contains(card.PointFromScreen(press.Value)) &&
               !new Rect(anchor.RenderSize).Contains(anchor.PointFromScreen(press.Value))) Close();
        }

        private void PositionGlass()
        {
            if(!IsOpen || !card.IsVisible || card.ActualWidth<=0 || card.ActualHeight<=0) return;
            var source=PresentationSource.FromVisual(card) as HwndSource;
            if(source==null) return;
            var a=card.PointToScreen(new Point());
            var b=card.PointToScreen(new Point(card.ActualWidth,card.ActualHeight));
            var bounds=new Int32Rect((int)a.X,(int)a.Y,(int)Math.Round(b.X-a.X),(int)Math.Round(b.Y-a.Y));
            if(glass==null) glass=new DockBackdrop();
            glass.Show(source.Handle,bounds,(int)Math.Round(bounds.Width*22/card.ActualWidth));
        }

        internal void Close() { outside.Stop();popup.IsOpen=false; }

        internal void Toggle()
        {
            if(IsOpen) { Close();return; }
            if(dismissing || !popup.PlacementTarget.IsVisible) return;
            icons.Children.Clear();
            count.Text="";
            caption.Text="系统托盘";
            ShowStatus("正在读取托盘…");
            popup.IsOpen=true;
            Refresh();
        }

        private void ShowStatus(string message)
        {
            status.Text=message;
            status.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void Refresh()
        {
            int request=++generation;
            refresh.IsEnabled=false;
            try
            {
                var tray=await Task.Run(read);
                if(!IsOpen || request!=generation) return;
                icons.Children.Clear();
                caption.Text="系统托盘";
                foreach(var app in tray.Pinned.OrderByDescending(x=>x.IsLauncher)
                    .ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase))
                    icons.Children.Add(Tile(app));
                count.Text=icons.Children.Count.ToString();
                ShowStatus(icons.Children.Count==0 ? "暂无托盘应用" : "");
            }
            catch(Exception error)
            {
                System.Diagnostics.Trace.TraceWarning(error.Message);
                if(request==generation) ShowStatus("暂时无法读取，点击刷新重试");
            }
            finally { if(request==generation) refresh.IsEnabled=true; }
        }

        private Button Tile(SystemTray.Item app)
        {
            string text=app.Name.Split('\r','\n')[0].Trim();
            if(text.Length==0) text="托盘应用";
            var tile=new Button { Width=48, Height=48,Margin=new Thickness(2),ToolTip=app.Name };
            AutomationProperties.SetName(tile,app.Name);
            ToolTipService.SetInitialShowDelay(tile,450);
            double hoverScale=1.13;
            if(app.Icon!=null)
            {
                var source=PresentationSource.FromVisual(card);
                double dpi=source==null ? 1 : source.CompositionTarget.TransformToDevice.M11;
                double pixels=Math.Min(app.Icon.PixelWidth,app.Icon.PixelHeight);
                double side=Math.Min(28,pixels/dpi);
                hoverScale=Math.Min(hoverScale,pixels/(side*dpi));
                var image=new Image { Width=side,Height=side,Source=app.Icon,Stretch=Stretch.Uniform,
                    UseLayoutRounding=true,SnapsToDevicePixels=true };
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
                tile.Content=image;
            }
            else tile.Content=new Border { CornerRadius=new CornerRadius(9),Background=new SolidColorBrush(Color.FromRgb(67,98,145)),
                Width=30, Height=30,Child=new TextBlock { Text=System.Globalization.StringInfo.GetNextTextElement(text),
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,FontSize=15 } };
            var artwork=(FrameworkElement)tile.Content;
            var zoom=new ScaleTransform();
            artwork.RenderTransformOrigin=new Point(0.5,0.5);
            artwork.RenderTransform=zoom;
            Action<double> scale=value=>{
                if(!SystemParameters.ClientAreaAnimation) return;
                var easing=new DoubleAnimation(value,TimeSpan.FromMilliseconds(130)) {
                    EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut }
                };
                zoom.BeginAnimation(ScaleTransform.ScaleXProperty,easing);
                zoom.BeginAnimation(ScaleTransform.ScaleYProperty,easing);
            };
            tile.MouseEnter+=(s,e)=>{caption.Text=text;scale(hoverScale);};
            tile.MouseLeave+=(s,e)=>{caption.Text="系统托盘";scale(1);};
            tile.GotKeyboardFocus+=(s,e)=>caption.Text=text;
            tile.LostKeyboardFocus+=(s,e)=>caption.Text="系统托盘";
            tile.Click+=async (s,e)=>{
                if(app.IsLauncher && launcher!=null) { Close();launcher();return; }
                tile.IsEnabled=false;
                int request=generation;
                bool opened=false;
                try { opened=app.Activate!=null && await Task.Run(app.Activate); }
                catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
                finally { tile.IsEnabled=true; }
                if(request!=generation || !IsOpen) return;
                if(opened) Close();
                else ShowStatus("此图标暂不支持打开，请刷新后重试");
            };
            return tile;
        }

        private const string Layout=@"
<Border xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Width=""294"" CornerRadius=""22"" Padding=""16,12,16,15"" BorderThickness=""1""
        UseLayoutRounding=""True"" Focusable=""True"" TextElement.FontFamily=""Microsoft YaHei UI, Segoe UI""
        TextElement.Foreground=""#F6FAFF"" KeyboardNavigation.TabNavigation=""Cycle"" AutomationProperties.Name=""启格系统托盘"">
  <Border.Background>
    <LinearGradientBrush StartPoint=""0,0"" EndPoint=""0.6,1"">
      <GradientStop Color=""#DA2A405F"" Offset=""0""/><GradientStop Color=""#E316253B"" Offset=""1""/>
    </LinearGradientBrush>
  </Border.Background>
  <Border.BorderBrush>
    <LinearGradientBrush StartPoint=""0,0"" EndPoint=""0.35,1"">
      <GradientStop Color=""#C6E3F2FF"" Offset=""0""/><GradientStop Color=""#3FCEE5FF"" Offset=""0.5""/>
      <GradientStop Color=""#70B1CDF3"" Offset=""1""/>
    </LinearGradientBrush>
  </Border.BorderBrush>
  <Border.Resources>
    <Style TargetType=""Button"">
      <Setter Property=""Width"" Value=""30""/><Setter Property=""Height"" Value=""30""/>
      <Setter Property=""Cursor"" Value=""Hand""/><Setter Property=""Foreground"" Value=""#EAF4FF""/>
      <Setter Property=""Background"" Value=""Transparent""/>
      <Setter Property=""Template""><Setter.Value><ControlTemplate TargetType=""Button"">
        <Border x:Name=""Plate"" CornerRadius=""12"" Background=""{TemplateBinding Background}"" BorderThickness=""1"" BorderBrush=""Transparent"">
          <ContentPresenter HorizontalAlignment=""Center"" VerticalAlignment=""Center""/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property=""IsMouseOver"" Value=""True"">
            <Setter TargetName=""Plate"" Property=""Background"" Value=""#30CFEAFF""/>
            <Setter TargetName=""Plate"" Property=""BorderBrush"" Value=""#40E3F2FF""/>
          </Trigger>
          <Trigger Property=""IsKeyboardFocused"" Value=""True""><Setter TargetName=""Plate"" Property=""BorderBrush"" Value=""#81DAFF""/></Trigger>
          <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""Plate"" Property=""Background"" Value=""#4E8CD9FF""/></Trigger>
          <Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value=""0.55""/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate></Setter.Value></Setter>
    </Style>
  </Border.Resources>
  <StackPanel>
    <DockPanel Margin=""5,0,0,8"">
      <Button x:Name=""Settings"" DockPanel.Dock=""Right"" ToolTip=""Dock 设置"" AutomationProperties.Name=""Dock 设置""
              FontFamily=""Segoe MDL2 Assets"" FontSize=""16"" Content=""&#xE713;""/>
      <Button x:Name=""Refresh"" DockPanel.Dock=""Right"" ToolTip=""刷新"" AutomationProperties.Name=""刷新托盘""
              FontFamily=""Segoe MDL2 Assets"" FontSize=""14"" Content=""&#xE72C;""/>
      <StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
        <TextBlock x:Name=""Caption"" Text=""系统托盘"" FontSize=""14"" MaxWidth=""155"" TextTrimming=""CharacterEllipsis""/>
        <TextBlock x:Name=""Count"" Margin=""9,0,0,0"" FontSize=""12"" Foreground=""#AAC7EB"" VerticalAlignment=""Center""/>
      </StackPanel>
    </DockPanel>
    <Border Height=""1"" Margin=""4,0,4,7"" Background=""#25D3E5FF""/>
    <ScrollViewer MaxHeight=""208"" Margin=""-5,0,-11,0"" VerticalScrollBarVisibility=""Auto"" HorizontalScrollBarVisibility=""Disabled"" Focusable=""False"">
      <WrapPanel x:Name=""Icons"" Width=""260"" Margin=""5,0,0,0"" HorizontalAlignment=""Left"" KeyboardNavigation.DirectionalNavigation=""Cycle""/>
    </ScrollViewer>
    <TextBlock x:Name=""Status"" HorizontalAlignment=""Center"" FontSize=""12"" Margin=""0,12,0,10"" Foreground=""#C4DBF6""/>
  </StackPanel>
</Border>";
    }
}
