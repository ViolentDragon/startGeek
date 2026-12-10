using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DesktopIsland : IDisposable
    {
        private readonly Window window;
        private readonly StackPanel details;
        private readonly FrameworkElement edge;
        private readonly Button toggle, access, clear, music;
        private readonly TextBlock clock, date, weather, weatherCredit, notificationStatus, musicFeedback;
        private readonly Ellipse dot, edgeDot;
        private readonly ItemsControl notices;
        private readonly IslandMascot mascot;
        private readonly Func<IslandNoticeSource,long,bool> saveClearedThrough;
        private readonly Func<IEnumerable<Row>> musicPlayers;
        private readonly Func<bool> otherAppForeground;
        private readonly DispatcherTimer timeTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly DispatcherTimer notificationTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        private readonly DispatcherTimer collapse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        private readonly HashSet<uint> seen = new HashSet<uint>();
        private readonly long[] clearedThrough = new long[3];
        private List<IslandNotice> current = new List<IslandNotice>();
        private List<IslandNotice> visible = new List<IslandNotice>();
        private IslandNotifications feed;
        private ContextMenu musicMenu;
        private bool reading, requesting, disposed, atEdge;
        private int visibilityVersion;
        private IslandNoticeSource filter;
        private string city, noticeError;
        private DateTime nextWeather;
        private CancellationTokenSource weatherRequest;

        public DesktopIsland(Action settings,Func<IslandNoticeSource,long,bool> saveClearedThrough,
            Func<IEnumerable<Row>> musicPlayers,Func<bool> otherAppForeground = null)
        {
            this.saveClearedThrough = saveClearedThrough;
            this.musicPlayers = musicPlayers;
            this.otherAppForeground = otherAppForeground ?? IsOtherApplicationForeground;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Island.xaml"))
                window = (Window)XamlReader.Load(stream);
            details = Find<StackPanel>("IslandDetails");
            edge = Find<FrameworkElement>("IslandEdge");
            toggle = Find<Button>("IslandToggle");
            access = Find<Button>("NotificationAccess");
            clear = Find<Button>("ClearNotices");
            music = Find<Button>("IslandMusic");
            musicFeedback = Find<TextBlock>("MusicFeedback");
            clock = Find<TextBlock>("IslandClock");
            date = Find<TextBlock>("IslandDate");
            weather = Find<TextBlock>("WeatherLine");
            weatherCredit = Find<TextBlock>("WeatherCredit");
            notificationStatus = Find<TextBlock>("NotificationStatus");
            dot = Find<Ellipse>("NotificationDot");
            edgeDot = Find<Ellipse>("EdgeNotificationDot");
            notices = Find<ItemsControl>("IslandNotices");
            mascot = new IslandMascot(Find<ContentControl>("IslandMascot"));
            window.MouseEnter += (sender,args) => { collapse.Stop(); SetExpanded(true); };
            window.MouseLeave += (sender,args) => collapse.Start();
            window.PreviewKeyDown += (sender,args) =>
            {
                if (args.Key == Key.Escape) { SetExpanded(false); args.Handled = true; }
            };
            window.SizeChanged += (sender,args) => Position();
            toggle.Click += (sender,args) => SetExpanded(details.Visibility != Visibility.Visible);
            access.Click += async (sender,args) => await RequestAccess();
            clear.Click += (sender,args) => ClearNotifications();
            music.Click += (sender,args) => OpenMusic();
            Find<RadioButton>("AllNotices").Checked += (sender,args) => FilterNotifications(IslandNoticeSource.All);
            Find<RadioButton>("WeChatNotices").Checked += (sender,args) => FilterNotifications(IslandNoticeSource.WeChat);
            Find<RadioButton>("CodexNotices").Checked += (sender,args) => FilterNotifications(IslandNoticeSource.Codex);
            Find<Button>("WeatherSettings").Click += (sender,args) => { SetExpanded(false); settings(); };
            Find<Button>("SystemNotifications").Click += (sender,args) => { SetExpanded(false); OpenNotifications(); };
            timeTick.Tick += (sender,args) => { UpdateClock(); UpdateForeground(); };
            notificationTick.Tick += async (sender,args) => await RefreshNotifications();
            collapse.Tick += (sender,args) => { collapse.Stop(); if (!window.IsMouseOver && musicMenu == null) SetExpanded(false); };
            SystemParameters.StaticPropertyChanged += WorkAreaChanged;
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        public void Apply(Preferences settings)
        {
            clearedThrough[(int)IslandNoticeSource.All] = settings.IslandClearedThroughUtcTicks;
            clearedThrough[(int)IslandNoticeSource.WeChat] = settings.IslandWeChatClearedThroughUtcTicks;
            clearedThrough[(int)IslandNoticeSource.Codex] = settings.IslandCodexClearedThroughUtcTicks;
            mascot.Apply(settings.IslandMascot,settings.IslandMascotGif);
            string nextCity = (settings.IslandCity ?? "").Trim();
            if (city != nextCity)
            {
                city = nextCity;
                CancelWeather();
                nextWeather = DateTime.MinValue;
                weatherCredit.Visibility = Visibility.Collapsed;
                weather.Text = city.Length == 0 ? "设置城市后显示天气" : city;
            }
            if (settings.HideIsland)
            {
                if (!window.IsVisible) return;
                visibilityVersion++;
                timeTick.Stop();
                notificationTick.Stop();
                collapse.Stop();
                CancelWeather();
                window.Hide();
                SetExpanded(false);
                return;
            }
            if (!window.IsVisible)
            {
                UpdateForeground();
                Position();
                UpdateClock();
                window.Show();
                timeTick.Start();
                notificationTick.Start();
                notificationStatus.Text = "正在读取 Windows 通知…";
                window.Dispatcher.BeginInvoke(new Action(async () => await RefreshNotifications()),DispatcherPriority.Background);
            }
            else if (details.Visibility == Visibility.Visible) RefreshWeather();
        }

        private void Position()
        {
            var area = SystemParameters.WorkArea;
            double width = window.ActualWidth > 0 ? window.ActualWidth : (atEdge ? edge.Width : toggle.MinWidth) + 2;
            window.Left = Math.Max(area.Left,area.Left + (area.Width - width) / 2);
            window.Top = area.Top + (atEdge ? 0 : 6);
        }

        private void UpdateForeground()
        {
            bool next = otherAppForeground();
            if (next == atEdge) return;
            atEdge = next;
            if (atEdge && musicMenu == null) SetExpanded(false);
            UpdateHeader();
            Position();
        }

        private void UpdateHeader()
        {
            bool parked = atEdge && details.Visibility != Visibility.Visible;
            toggle.Visibility = parked ? Visibility.Collapsed : Visibility.Visible;
            edge.Visibility = parked ? Visibility.Visible : Visibility.Collapsed;
        }

        private void WorkAreaChanged(object sender,PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "WorkArea" || args.PropertyName == "PrimaryScreenWidth" || args.PropertyName == "PrimaryScreenHeight")
                window.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) Position(); }));
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            var locale = CultureInfo.GetCultureInfo("zh-CN");
            clock.Text = now.ToString("yyyy年M月d日 HH:mm",locale);
            date.Text = now.ToString("yyyy年M月d日 dddd",locale);
        }

        private void SetExpanded(bool expanded)
        {
            if ((details.Visibility == Visibility.Visible) == expanded) return;
            details.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeader();
            if (!expanded) return;
            UpdateNoticeDot();
            RefreshWeather();
        }

        private async Task RequestAccess()
        {
            if (requesting || feed == null) return;
            requesting = true;
            access.IsEnabled = false;
            try { await feed.RequestAccess(); }
            catch (Exception) { notificationStatus.Text = "无法申请通知权限。可打开系统通知中心查看。"; }
            finally { requesting = false; access.IsEnabled = true; }
            await RefreshNotifications();
        }

        private async Task RefreshNotifications()
        {
            if (reading || requesting || disposed || !window.IsVisible) return;
            reading = true;
            int version = visibilityVersion;
            try
            {
                if (feed == null) feed = new IslandNotifications();
                string status = feed.AccessStatus();
                if (status != "Allowed")
                {
                    SetNotificationStatus(status == "Unspecified" ? "授权后可以查看 Windows 通知。" :
                        status == "Denied" ? "Windows 通知权限未开启。" : "当前系统无法读取 Windows 通知。",status == "Unspecified");
                    return;
                }
                var snapshot = await feed.Read();
                if (disposed || version != visibilityVersion) return;
                noticeError = null;
                access.Visibility = Visibility.Collapsed;
                UpdateNotifications(snapshot);
            }
            catch (Exception)
            {
                if (!disposed && version == visibilityVersion)
                    SetNotificationStatus("暂时无法读取 Windows 通知。可打开系统通知中心查看。",false);
            }
            finally { reading = false; }
        }

        private void SetNotificationStatus(string status,bool canRequest)
        {
            noticeError = status;
            UpdateNotifications(new List<IslandNotice>());
            access.Visibility = canRequest ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateNotifications(List<IslandNotice> snapshot)
        {
            current = snapshot.Where(notice => notice.Created.UtcDateTime.Ticks >
                Math.Max(clearedThrough[(int)IslandNoticeSource.All],clearedThrough[(int)notice.Channel])).ToList();
            seen.IntersectWith(current.Select(notice => notice.Id));
            ShowNotifications();
        }

        private void FilterNotifications(IslandNoticeSource source)
        {
            filter = source;
            ShowNotifications();
        }

        private IEnumerable<IslandNotice> FilteredNotices()
        {
            return filter == IslandNoticeSource.All ? current : current.Where(notice => notice.Channel == filter);
        }

        private void ShowNotifications()
        {
            var snapshot = FilteredNotices().Take(16).ToList();
            if (visible.Count != snapshot.Count || visible.Zip(snapshot,(old,next) => old.Id == next.Id &&
                old.Title == next.Title && old.Message == next.Message && old.Source == next.Source && old.Created == next.Created).Any(equal => !equal))
                notices.ItemsSource = snapshot;
            visible = snapshot;
            string title = filter == IslandNoticeSource.WeChat ? "微信" : filter == IslandNoticeSource.Codex ? "Codex" : "";
            clear.Content = title.Length == 0 ? "一键清除" : "清除 " + title;
            AutomationProperties.SetName(clear,title.Length == 0 ? "清除灵动岛通知" : "清除 " + title + " 通知");
            clear.IsEnabled = visible.Count > 0;
            notificationStatus.Text = noticeError ?? (title.Length == 0 ? "暂无 Windows 通知" : "暂无 " + title + " 通知");
            notificationStatus.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateNoticeDot();
        }

        private void ClearNotifications()
        {
            if (visible.Count == 0) return;
            long cutoff = Math.Max(DateTime.UtcNow.Ticks,visible.Max(notice => notice.Created.UtcDateTime.Ticks));
            if (!saveClearedThrough(filter,cutoff)) return;
            clearedThrough[(int)filter] = cutoff;
            UpdateNotifications(current);
        }

        private void UpdateNoticeDot()
        {
            if (details.Visibility == Visibility.Visible) seen.UnionWith(FilteredNotices().Select(notice => notice.Id));
            bool unread = current.Any(notice => !seen.Contains(notice.Id));
            dot.Visibility = unread ? Visibility.Visible : Visibility.Hidden;
            edgeDot.Visibility = dot.Visibility;
            AutomationProperties.SetHelpText(toggle,unread ? "有新通知" : "暂无新通知");
        }

        private async void RefreshWeather()
        {
            if (String.IsNullOrEmpty(city) || weatherRequest != null || DateTime.UtcNow < nextWeather) return;
            var request = new CancellationTokenSource();
            weatherRequest = request;
            string requestedCity = city;
            weather.Text = requestedCity + "  正在查询天气…";
            try
            {
                string report = await IslandWeather.Current(requestedCity,request.Token);
                if (disposed || request.IsCancellationRequested) return;
                weather.Text = report ?? "未找到城市 · 更改城市后重试";
                weatherCredit.Visibility = report == null ? Visibility.Collapsed : Visibility.Visible;
                nextWeather = DateTime.UtcNow.AddMinutes(15);
            }
            catch (Exception)
            {
                if (disposed || request.IsCancellationRequested) return;
                weather.Text = requestedCity + "  暂时无法获取天气";
                weatherCredit.Visibility = Visibility.Collapsed;
                nextWeather = DateTime.UtcNow.AddMinutes(1);
            }
            finally
            {
                if (weatherRequest == request) weatherRequest = null;
                request.Dispose();
            }
        }

        private void CancelWeather()
        {
            if (weatherRequest == null) return;
            weatherRequest.Cancel();
            weatherRequest = null;
        }

        private static void OpenNotifications()
        {
            const byte win = 0x5B;
            byte key = Environment.OSVersion.Version.Build >= 22000 ? (byte)'N' : (byte)'A';
            KeyEvent(win,0,0,UIntPtr.Zero);
            KeyEvent(key,0,0,UIntPtr.Zero);
            KeyEvent(key,0,2,UIntPtr.Zero);
            KeyEvent(win,0,2,UIntPtr.Zero);
        }

        private void OpenMusic()
        {
            if (musicMenu != null) return;
            musicFeedback.Visibility = Visibility.Collapsed;
            var players = musicPlayers().ToList();
            if (players.Count == 0)
            {
                try { Process.Start(new ProcessStartInfo("mswindowsmusic:"){UseShellExecute=true}); }
                catch (Win32Exception)
                {
                    musicFeedback.Text = "请先收纳一个音乐播放器。";
                    musicFeedback.Visibility = Visibility.Visible;
                }
                return;
            }
            var menu = new ContextMenu { PlacementTarget = music };
            foreach (var player in players) menu.Items.Add(new MenuItem { Header = player.Name, Command = player.Open });
            menu.Closed += (sender,args) => { musicMenu = null; collapse.Start(); };
            musicMenu = menu;
            menu.IsOpen = true;
        }

        private static bool IsOtherApplicationForeground()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || foreground == GetShellWindow()) return false;
            uint owner;
            GetWindowThreadProcessId(foreground,out owner);
            if (owner == 0 || owner == GetCurrentProcessId()) return false;
            var name = new StringBuilder(32);
            GetClassName(foreground,name,name.Capacity);
            string kind = name.ToString();
            return kind != "Progman" && kind != "WorkerW" && kind != "Shell_TrayWnd" && kind != "Shell_SecondaryTrayWnd";
        }

        public void Dispose()
        {
            disposed = true;
            CancelWeather();
            timeTick.Stop();
            notificationTick.Stop();
            collapse.Stop();
            SystemParameters.StaticPropertyChanged -= WorkAreaChanged;
            mascot.Dispose();
            window.Close();
        }

        [DllImport("user32.dll",EntryPoint="keybd_event")]
        private static extern void KeyEvent(byte key,byte scan,uint flags,UIntPtr extra);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int size);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    }
}
