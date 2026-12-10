using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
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
        private readonly Button toggle, access;
        private readonly TextBlock clock, date, weather, weatherCredit, notificationStatus;
        private readonly Ellipse dot;
        private readonly ItemsControl notices;
        private readonly DispatcherTimer timeTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer notificationTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        private readonly DispatcherTimer collapse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        private readonly HashSet<uint> seen = new HashSet<uint>();
        private List<IslandNotice> current = new List<IslandNotice>();
        private IslandNotifications feed;
        private bool reading, requesting, disposed;
        private int visibilityVersion;
        private string city;
        private DateTime nextWeather;
        private CancellationTokenSource weatherRequest;

        public DesktopIsland(Action settings)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Island.xaml"))
                window = (Window)XamlReader.Load(stream);
            details = Find<StackPanel>("IslandDetails");
            toggle = Find<Button>("IslandToggle");
            access = Find<Button>("NotificationAccess");
            clock = Find<TextBlock>("IslandClock");
            date = Find<TextBlock>("IslandDate");
            weather = Find<TextBlock>("WeatherLine");
            weatherCredit = Find<TextBlock>("WeatherCredit");
            notificationStatus = Find<TextBlock>("NotificationStatus");
            dot = Find<Ellipse>("NotificationDot");
            notices = Find<ItemsControl>("IslandNotices");
            window.MouseEnter += (sender,args) => { collapse.Stop(); SetExpanded(true); };
            window.MouseLeave += (sender,args) => collapse.Start();
            window.PreviewKeyDown += (sender,args) =>
            {
                if (args.Key == Key.Escape) { SetExpanded(false); args.Handled = true; }
            };
            window.SizeChanged += (sender,args) => Position();
            toggle.Click += (sender,args) => SetExpanded(details.Visibility != Visibility.Visible);
            access.Click += async (sender,args) => await RequestAccess();
            Find<Button>("WeatherSettings").Click += (sender,args) => { SetExpanded(false); settings(); };
            Find<Button>("SystemNotifications").Click += (sender,args) => { SetExpanded(false); OpenNotifications(); };
            timeTick.Tick += (sender,args) => UpdateClock();
            notificationTick.Tick += async (sender,args) => await RefreshNotifications();
            collapse.Tick += (sender,args) => { collapse.Stop(); if (!window.IsMouseOver) SetExpanded(false); };
            SystemParameters.StaticPropertyChanged += WorkAreaChanged;
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        public void Apply(Preferences settings)
        {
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
                details.Visibility = Visibility.Collapsed;
                return;
            }
            if (!window.IsVisible)
            {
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
            double width = window.ActualWidth > 0 ? window.ActualWidth : 158;
            window.Left = Math.Max(area.Left,area.Left + (area.Width - width) / 2);
            window.Top = area.Top + 6;
        }

        private void WorkAreaChanged(object sender,PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "WorkArea" || args.PropertyName == "PrimaryScreenWidth" || args.PropertyName == "PrimaryScreenHeight")
                window.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) Position(); }));
        }

        private void UpdateClock()
        {
            var now = DateTime.Now;
            clock.Text = now.ToString("HH:mm");
            date.Text = now.ToString("M月d日 dddd",System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));
        }

        private void SetExpanded(bool expanded)
        {
            if ((details.Visibility == Visibility.Visible) == expanded) return;
            details.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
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
            UpdateNotifications(new List<IslandNotice>());
            notificationStatus.Text = status;
            access.Visibility = canRequest ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateNotifications(List<IslandNotice> snapshot)
        {
            access.Visibility = Visibility.Collapsed;
            if (current.Count != snapshot.Count || current.Zip(snapshot,(old,next) => old.Id == next.Id &&
                old.Title == next.Title && old.Message == next.Message && old.Source == next.Source && old.Created == next.Created).Any(equal => !equal))
                notices.ItemsSource = snapshot;
            current = snapshot;
            seen.IntersectWith(current.Select(notice => notice.Id));
            notificationStatus.Text = current.Count == 0 ? "暂无 Windows 通知" : "";
            notificationStatus.Visibility = current.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateNoticeDot();
        }

        private void UpdateNoticeDot()
        {
            if (details.Visibility == Visibility.Visible) seen.UnionWith(current.Select(notice => notice.Id));
            bool unread = current.Any(notice => !seen.Contains(notice.Id));
            dot.Visibility = unread ? Visibility.Visible : Visibility.Hidden;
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

        public void Dispose()
        {
            disposed = true;
            CancelWeather();
            timeTick.Stop();
            notificationTick.Stop();
            collapse.Stop();
            SystemParameters.StaticPropertyChanged -= WorkAreaChanged;
            window.Close();
        }

        [DllImport("user32.dll",EntryPoint="keybd_event")]
        private static extern void KeyEvent(byte key,byte scan,uint flags,UIntPtr extra);
    }
}
