using System;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace Qige
{
    internal sealed class TopBarStatus
    {
        internal bool Connected,Muted,Charging;
        internal int Volume=-1,Battery=-1;

        internal static TopBarStatus Read(TopBarItem items)
        {
            var status=new TopBarStatus();
            if((items & TopBarItem.Network)!=0)
            {
                try { status.Connected=NetworkInterface.GetIsNetworkAvailable(); }
                catch(NetworkInformationException) { }
            }
            if((items & TopBarItem.Volume)!=0)
            {
                try
                {
                    var device=IslandAudioOutput.MasterVolume(null,null);
                    status.Volume=device.Percent;
                    status.Muted=device.Muted;
                }
                catch(Exception) { } // The default device can disappear while switching outputs.
            }
            if((items & TopBarItem.Battery)==0) return status;
            var power=Forms.SystemInformation.PowerStatus;
            var flags=power.BatteryChargeStatus;
            float percent=power.BatteryLifePercent;
            if(flags!=Forms.BatteryChargeStatus.Unknown && (flags & Forms.BatteryChargeStatus.NoSystemBattery)==0 &&
                percent>=0 && percent<=1)
            {
                status.Battery=(int)Math.Round(100*percent);
                status.Charging=(flags & Forms.BatteryChargeStatus.Charging)!=0;
            }
            return status;
        }

        internal string BatteryGlyph
        {
            get
            {
                int step=Math.Max(0,Math.Min(10,Battery/10));
                if(step==10) return Charging ? "\uEA93" : "\uE83F";
                return ((char)((Charging ? 0xE85A : 0xE850)+step)).ToString();
            }
        }
    }

    // The live strip and settings preview share the same measurements and status samples.
    internal sealed class TopBarView
    {
        internal readonly Canvas Root;
        internal readonly Button Apps,Clock,Input,Status,Performance,Weather,News;
        private readonly TextBlock day,time,language,sound,network,batteryIcon,percent,quick,cpu,memory,forecast,headline;
        private readonly StackPanel battery;
        private readonly FrameworkElement offline,networkGroup;
        private TopBarItem items=TopBarItem.Default;
        private TopBarClockPosition clockPosition;
        private TopBarStatus devices=new TopBarStatus();
        private static readonly CultureInfo Chinese=CultureInfo.GetCultureInfo("zh-CN");
        private static readonly Brush frost=new SolidColorBrush(Color.FromArgb(22,255,255,255));
        private Rect cover=Rect.Empty;

        internal TopBarView()
        {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("TopBar.xaml"))
                Root=(Canvas)XamlReader.Load(stream);
            Apps=(Button)Root.FindName("Apps");
            Clock=(Button)Root.FindName("Clock");
            Input=(Button)Root.FindName("Input");
            Status=(Button)Root.FindName("Status");
            Performance=(Button)Root.FindName("Performance");
            Weather=(Button)Root.FindName("Weather");
            News=(Button)Root.FindName("News");
            forecast=(TextBlock)Root.FindName("Forecast");
            headline=(TextBlock)Root.FindName("Headline");
            cpu=(TextBlock)Root.FindName("Cpu");
            memory=(TextBlock)Root.FindName("Memory");
            quick=(TextBlock)Root.FindName("Quick");
            networkGroup=(FrameworkElement)Root.FindName("NetworkGroup");
            day=(TextBlock)Root.FindName("Day");
            time=(TextBlock)Root.FindName("Time");
            language=(TextBlock)Root.FindName("Language");
            network=(TextBlock)Root.FindName("Network");
            offline=(FrameworkElement)Root.FindName("Offline");
            sound=(TextBlock)Root.FindName("Sound");
            battery=(StackPanel)Root.FindName("Battery");
            batteryIcon=(TextBlock)Root.FindName("BatteryIcon");
            percent=(TextBlock)Root.FindName("BatteryPercent");
            Root.SizeChanged+=(s,e)=>Layout();
            foreach(Button item in Root.Children) item.SizeChanged+=(s,e)=>Layout();
        }

        internal void Configure(Preferences prefs)
        {
            Root.Background=SystemParameters.HighContrast ? SystemColors.WindowBrush :
                prefs.ClearTopBar ? Brushes.Transparent : frost;
            foreach(Button item in Root.Children)
                item.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.White;
            items=prefs.BarItems;
            clockPosition=prefs.TopBarClock;
            Apps.Visibility=Show(TopBarItem.Apps);
            Weather.Visibility=Show(TopBarItem.Weather);
            News.Visibility=Show(TopBarItem.News);
            Clock.Visibility=Show(TopBarItem.Time|TopBarItem.Date);
            time.Visibility=Show(TopBarItem.Time);
            day.Visibility=Show(TopBarItem.Date);
            Input.Visibility=Show(TopBarItem.Input);
            Performance.Visibility=Show(TopBarItem.Cpu|TopBarItem.Memory);
            cpu.Visibility=Show(TopBarItem.Cpu);
            memory.Visibility=Show(TopBarItem.Memory);
            SetStatus(devices);
            Layout();
        }

        private Visibility Show(TopBarItem mask)
        {
            return (items & mask)!=0 ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void SetPerformance(int usage,int load)
        {
            cpu.Text="CPU  "+(usage<0 ? "—" : usage+"%");
            memory.Text="内存  "+(load<0 ? "—" : load+"%");
        }

        internal void SetFeeds(string weather,string news)
        {
            forecast.Text=weather;
            Weather.ToolTip=weather+"\nOpen-Meteo";
            headline.Text=news;
            News.ToolTip=news+"\nIT 之家";
        }

        internal void SetTime(DateTime now)
        {
            day.Text=now.ToString("M月d日 ddd",Chinese);
            time.Text=now.ToString("HH:mm",CultureInfo.InvariantCulture);
        }

        internal void SetLanguage(int id)
        {
            string label="输入法",description="切换输入法";
            try
            {
                var culture=CultureInfo.GetCultureInfo(id);
                var code=culture.TwoLetterISOLanguageName;
                label=code=="zh" ? "中" : code.ToUpperInvariant();
                description+="，"+culture.DisplayName;
            }
            catch(CultureNotFoundException) { }
            language.Text=label;
            AutomationProperties.SetName(Input,description);
        }

        internal void SetStatus(TopBarStatus value)
        {
            devices=value;
            var visibleDevices=items & (TopBarItem.Devices|TopBarItem.Quick);
            if(value.Battery<0) visibleDevices &= ~TopBarItem.Battery;
            Status.Visibility=visibleDevices==0 ? Visibility.Collapsed : Visibility.Visible;
            networkGroup.Visibility=Show(TopBarItem.Network);
            sound.Visibility=Show(TopBarItem.Volume);
            sound.Margin=new Thickness((items & TopBarItem.Network)!=0 ? 14 : 0,0,0,0);
            battery.Margin=new Thickness((items & (TopBarItem.Volume|TopBarItem.Network))!=0 ? 14 : 0,0,0,0);
            quick.Visibility=Show(TopBarItem.Quick);
            Status.IsEnabled=quick.Visibility==Visibility.Visible;
            Status.Cursor=Status.IsEnabled ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow;
            quick.Margin=new Thickness((visibleDevices & TopBarItem.Devices)!=0 ? 9 : 0,0,0,0);
            network.Opacity=value.Connected ? 1 : 0.55;
            offline.Visibility=value.Connected ? Visibility.Collapsed : Visibility.Visible;
            string level=value.Volume<0 ? "无音频设备" : value.Muted ? "已静音" : "音量 "+value.Volume+"%";
            sound.Text=value.Volume<=0 || value.Muted ? "\uE74F" : value.Volume<=33 ? "\uE993" :
                value.Volume<=66 ? "\uE994" : "\uE995";
            sound.Opacity=value.Volume<0 ? 0.55 : 1;
            battery.Visibility=value.Battery<0 ? Visibility.Collapsed : Show(TopBarItem.Battery);
            if(value.Battery>=0)
            {
                batteryIcon.Text=value.BatteryGlyph;
                percent.Text=value.Battery+"%";
            }
            var details=new System.Collections.Generic.List<string>();
            if((items & TopBarItem.Network)!=0) details.Add(value.Connected ? "已连接网络" : "无网络连接");
            if((items & TopBarItem.Volume)!=0) details.Add(level);
            if((visibleDevices & TopBarItem.Battery)!=0) details.Add((value.Charging ? "充电中 " : "电量 ")+percent.Text);
            Status.ToolTip=details.Count==0 ? null : String.Join("  ·  ",details);
        }

        // The topmost island floats over this fixed desktop layer without changing its layout.
        private void Layout()
        {
            double width=Root.ActualWidth;
            if(width<=16) return;
            Canvas.SetLeft(Apps,8);
            double left=8+(Apps.Visibility==Visibility.Visible ? Apps.ActualWidth : 0),right=width-8;
            if(Status.Visibility==Visibility.Visible)
            {
                right-=Status.ActualWidth;
                Canvas.SetLeft(Status,right);
            }
            if(Input.Visibility==Visibility.Visible)
            {
                right-=Input.ActualWidth;
                Canvas.SetLeft(Input,right);
            }
            double beforeInput=right;
            if(Performance.Visibility!=Visibility.Collapsed)
            {
                bool fits=right-left>=Performance.ActualWidth+(Clock.Visibility==Visibility.Collapsed ? 0 : 72);
                Performance.Visibility=fits ? Visibility.Visible : Visibility.Hidden;
                if(fits) right-=Performance.ActualWidth;
            }
            double performanceLeft=right;
            day.Visibility=right-left<175 && time.Visibility==Visibility.Visible ? Visibility.Collapsed : Show(TopBarItem.Date);
            time.Margin=new Thickness(day.Visibility==Visibility.Visible ? 10 : 0,0,0,0);
            if(Clock.Visibility!=Visibility.Collapsed)
                Clock.Visibility=right-left<Clock.ActualWidth ? Visibility.Hidden : Visibility.Visible;
            if(Clock.Visibility==Visibility.Visible)
            {
                if(clockPosition==TopBarClockPosition.Left)
                {
                    Canvas.SetLeft(Clock,left);
                    left+=Clock.ActualWidth;
                }
                else if(clockPosition==TopBarClockPosition.Right)
                {
                    Canvas.SetLeft(Clock,beforeInput-Clock.ActualWidth);
                    right-=Clock.ActualWidth;
                    performanceLeft=right;
                }
                else
                {
                    right=Math.Max(left,Math.Min((width-Clock.ActualWidth)/2,right-Clock.ActualWidth));
                    Canvas.SetLeft(Clock,right);
                }
            }
            Canvas.SetLeft(Performance,performanceLeft);
            if(Weather.Visibility!=Visibility.Collapsed)
            {
                double space=right-left-(News.Visibility!=Visibility.Collapsed && right-left>=88 ? 44 : 0);
                Weather.MaxWidth=Math.Max(0,Math.Min(196,space));
                Weather.Visibility=space>=40 ? Visibility.Visible : Visibility.Hidden;
                Canvas.SetLeft(Weather,left);
                if(space>=40) left+=Weather.ActualWidth;
            }
            Canvas.SetLeft(News,left);
            newsSpace=right-left;
            Cover(cover);
        }

        private double newsSpace;
        internal void Cover(Rect bounds)
        {
            cover=bounds;
            if(News.Visibility!=Visibility.Collapsed)
            {
                double space=newsSpace;
                if(bounds.Left>Canvas.GetLeft(News) && bounds.Bottom>7 && bounds.Top<Root.Height-7)
                    space=Math.Min(space,bounds.Left-Canvas.GetLeft(News));
                News.MaxWidth=Math.Max(0,Math.Min(370,space));
                News.Visibility=space>=40 ? Visibility.Visible : Visibility.Hidden;
            }
            // Do not let a second clock show through the translucent island. Keep all slots fixed.
            foreach(Button item in Root.Children)
            {
                if(item.Visibility==Visibility.Collapsed) continue;
                var overlap=Rect.Intersect(new Rect(Canvas.GetLeft(item),0,item.ActualWidth,Root.Height),bounds);
                bool hidden=overlap.Height>7 && overlap.Width>item.Padding.Left;
                item.Opacity=hidden ? 0 : 1;
                item.IsHitTestVisible=!hidden;
            }
        }
    }
}
