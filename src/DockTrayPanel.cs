using System;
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
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DockTrayPanel
    {
        private readonly Popup popup;
        private readonly Border card;
        private readonly WrapPanel icons;
        private readonly TextBlock caption,count,status;
        private readonly Button refresh,back;
        private readonly StackPanel actions;
        private readonly ScrollViewer list;
        private readonly DockGlassEdge edge=new DockGlassEdge { Margin=new Thickness(-1) };
        private readonly DispatcherTimer poll=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromSeconds(5) };
        private readonly Func<SystemTray> read;
        private readonly Action launcher,settings,quit;
        private readonly DockPopup behavior;
        private DockWindowPreview previews;
        private readonly Button anchor;
        private bool reading,refreshAgain,hasSnapshot;
        private DateTime lastRead;
        private int generation;
        private bool busy;
        internal bool IsOpen { get { return popup.IsOpen; } }
        internal Func<SystemTray.Item,bool> OpenFromTray { get; set; }
        internal bool IsAnchor(Button button) { return button==anchor; }
        internal Border Card { get { return card; } }

        internal DockTrayPanel(Button anchor,Func<SystemTray> read,Action launcher,Action settings,
            DockMaterial material=DockMaterial.Solid,Action quit=null)
        {
            this.read=read;
            this.anchor=anchor;
            this.launcher=launcher;
            this.settings=settings;
            this.quit=quit;
            card=(Border)XamlReader.Parse(Layout);
            ((Grid)card.FindName("Layers")).Children.Insert(0,edge);
            actions=(StackPanel)card.FindName("Actions");
            list=(ScrollViewer)card.FindName("List");
            back=(Button)card.FindName("Back");
            back.Click+=(s,e)=>{ ShowGrid();Refresh(); };
            icons=(WrapPanel)card.FindName("Icons");
            caption=(TextBlock)card.FindName("Caption");
            count=(TextBlock)card.FindName("Count");
            status=(TextBlock)card.FindName("Status");
            refresh=(Button)card.FindName("Refresh");
            refresh.Click+=(s,e)=>Refresh();
            ((Button)card.FindName("Settings")).Click+=(s,e)=>{ Close();settings(); };
            popup=new Popup {
                PlacementTarget=anchor,Child=card,StaysOpen=true,AllowsTransparency=true,
                PopupAnimation=PopupAnimation.None,
                Placement=PlacementMode.Custom,CustomPopupPlacementCallback=(size,target,offset)=>new[]{
                    new CustomPopupPlacement(new Point((target.Width-size.Width)/2,-size.Height-14),PopupPrimaryAxis.Horizontal)
                }
            };
            behavior=new DockPopup(popup,card);
            SetMaterial(material);
            poll.Tick+=(s,e)=>{
                if(IsOpen && !busy && refresh.IsEnabled && actions.Visibility!=Visibility.Visible &&
                    Mouse.LeftButton==MouseButtonState.Released && Mouse.RightButton==MouseButtonState.Released) Refresh(true);
            };
            popup.Opened+=(s,e)=>poll.Start();
            // The Dock can be built before Application.Run installs a dispatcher context.
            anchor.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(Warm));
            popup.Closed+=(s,e)=>{
                if(IsOpen) return;
                if(previews!=null) previews.Close();
                poll.Stop();
                generation++;
                actions.Children.Clear();
            };
        }

        internal void ObserveOutside(IntPtr active,Point? press) { behavior.ObserveOutside(active,press); }
        internal void Close() { behavior.Close(); }
        internal void SetMaterial(DockMaterial material)
        {
            behavior.SetTrayMaterial(material,edge);
            var shadow=material==DockMaterial.Clear ? (System.Windows.Media.Effects.Effect)card.Resources["LabelShadow"] : null;
            ((DockPanel)card.FindName("Header")).Effect=shadow;
            actions.Effect=status.Effect=shadow;
        }

        internal void Toggle()
        {
            if(!behavior.BeginToggle()) return;
            busy=false;
            refresh.IsEnabled=!reading;
            back.IsEnabled=true;
            gridOffset=0;
            ShowGrid();
            list.ScrollToTop();
            if(hasSnapshot && icons.Children.Count==0) ShowStatus("暂无托盘应用");
            popup.IsOpen=true;
            Refresh(true);
        }

        private void ShowStatus(string message)
        {
            status.Text=message;
            status.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private double gridOffset;
        private void ShowGrid()
        {
            actions.Children.Clear();
            actions.Visibility=back.Visibility=Visibility.Collapsed;
            icons.Visibility=count.Visibility=refresh.Visibility=Visibility.Visible;
            caption.Text="系统托盘";
            ShowStatus("");
            list.ScrollToVerticalOffset(gridOffset);
        }

        internal void Warm()
        {
            if(!IsOpen && (DateTime.UtcNow-lastRead).TotalSeconds>=2) Refresh(true);
        }

        private async Task<SystemTray> ReadWithPreview()
        {
            // Start both providers together and reuse the first window enumeration for the final list.
            var iconsTask=Task.Run(()=>SystemTray.ReadIcons());
            var preview=new SystemTray();
            try
            {
                preview.MergeWindows(await Task.Run(()=>DockWindows.RunningTrayApps()));
                if(!iconsTask.IsCompleted && preview.Pinned.Count>0) Present(preview);
            }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            var snapshot=await iconsTask;
            snapshot.MergeWindows(preview.Pinned);
            return snapshot;
        }

        private async void Refresh(bool automatic=false)
        {
            if(reading)
            {
                if(!automatic) refreshAgain=true;
                return;
            }
            reading=true;
            lastRead=DateTime.UtcNow;
            refresh.IsEnabled=false;
            try
            {
                var snapshot=await (!hasSnapshot && read==SystemTray.Read ? ReadWithPreview() : Task.Run(read));
                Present(snapshot);
            }
            catch(Exception error)
            {
                System.Diagnostics.Trace.TraceWarning(error.Message);
                if(IsOpen && !busy && actions.Visibility!=Visibility.Visible && (!automatic || !hasSnapshot))
                    ShowStatus("暂时无法读取");
            }
            finally
            {
                reading=false;
                refresh.IsEnabled=!busy;
                if(refreshAgain)
                {
                    refreshAgain=false;
                    if(IsOpen && !busy && actions.Visibility!=Visibility.Visible) Refresh();
                }
            }
        }

        private void Present(SystemTray tray)
        {
            if(IsOpen && (busy || previews!=null || actions.Visibility==Visibility.Visible)) return;
            if(IsOpen && hasSnapshot && (Mouse.LeftButton==MouseButtonState.Pressed || Mouse.RightButton==MouseButtonState.Pressed)) return;
            var apps=tray.Pinned.OrderByDescending(x=>x.IsLauncher)
                .ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
            bool changed=false;
            for(int i=0;i<apps.Count;i++)
            {
                var app=apps[i];
                var button=i<icons.Children.Count ? (Button)icons.Children[i] : null;
                var prior=button==null ? null : (SystemTray.Item)button.Tag;
                if(prior!=null && prior.Name==app.Name && prior.Owner==app.Owner && prior.Path==app.Path &&
                    (prior.Icon==null)==(app.Icon==null))
                {
                    // Keep the rendered button and focus, replace stale window actions.
                    var image=button.Content as Image;
                    if(image!=null && image.Source!=app.Icon) image.Source=app.Icon;
                    button.Tag=app;
                    continue;
                }
                if(button!=null) icons.Children.RemoveAt(i);
                icons.Children.Insert(i,Tile(app));
                changed=true;
            }
            if(icons.Children.Count>apps.Count)
            {
                icons.Children.RemoveRange(apps.Count,icons.Children.Count-apps.Count);
                changed=true;
            }
            hasSnapshot=true;
            count.Text=apps.Count.ToString();
            ShowStatus(apps.Count==0 ? "暂无托盘应用" : "");
            if(changed && !IsOpen) card.Measure(new Size(card.Width,double.PositiveInfinity));
        }

        private async void Execute(Func<bool> command,string errorText,bool externalMenu=false)
        {
            if(busy || !IsOpen) return;
            busy=true;
            int request=++generation;
            refresh.IsEnabled=back.IsEnabled=false;
            bool success=false;
            try { success=command!=null && await Task.Run(command); }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            // Some providers acknowledge ShowContextMenu without displaying a menu.
            // A real menu normally takes focus or capture and dismisses this popup.
            if(success && externalMenu) await Task.Delay(550);
            if(request!=generation || !IsOpen) return;
            busy=false;
            refresh.IsEnabled=!reading;
            back.IsEnabled=true;
            if(!success) ShowStatus(errorText);
            else if(externalMenu) ShowStatus("若菜单未弹出，可在应用内查看选项");
            else Close();
        }

        private void Open(SystemTray.Item item)
        {
            if(item.IsLauncher && launcher!=null) { Close();launcher();return; }
            if(item.Windows.Count==0 && OpenFromTray!=null) Execute(()=>OpenFromTray(item),"暂时无法打开");
            else Execute(item.Activate,"暂时无法打开");
        }

        private Button AddAction(string label,Action click,bool destructive=false,string glyph=null)
        {
            var text=new TextBlock { Text=label,Width=188,FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis };
            var row=new StackPanel { Orientation=Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),Width=30,
                FontSize=14,VerticalAlignment=VerticalAlignment.Center });
            row.Children.Add(text);
            if(destructive) text.Foreground=new SolidColorBrush(Color.FromRgb(255,188,184));
            var button=new Button { Content=row,ToolTip=label,Width=252,Height=34 };
            AutomationProperties.SetName(button,label);
            button.Click+=(s,e)=>{ if(!busy && IsOpen && actions.Children.Contains(button)) click(); };
            actions.Children.Add(button);
            return button;
        }

        private async void ExitApp(SystemTray.Item item,bool force)
        {
            if(busy || !IsOpen || item.Exit==null || item.IsLauncher) return;
            int request=++generation;
            busy=true;
            back.IsEnabled=refresh.IsEnabled=false;
            ShowStatus(force ? "正在结束程序…" : "正在请求退出…");
            var result=TrayExitResult.Unavailable;
            try { result=await Task.Run(()=>item.Exit(force)); }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            if(request!=generation || !IsOpen) return;
            busy=false;
            back.IsEnabled=true;
            refresh.IsEnabled=!reading;
            if(result==TrayExitResult.Exited)
            {
                Close();
                Refresh(true);
                return;
            }
            if(!force && result==TrayExitResult.StillRunning)
            {
                ShowExitOptions(item,false);
                return;
            }
            ShowStatus("无法结束程序，请返回刷新或在应用内退出");
        }

        private void ShowExitOptions(SystemTray.Item item,bool confirm)
        {
            actions.Children.Clear();
            ShowStatus("");
            list.ScrollToTop();
            caption.Text=confirm ? "确认强制结束？" : "程序仍在运行";
            string file=System.IO.Path.GetFileName(item.Path);
            var target=new TextBlock { Text="PID "+item.Owner+"  ·  "+file,ToolTip=item.Path,Width=232,
                Margin=new Thickness(10,4,10,0),FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis };
            actions.Children.Add(target);
            actions.Children.Add(new TextBlock { Width=232,Margin=new Thickness(10,5,10,9),FontSize=12,Opacity=.85,
                TextWrapping=TextWrapping.Wrap,Text=confirm ? "强制结束可能丢失未保存的内容。" :
                "请先检查应用是否在等待保存。" });
            var cancel=AddAction("取消",()=>{ ShowGrid();ShowActions(item); },glyph:"\uE711");
            if(confirm)
            {
                var end=AddAction("确认结束",()=>ExitApp(item,true),true,"\uE7E8");
                end.PreviewMouseLeftButtonDown+=(s,e)=>{ if(e.ClickCount>1) e.Handled=true; };
            }
            else AddAction("强制结束",()=>ShowExitOptions(item,true),true,"\uE7E8");
            cancel.Focus();
        }

        internal void ShowActions(SystemTray.Item item)
        {
            if(busy || !IsOpen || actions.Visibility==Visibility.Visible) return;
            if(previews!=null) previews.Close();
            ++generation;
            gridOffset=list.VerticalOffset;
            icons.Visibility=count.Visibility=refresh.Visibility=Visibility.Collapsed;
            actions.Visibility=back.Visibility=Visibility.Visible;
            back.IsEnabled=true;
            caption.Text=item.Name.Split('\r','\n')[0];
            ShowStatus("");
            if(item.Windows.Count==0) AddAction("打开",()=>Open(item),glyph:"\uE8A7");
            if(item.IsLauncher)
            {
                AddAction("设置",()=>{Close();settings();},glyph:"\uE713");
                if(quit!=null) AddAction("退出启格",()=>{Close();quit();},true,"\uE7E8");
            }
            else if(item.ShowMenu!=null)
                AddAction("应用托盘菜单",()=>Execute(item.ShowMenu,"此应用未提供可用的托盘菜单",true),glyph:"\uE700");
            if(!item.IsLauncher && item.Exit!=null)
                AddAction("退出程序",()=>ExitApp(item,false),true,"\uE7E8");
            foreach(var window in item.Windows)
            {
                Action<TrayCommand> run=command=>Execute(()=>window.Run(command),"窗口已变化或无法操作，请返回刷新");
                if(actions.Children.Count>0)
                    actions.Children.Add(new Border { Height=1,Margin=new Thickness(10,3,10,3),Background=Brushes.White,Opacity=0.2 });
                AddAction(window.Title,()=>run(TrayCommand.Activate),glyph:window.Minimized ? "\uE923" : "\uE8A7");
                var controls=new StackPanel { Orientation=Orientation.Horizontal,Margin=new Thickness(5,0,0,0) };
                Action<string,string,TrayCommand> add=(label,glyph,command)=>{
                    var button=new Button { Content=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=12,
                        Width=77,Height=30,Margin=new Thickness(2,0,2,2),Background=new SolidColorBrush(Color.FromArgb(24,220,236,255)),
                        ToolTip=label+" · "+window.Title };
                    if(command==TrayCommand.Close) button.Foreground=new SolidColorBrush(Color.FromRgb(255,188,184));
                    AutomationProperties.SetName(button,label+" · "+window.Title);
                    button.Click+=(s,e)=>run(command);
                    controls.Children.Add(button);
                };
                if(window.Minimized) add("还原","\uE923",TrayCommand.Restore);
                else add("最小化","\uE921",TrayCommand.Minimize);
                if(window.Maximized) add("还原","\uE923",TrayCommand.Restore);
                else add("最大化","\uE922",TrayCommand.Maximize);
                add("关闭窗口","\uE8BB",TrayCommand.Close);
                actions.Children.Add(controls);
            }
            if(!String.IsNullOrEmpty(item.Path))
                AddAction("打开文件所在位置",()=>Execute(()=>{
                    if(!System.IO.File.Exists(item.Path)) return false;
                    DesktopShell.OpenExplorer("/select,\""+item.Path+"\"");
                    return true;
                },"无法打开文件所在位置"),glyph:"\uE838");
            list.ScrollToTop();
            back.Focus();
        }

        private Button Tile(SystemTray.Item app)
        {
            string text=app.Name.Split('\r','\n')[0].Trim();
            if(text.Length==0) text="托盘应用";
            var tile=new Button { Width=48, Height=48,Margin=new Thickness(2),ToolTip=app.Name,Tag=app };
            AutomationProperties.SetName(tile,app.Name);
            ToolTipService.SetInitialShowDelay(tile,450);
            tile.ToolTipOpening+=(s,e)=>{
                if(busy || !IsOpen) { e.Handled=true;return; }
                if(previews!=null) previews.Close();
                var current=(SystemTray.Item)tile.Tag;
                if(current.Windows.Count==0) return;
                previews=DockWindowPreview.Show(tile,current.Path,current.Windows.Select(w=>w.Handle),current.Icon,
                    target=>{ Close();IslandNoticeActions.Open(target); },
                    ()=>{ previews=null;behavior.Flyout=null; });
                if(previews!=null) { behavior.Flyout=previews.Surface;e.Handled=true; }
            };
            double hoverScale=1.13;
            if(app.Icon!=null)
            {
                var source=PresentationSource.FromVisual(card) ?? PresentationSource.FromVisual(anchor);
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
            tile.MouseLeave+=(s,e)=>{if(icons.IsVisible) caption.Text="系统托盘";scale(1);};
            tile.GotKeyboardFocus+=(s,e)=>caption.Text=text;
            tile.LostKeyboardFocus+=(s,e)=>{if(icons.IsVisible) caption.Text="系统托盘";};
            tile.Click+=(s,e)=>Open((SystemTray.Item)tile.Tag);
            tile.MouseRightButtonUp+=(s,e)=>{ e.Handled=true;ShowActions((SystemTray.Item)tile.Tag); };
            tile.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Apps && !(e.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift)) return;
                e.Handled=true;
                ShowActions((SystemTray.Item)tile.Tag);
            };
            return tile;
        }

        private const string Layout=@"
