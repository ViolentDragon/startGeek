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
    internal sealed partial class TopBarView
    {
        internal readonly Canvas Root;
        internal readonly TopBarRunningApps Running;
        internal readonly Button Apps,Date,Time,Input,Weather,News,Cpu,Memory,Network,Volume,Battery;
        internal readonly StackPanel Clock,Status,Performance;
        internal readonly StackPanel Reminders=new StackPanel { Orientation=Orientation.Horizontal,Visibility=Visibility.Collapsed };
        private readonly StackPanel calendarDate;
        private readonly TextBlock railWeather,railNews;
        private readonly TextBlock day,lunarDate,time,language,sound,network,batteryIcon,percent,cpu,memory,forecast,headline;
        private readonly FrameworkElement offline;
        private TopBarItem items=TopBarItem.Default;
        private TopBarClockPosition clockPosition;
        private TopBarStatus devices=new TopBarStatus();
        internal TopBarStatus Devices { get { return devices; } }
        internal string Forecast { get { return forecast.Text; } }
        internal string Headline { get { return headline.Text; } }
        internal int CpuLoad { get; private set; }
        internal int MemoryLoad { get; private set; }
        private DateTime? displayedDate;
        private static readonly Brush frost=new SolidColorBrush(Color.FromArgb(22,255,255,255));
        private Rect cover=Rect.Empty;

        internal TopBarView()
        {
            Root=Views.Load<Canvas>("TopBar.xaml");
            Running=new TopBarRunningApps(Root,Layout);
            Apps=(Button)Root.FindName("Apps");
            Clock=(StackPanel)Root.FindName("Clock");
            Date=(Button)Root.FindName("DateButton");
            Time=(Button)Root.FindName("TimeButton");
            Input=(Button)Root.FindName("Input");
            Status=(StackPanel)Root.FindName("Status");
            Reminders.SizeChanged+=(s,e)=>Layout();
            Network=(Button)Root.FindName("NetworkButton");
            Volume=(Button)Root.FindName("VolumeButton");
            Battery=(Button)Root.FindName("BatteryButton");
            Performance=(StackPanel)Root.FindName("Performance");
            Cpu=(Button)Root.FindName("CpuButton");
            Memory=(Button)Root.FindName("MemoryButton");
            Weather=(Button)Root.FindName("Weather");
            News=(Button)Root.FindName("News");
            forecast=(TextBlock)Root.FindName("Forecast");
            headline=(TextBlock)Root.FindName("Headline");
            railWeather=(TextBlock)Root.FindName("RailWeather");
            railNews=(TextBlock)Root.FindName("RailNews");
            cpu=(TextBlock)Root.FindName("Cpu");
            memory=(TextBlock)Root.FindName("Memory");
            calendarDate=(StackPanel)Root.FindName("CalendarDate");
            day=(TextBlock)Root.FindName("Day");
            lunarDate=(TextBlock)Root.FindName("LunarDate");
            time=(TextBlock)Root.FindName("Time");
            language=(TextBlock)Root.FindName("Language");
            network=(TextBlock)Root.FindName("Network");
            offline=(FrameworkElement)Root.FindName("Offline");
            sound=(TextBlock)Root.FindName("Sound");
            batteryIcon=(TextBlock)Root.FindName("BatteryIcon");
            percent=(TextBlock)Root.FindName("BatteryPercent");
            Root.SizeChanged+=(s,e)=>Layout();
            foreach(FrameworkElement item in Root.Children) item.SizeChanged+=(s,e)=>Layout();
        }

        internal void Configure(Preferences prefs,bool preview=false)
        {
            SetOrientation(preview ? AppBarEdge.Top : prefs.BarEdge);
            Running.Configure(prefs,edge);
            Root.Background=SystemParameters.HighContrast ? SystemColors.WindowBrush :
                prefs.ClearTopBar ? Brushes.Transparent : frost;
            foreach(var button in new[]{Apps,Weather,News,Date,Time,Cpu,Memory,Input,Network,Volume,Battery})
                button.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.White;
            items=prefs.BarItems;
            clockPosition=prefs.TopBarClock;
            Apps.Visibility=Show(TopBarItem.Apps);
            Weather.Visibility=Show(TopBarItem.Weather);
            News.Visibility=Show(TopBarItem.News);
            Clock.Visibility=Show(TopBarItem.Time|TopBarItem.Date);
            Time.Visibility=Show(TopBarItem.Time);
            Date.Visibility=Show(TopBarItem.Date);
            Input.Visibility=Show(TopBarItem.Input);
            Performance.Visibility=Show(TopBarItem.Cpu|TopBarItem.Memory);
            Cpu.Visibility=Show(TopBarItem.Cpu);
            Memory.Visibility=Show(TopBarItem.Memory);
            SetStatus(devices);
            Layout();
        }

        private Visibility Show(TopBarItem mask)
        {
            return (items & mask)!=0 ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void SetPerformance(int usage,int load)
        {
            CpuLoad=usage;
            MemoryLoad=load;
            cpu.Text="CPU  "+(usage<0 ? "—" : usage+"%");
            memory.Text="内存  "+(load<0 ? "—" : load+"%");
        }

        internal void SetFeeds(string weather,string news)
        {
            forecast.Text=weather;
            railWeather.Text=Temperature(weather);
            AutomationProperties.SetName(Weather,"天气 · "+weather);
            headline.Text=news;
            AutomationProperties.SetName(News,"新闻 · "+news);
        }

        internal void SetTime(DateTime now)
        {
            if(displayedDate!=now.Date) SetDate(now.Date);
            time.Text=now.ToString("HH:mm",CultureInfo.InvariantCulture);
        }

        private void SetDate(DateTime date)
        {
            displayedDate=date;
            string solar=date.ToString("yyyy年M月d日",CultureInfo.InvariantCulture);
            string lunar=FormatLunarDate(date);
            day.Text=vertical ? solar.Replace("年","年\n") : solar;
            lunarDate.Text=vertical ? lunar.Trim('（','）') : lunar;
            lunarDate.Visibility=lunar.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(Date,"日期 · "+solar+lunar);
        }

        internal static string FormatLunarDate(DateTime date)
        {
            return ChineseAlmanac.Supports(date) ? "（农历"+new ChineseAlmanac(date).Lunar+"）" : "";
        }

        internal void SetLanguage(int id)
        {
            string label="输入法",description="输入法";
            try
            {
                var culture=CultureInfo.GetCultureInfo(id);
                var code=culture.TwoLetterISOLanguageName;
                label=code=="zh" ? "中" : code.ToUpperInvariant();
                description+=" · "+culture.DisplayName;
            }
            catch(CultureNotFoundException) { }
            language.Text=label;
            AutomationProperties.SetName(Input,description);
        }

        internal void SetStatus(TopBarStatus value)
        {
            devices=value;
            var visibleDevices=items & TopBarItem.Devices;
            if(value.Battery<0) visibleDevices &= ~TopBarItem.Battery;
            Status.Visibility=visibleDevices==0 ? Visibility.Collapsed : Visibility.Visible;
            Network.Visibility=Show(TopBarItem.Network);
            Volume.Visibility=Show(TopBarItem.Volume);
            network.Opacity=value.Connected ? 1 : 0.55;
            offline.Visibility=value.Connected ? Visibility.Collapsed : Visibility.Visible;
            string level=value.Volume<0 ? "无音频设备" : value.Muted ? "已静音" : value.Volume+"%";
            sound.Text=value.Volume<=0 || value.Muted ? "\uE74F" : value.Volume<=33 ? "\uE993" :
                value.Volume<=66 ? "\uE994" : "\uE995";
            sound.Opacity=value.Volume<0 ? 0.55 : 1;
            AutomationProperties.SetName(Network,value.Connected ? "网络 · 已连接" : "网络 · 未连接");
            AutomationProperties.SetName(Volume,"音量 · "+level);
            Battery.Visibility=value.Battery<0 ? Visibility.Collapsed : Show(TopBarItem.Battery);
            if(value.Battery>=0)
            {
                batteryIcon.Text=value.BatteryGlyph;
                percent.Text=value.Battery+"%";
                AutomationProperties.SetName(Battery,"电池电量 · "+percent.Text+(value.Charging ? " · 充电中" : ""));
            }
        }

        internal void RefreshReminders()
        {
            bool show=Reminders.Children.Count>0;
            Reminders.Visibility=show ? Visibility.Visible : Visibility.Collapsed;
            if(show && Reminders.Parent==null)
            {
                Canvas.SetLeft(Reminders,0);
                Canvas.SetTop(Reminders,0);
                Root.Children.Add(Reminders);
            }
            if(!show) Root.Children.Remove(Reminders);
            Layout();
        }

        // Alerts use the right-hand clock slot even when the clock is elsewhere.
        // When the island overlaps the slot, stay just clear of its left edge.
        private double ReminderStart(double end,double size,double minimum)
        {
            double start=end-size;
            if(!cover.IsEmpty && (vertical ? cover.Right>7 && cover.Left<Root.Width-7 : cover.Bottom>7 && cover.Top<Root.Height-7))
            {
                double near=vertical ? cover.Top : cover.Left,far=vertical ? cover.Bottom : cover.Right;
                if(near<end && far>start && near-size-5>=minimum) start=near-size-5;
            }
            return Math.Max(minimum,start);
        }

        private void Layout()
        {
            if(PanelEngine.Strip!=null) { LayoutMeasuredBar();return; }
            if(vertical) { LayoutRail(); return; }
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
            double alerts=Reminders.Visibility==Visibility.Visible ? Reminders.ActualWidth : 0;
            double timeWidth=Time.Visibility==Visibility.Visible ? Time.ActualWidth : 0;
            const double compactDateWidth=78;
            bool showDate=(items & TopBarItem.Date)!=0;
            double appSpace=Running.Minimum;
            double beforeInput=right;
            if(Performance.Visibility!=Visibility.Collapsed)
            {
                bool fits=right-left>=Performance.ActualWidth+timeWidth+alerts+appSpace+(showDate ? compactDateWidth : 0);
                Performance.Visibility=fits ? Visibility.Visible : Visibility.Hidden;
                if(fits) right-=Performance.ActualWidth;
            }
            double dateSpace=Math.Floor(right-left-timeWidth-alerts-appSpace);
            Date.Visibility=showDate && dateSpace>=compactDateWidth ? Visibility.Visible : Visibility.Collapsed;
            if(Date.Visibility==Visibility.Visible)
            {
                // Use the unscaled text widths so switching rows cannot cause layout oscillation.
                double fullWidth=day.DesiredSize.Width+lunarDate.DesiredSize.Width+Date.Padding.Left+Date.Padding.Right;
                calendarDate.Orientation=dateSpace<fullWidth ? Orientation.Vertical : Orientation.Horizontal;
                Date.MaxWidth=dateSpace;
            }
            if(Clock.Visibility!=Visibility.Collapsed)
                Clock.Visibility=right-left<Clock.ActualWidth+alerts ? Visibility.Hidden : Visibility.Visible;
            double clockWidth=Clock.Visibility==Visibility.Visible ? Clock.ActualWidth : 0;
            bool clockRight=clockPosition==TopBarClockPosition.Right;
            double end=beforeInput-(clockRight ? clockWidth : 0);
            double reserved=beforeInput-right+(clockRight ? 0 : clockWidth);
            double start=alerts>0 ? ReminderStart(end,alerts,left+reserved) : end;
            Canvas.SetLeft(Reminders,start);
            right-=beforeInput-start;
            Canvas.SetLeft(Performance,right);
            if(clockWidth>0)
            {
                if(clockPosition==TopBarClockPosition.Left)
                {
                    Canvas.SetLeft(Clock,left);
                    left+=clockWidth;
                }
                else if(clockRight) Canvas.SetLeft(Clock,end);
                else
                {
                    right=Math.Max(left,Math.Min(Math.Max(left+appSpace,(width-clockWidth)/2),right-clockWidth));
                    Canvas.SetLeft(Clock,right);
                }
            }
            right-=appSpace;
            if(Weather.Visibility!=Visibility.Collapsed)
            {
                double space=right-left-(News.Visibility!=Visibility.Collapsed && right-left>=88 ? 44 : 0);
                Weather.MaxWidth=Math.Max(0,Math.Min(196,space));
                FeedLabel(forecast,railWeather,space);
                Weather.Visibility=space>=40 ? Visibility.Visible : Visibility.Hidden;
                Canvas.SetLeft(Weather,left);
                if(space>=40) left+=Weather.ActualWidth;
            }
            Canvas.SetLeft(News,left);
            newsSpace=right-left;
            Cover(cover);
        }

        private double Extent(FrameworkElement item)
        {
            return item.Visibility==Visibility.Collapsed ? -1 : vertical ? item.ActualHeight : item.ActualWidth;
        }

        private void LayoutMeasuredBar()
        {
            double length=vertical ? Root.ActualHeight : Root.ActualWidth;
            if(length<=16) return;
            bool intersects=!cover.IsEmpty && (vertical ? cover.Right>7 && cover.Left<Root.Width-7 :
                cover.Bottom>7 && cover.Top<Root.Height-7);
            var plan=new PanelEngine.Bar {
                Length=length,Vertical=vertical ? 1 : 0,Align=(int)clockPosition,
                Date=(items & TopBarItem.Date)!=0 ? 1 : 0,App=Extent(Apps),Status=Extent(Status),
                Input=Extent(Input),Performance=Extent(Performance),Clock=Extent(Clock),
                Time=Math.Max(0,Extent(Time)),Alerts=Math.Max(0,Extent(Reminders)),
                Running=Running.Minimum,Weather=Extent(Weather),News=Extent(News),
                Near=intersects ? (vertical ? cover.Top : cover.Left) : length,
                Far=intersects ? (vertical ? cover.Bottom : cover.Right) : 0
            };
            PanelEngine.Strip(ref plan);
            if(vertical)
            {
                if(Apps.Height!=plan.Slot)
                {
                    Apps.Height=Weather.Height=News.Height=Time.Height=Cpu.Height=Memory.Height=
                        Input.Height=Network.Height=Volume.Height=Battery.Height=plan.Slot;
                }
                Date.Height=52;
                Canvas.SetTop(Apps,8);
                Canvas.SetTop(Weather,plan.WeatherAt);
                Canvas.SetTop(News,plan.NewsAt);
                Canvas.SetTop(Status,plan.StatusAt);
                Canvas.SetTop(Input,plan.InputAt);
                Canvas.SetTop(Performance,plan.CountersAt);
                Canvas.SetLeft(Reminders,(Root.Width-Reminders.ActualWidth)/2);
                Canvas.SetTop(Reminders,plan.AlertAt);
                Canvas.SetTop(Clock,plan.ClockAt);
            }
            else
            {
                Canvas.SetLeft(Apps,8);
                Canvas.SetLeft(Status,plan.StatusAt);
                Canvas.SetLeft(Input,plan.InputAt);
                if(plan.Performance>=0) Performance.Visibility=plan.ShowPerformance!=0 ? Visibility.Visible : Visibility.Hidden;
                Date.Visibility=plan.Date!=0 && plan.DateSpace>=78 ? Visibility.Visible : Visibility.Collapsed;
                if(Date.Visibility==Visibility.Visible)
                {
                    double full=day.DesiredSize.Width+lunarDate.DesiredSize.Width+Date.Padding.Left+Date.Padding.Right;
                    calendarDate.Orientation=plan.DateSpace<full ? Orientation.Vertical : Orientation.Horizontal;
                    Date.MaxWidth=plan.DateSpace;
                }
                if(plan.Clock>=0) Clock.Visibility=plan.ShowClock!=0 ? Visibility.Visible : Visibility.Hidden;
                Canvas.SetLeft(Reminders,plan.AlertAt);
                Canvas.SetLeft(Performance,plan.CountersAt);
                if(plan.Clock>0 && plan.ShowClock!=0) Canvas.SetLeft(Clock,plan.ClockAt);
                if(plan.Weather>=0)
                {
                    Weather.MaxWidth=Math.Max(0,Math.Min(196,plan.WeatherSpace));
                    FeedLabel(forecast,railWeather,plan.WeatherSpace);
                    Weather.Visibility=plan.WeatherSpace>=40 ? Visibility.Visible : Visibility.Hidden;
                    Canvas.SetLeft(Weather,plan.WeatherAt);
                }
                Canvas.SetLeft(News,plan.NewsAt);
                newsSpace=plan.NewsSpace;
            }
            Cover(cover);
        }

        private double newsSpace;
        internal void Cover(Rect bounds)
        {
            if(!bounds.Equals(cover) && (Reminders.Children.Count>0 || Running.Enabled))
            {
                cover=bounds;
                Layout();
                return;
            }
            cover=bounds;
            if(!vertical && News.Visibility!=Visibility.Collapsed)
            {
                double space=newsSpace;
                if(bounds.Left>Canvas.GetLeft(News) && bounds.Bottom>7 && bounds.Top<Root.Height-7)
                    space=Math.Min(space,bounds.Left-Canvas.GetLeft(News));
                News.MaxWidth=Math.Max(0,Math.Min(370,space));
                FeedLabel(headline,railNews,space);
                News.Visibility=space>=40 ? Visibility.Visible : Visibility.Hidden;
            }
            // Do not let a second clock show through the translucent island. Keep all slots fixed.
            foreach(FrameworkElement item in Root.Children)
            {
                if(item.Visibility==Visibility.Collapsed || item==Running.Strip) continue;
                var overlap=Rect.Intersect(new Rect(Canvas.GetLeft(item),vertical ? Canvas.GetTop(item) : 0,
                    item.ActualWidth,item.ActualHeight),bounds);
                bool hidden=overlap.Height>7 && overlap.Width>7;
                double opacity=hidden ? 0 : 1;
                if(item.Opacity!=opacity) item.Opacity=opacity;
                if(item.IsHitTestVisible==hidden) item.IsHitTestVisible=!hidden;
            }
            Running.Place(bounds);
        }
    }
}
