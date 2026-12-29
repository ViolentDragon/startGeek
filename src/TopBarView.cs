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
        internal readonly Button Apps,Date,Time,Input,Weather,News,Cpu,Memory,Network,Volume,Battery,Quick;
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
        private static readonly ChineseLunisolarCalendar LunarCalendar=new ChineseLunisolarCalendar();
        private static readonly string[] LunarMonths={"正月","二月","三月","四月","五月","六月","七月","八月","九月","十月","十一月","腊月"};
        private static readonly string[] LunarDays={
            "初一","初二","初三","初四","初五","初六","初七","初八","初九","初十",
            "十一","十二","十三","十四","十五","十六","十七","十八","十九","二十",
            "廿一","廿二","廿三","廿四","廿五","廿六","廿七","廿八","廿九","三十"
        };
        private DateTime? displayedDate;
        private static readonly Brush frost=new SolidColorBrush(Color.FromArgb(22,255,255,255));
        private Rect cover=Rect.Empty;

        internal TopBarView()
        {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("TopBar.xaml"))
                Root=(Canvas)XamlReader.Load(stream);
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
            Quick=(Button)Root.FindName("QuickButton");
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
            Root.Background=SystemParameters.HighContrast ? SystemColors.WindowBrush :
                prefs.ClearTopBar ? Brushes.Transparent : frost;
            foreach(var button in new[]{Apps,Weather,News,Date,Time,Cpu,Memory,Input,Network,Volume,Battery,Quick})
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
            if(date<LunarCalendar.MinSupportedDateTime || date>LunarCalendar.MaxSupportedDateTime) return "";
            int month=LunarCalendar.GetMonth(date);
            int leap=LunarCalendar.GetLeapMonth(LunarCalendar.GetYear(date));
            // The calendar numbers the inserted leap month and all subsequent months consecutively.
            bool isLeap=month==leap;
            if(leap!=0 && month>=leap) month--;
            return "（农历"+(isLeap ? "闰" : "")+LunarMonths[month-1]+LunarDays[LunarCalendar.GetDayOfMonth(date)-1]+"）";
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
            var visibleDevices=items & (TopBarItem.Devices|TopBarItem.Quick);
            if(value.Battery<0) visibleDevices &= ~TopBarItem.Battery;
            Status.Visibility=visibleDevices==0 ? Visibility.Collapsed : Visibility.Visible;
            Network.Visibility=Show(TopBarItem.Network);
            Volume.Visibility=Show(TopBarItem.Volume);
            Quick.Visibility=Show(TopBarItem.Quick);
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

        // Keep a separate slot immediately before the calendar, outside the system status group.
        // When the island overlaps the calendar, keep the icons just beyond its left shoulder.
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
            double beforeInput=right;
            double alerts=Reminders.Visibility==Visibility.Visible ? Reminders.ActualWidth : 0;
            double timeWidth=Time.Visibility==Visibility.Visible ? Time.ActualWidth : 0;
            const double compactDateWidth=78;
            bool showDate=(items & TopBarItem.Date)!=0;
            if(Performance.Visibility!=Visibility.Collapsed)
            {
                bool fits=right-left>=Performance.ActualWidth+timeWidth+alerts+(showDate ? compactDateWidth : 0);
                Performance.Visibility=fits ? Visibility.Visible : Visibility.Hidden;
                if(fits) right-=Performance.ActualWidth;
            }
            double performanceLeft=right;
            double dateSpace=Math.Floor(right-left-timeWidth-alerts);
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
            if(Clock.Visibility==Visibility.Visible || alerts>0)
            {
                double clockWidth=Clock.Visibility==Visibility.Visible ? Clock.ActualWidth : 0;
                if(clockPosition==TopBarClockPosition.Left)
                {
                    Canvas.SetLeft(Reminders,left);
                    Canvas.SetLeft(Clock,left+alerts);
                    left+=clockWidth+alerts;
                }
                else if(clockPosition==TopBarClockPosition.Right)
                {
                    Canvas.SetLeft(Clock,beforeInput-clockWidth);
                    double start=beforeInput-clockWidth;
                    if(alerts>0) start=ReminderStart(start,alerts,left+beforeInput-right);
                    Canvas.SetLeft(Reminders,start);
                    right-=beforeInput-start;
                    performanceLeft=right;
                }
                else
                {
                    right=Math.Max(left+alerts,Math.Min((width-clockWidth)/2,right-clockWidth));
                    Canvas.SetLeft(Clock,right);
                    if(alerts>0) right=ReminderStart(right,alerts,left);
                    Canvas.SetLeft(Reminders,right);
                }
            }
            Canvas.SetLeft(Performance,performanceLeft);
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

        private double newsSpace;
        internal void Cover(Rect bounds)
        {
            if(!bounds.Equals(cover) && Reminders.Children.Count>0)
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
                if(item.Visibility==Visibility.Collapsed) continue;
                var overlap=Rect.Intersect(new Rect(Canvas.GetLeft(item),vertical ? Canvas.GetTop(item) : 0,
                    item.ActualWidth,item.ActualHeight),bounds);
                bool hidden=overlap.Height>7 && overlap.Width>7;
                item.Opacity=hidden ? 0 : 1;
                item.IsHitTestVisible=!hidden;
            }
        }
    }
}