<Border xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
        xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
        Width=""294"" CornerRadius=""22"" BorderThickness=""1""
        UseLayoutRounding=""True"" Focusable=""True"" TextElement.FontFamily=""Microsoft YaHei UI, Segoe UI""
        TextElement.Foreground=""#F6FAFF"" KeyboardNavigation.TabNavigation=""Cycle"" AutomationProperties.Name=""启格系统托盘"">
  <Border.Resources>
    <DropShadowEffect x:Key=""LabelShadow"" BlurRadius=""5"" ShadowDepth=""1"" Opacity=""0.75""/>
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
  <Grid x:Name=""Layers"">
  <StackPanel Margin=""16,12,16,15"">
    <DockPanel x:Name=""Header"" Margin=""5,0,0,8"">
      <Button x:Name=""Back"" DockPanel.Dock=""Left"" ToolTip=""返回"" AutomationProperties.Name=""返回""
              FontFamily=""Segoe MDL2 Assets"" Content=""&#xE72B;"" Visibility=""Collapsed""/>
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
    <ScrollViewer x:Name=""List"" MaxHeight=""208"" Margin=""-5,0,-11,0"" VerticalScrollBarVisibility=""Auto"" HorizontalScrollBarVisibility=""Disabled"" Focusable=""False"">
      <StackPanel>
        <WrapPanel x:Name=""Icons"" Width=""260"" Margin=""5,0,0,0"" HorizontalAlignment=""Left"" KeyboardNavigation.DirectionalNavigation=""Cycle""/>
        <StackPanel x:Name=""Actions"" Visibility=""Collapsed"" Margin=""5,0,0,0"" HorizontalAlignment=""Left""/>
      </StackPanel>
    </ScrollViewer>
    <TextBlock x:Name=""Status"" HorizontalAlignment=""Center"" TextWrapping=""Wrap"" TextAlignment=""Center"" FontSize=""12"" Margin=""0,12,0,10""/>
  </StackPanel>
  </Grid>
</Border>";
    }
}
