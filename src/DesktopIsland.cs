using System;
using System.Collections.Generic;
using System.ComponentModel;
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
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DesktopIsland : IDisposable
    {
        private const int NoticePreviewLimit = 16;
        private readonly Window window;
        private AndroidPhoneWindow phone;
        private readonly Action showPhone;
        private readonly Action openUpdate;
        private readonly Action downloadUpdate;
        private readonly StackPanel details;
        private readonly IslandGlass glass;
        private readonly Button toggle, access, clear, music;
        private readonly TextBlock clock, clockTime, date, weather, weatherCredit, notificationStatus, noticeCount;
        private readonly TextBlock noticeOpenStatus;
        private readonly Ellipse dot, edgeDot;
        private readonly ItemsControl notices;
        private readonly FrameworkElement noticeFilters;
        private readonly WrapPanel noticeCategories;
        private readonly RadioButton allNotices;
        private readonly ScaleTransform[] musicBars;
        private readonly IslandMascot mascot;
        private readonly IslandPetDrag petDrag;
        private readonly IslandPlacement placement;
        private readonly Func<bool,bool> saveManualTuck;
        private readonly IslandNoticePrompt noticePrompt;
        private readonly IslandNoticeHistory noticeHistory;
        private readonly Func<IslandNotice,CancellationToken,Task<IslandNoticeOpen>> openNotice;
        private readonly Func<string,long,Preferences> saveClearedThrough;
        private readonly IslandMusicCard musicCard;
        private readonly IslandWidgets widgets;
        private readonly IslandUsb usb;
        private readonly Func<bool> shouldTuckForForeground;
        private readonly Func<DateTime> localNow;
        private readonly DispatcherTimer timeTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly DispatcherTimer notificationTick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        private readonly DispatcherTimer collapse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        private readonly HashSet<ulong> seen = new HashSet<ulong>();
        private readonly IslandTaskbarNotices taskbarNotices;
        private Preferences notificationPreferences = Preferences.Default();
        private List<IslandNotice> windowsNotices = new List<IslandNotice>();
        private List<IslandNotice> noticeSnapshot = new List<IslandNotice>();
        private List<IslandNotice> current = new List<IslandNotice>();
        private List<IslandNotice> visible = new List<IslandNotice>();
        private IslandNotice updateNotice;
        private IslandNotifications feed;
        private bool reading, requesting, disposed, atEdge;
        private bool widgetPreviewOpened;
        private CancellationTokenSource chatRead, noticeOpen;
        private IslandNotice pendingChatAlert;
        private ulong? inspectedAlert;
        private int visibilityVersion;
        private string filter;
        private string city, noticeError;
        private DateTime displayedClock;
        private DateTime nextWeather;
        private CancellationTokenSource weatherRequest;

        public DesktopIsland(Action settings,Func<string,long,Preferences> saveClearedThrough,
            Func<MusicWindowAction,Task<string>> openMusic,Func<bool> shouldTuckForForeground = null,Func<string,Task<IslandTrack>> readTrack = null,
            Func<string,Task<bool>> playWithoutSession = null,Func<List<IslandTodo>,bool> saveTodos = null,
            Func<CancellationToken,Task<List<IslandHeadline>>> readNews = null,Func<UsbVolume[]> readUsb = null,
            Action<string> openUsbFolder = null, Action showPhone = null, string noticeDirectory = null,
            Func<IslandNotice,CancellationToken,Task<IslandNoticeOpen>> openNotice = null, Func<DateTime> localNow = null,
            Action openUpdate = null, Action downloadUpdate = null, Func<bool,bool> saveManualTuck = null,
            Func<IslandAnchor,bool> savePosition = null)
        {
            this.saveClearedThrough = saveClearedThrough;
            this.saveManualTuck = saveManualTuck;
            noticeHistory = new IslandNoticeHistory(noticeDirectory);
            taskbarNotices = new IslandTaskbarNotices(noticeHistory.IsRead);
            this.openNotice = openNotice ?? (async (item,token) => (await IslandNoticeWorker.Run(item,true,token)).Opened);
            this.showPhone = showPhone;
            this.openUpdate = openUpdate;
            this.downloadUpdate = downloadUpdate;
            this.shouldTuckForForeground = shouldTuckForForeground ?? ShouldTuckForForeground;
            this.localNow = localNow ?? (() => DateTime.Now);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Island.xaml"))
                window = (Window)XamlReader.Load(stream);
            details = Find<StackPanel>("IslandDetails");
            widgets = new IslandWidgets(window,saveTodos,readNews);
            usb = new IslandUsb(window,() => SetExpanded(true),readUsb ?? UsbVolume.FindConnected,openUsbFolder);
            glass = new IslandGlass(window);
            toggle = Find<Button>("IslandToggle");
            access = Find<Button>("NotificationAccess");
            clear = Find<Button>("ClearNotices");
            music = Find<Button>("IslandMusic");
            musicCard = new IslandMusicCard(window,openMusic,readTrack ?? new IslandPlayback().Read,
                playWithoutSession ?? IslandPlayback.ToggleNetEaseWithoutSession);
            clock = Find<TextBlock>("IslandClock");
            clockTime = Find<TextBlock>("IslandClockTime");
            noticePrompt = new IslandNoticePrompt(Find<Grid>("IslandClockSlot"),clock,Find<TextBlock>("IslandNoticePrompt"));
            Find<Button>("OpenIslandPrompt").Click += OpenNotice;
            date = Find<TextBlock>("IslandDate");
            weather = Find<TextBlock>("WeatherLine");
            weatherCredit = Find<TextBlock>("WeatherCredit");
            notificationStatus = Find<TextBlock>("NotificationStatus");
            noticeCount = Find<TextBlock>("NoticeCount");
            noticeOpenStatus = Find<TextBlock>("NoticeOpenStatus");
            dot = Find<Ellipse>("NotificationDot");
            edgeDot = Find<Ellipse>("EdgeNotificationDot");
            notices = Find<ItemsControl>("IslandNotices");
            notices.AlternationCount = NoticePreviewLimit;
            notices.AddHandler(Button.ClickEvent,new RoutedEventHandler(OpenNotice));
            noticeFilters = Find<FrameworkElement>("NoticeFilters");
            noticeCategories = Find<WrapPanel>("NoticeCategories");
            allNotices = Find<RadioButton>("AllNotices");
            musicBars = new[]{"MusicBarStart","MusicBarLeft","MusicBarCenter","MusicBarRight","MusicBarEnd"}
                .Select(name => (ScaleTransform)Find<Border>(name).RenderTransform).ToArray();
            mascot = new IslandMascot(Find<ContentControl>("IslandMascot"));
            petDrag = new IslandPetDrag(window,ToggleManualTuck,ToggleDetails);
            placement = new IslandPlacement(window,savePosition,() => {
                RefreshPosition();
                if (!disposed && window.IsVisible && !window.IsMouseOver) collapse.Start();
            },ToggleDetails);
            window.MouseEnter += (sender,args) => { collapse.Stop(); if(!placement.Pressed) SetExpanded(true); };
            window.MouseLeave += (sender,args) => collapse.Start();
            window.Deactivated += (sender,args) => { if (!window.IsMouseOver) collapse.Start(); };
            window.PreviewKeyDown += (sender,args) =>
            {
                if (args.Key == Key.Escape)
                {
                    if (placement.Pressed) placement.Cancel();
                    else if (petDrag.Pressed) petDrag.Reset();
                    else SetExpanded(false);
                    args.Handled = true;
                }
                if (args.Key == Key.F5 && Keyboard.Modifiers==ModifierKeys.None)
                { args.Handled=true; if(!args.IsRepeat) settings(); }
            };
            window.SizeChanged += (sender,args) => Position();
            toggle.Click += (sender,args) => ToggleDetails();
            access.Click += async (sender,args) => await RequestAccess();
            clear.Click += (sender,args) => ClearNotifications();
            music.IsVisibleChanged += (sender,args) => AnimateMusicIcon();
            allNotices.Checked += (sender,args) => FilterNotifications(null);
            var menu=new ContextMenu();
            var settingsItem=new MenuItem { Header="灵动岛设置", Tag="\uE713", InputGestureText="F5" };
            settingsItem.Click+=(sender,args)=>{SetExpanded(false);settings();};
            menu.Items.Add(settingsItem);
            petDrag.Menu.Tag="\uE70E";
            menu.Items.Add(petDrag.Menu);
            var phoneItem = new MenuItem { Header = "手机投屏", Tag="\uE8EA" };
            phoneItem.Click += (sender,args) => OpenPhone();
            menu.Items.Add(phoneItem);
            var restoreItem = new MenuItem { Header = "复原位置", Tag="\uE777", ToolTip = "回到主屏幕顶部中央" };
            restoreItem.Click += (sender,args) => placement.Restore();
            menu.Items.Add(restoreItem);
            Find<Button>("OpenPhone").Click += (sender,args) => OpenPhone();
            PopupUi.ApplyMenu(menu);
            window.ContextMenu=menu;
            menu.Closed+=(sender,args)=>{ if(!disposed && !window.IsMouseOver) collapse.Start(); };
            Find<Button>("SystemNotifications").Click += (sender,args) => { SetExpanded(false); OpenNotifications(); };
            timeTick.Tick += (sender,args) => { UpdateClock(); UpdateForeground(); };
            notificationTick.Tick += async (sender,args) => await RefreshNotifications();
            taskbarNotices.Changed += UpdateCombinedNotifications;
            taskbarNotices.Received += ReadConversations;
            collapse.Tick += (sender,args) => {
                collapse.Stop();
                if (!window.IsMouseOver && !menu.IsOpen && !petDrag.Pressed && !placement.Pressed && !usb.KeepExpanded && !(window.IsActive && widgets.EditingTodo)) SetExpanded(false);
            };
            SystemParameters.StaticPropertyChanged += WorkAreaChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += DisplayChanged;
            window.DpiChanged += (sender,args) => {
                if (!placement.Pressed) DisplayChanged(sender,args);
            };
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        internal bool CanTrimWorkingSet(Window candidate)
        {
            return window == candidate && !window.IsMouseOver && details.Visibility != Visibility.Visible;
        }

        internal void ShowWidgetPreview()
        {
            if(!window.IsVisible) return;
            if(details.Visibility!=Visibility.Visible) widgetPreviewOpened=true;
            collapse.Stop();
            SetExpanded(true);
        }

        internal void EndWidgetPreview()
        {
            if(!widgetPreviewOpened) return;
            widgetPreviewOpened=false;
            if(!window.IsMouseOver && !usb.KeepExpanded) SetExpanded(false);
        }

        private void OpenPhone()
        {
            SetExpanded(false);
            if (showPhone != null) { showPhone(); return; }
            if (phone == null) phone = new AndroidPhoneWindow();
            phone.Show();
        }

        public void Apply(Preferences settings)
        {
            notificationPreferences = settings;
            if(placement.Anchor!=settings.IslandPosition)
            {
                placement.Apply(settings.IslandPosition);
                RefreshPosition();
            }
            musicCard.Apply(settings.IslandMusicTarget);
            mascot.Apply(settings.IslandMascot,settings.IslandMascotGif);
            if (settings.IslandManualTuck != petDrag.Manual)
            {
                petDrag.SetManual(settings.IslandManualTuck);
                if (window.IsVisible) UpdateForeground();
            }
            string nextCity = (settings.IslandCity ?? "").Trim();
            if (city != nextCity || widgets.Mode != settings.EffectiveWidget)
            {
                city = nextCity;
                CancelWeather();
                nextWeather = DateTime.MinValue;
                weatherCredit.Visibility = Visibility.Collapsed;
                weather.DataContext = city;
                weather.Text = city.Length == 0 ? "在设置中填写城市即可查看天气" : city;
            }
            if (settings.HideIsland)
            {
                if (!window.IsVisible) return;
                placement.Cancel();
                visibilityVersion++;
                CancelNoticeWork();
                timeTick.Stop();
                notificationTick.Stop();
                taskbarNotices.Stop();
                collapse.Stop();
                CancelWeather();
                noticePrompt.Stop();
                window.Hide();
                SetExpanded(false);
                return;
            }
            widgets.Apply(settings);
            if (!window.IsVisible)
            {
                UpdateForeground();
                Position();
                UpdateClock();
                noticePrompt.Start();
                window.Show();
                taskbarNotices.Start(window);
                timeTick.Start();
                notificationTick.Start();
                notificationStatus.Text = "正在读取 Windows 通知…";
                window.Dispatcher.BeginInvoke(new Action(async () => await RefreshNotifications()),DispatcherPriority.Background);
            }
            else if (details.Visibility == Visibility.Visible) RefreshWeather();
        }

        private void Position()
        {
            if(placement.Pressed || disposed) return;
            var area = placement.Anchor!=null ? placement.Area(placement.Display) :
                atEdge ? new Rect(0,0,SystemParameters.PrimaryScreenWidth,SystemParameters.PrimaryScreenHeight) : SystemParameters.WorkArea;
            window.MaxHeight = area.Height;
            double width = window.ActualWidth > 0 ? window.ActualWidth : glass.CompactWidth;
            double height = window.ActualHeight > 0 ? window.ActualHeight : 48;
            var point=placement.Anchor==null ?
                new Point(area.Left+Math.Max(0,(area.Width-width)/2),area.Top+(atEdge ? 0 : 8)) :
                placement.Anchor.Locate(area,new Size(width,height));
            window.Left=point.X;
            window.Top=point.Y;
        }

        private void RefreshPosition()
        {
            if(disposed) return;
            UpdateForeground();
            UpdateHeader();
            Position();
        }

        private void ToggleManualTuck()
        {
            bool manual = !petDrag.Manual;
            if (saveManualTuck != null && !saveManualTuck(manual)) return;
            petDrag.SetManual(manual);
            UpdateForeground();
            // The foreground app may already have tucked the island.
            if (manual && !usb.KeepExpanded) SetExpanded(false);
        }

        private void UpdateForeground()
        {
            if (petDrag.Pressed || placement.Pressed) return;
            bool next = petDrag.Manual || shouldTuckForForeground();
            if (next == atEdge) return;
            atEdge = next;
            if (atEdge && !usb.KeepExpanded) SetExpanded(false);
            UpdateHeader();
            Position();
        }

        private void UpdateHeader()
        {
            glass.SetState(atEdge,details.Visibility == Visibility.Visible,placement.Anchor);
        }

        private void DisplayChanged(object sender,EventArgs args)
        {
            window.Dispatcher.BeginInvoke(new Action(() => {
                if(disposed || placement.Pressed) return;
                placement.Apply(placement.Anchor);
                RefreshPosition();
            }));
        }

        private void WorkAreaChanged(object sender,PropertyChangedEventArgs args)
        {
            if (args.PropertyName == "WorkArea" || args.PropertyName == "PrimaryScreenWidth" || args.PropertyName == "PrimaryScreenHeight")
                DisplayChanged(sender,args);
            if (args.PropertyName == "ClientAreaAnimation")
                window.Dispatcher.BeginInvoke(new Action(() => { if (!disposed) AnimateMusicIcon(); }));
        }

        private void AnimateMusicIcon()
        {
            for (int i = 0; i < musicBars.Length; i++)
            {
                DoubleAnimation pulse = null;
                if (music.IsVisible && SystemParameters.ClientAreaAnimation)
                    pulse = new DoubleAnimation(0.43,1,TimeSpan.FromMilliseconds(340 + i * 53))
                    {
                        AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                        EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                    };
                musicBars[i].BeginAnimation(ScaleTransform.ScaleYProperty,pulse);
            }
        }

        private void UpdateClock()
        {
            var now = localNow();
            if (now.Ticks / TimeSpan.TicksPerMinute == displayedClock.Ticks / TimeSpan.TicksPerMinute) return;
            bool dayChanged = now.Date != displayedClock.Date;
            displayedClock = now;
            var locale = CultureInfo.GetCultureInfo("zh-CN");
            clockTime.Text = now.ToString("HH:mm",locale);
            if (!dayChanged) return;
            clock.Text = now.ToString("yyyy年M月d日",locale);
            date.Text = now.ToString("dddd",locale);
            noticeOpenStatus.Visibility = Visibility.Collapsed;
            UpdateCombinedNotifications();
        }

        private void ToggleDetails()
        {
            SetExpanded(details.Visibility != Visibility.Visible);
        }

        private void SetExpanded(bool expanded)
        {
            if (!expanded) petDrag.Reset();
            if ((details.Visibility == Visibility.Visible) == expanded) return;
            if (!expanded && usb.KeepExpanded) usb.CancelSelection();
            details.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            notificationTick.Interval = TimeSpan.FromSeconds(expanded ? 2 : 6);
            UpdateHeader();
            if (!expanded)
            {
                if (chatRead != null) chatRead.Cancel();
                return;
            }
            UpdateNoticeDot();
            RefreshWeather();
            ReadPendingChat();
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
                noticeHistory.RetainToasts(snapshot);
                windowsNotices = snapshot;
                UpdateCombinedNotifications();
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
            windowsNotices = new List<IslandNotice>();
            UpdateCombinedNotifications();
            access.Visibility = canRequest ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void SetUpdateNotice(Version version,DateTimeOffset? arrived,UpdateState state=UpdateState.Available,
            UpdateProgress transfer=null)
        {
            if(version==null || version<=AppUpdate.CurrentVersion || !arrived.HasValue || arrived.Value.LocalDateTime.Date!=localNow().Date)
            {
                if(updateNotice==null) return;
                updateNotice=null;
            }
            else
            {
                string summary="v"+version;
                if(state==UpdateState.Downloading && transfer!=null)
                    summary+="  ·  "+transfer.Amount+"  ·  "+transfer.Percent+"%";
                if(updateNotice!=null && updateNotice.UpdateVersion==version && updateNotice.Created==arrived.Value &&
                    updateNotice.UpdateState==state)
                {
                    // Progress changes only the visible text, never the unread state or the list position.
                    updateNotice.SetTransferSummary(summary);
                    return;
                }
                string title=state==UpdateState.Downloading ? "启格正在后台下载" :
                    state==UpdateState.Ready ? "启格更新已就绪" :
                    state==UpdateState.Failed ? "启格更新失败" : "启格有更新";
                updateNotice=new IslandNotice { UpdateVersion=version, UpdateState=state, Source="启格", Title=title,
                    Message=summary, Created=arrived.Value };
            }
            UpdateCombinedNotifications();
        }

        private void UpdateCombinedNotifications()
        {
            var today = localNow().Date;
            windowsNotices.RemoveAll(notice => notice.LocalDay != today);
            if(updateNotice!=null && updateNotice.LocalDay!=today) updateNotice=null;
            taskbarNotices.RetainDay(today);
            if (pendingChatAlert != null && pendingChatAlert.LocalDay != today)
            {
                pendingChatAlert = null;
                if (chatRead != null) chatRead.Cancel();
            }
            var combined=taskbarNotices.Merge(windowsNotices);
            if(updateNotice!=null) combined=combined.Concat(new[]{updateNotice}).OrderByDescending(notice=>notice.Created).ToList();
            UpdateNotifications(combined);
        }

        private void ReadConversations(IslandNotice alert)
        {
            if (alert.Source != "微信" || alert.TargetWindow == IntPtr.Zero || alert.LocalDay != localNow().Date) return;
            pendingChatAlert = alert;
            ReadPendingChat();
        }

        private async void ReadPendingChat()
        {
            var alert = pendingChatAlert;
            if (alert == null || alert.LocalDay != localNow().Date || inspectedAlert == alert.NoticeKey ||
                noticeHistory.IsRead(alert) || chatRead != null || noticeOpen != null ||
                disposed || !window.IsVisible || details.Visibility != Visibility.Visible) return;
            using (var request = new CancellationTokenSource())
            {
                chatRead = request;
                try
                {
                    var result = await IslandNoticeWorker.Run(alert,false,request.Token);
                    if (!request.IsCancellationRequested && !disposed)
                    {
                        inspectedAlert = alert.NoticeKey;
                        taskbarNotices.SetConversations(alert,result.Conversations);
                    }
                }
                finally { chatRead = null; }
            }
            ReadPendingChat();
        }

        private async void OpenNotice(object sender,RoutedEventArgs args)
        {
            var button = args.OriginalSource as Button;
            var item = button == null ? null : button.DataContext as IslandNotice;
            if (item == null || !item.CanOpen || item.LocalDay != localNow().Date) return;
            args.Handled = true;
            if (!current.Any(notice => notice.NoticeKey == item.NoticeKey && notice.Created == item.Created)) return;
            CancelNoticeWork();
            SetExpanded(false);
            noticeOpenStatus.Visibility = Visibility.Collapsed;
            if(item.UpdateVersion!=null)
            {
                if(button.Name=="BackgroundUpdate")
                {
                    if(item==updateNotice && item.CanDownload && downloadUpdate!=null) downloadUpdate();
                    return;
                }
                var updated=saveClearedThrough(item.SourceKey,item.Created.UtcDateTime.Ticks);
                if(updated!=null) notificationPreferences=updated;
                updateNotice=null;
                UpdateCombinedNotifications();
                if(openUpdate!=null) openUpdate();
                return;
            }
            using (var request = new CancellationTokenSource())
            {
                noticeOpen = request;
                try
                {
                    var result = await openNotice(item,request.Token);
                    if (disposed || request.IsCancellationRequested || item.LocalDay != localNow().Date) return;
                    if (result == IslandNoticeOpen.Conversation || result == IslandNoticeOpen.Application)
                    {
                        noticeHistory.MarkRead(item,noticeSnapshot);
                        UpdateNotifications(noticeSnapshot);
                        if (result == IslandNoticeOpen.Conversation || item.Conversation == null) return;
                    }
                    noticeOpenStatus.Text = result == IslandNoticeOpen.Application ? "已打开" + item.Source + "，请在应用中选择会话。" :
                        result == IslandNoticeOpen.TrayRequired ? "微信尚未恢复，请双击系统托盘中的微信图标。" :
                        result == IslandNoticeOpen.ForegroundDenied ? "请点击任务栏中的" + item.Source + "继续。" :
                        result == IslandNoticeOpen.TimedOut ? item.Source + "暂未响应，请从任务栏打开。" : "无法打开" + item.Source + "。";
                    noticeOpenStatus.Visibility = Visibility.Visible;
                }
                finally { if (noticeOpen == request) noticeOpen = null; }
            }
        }

        private void CancelNoticeWork()
        {
            if (chatRead != null) chatRead.Cancel();
            if (noticeOpen != null) noticeOpen.Cancel();
        }

        private void UpdateNotifications(List<IslandNotice> snapshot)
        {
            var today = localNow().Date;
            noticeSnapshot = snapshot.Where(notice => notice.LocalDay == today).ToList();
            current = noticeSnapshot.Where(notice => !notice.IsQigeMessage && !IslandBrowserSource.Matches(notice) && !noticeHistory.IsRead(notice) &&
                notice.Created.UtcDateTime.Ticks > notificationPreferences.IslandNoticeCutoff(notice)).ToList();
            noticePrompt.Observe(current);
            seen.IntersectWith(current.Select(notice => notice.NoticeKey));
            UpdateNoticeFilters();
            ShowNotifications();
        }

        private void UpdateNoticeFilters()
        {
            var sources = current.Where(notice=>!notice.IsUpdate).GroupBy(notice => notice.SourceKey).Select(group => group.First())
                .OrderBy(notice => notice.Source,StringComparer.CurrentCultureIgnoreCase).ThenBy(notice => notice.SourceKey).ToList();
            bool showFilters = sources.Count > 1 || (sources.Count == 1 && current.Any(notice=>notice.IsUpdate));
            noticeFilters.Visibility = showFilters ? Visibility.Visible : Visibility.Collapsed;
            if (filter != null && (!showFilters || !sources.Any(source => source.SourceKey == filter))) filter = null;
            allNotices.IsChecked = filter == null;
            if (sources.Count == noticeCategories.Children.Count && sources.Zip(noticeCategories.Children.Cast<RadioButton>(),
                (source,button) => source.SourceKey == (string)button.Tag && source.Source == (string)button.ToolTip).All(same => same)) return;

            noticeCategories.Children.Clear();
            foreach (var source in sources)
            {
                var button = new RadioButton
                {
                    Tag = source.SourceKey, ToolTip = source.Source, GroupName = allNotices.GroupName,
                    Style = allNotices.Style, MaxWidth = 162, IsChecked = source.SourceKey == filter,
                    Content = new TextBlock { Text = source.Source, TextTrimming = TextTrimming.CharacterEllipsis }
                };
                AutomationProperties.SetName(button,source.Source);
                button.Checked += (sender,args) => FilterNotifications((string)button.Tag);
                noticeCategories.Children.Add(button);
            }
        }

        private void FilterNotifications(string source)
        {
            if (source == filter) return;
            filter = source;
            ShowNotifications();
            Find<ScrollViewer>("NoticeScroll").ScrollToTop();
        }

        private IEnumerable<IslandNotice> FilteredNotices()
        {
            return filter == null ? current : current.Where(notice => !notice.IsUpdate && notice.SourceKey == filter);
        }

        private void ShowNotifications()
        {
            var filtered = FilteredNotices();
            var snapshot = filtered.Take(NoticePreviewLimit).ToList();
            int total = snapshot.Count < NoticePreviewLimit ? snapshot.Count : filtered.Count();
            noticeCount.Text = total.ToString();
            noticeCount.ToolTip = total > NoticePreviewLimit ? "共 " + total + " 条，显示最近 " + NoticePreviewLimit + " 条" : null;
            if (visible.Count != snapshot.Count || visible.Zip(snapshot,(old,next) => old.NoticeKey == next.NoticeKey &&
                old.Title == next.Title && old.Message == next.Message && old.Conversation == next.Conversation &&
                old.SourceKey == next.SourceKey && old.Source == next.Source && old.Created == next.Created &&
                old.TargetWindow == next.TargetWindow && old.TargetExecutable == next.TargetExecutable).Any(equal => !equal))
            {
                // Share the launcher's lazy icon loader across rows from the same app.
                // Keep only the displayed page, with no permanent notification icon cache.
                var icons = new Dictionary<string,Row>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in visible)
                    if (item.IconRow != null) icons[item.IconRow.Entry.Target] = item.IconRow;
                foreach (var item in snapshot)
                {
                    string target = item.IconTarget;
                    if (target == null) continue;
                    Row icon;
                    if (!icons.TryGetValue(target,out icon))
                        icons[target] = icon = new Row { Entry = new AppEntry { Target = target } };
                    item.IconRow = icon;
                }
                visible = snapshot;
                notices.ItemsSource = snapshot;
            }
            string title = filter == null || snapshot.Count == 0 ? null : snapshot[0].Source;
            clear.Content = title == null ? "一键清除" : "清除此类";
            string clearLabel = title == null ? "清除所有灵动岛通知" : "清除 " + title + " 通知";
            clear.ToolTip = clearLabel;
            AutomationProperties.SetName(clear,clearLabel);
            clear.IsEnabled = visible.Count > 0;
            notificationStatus.Text = noticeError ?? "暂无通知";
            notificationStatus.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateNoticeDot();
        }

        private void ClearNotifications()
        {
            if (visible.Count == 0) return;
            long cutoff = Math.Max(DateTime.UtcNow.Ticks,FilteredNotices().Max(notice => notice.Created.UtcDateTime.Ticks));
            var updated = saveClearedThrough(filter,cutoff);
            if (updated == null) return;
            notificationPreferences = updated;
            UpdateNotifications(noticeSnapshot);
        }

        private void UpdateNoticeDot()
        {
            if (details.Visibility == Visibility.Visible) seen.UnionWith(FilteredNotices().Select(notice => notice.NoticeKey));
            bool unread = current.Any(notice => !seen.Contains(notice.NoticeKey));
            dot.Visibility = unread ? Visibility.Visible : Visibility.Hidden;
            edgeDot.Visibility = dot.Visibility;
            AutomationProperties.SetHelpText(toggle,unread ? "有新通知" : "暂无新通知");
        }

        private async void RefreshWeather()
        {
            if (widgets.Mode != IslandWidget.Weather || String.IsNullOrEmpty(city) || weatherRequest != null || DateTime.UtcNow < nextWeather) return;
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

        private bool ShouldTuckForForeground()
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero || foreground == GetShellWindow()) return false;
            uint owner;
            GetWindowThreadProcessId(foreground,out owner);
            if (owner == 0 || owner == GetCurrentProcessId()) return false;
            var name = new StringBuilder(32);
            GetClassName(foreground,name,name.Capacity);
            string kind = name.ToString();
            if(kind=="Progman" || kind=="WorkerW" || kind=="Shell_TrayWnd" || kind=="Shell_SecondaryTrayWnd") return false;
            var bounds=placement.Display.Bounds;
            return ShouldTuckOnScreen(foreground,new NativePoint { X=bounds.Left,Y=bounds.Top },true);
        }

        internal static bool ShouldTuckOnPrimaryScreen(IntPtr handle,bool includeMaximized = true)
        {
            return ShouldTuckOnScreen(handle,new NativePoint(),includeMaximized);
        }

        private static bool ShouldTuckOnScreen(IntPtr handle,NativePoint location,bool includeMaximized)
        {
            if (!IsWindowVisible(handle) || IsIconic(handle)) return false;

            // A maximized browser can place its toolbar directly under the island.
            var monitor = MonitorFromPoint(location,0);
            if (monitor == IntPtr.Zero) return false;
            if (includeMaximized && IsZoomed(handle) && MonitorFromWindow(handle,0) == monitor) return true;

            const int GwlStyle = -16, WsCaption = 0x00C00000;
            if ((GetWindowLong(handle,GwlStyle) & WsCaption) == WsCaption) return false;

            const int DwmwaExtendedFrameBounds = 9;
            NativeRect bounds;
            if (DwmGetWindowAttribute(handle,DwmwaExtendedFrameBounds,out bounds,Marshal.SizeOf(typeof(NativeRect))) != 0) return false;

            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(monitor,ref info)) return false;
            var screen = info.Monitor;
            return bounds.Left <= screen.Left && bounds.Top <= screen.Top && bounds.Right >= screen.Right && bounds.Bottom >= screen.Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X,Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left,Top,Right,Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor,WorkArea;
            public uint Flags;
        }

        public void Dispose()
        {
            disposed = true;
            CancelNoticeWork();
            noticePrompt.Stop();
            if (phone != null) phone.Dispose();
            usb.Dispose();
            widgets.Dispose();
            musicCard.Dispose();
            CancelWeather();
            timeTick.Stop();
            notificationTick.Stop();
            taskbarNotices.Stop();
            collapse.Stop();
            SystemParameters.StaticPropertyChanged -= WorkAreaChanged;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            placement.Cancel();
            petDrag.Reset();
            mascot.Dispose();
            glass.Dispose();
            window.Close();
        }

        [DllImport("user32.dll",EntryPoint="keybd_event")]
        private static extern void KeyEvent(byte key,byte scan,uint flags,UIntPtr extra);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int size);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr window,int index);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(NativePoint point,uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
        [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out NativeRect bounds,int size);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    }
}
