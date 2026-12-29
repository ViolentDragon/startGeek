using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace Qige
{
    // One shared visual tree. Each visited button keeps only its placement and click handling.
    internal sealed class TopBarFlyouts
    {
        private readonly TopBarView bar;
        private readonly Action<string> open;
        private readonly Func<NetworkConnection> network;
        private FrameworkElement networkInfo;
        private TextBox address;
        private TextBlock connectionName,rate;
        private readonly Func<CancellationToken,Task<WifiNetwork[]>> scan;
        private readonly Func<WifiNetwork,string,CancellationToken,Task<bool>> join;
        private readonly Func<WifiNetwork,CancellationToken,Task<bool>> disconnect,forget;
        private TopBarWifi wifi;
        private DockPopup networkPopup;
        private readonly Func<int?,bool?,IslandAudioOutput.Volume> audio;
        private readonly Dictionary<Button,Action> components=new Dictionary<Button,Action>();
        private Border card;
        private StackPanel details,actions;
        private TextBlock title,icon,state;
        private Button mute;
        private Slider level;
        private FrameworkElement sound;
        private DockInputList inputs;
        private bool updating,muted;
        private DateTime calendarDay;
        private TopBarCalendar calendar;
        internal CalendarSchedules Schedules { get; set; }
        private Border fill;
        private int request;
        private Popup current;
        internal Button Anchor { get { return current==null ? null : (Button)current.PlacementTarget; } }
        internal bool IsOpen { get { return current!=null; } }

        internal TopBarFlyouts(TopBarView bar,Action<string> open,Func<NetworkConnection> network=null,
            Func<int?,bool?,IslandAudioOutput.Volume> audio=null,Func<CancellationToken,Task<WifiNetwork[]>> scan=null,
            Func<WifiNetwork,string,CancellationToken,Task<bool>> join=null,
            Func<WifiNetwork,CancellationToken,Task<bool>> disconnect=null,
            Func<WifiNetwork,CancellationToken,Task<bool>> forget=null)
        {
            this.bar=bar;
            this.open=open;
            this.network=network ?? NetworkConnection.Read;
            this.scan=scan ?? WifiNetworks.Scan;
            this.join=join ?? WifiNetworks.Connect;
            this.disconnect=disconnect ?? WifiNetworks.Disconnect;
            this.forget=forget ?? WifiNetworks.Forget;
            this.audio=audio ?? IslandAudioOutput.MasterVolume;
            Action tasks=()=>open(System.IO.Path.Combine(Environment.SystemDirectory,"Taskmgr.exe"));
            Bind(bar.Date,"日期","\uE787","日期和时间设置",()=>open("ms-settings:dateandtime"));
            Bind(bar.Time,"时间","\uE823","打开时钟",()=>open(DesktopTopBar.SystemPage("ms-settings:dateandtime","ms-clock")));
            Bind(bar.Network,"网络","\uE774","可用网络",OpenWifi);
            Bind(bar.Volume,"音量","\uE767","声音设置",()=>open("ms-settings:sound"));
            Bind(bar.Battery,"电池电量","\uE850","电源和电池设置",()=>open("ms-settings:powersleep"));
            Bind(bar.Input,"输入法","\uE765","输入设置",()=>open("ms-settings:typing"));
            Bind(bar.Quick,"快捷设置","\uE9E9","Windows 快捷设置",()=>open(DesktopTopBar.SystemPage("ms-actioncenter:","ms-controlcenter")));
            Bind(bar.Cpu,"CPU 占用","\uE9D9","任务管理器",tasks);
            Bind(bar.Memory,"内存占用","\uE9D9","任务管理器",tasks);
            Bind(bar.Weather,"天气","\uE753","打开天气",()=>open(DesktopTopBar.SystemPage(null,"bingweather","ms-widgetboard","ms-widgets")));
            Bind(bar.News,"新闻","\uE8A5","打开新闻",()=>open(DesktopTopBar.SystemPage(null,"bingnews","ms-widgetboard","ms-widgets")));
            bar.Root.PreviewMouseRightButtonDown+=(s,e)=>Close();
        }

        internal void Launch(Button button) { Close(); components[button](); }
        internal void CloseForReposition()
        {
            if(wifi==null) Close();
        }

        internal void Close()
        {
            var popup=current;
            if(popup==null) return;
            popup.IsOpen=false;
            Release(popup);
        }

        // Popup.Closed is deferred. A second button can need the shared card immediately.
        private void Release(Popup popup)
        {
            if(current!=popup || popup.IsOpen) return;
            Anchor.ClearValue(FrameworkElement.TagProperty);
            current=null;
            request++;
            ReleaseWifi();
            address.ContextMenu.IsOpen=false;
            networkInfo.Visibility=Visibility.Collapsed;
            address.Select(0,0);
            ((Border)popup.Child).Child=null;
            details.Children.Clear();
            actions.Children.Clear();
            if(calendar!=null) calendar.Hide();
            fill=null;
        }

        private void Bind(Button button,string name,string glyph,string primary,Action launch)
        {
            components.Add(button,launch);
            Popup popup=null;
            DockPopup behavior=null;
            button.Click+=(s,e)=>{
                if(!button.IsVisible || !button.IsHitTestVisible) return;
                if(popup==null)
                {
                    var host=new Border { CornerRadius=new CornerRadius(19),Focusable=true };
                    if(button==bar.Network)
                        host.PreviewKeyDown+=(sender,args)=>{
                            if(args.Key==System.Windows.Input.Key.Escape && wifi!=null && wifi.CancelForget()) args.Handled=true;
                        };
                    popup=new Popup { Child=host,PlacementTarget=button,AllowsTransparency=true,StaysOpen=true,
                        Placement=PlacementMode.Custom,CustomPopupPlacementCallback=(size,target,offset)=>Place(button,size,target) };
                    behavior=new DockPopup(popup,host);
                    if(button==bar.Network) networkPopup=behavior;
                    popup.Closed+=(sender,args)=>Release(popup);
                    button.IsHitTestVisibleChanged+=(sender,args)=>{if(!button.IsHitTestVisible) behavior.Close();};
                }
                if(!behavior.BeginToggle()) return;
                Close();
                if(card==null) LoadCard();
                if(button==bar.Network) behavior.Flyout=address.ContextMenu;
                current=popup;
                var area=WorkArea(button);
                var scale=PresentationSource.FromVisual(button).CompositionTarget.TransformToDevice;
                card.MaxWidth=Math.Max(1,area.Width/scale.M11-16);
                card.MaxHeight=Math.Max(1,area.Height/scale.M22-button.ActualHeight-18);
                ((Border)popup.Child).Child=card;
                button.Tag="PanelOpen";
                AutomationProperties.SetName(card,name);
                icon.Text=glyph;
                title.Text=name;
                state.Text="";
                state.Foreground=Brush("Accent");
                sound.Visibility=details.Visibility=Visibility.Collapsed;
                calendarDay=DateTime.MinValue;
                Link(primary,glyph,launch,button!=bar.Network);
                Populate(button);
                ((ScrollViewer)card.Child).ScrollToTop();
                popup.IsOpen=true;
            };
        }

        private static Rect WorkArea(Button button)
        {
            var point=button.PointToScreen(new Point(button.ActualWidth/2,button.ActualHeight/2));
            var area=Forms.Screen.FromPoint(new System.Drawing.Point((int)point.X,(int)point.Y)).WorkingArea;
            return new Rect(area.Left,area.Top,area.Width,area.Height);
        }

        // WPF supplies device pixels here. WorkArea may start below a reserved top bar.
        private static CustomPopupPlacement[] Place(Button button,Size size,Size target)
        {
            var origin=button.PointToScreen(new Point());
            double gap=Math.Round(7*PresentationSource.FromVisual(button).CompositionTarget.TransformToDevice.M11);
            var direction=ToolTipService.GetPlacement(button);
            var point=Position(new Rect(origin,target),size,WorkArea(button),gap,direction);
            var axis=direction==PlacementMode.Left || direction==PlacementMode.Right ?
                PopupPrimaryAxis.Vertical : PopupPrimaryAxis.Horizontal;
            return new[]{new CustomPopupPlacement(new Point(point.X-origin.X,point.Y-origin.Y),axis)};
        }

        internal static Point Position(Rect target,Size size,Rect area,double gap,PlacementMode direction=PlacementMode.Bottom)
        {
            double x=target.Left+(target.Width-size.Width)/2;
            double below=target.Bottom+gap,above=target.Top-gap-size.Height;
            double y=below+size.Height>area.Bottom && above>=area.Top ? above : below;
            if(direction==PlacementMode.Left || direction==PlacementMode.Right)
            {
                x=direction==PlacementMode.Left ? target.Left-gap-size.Width : target.Right+gap;
                y=target.Top+(target.Height-size.Height)/2;
            }
            else if(direction==PlacementMode.Top) y=above;
            return new Point(Math.Max(area.Left+gap,Math.Min(x,area.Right-gap-size.Width)),
                Math.Max(area.Top,Math.Min(y,area.Bottom-size.Height)));
        }

        private void LoadCard()
        {
            card=DockPopup.LoadQuickSurface("TopBarFlyout.xaml");
            title=(TextBlock)card.FindName("Title");
            icon=(TextBlock)card.FindName("Icon");
            state=(TextBlock)card.FindName("State");
            details=(StackPanel)card.FindName("Details");
            networkInfo=(FrameworkElement)card.FindName("NetworkInfo");
            connectionName=(TextBlock)card.FindName("ConnectionName");
            rate=(TextBlock)card.FindName("LinkRate");
            address=(TextBox)card.FindName("NetworkAddress");
            var menu=new ContextMenu();
            PopupUi.ApplyMenu(menu);
            menu.Items.Add(new MenuItem { Header="复制",Tag="\uE8C8",InputGestureText="Ctrl+C",
                Command=System.Windows.Input.ApplicationCommands.Copy,CommandTarget=address });
            address.ContextMenu=menu;
            address.PreviewMouseDown+=(s,e)=>TopBarWifi.FocusField(address);
            address.ContextMenuOpening+=(s,e)=>{ if(address.SelectionLength==0) address.SelectAll(); };
            address.MouseDoubleClick+=(s,e)=>{ address.SelectAll();e.Handled=true; };
            actions=(StackPanel)card.FindName("Actions");
            sound=(FrameworkElement)card.FindName("Sound");
            mute=(Button)card.FindName("Mute");
            level=(Slider)card.FindName("Level");
            ((Button)card.FindName("Dismiss")).Click+=(s,e)=>Close();
            mute.Click+=(s,e)=>Adjust(null,!muted);
            level.ValueChanged+=(s,e)=>{
                if(!updating && Anchor==bar.Volume) Adjust((int)Math.Round(level.Value),false);
            };
        }

        private Brush Brush(string name) { return (Brush)card.Resources[name]; }

        private void Link(string name,string glyph,Action action,bool dismiss=true)
        {
            var row=new Button { Content=name,Tag=glyph };
            row.Click+=(s,e)=>{ if(dismiss) Close();action(); };
            actions.Children.Add(row);
        }

        private void Settings(string name,string uri) { Link(name,"\uE713",()=>open(uri)); }

        private void Populate(Button button)
        {
            if(button==bar.Network)
            {
                Link("Wi-Fi 设置","\uE701",()=>open("ms-settings:network-wifi"));
                Settings("网络和 Internet 设置","ms-settings:network-status");
            }
            else if(button==bar.Volume)
                Link("音量合成器","\uE9E9",()=>open("ms-settings:apps-volume"));
            else if(button==bar.Quick)
            {
                Link("显示设置","\uE7F4",()=>open("ms-settings:display"));
                Link("蓝牙和设备","\uE702",()=>open("ms-settings:bluetooth"));
                Settings("Windows 设置","ms-settings:");
            }
            else if(button==bar.Input)
            {
                if(inputs==null)
                {
                    inputs=new DockInputList(choice=>Close(),uri=>{ Close();open(uri); });
                    inputs.Card.Background=Brushes.Transparent;
                    inputs.Card.BorderThickness=new Thickness(0);
                    inputs.Card.Width=double.NaN;
                    inputs.Card.Padding=new Thickness(0);
                }
                inputs.Populate(DockInputMethod.Read());
                details.Children.Add(inputs.Card);
                details.Visibility=Visibility.Visible;
            }
            else if(button==bar.Cpu || button==bar.Memory)
                Link("资源监视器","\uE9F9",()=>open(System.IO.Path.Combine(Environment.SystemDirectory,"resmon.exe")));
            else if(button==bar.Time) Settings("日期和时间设置","ms-settings:dateandtime");
            else if(button==bar.Battery)
                Link("电源选项","\uE945",()=>open(System.IO.Path.Combine(Environment.SystemDirectory,"powercfg.cpl")));
            RefreshClockAndLoad(DateTime.Now);
            RefreshDevices();
            RefreshFeeds();
        }

        private TextBlock Line(string text,double size=13)
        {
            var line=new TextBlock { Text=text,TextWrapping=TextWrapping.Wrap,FontSize=size,
                Margin=new Thickness(0,3,0,2),Foreground=size>13 ? Brushes.White : Brush("Secondary") };
            details.Children.Add(line);
            details.Visibility=Visibility.Visible;
            return line;
        }

        internal void RefreshFeeds()
        {
            if(Anchor!=bar.Weather && Anchor!=bar.News) return;
            details.Children.Clear();
            Line(Anchor==bar.Weather ? bar.Forecast : bar.Headline,Anchor==bar.Weather ? 21 : 15);
        }

        internal void RefreshClockAndLoad(DateTime now)
        {
            var button=Anchor;
            if(button==null) return;
            if(button==bar.Cpu || button==bar.Memory)
                Gauge(button==bar.Cpu ? bar.CpuLoad : bar.MemoryLoad,"");
            if(button==bar.Time) state.Text=now.ToString("HH:mm:ss",CultureInfo.InvariantCulture);
            if((button!=bar.Time && button!=bar.Date) || calendarDay==now.Date) return;
            bool opening=calendarDay==DateTime.MinValue;
            calendarDay=now.Date;
            details.Children.Clear();
            if(button==bar.Time)
            {
                Line(now.ToString("yyyy年M月d日",CultureInfo.InvariantCulture)+TopBarView.FormatLunarDate(now),14);
                return;
            }
            if(calendar==null) calendar=new TopBarCalendar(card,Schedules,Close);
            calendar.Show(now.Date,opening);
        }

        private void Gauge(int percent,string prefix)
        {
            state.Text=percent<0 ? "读取中…" : prefix+percent+"%";
            if(fill==null)
            {
                fill=new Border { Background=Brush("Accent"),CornerRadius=new CornerRadius(3),
                    HorizontalAlignment=HorizontalAlignment.Left };
                var track=new Border { Height=6,CornerRadius=new CornerRadius(3),Child=fill,
                    Background=new SolidColorBrush(Color.FromArgb(52,204,224,255)),Margin=new Thickness(1,6,1,4) };
                details.Children.Add(track);
                details.Visibility=Visibility.Visible;
            }
            fill.Width=280*Math.Max(0,Math.Min(100,percent))/100.0;
        }

        internal void RefreshDevices()
        {
            var value=bar.Devices;
            if(Anchor==bar.Battery) Gauge(value.Battery,value.Charging ? "充电中  " : "");
            if(Anchor==bar.Volume && !level.IsMouseCaptureWithin) ShowVolume(value.Volume,value.Muted);
            if(Anchor==bar.Network && wifi==null) ShowNetwork(value.Connected);
        }

        private void Adjust(int? percent,bool? silent)
        {
            try
            {
                var value=audio(percent,silent);
                bar.Devices.Volume=value.Percent;
                bar.Devices.Muted=value.Muted;
                bar.SetStatus(bar.Devices);
                ShowVolume(value.Percent,value.Muted);
            }
            catch(Exception) { ShowVolume(-1,false); }
        }

        private void ShowVolume(int percent,bool silent)
        {
            muted=silent;
            state.Text=percent<0 ? "无音频输出" : (silent ? "已静音  " : "")+percent+"%";
            sound.Visibility=percent<0 ? Visibility.Collapsed : Visibility.Visible;
            mute.Tag=silent || percent==0 ? "\uE74F" : "\uE767";
            mute.ToolTip=silent ? "取消静音" : "静音";
            AutomationProperties.SetName(mute,(string)mute.ToolTip);
            updating=true;
            level.Value=Math.Max(0,percent);
            updating=false;
        }

        private async void ShowNetwork(bool connected)
        {
            int version=++request;
            state.Text=connected ? "已连接" : "未连接";
            state.Foreground=connected ? new SolidColorBrush(Color.FromRgb(118,235,194)) : Brush("Secondary");
            if(!connected || networkInfo.Visibility!=Visibility.Visible)
            {
                networkInfo.Visibility=Visibility.Collapsed;
                details.Children.Clear();
                details.Visibility=Visibility.Collapsed;
            }
            if(!connected) return;
            NetworkConnection info=null;
            try { info=await Task.Run(network); }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            await bar.Root.Dispatcher.InvokeAsync(()=>{
                if(version!=request || Anchor!=bar.Network) return;
                details.Children.Clear();
                if(info==null)
                {
                    networkInfo.Visibility=Visibility.Collapsed;
                    Line("无法读取网络信息");
                    return;
                }
                details.Visibility=Visibility.Collapsed;
                networkInfo.Visibility=Visibility.Visible;
                connectionName.Text=info.Title;
                rate.Text=info.Rate;
                // The status timer also runs while the user is selecting an address.
                if(address.Text!=info.Address) address.Text=info.Address;
                address.Visibility=String.IsNullOrEmpty(info.Address) ? Visibility.Collapsed : Visibility.Visible;
            });
        }

        private void OpenWifi()
        {
            if(Anchor!=bar.Network || wifi!=null) return;
            request++;
            // A scan or the password field can change focus without an outside click.
            networkPopup.KeepOpenOnFocusChange=true;
            wifi=new TopBarWifi(card,()=>{
                ReleaseWifi();
                RefreshDevices();
                actions.Children[0].Focus();
            },Close,scan,join,disconnect,forget);
        }

        private void ReleaseWifi()
        {
            if(wifi==null) return;
            networkPopup.KeepOpenOnFocusChange=false;
            wifi.Dispose();
            wifi=null;
        }
    }
}
