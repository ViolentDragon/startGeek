using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PanelCommand = Qige.PanelEngine.Command;
using ButtonAction = Qige.ControlBindings.Command;
using PanelFocus = Qige.PanelEngine.Focus;
using SettingsAction = Qige.SettingsEngine.Action;

namespace Qige
{
    public sealed class Row : INotifyPropertyChanged
    {
        public AppEntry Entry { get; set; }
        internal void RefreshEntry()
        {
            searchText = null;
            fileNames = null;
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs("Entry"));
        }
        private bool saved;
        public bool Saved
        {
            get { return saved; }
            set
            {
                if(saved==value) return;
                saved=value;
                if(PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs("Saved"));
            }
        }
        public string Name { get { return Entry.Name; } }
        public string Detail { get { return Entry.Detail; } }
        // Keep the filename visible when the library column has to elide a long directory.
        private int FileStart
        {
            get { return Entry.IsShellApp ? Detail.Length : Math.Max(Detail.LastIndexOf('\\'), Detail.LastIndexOf('/')) + 1; }
        }
        public string FileLeaf { get { return Detail.Substring(FileStart); } }
        public string LocationPrefix { get { return Detail.Substring(0, FileStart); } }
        public string IconHint { get { return state==null || state.Status==null ? Detail : state.Status + Environment.NewLine + Detail; } }
        internal int SortInitial { get; set; }
        private string searchText;
        internal string SearchText { get { return searchText ?? (searchText = Entry.SearchText); } }
        private string[] fileNames;
        internal string[] SearchFileNames
        {
            get
            {
                if(fileNames!=null) return fileNames;
                var values=Entry.SearchFileNames();
                // Native indexes already retain these strings in a single packed buffer.
                if(CatalogSearch.Native==null) fileNames=values;
                return values;
            }
            set { fileNames = value; }
        }
        public string Label { get { return Saved ? (String.IsNullOrEmpty(Entry.Category) ? "已收纳" : Entry.Category) : "全盘结果"; } }
        public string ActionLabel { get { return Saved ? "编辑软件" : "收纳此软件"; } }
        public string ActionGlyph { get { return Saved ? "\uE712" : "\uE710"; } }
        // Only realized tiles and the active context menu need command objects.
        internal Launcher Owner { private get; set; }
        private sealed class TileState
        {
            internal ICommand Edit,Open,Reveal;
            internal bool Loading;
            internal string Status;
            internal DateTime Retry;
            internal WeakReference<BitmapSource> Cached;
        }
        private TileState state;
        private TileState Tile {get{return state ?? (state=new TileState());}}
        public ICommand Action { get { return Owner == null ? null : Tile.Edit ?? (Tile.Edit = new ClickCommand(() => Owner.EditOrAdd(this))); } }
        public ICommand Open { get { return Owner == null ? null : Tile.Open ?? (Tile.Open = new ClickCommand(() => Owner.Launch(this))); } }
        public ICommand RevealFile { get { return Owner == null ? null : Tile.Reveal ?? (Tile.Reveal = new ClickCommand(() => Owner.RevealFile(Entry))); } }
        public bool HasFile { get { return !Entry.IsShellApp; } }
        private BitmapSource CachedIcon
        {
            get
            {
                BitmapSource image;
                return state!=null && state.Cached!=null && state.Cached.TryGetTarget(out image) ? image : null;
            }
        }
        public BitmapSource Icon
        {
            get
            {
                var image = CachedIcon;
                if (image != null) return image;
                if (state==null || (!state.Loading && DateTime.UtcNow>=state.Retry)) Fetch();
                return CachedIcon;
            }
        }
        public bool LightIcon { get { return IconContrast.NeedsBackdrop(CachedIcon); } }
        public Visibility Placeholder { get { return CachedIcon == null ? Visibility.Visible : Visibility.Hidden; } }
        public event PropertyChangedEventHandler PropertyChanged;
        internal void RetryUnavailableIcon()
        {
            if (state!=null && state.Status!=null && !state.Loading && DateTime.UtcNow>=state.Retry) Fetch();
        }
        private async void Fetch()
        {
            var tile=Tile;
            tile.Loading=true;
            Discovery.IconResult result;
            try { result=await Discovery.LoadRowIcon(Entry); }
            catch(Exception) { result=new Discovery.IconResult(); }
            var image=result.Image;
            if (image == null)
            {
                tile.Status = result.Missing ? "原路径不可用，请从新位置重新添加软件。" : "暂未取得软件图标，可在「编辑软件」中选择图标。";
                tile.Retry = DateTime.UtcNow.AddSeconds(10);
            }
            else
            {
                tile.Status = null;
                tile.Cached = new WeakReference<BitmapSource>(image);
            }
            tile.Loading=false;
            if (PropertyChanged != null)
            {
                PropertyChanged(this,new PropertyChangedEventArgs("IconHint"));
                if (image == null) return;
                PropertyChanged(this,new PropertyChangedEventArgs("Icon"));
                PropertyChanged(this,new PropertyChangedEventArgs("LightIcon"));
                PropertyChanged(this,new PropertyChangedEventArgs("Placeholder"));
                GC.KeepAlive(image);
            }
        }
    }
    internal class ClickCommand : ICommand
    {
        private readonly Action action;
        public ClickCommand(Action callback) { action = callback; }
        public event EventHandler CanExecuteChanged { add {} remove {} }
        public bool CanExecute(object parameter) { return true; }
        public void Execute(object parameter) { action(); }
    }
    public class CategoryItem
    {
        public string Key { get; set; }
        public string Name { get; set; }
        public int Count { get; set; }
        public bool VerticalText { get { return Name != null && Name.Any(c => c >= '\u2E80' && c <= '\u9FFF'); } }
        public override string ToString() { return Name; }
    }

    internal sealed class Launcher : IDisposable
    {
        private const string WindowsMusicTarget = "mswindowsmusic:";
        private Window main;
        private Window firstPanel;
        private Task<ImageSource> firstWallpaper;
        public Window Main { get { return main ?? CreatePanel(); } }
        private readonly LibraryStore store;
        private readonly string dataDirectory;
        private LibraryData data;
        private Everything everything;
        private TextBox search;
        private ListBox results;
        private TileReorder tileReorder;
        private Grid tileArea;
        private ScrollBar tileScroll;
        private AlphabetBar tileAlphabet;
        private ImageSource defaultBackdrop;
        private LabelContrast labelContrast;
        private ImageSource DefaultWallpaper { get { return defaultBackdrop ?? (defaultBackdrop = DefaultBackdrop.Load()); } }
        private Window settingsWindow;
        private AboutSettings activeAboutEditor;
        private UpdateReminder updateReminder;
        private BackgroundUpdate backgroundUpdate;
        private Func<Preferences> visualSettings;
        private Action finishVisualPreview;
        private DockSettingsEditor activeDockEditor;
        private Action completeSettings;
        private Preferences CurrentVisualSettings { get { return visualSettings==null ? data.Settings : visualSettings(); } }
        private DesktopIsland island;
        private MessageReminders messageReminders;
        private readonly CalendarSchedules schedules;
        private DesktopDock dock;
        private DesktopTopBar topBar;
        private TopBarSettings activeBarEditor;
        private readonly WindowsTaskbar taskbar=new WindowsTaskbar();
        private readonly DockWindowAnimations dockAnimations=new DockWindowAnimations();
        private bool dockStarted;
        private AndroidPhoneUsbWatcher usbPhoneWatcher;
        private readonly AndroidPhoneTools phoneTools = new AndroidPhoneTools();
        private AndroidPhoneWindow phone;
        private bool islandStarted;
        private Window Owner { get { return settingsWindow ?? Main; } }
        private readonly DispatcherTimer debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        private readonly DispatcherTimer checkIndex = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        // Reuse the visual tree and decoded icons during a sequence of launches.
        private readonly DispatcherTimer releasePanel = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(30) };
        private readonly Stopwatch lastIdleTrim = new Stopwatch();
        private TrayService tray;
        private readonly WindowEvents hotkeySource;
        private readonly ILoginTask loginTask;
        private int keyId = 7270, revision;
        private bool hotkey, searching, composing, exiting, available, disposed;
        private bool resettingSearch, hasIndexQuery;
        private bool warnedAboutLibrary;
        private string group;
        private bool buildingTabs, releasingPanel;
        private Rect panelBounds = Rect.Empty;
        private bool autoShowTabs;
        private Action emptyAction;
        private List<Row> matches = new List<Row>();
        private List<Row> unfilteredMatches;
        private string unfilteredSummary;
        private List<Row> libraryRows = new List<Row>();
        private CatalogSearch panelSearch,librarySearch;
        private List<Row> panelRows = new List<Row>();
        private List<Row> newRows = new List<Row>();
        private readonly ObservableCollection<Row> visibleTiles = new ObservableCollection<Row>();
        private readonly HashSet<Row> wantedTiles = new HashSet<Row>();
        private int columns = 6, visibleRows = 4, topRow;
        private bool updatingScroll;
        private Point? pointerAtLastKey;
        // Deserialize and resolve shortcuts on one STA, in parallel with WPF
        // and the tray initialization. The live library has one owner after Read.
        internal sealed class OpenLibrary
        {
            internal readonly LibraryStore Store;
            private readonly Task pending;
            private LibraryData loaded;
            private AppearanceSettings initialAppearance;
            internal OpenLibrary(string directory)
            {
                Store=new LibraryStore(directory);
                pending=DesktopShell.RunAsync(()=>{
                    loaded=Store.Load();
                    initialAppearance=loaded.Settings.Appearance;
                });
            }
            internal Task<ImageSource> PrepareWallpaper()
            {
                // The library worker never waits for an image or the UI. Only
                // the foreground startup path schedules this continuation.
                return pending.ContinueWith<ImageSource>(t=>{
                    var appearance=initialAppearance ?? AppearanceSettings.Default();
                    initialAppearance=null;
                    if(t.IsFaulted || appearance.Opacity<=0) return null;
                    return appearance.Wallpaper() ?? DefaultBackdrop.Load();
                },TaskScheduler.Default);
            }
            internal LibraryData Read()
            {
                pending.GetAwaiter().GetResult();
                var data=loaded;
                loaded=null;
                return data;
            }
        }

        public Launcher(string directory, EarlyHotkey early = null, ILoginTask loginTask = null)
            : this(directory,early,loginTask,new OpenLibrary(directory)) { }

        internal Launcher(string directory, EarlyHotkey early, ILoginTask loginTask,OpenLibrary opening,bool foreground=false)
        {
            this.loginTask = loginTask;
            dataDirectory = directory;
            schedules=new CalendarSchedules(directory);
            store = opening.Store;
            // Load panel resources while the STA reads the library.
            try
            {
                if(foreground)
                {
                    firstWallpaper=opening.PrepareWallpaper();
                    firstPanel=Views.Load<Window>("Main.xaml");
                }
                data=opening.Read();
            }
            catch
            {
                if(firstPanel!=null) firstPanel.Close();
                throw;
            }
            group = data.Settings.DisplayCategory;
            hotkeySource = new WindowEvents("Qige.Hotkey");
            hotkeySource.AddHook(Messages);
            if (early != null) early.ReleaseBinding();
            hotkey = BindHotkey(keyId, data.Settings);
            if(foreground)
            {
                // A manual launch renders first. Login still creates its only visible entry immediately.
                hotkeySource.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(()=>{
                    if(disposed || exiting) return;
                    SetupTray();
                }));
            }
            else SetupTray();
            debounce.Tick += (s,e) => { debounce.Stop(); Refresh(); };
            checkIndex.Tick += (s,e) => { if (UpdateIndex()) QueueSearch(); };
            releasePanel.Tick += (s,e) => ReleasePanel();
        }
        private Window CreatePanel()
        {
            // Sort a large, fresh library while the UI thread constructs the
            // panel. Only newly created data rows cross the thread boundary.
            var entries=data.Entries;
            var prepared=entries.Count>=512 && libraryRows.Count==0 ? Task.Run(()=>{
                var rows=entries.ConvertAll(entry=>MakeRow(entry,true));
                return Tuple.Create(rows,SortRows(rows));
            }) : null;
            var appearance=CurrentVisualSettings.Appearance ?? AppearanceSettings.Default();
            // Decode only when there is a panel to display. All decoders return
            // frozen sources. Never retain a full-size preload on a tray login.
            var wallpaper=appearance.Opacity>0 ? firstWallpaper ?? Task.Run(()=>appearance.Wallpaper() ?? DefaultWallpaper) : null;
            firstWallpaper=null;
            main = firstPanel ?? Views.Load<Window>("Main.xaml");
            firstPanel=null;
            labelContrast = new LabelContrast(Get<ListBox>("Results"), Get<Grid>("PanelBackdrop"), main);
            if (panelBounds.IsEmpty)
            {
                Main.Width = Math.Min(Main.Width, Math.Max(Main.MinWidth, SystemParameters.WorkArea.Width - 36));
                Main.Height = Math.Min(Main.Height, Math.Max(Main.MinHeight, SystemParameters.WorkArea.Height - 36));
            }
            else
            {
                Main.WindowStartupLocation = WindowStartupLocation.Manual;
                Main.Left = panelBounds.Left; Main.Top = panelBounds.Top;
                Main.Width = panelBounds.Width; Main.Height = panelBounds.Height;
            }
            search = Get<TextBox>("Search"); results = Get<ListBox>("Results");
            tileArea = Get<Grid>("TileArea");
            ApplyPanelAppearance(appearance,wallpaper==null ? null : wallpaper.GetAwaiter().GetResult());
            // Estimate the first page before creating item containers. The actual
            // SizeChanged event corrects DPI rounding and any shell size changes.
            double insets=2*Get<RowDefinition>("ToolbarRow").Height.Value+4;
            var firstPage=MeasureTiles(Main.Width-insets,Main.Height-insets);
            columns=firstPage.Columns;
            visibleRows=firstPage.Rows;
            var tileMenu = (ContextMenu)Main.Resources["TileMenu"];
            tileMenu.Items.Add(new MenuItem { Header = "设置", Tag="\uE713", InputGestureText = "F5", Command = new ClickCommand(Settings) });
            PopupUi.OnFirstMenu(results,tileMenu,null);
            tileMenu.Opened += (s,e) => PopulateGroupMenu(tileMenu);
            var dockPin = tileMenu.Items.OfType<MenuItem>().Single(item => item.Name == "DockPin");
            dockPin.Click += (s,e) =>
            {
                var tile = tileMenu.PlacementTarget as FrameworkElement;
                var row = tile == null ? null : tile.DataContext as Row;
                if (row == null) return;
                if (DockPinIndex(row.Entry.Target) >= 0) EditDockPin(row.Entry.Target,0);
                else PinDock(row.Entry);
            };
            results.Tag = columns;
            tileArea.Tag = visibleRows;
            tileReorder = new TileReorder(results, tileArea, () => CanReorderTiles, MoveTile, direction =>
            {
                int next = topRow + direction;
                if (next < 0 || next > LastTopRow) return false;
                ScrollTiles(next, next * columns);
                return true;
            });
            tileScroll = Get<ScrollBar>("TileScroll");
            tileScroll.ValueChanged += (sender, args) =>
            {
                if (!updatingScroll) ScrollTiles((int)Math.Round(args.NewValue), topRow * columns + Math.Max(0, results.SelectedIndex));
            };
            Main.SourceInitialized += (s,e) => HwndSource.FromHwnd(new WindowInteropHelper((Window)s).Handle).AddHook(Messages);
            Main.StateChanged += (s,e) =>
            {
                var panel=(Window)s;
                if (panel.WindowState==WindowState.Minimized && panel.IsVisible) panel.Hide();
            };
            // System close (Alt+F4) exits. The panel's × only hides it, and idle cleanup releases it later.
            Main.Closed += (s,e) => { if (!exiting && !releasingPanel) ExitLauncher(); };
            Main.IsVisibleChanged += PanelVisibilityChanged;
            Main.Loaded += (s,e) => { search.Focus(); if (store.Warning != null && !warnedAboutLibrary) { warnedAboutLibrary = true; Notify(store.Warning); } };
            Main.PreviewKeyDown += OnKey;
            TextCompositionManager.AddPreviewTextInputStartHandler(search, (s,e) => { composing = true; RevealSearch(); });
            TextCompositionManager.AddPreviewTextInputUpdateHandler(search, (s,e) => { composing = true; RevealSearch(); });
            Main.PreviewTextInput += (s,e) =>
            {
                composing = false;
                if (!String.IsNullOrEmpty(e.Text) && !e.Text.Any(Char.IsControl))
                {
                    RevealSearch();
                    if (!search.IsKeyboardFocusWithin)
                    {
                        search.Focus(); search.SelectedText = e.Text; search.Select(search.SelectionStart + search.SelectionLength, 0); e.Handled = true;
                    }
                }
                else DispatcherAfterComposition();
            };
            AttachFileDrops(Main, (paths, sourceElement) =>
            {
                var groupTabs = Get<ListBox>("Groups");
                var tab = sourceElement == null ? null : ItemsControl.ContainerFromElement(groupTabs,sourceElement) as ListBoxItem;
                var destination = tab == null ? null : tab.Content as CategoryItem;
                ImportFiles(paths, destination == null ? null : destination.Key);
            });
            Main.AddHandler(Button.ClickEvent,new RoutedEventHandler(PanelButton));
            tileArea.SizeChanged += (sender, args) => LayoutTiles();
            Main.MouseLeftButtonDown += (sender, args) =>
            {
                var hit = args.OriginalSource as Visual;
                var bar = Get<Grid>("SearchBar");
                if (hit != null && hit != bar && !bar.IsAncestorOf(hit)) LeaveQueryEditor();
            };
            results.PreviewMouseMove += (sender, args) =>
            {
                if (args.LeftButton != MouseButtonState.Released || args.RightButton != MouseButtonState.Released) return;
                // A layout update can send another move at the same spot after a key press.
                if (pointerAtLastKey.HasValue && args.GetPosition(Main) == pointerAtLastKey.Value) return;
                pointerAtLastKey = null;
                var tile = ItemsControl.ContainerFromElement(results, args.OriginalSource as DependencyObject) as ListBoxItem;
                if (tile != null && !tile.IsSelected) tile.IsSelected = true;
                LeaveQueryEditor();
            };
            Get<Grid>("TileViewport").PreviewMouseWheel += (sender, args) =>
            {
                if (LastTopRow == 0 || args.Delta == 0) return;
                int scrollLines = SystemParameters.WheelScrollLines;
                int step = scrollLines < 0 ? visibleRows : Math.Max(1, scrollLines);
                int row = topRow + (args.Delta < 0 ? step : -step);
                ScrollTiles(row, topRow * columns + Math.Max(0, results.SelectedIndex));
                args.Handled = true;
            };
            Get<RadioButton>("LibraryScope").Checked += (s,e) => ScopeChanged();
            Get<RadioButton>("EverythingScope").Checked += (s,e) => ScopeChanged();
            search.TextChanged += (s,e) =>
            {
                if (resettingSearch) return;
                if(search.Text.Length > 0) RevealSearch();
                else if(!composing) SetSearchVisible(false);
                QueueSearch();
            };
            search.GotKeyboardFocus += (s,e) => Get<Border>("SearchFrame").BorderBrush = (Brush)Main.Resources["Accent"];
            search.LostKeyboardFocus += (s,e) => Get<Border>("SearchFrame").BorderBrush = (Brush)Main.Resources["Stroke"];
            var tabs = Get<ListBox>("Groups");
            tabs.PreviewMouseWheel += (s,e) =>
            {
                var scroll = tabs.Template.FindName("GroupScroll", tabs) as ScrollViewer;
                if (scroll == null || scroll.ScrollableWidth <= 0) return;
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
                e.Handled = true;
            };
            tabs.PreviewMouseLeftButtonDown += (s,e) =>
            {
                var tab = ItemsControl.ContainerFromElement(tabs, e.OriginalSource as DependencyObject) as ListBoxItem;
                if (tab == null || !tab.IsSelected) return;
                e.Handled = true;
                ClearGroupFilter();
            };
            tabs.SelectionChanged += (s,e) =>
            {
                var item = Get<ListBox>("Groups").SelectedItem as CategoryItem;
                if(buildingTabs || item == null) return;
                group = item.Key; QueueSearch(); search.Focus();
            };
            if(prepared!=null && entries==data.Entries)
            {
                var index=prepared.GetAwaiter().GetResult();
                InstallIndex(index.Item1,index.Item2);
            }
            else IndexLibrary();
            RebuildGroups();
            ResetSearch();
            return main;
        }

        private void PanelVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            releasePanel.Stop();
            UpdateIndexPolling();
            if ((bool)args.NewValue) return;
            revision++;
            debounce.Stop();
            if (!exiting && !releasingPanel) releasePanel.Start();
        }

        private bool DesktopIdle()
        {
            if (settingsWindow != null || Mouse.Captured != null) return false;
            foreach (Window window in Application.Current.Windows)
            {
                if (!window.IsVisible) continue;
                if (island != null && island.CanTrimWorkingSet(window)) continue;
                if (messageReminders != null && messageReminders.Owns(window)) continue;
                if (dock != null && dock.CanTrimWorkingSet(window)) continue;
                if (topBar != null && topBar.CanTrimWorkingSet(window)) continue;
                return false;
            }
            return true;
        }

        private async void ReleasePanel()
        {
            releasePanel.Stop();
            if (disposed || exiting || main == null || main.IsVisible) return;
            if (!DesktopIdle()) { releasePanel.Start(); return; }
            CloseHiddenPanel();
            // Let queued WPF layout and rendering callbacks drop the old window first.
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if(disposed || exiting || main!=null || !DesktopIdle()) return;
            GC.Collect(GC.MaxGeneration,GCCollectionMode.Forced,false);
            // Only after a real panel close, never on a periodic timer. Do not repeatedly
            // page out the code used by the Dock when a user is switching between apps.
            if(lastIdleTrim.IsRunning && lastIdleTrim.Elapsed<TimeSpan.FromMinutes(5)) return;
            await Task.Delay(1200);
            if(disposed || exiting || main!=null || launching.Count!=0 || !DesktopIdle() ||
                (backgroundUpdate!=null && backgroundUpdate.State==UpdateState.Downloading)) return;
            lastIdleTrim.Restart();
            K32EmptyWorkingSet(GetCurrentProcess());
        }

        private void CloseHiddenPanel()
        {
            panelBounds = main.RestoreBounds;
            revision++;
            debounce.Stop();
            if (everything != null) { everything.Dispose(); everything = null; }
            Get<Border>("WallpaperLayer").Background = null;
            results.ItemsSource = null;
            visibleTiles.Clear();
            if (ReferenceEquals(Application.Current.MainWindow, main)) Application.Current.MainWindow = null;
            releasingPanel = true;
            try { main.Close(); }
            finally { releasingPanel = false; }
            main = null;
            labelContrast = null;
            initials=null;
            letterMatches=null;
            search = null; results = null; tileArea = null; tileReorder = null;
            tileScroll = null; tileAlphabet = null;
            emptyAction = null;
            ReleaseLibraryRows();
        }
        private void ReleaseLibraryRows()
        {
            defaultBackdrop = null;
            libraryRows=new List<Row>(); panelRows=new List<Row>();
            panelSearch=librarySearch=null;
            newRows=new List<Row>(); matches=new List<Row>();
            unfilteredMatches = null; unfilteredSummary = null;
        }
        private T Get<T>(string name) where T:class { return (T)Main.FindName(name); }
        private void PanelButton(object sender,RoutedEventArgs args)
        {
            var source=args.OriginalSource as Button;
            if(source==null || !source.IsEnabled || sender!=main || source.Name.Length==0 || main.FindName(source.Name)!=source) return;
            switch(ControlBindings.Button(ControlBindings.Surface.Panel,source.Name,0))
            {
                case ButtonAction.SettingsButton: Settings();break;
                case ButtonAction.CloseButton: main.Hide();break;
                case ButtonAction.PrevPage: TurnPage(-1);break;
                case ButtonAction.NextPage: TurnPage(1);break;
                case ButtonAction.EmptyAction: if(emptyAction!=null) emptyAction();break;
                case ButtonAction.ClearButton: search.Clear();search.Focus();break;
            }
        }
        private bool Global { get { return searching && Get<RadioButton>("EverythingScope").IsChecked == true; } }
        private void ClearGroupFilter()
        {
            group = null;
            Get<ListBox>("Groups").SelectedItem = null;
            QueueSearch();
            search.Focus();
        }
        private void ScopeChanged()
        {
            UpdateTabs();
            Get<TextBlock>("SearchHint").Text = Get<RadioButton>("EverythingScope").IsChecked == true ? "输入文件名，在 Everything 索引中搜索" : "搜索软件名称或入口文件名";
            if (!resettingSearch) { QueueSearch(); search.Focus(); }
        }
        private void RevealSearch()
        {
            if (searching) return;
            SetSearchVisible(true);
        }
        private void SetSearchVisible(bool visible)
        {
            searching = visible;
            var bar = Get<Grid>("SearchBar");
            // Keep the editor in the visual tree so the first keystroke and IME pre-edit both reach it.
            bar.Opacity = visible ? 1 : 0;
            bar.IsHitTestVisible = visible;
            search.IsTabStop = visible;
            Get<DockPanel>("SearchStatus").Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            Get<RadioButton>("LibraryScope").IsTabStop = visible;
            Get<RadioButton>("EverythingScope").IsTabStop = visible;
            UpdateTabs();
        }
        private void DispatcherAfterComposition()
        {
            var panel = main;
            panel.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (main == panel && !composing && search.Text.Length == 0) { SetSearchVisible(false); QueueSearch(); }
            }));
        }
        private void ResetSearch()
        {
            if(main==null) return;
            resettingSearch = true;
            try
            {
                composing = false;
                search.Clear();
                Get<RadioButton>(data.Settings.SearchEntireIndex ? "EverythingScope" : "LibraryScope").IsChecked = true;
                SetSearchVisible(false);
            }
            finally { resettingSearch = false; }
            QueueSearch();
        }
        private void QueueSearch()
        {
            if(main==null) return;
            revision++; debounce.Stop();
            UpdateIndexPolling();
            bool empty = search.Text.Length == 0;
            Get<TextBlock>("SearchHint").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("ClearButton").Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            bool continuingIndexQuery = hasIndexQuery;
            hasIndexQuery = Global && !empty;
            if (hasIndexQuery)
            {
                ShowRows(new List<Row>(), "搜索中…");
                if (continuingIndexQuery) { debounce.Start(); return; }
            }
            Refresh();
        }
        private List<CategoryItem> Groups()
        {
            var groups = new List<CategoryItem>();
            var byName = new Dictionary<string,CategoryItem>(StringComparer.CurrentCultureIgnoreCase);
            foreach(var entry in data.Entries)
            {
                if(entry.AllOnly) continue;
                string key=entry.Category ?? "";
                CategoryItem groupItem;
                if(!byName.TryGetValue(key,out groupItem))
                    byName.Add(key,groupItem=new CategoryItem {Key=key,Name=key=="" ? "未分类" : key});
                groupItem.Count++;
            }
            if (data.CategoryOrder != null)
            {
                foreach (var key in data.CategoryOrder.Distinct(StringComparer.CurrentCultureIgnoreCase))
                {
                    CategoryItem item;
                    if (key == null) continue;
                    if (byName.TryGetValue(key, out item))
                    {
                        if (item.Count > 0) groups.Add(item);
                        byName.Remove(key);
                    }
                    else if (!String.IsNullOrWhiteSpace(key))
                        groups.Add(new CategoryItem { Key = key, Name = key });
                }
            }
            groups.AddRange(byName.Values.Where(item => item.Count > 0).OrderBy(item => item.Key, StringComparer.CurrentCultureIgnoreCase));
            return groups;
        }
        private void RebuildGroups()
        {
            if(main==null) return;
            var tabs = Get<ListBox>("Groups");
            var groups = Groups();
            autoShowTabs = groups.Any(item => !String.IsNullOrEmpty(item.Key));
            buildingTabs = true;
            try
            {
                tabs.ItemsSource = groups;
                var selected = groups.FirstOrDefault(g => String.Equals(g.Key,group,StringComparison.CurrentCultureIgnoreCase));
                group = selected == null ? null : selected.Key;
                tabs.SelectedItem = selected;
            }
            finally { buildingTabs = false; }
            UpdateTabs();
        }
        private void UpdateTabs()
        {
            if(main==null) return;
            var tabs = Get<ListBox>("Groups");
            var settings=CurrentVisualSettings;
            int mode = settings.TabMode;
            bool side = mode == 2;
            bool top = mode == 1;
            var layout=new PanelEngine.Panel { Mode=mode,Flags=(tabs.HasItems ? 1 : 0)|(autoShowTabs ? 2 : 0)|
                (Global ? 4 : 0)|(searching ? 8 : 0)|(settings.HideSettingsButton ? 0 : 16) };
            if(PanelEngine.Layout!=null) PanelEngine.Layout(ref layout);
            else
            {
                layout.Visible=tabs.HasItems && !Global && mode!=3 && (mode!=0 || autoShowTabs) ? 1 : 0;
                layout.GroupRow=top ? 0 : side ? 1 : 2;
                layout.SearchRow=top && tabs.HasItems ? 2 : 0;
                int pager=settings.HideSettingsButton ? 150 : 194;
                layout.StatusEnd=settings.HideSettingsButton ? 14 : 54;
                layout.SearchStart=layout.SearchRow==2 ? 96 : 52;
                layout.SearchEnd=layout.SearchRow==2 ? pager : 52;
                layout.GroupInset=side ? 0 : searching && !top ? pager : 48;
            }
            // All three rails live in the existing 44-DIP edge insets, outside the icon grid.
            Grid.SetRow(Get<DockPanel>("PanelContent"), layout.GroupRow);
            var gear = Get<Button>("SettingsButton");
            gear.Visibility = settings.HideSettingsButton ? Visibility.Collapsed : Visibility.Visible;
            Get<DockPanel>("SearchStatus").Margin = new Thickness(14,0,layout.StatusEnd,0);
            // Keep the top tabs accessible during search. Reserve room for the count and pager.
            var bar = Get<Grid>("SearchBar");
            Grid.SetRow(bar,layout.SearchRow);
            bar.Margin = new Thickness(layout.SearchStart,0,layout.SearchEnd,0);
            tabs.Visibility = layout.Visible!=0 ? Visibility.Visible : Visibility.Collapsed;
            DockPanel.SetDock(tabs,side ? Dock.Left : top ? Dock.Top : Dock.Bottom);
            tabs.Tag = side ? "Side" : top ? "Top" : "Bottom";
            tabs.HorizontalAlignment = side ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            tabs.VerticalAlignment = side ? VerticalAlignment.Center : top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            double inset = layout.GroupInset;
            tabs.Margin = new Thickness(inset,0,inset,0);
        }
        private bool UpdateIndex()
        {
            bool now=Everything.IsAvailable(data.Settings.EverythingInstance);
            bool changed=now!=available; available=now;
            return changed;
        }
        private void UpdateIndexPolling()
        {
            if (main != null && main.IsVisible && Global) checkIndex.Start();
            else checkIndex.Stop();
        }
        private async void Refresh()
        {
            int request=revision;
            string query=search.Text.Trim();
            if(!Global)
            {
                var filtered = FilterLibrary(query);
                if (group != null) filtered = filtered.Where(row => String.Equals(row.Entry.GroupKey, group, StringComparison.CurrentCultureIgnoreCase));
                else if (query.Length == 0 && newRows.Count > 0)
                    filtered = newRows.Concat(filtered.Where(row => !row.Entry.IsNew));
                var rows = filtered as List<Row> ?? filtered.ToList();
                ShowRows(rows,rows.Count+" 项");
                if (searching && rows.Count == 0)
                    Empty("没有找到匹配的软件","试试更短的名称，或清除搜索查看原来的列表。","清除搜索",()=>{search.Clear();search.Focus();});
                else if (rows.Count == 0 && group != null)
                    Empty("这个分组还是空的","把软件或快捷方式拖到分组标签上，即可收纳到此组。","查看全部软件",ClearGroupFilter);
                else if (rows.Count == 0)
                    Empty("还没有收纳软件","可以扫描文件夹，也可以从开始菜单添加软件。","打开软件管理",Settings);
                return;
            }
            UpdateIndex();
            if(!available)
            {
                ShowRows(new List<Row>(),"未连接");
                Empty("连接 Everything 后搜索全盘软件","请启动 Everything。使用命名实例时，可在设置中填写实例名。","启动 Everything",()=>StartEverything()); return;
            }
            if(query.Length==0) {ShowRows(new List<Row>(),"");Empty("查找电脑上的软件","输入名称，搜索已索引的软件启动器。",null,null); return;}
            if (everything == null) everything = new Everything();
            var found=await everything.Search("ext:"+LauncherFiles.Extensions+" "+query,data.Settings.EverythingInstance);
            if(request!=revision || disposed) return;
            if(found.Error!=null) {ShowRows(new List<Row>(),"搜索失败"); Empty("暂时无法搜索",found.Error,"重试",QueueSearch);return;}
            var launchers = await Task.Run(() =>
            {
                var apps = new List<AppEntry>();
                foreach (string path in found.Paths)
                {
                    try
                    {
                        var entry = LauncherFiles.Read(path);
                        if (entry != null) apps.Add(entry);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    catch (ArgumentException) { }
                }
                return ApplicationCopy.Unique(apps);
            });
            if (request != revision || disposed) return;
            var collected=libraryRows.ToDictionary(row=>row.Entry.Target,StringComparer.OrdinalIgnoreCase);
            var hits=new List<Row>();
            foreach(var foundEntry in launchers.Take(Everything.Limit))
            {
                Row row;
                hits.Add(collected.TryGetValue(foundEntry.Target,out row) ? row : MakeRow(foundEntry,false));
            }
            ShowRows(SortRows(hits), launchers.Count > Everything.Limit ? "显示前 "+Everything.Limit+" 项" : hits.Count+" 项");
            if(hits.Count==0) Empty("没有找到匹配的软件","试试更短的文件名，并确认目标目录已被 Everything 索引。","清除搜索",()=>search.Clear());
        }
        private Row MakeRow(AppEntry entry,bool saved)
        {
            var row=new Row{Owner=this,Entry=entry,Saved=saved,SortInitial=AlphabetBar.Initial(entry.Name)};
            return row;
        }
        internal void EditOrAdd(Row row)
        {
            if(row.Saved) Edit(row.Entry); else Add(new[]{row.Entry});
        }
        internal static List<Row> SortRows(List<Row> rows)
        {
            // Preserve equal-name order without separate LINQ key arrays and a copy of all rows.
            var order=new int[rows.Count];
            for(int i=0;i<order.Length;i++) order[i]=i;
            var names=StringComparer.CurrentCultureIgnoreCase;
            Array.Sort(order,(a,b)=>{
                var left=rows[a];
                var right=rows[b];
                int comparison=left.SortInitial.CompareTo(right.SortInitial);
                if(comparison==0) comparison=names.Compare(left.Name,right.Name);
                return comparison!=0 ? comparison : a.CompareTo(b);
            });
            var sorted=new List<Row>(rows.Count);
            foreach(int index in order) sorted.Add(rows[index]);
            return sorted;
        }
        private void IndexLibrary()
        {
            var existing = libraryRows.Count==0 ? null : libraryRows.ToDictionary(row => row.Entry);
            var rows = new List<Row>(data.Entries.Count);
            foreach(var entry in data.Entries)
            {
                Row row;
                rows.Add(existing!=null && existing.TryGetValue(entry,out row) ? row : MakeRow(entry,true));
            }
            InstallIndex(rows,SortRows(rows));
        }
        private void InstallIndex(List<Row> rows,List<Row> sorted)
        {
            libraryRows=sorted;
            panelSearch=librarySearch=null;
            panelRows = data.Settings.CustomTileOrder ? rows : libraryRows;
            // Collection appends entries. Show the latest first without changing their normal slots.
            newRows=new List<Row>();
            for(int i=rows.Count-1;i>=0;i--) if(rows[i].Entry.IsNew) newRows.Add(rows[i]);
        }
        private bool CanReorderTiles
        {
            get { return !searching && !HasInitial; }
        }
        private void MoveTile(Row sourceRow, Row destination, bool after)
        {
            if (!CanReorderTiles || sourceRow == destination) return;
            var movingNew = group == null && sourceRow.Entry.IsNew;
            var sortable = group != null || newRows.Count == 0 ? matches :
                movingNew ? newRows : matches.Where(row => !row.Entry.IsNew).ToList();
            var reordered = new List<Row>(sortable);
            if (!reordered.Remove(sourceRow)) return;
            int target = reordered.IndexOf(destination);
            if (target < 0) return;
            reordered.Insert(after ? target + 1 : target, sourceRow);
            if (reordered.SequenceEqual(sortable)) return;

            // Keep temporary promotions out of the saved order when rearranging other icons.
            if (movingNew) reordered.Reverse();
            var members = new HashSet<Row>(sortable);
            var queue = new Queue<Row>(reordered);
            var entries = panelRows.Select(row => (members.Contains(row) ? queue.Dequeue() : row).Entry).ToList();
            var prefs = data.Settings.Copy();
            prefs.CustomTileOrder = true;
            int previousTop = topRow;
            if (!Save(entries, prefs)) return;
            QueueSearch();
            int index = matches.IndexOf(sourceRow);
            if (index >= 0)
                ScrollTiles(Math.Max(index / columns - visibleRows + 1, Math.Min(previousTop, index / columns)), index);
        }
        private IEnumerable<Row> FilterLibrary(string query, bool includeEntryDetails = false)
        {
            var terms = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0) return includeEntryDetails ? libraryRows : panelRows;
            var ranked=includeEntryDetails ?
                CatalogSearch.Filter(ref librarySearch,libraryRows,CatalogSearch.Mode.Library,query,terms) :
                CatalogSearch.Filter(ref panelSearch,libraryRows,CatalogSearch.Mode.Panel,query,terms);
            if(ranked!=null) return ranked;
            if (includeEntryDetails) return libraryRows.Where(row => AppEntry.MatchesTerms(row.SearchText, terms));
            return libraryRows.Select(row => new { Row = row, Rank = AppEntry.SearchRank(row.Name, row.SearchFileNames, query, terms) })
                .Where(match => match.Rank >= 0).OrderBy(match => match.Rank).Select(match => match.Row);
        }
        private byte[] initials;
        private int[] letterMatches;
        private void ShowRows(List<Row> rows,string summary)
        {
            // Keep the whole group or query available when switching between initials.
            unfilteredMatches = rows;
            unfilteredSummary = summary;
            if(tileAlphabet!=null) UpdateInitials();
            FilterByInitial(0);
            Get<Border>("EmptyView").Visibility=Visibility.Collapsed;
        }
        private bool HasInitial { get { return tileAlphabet!=null && tileAlphabet.FilterInitial!=0; } }
        private void UpdateInitials()
        {
            var rows=unfilteredMatches;
            if(PanelEngine.Initials!=null)
            {
                if(initials==null || initials.Length<rows.Count) initials=new byte[rows.Count];
                for(int i=0;i<rows.Count;i++) initials[i]=(byte)rows[i].SortInitial;
                uint available;
                PanelEngine.Initials(initials,rows.Count,0,null,out available);
                tileAlphabet.SetAvailable(available);
            }
            else tileAlphabet.SetAvailable(rows.Select(row => row.SortInitial));
        }
        private void FilterByInitial(int initial)
        {
            if(tileAlphabet!=null) tileAlphabet.SetFilter(initial);
            if(initial==0) matches=unfilteredMatches;
            else if(PanelEngine.Initials!=null)
            {
                int count=unfilteredMatches.Count;
                if(letterMatches==null || letterMatches.Length<count) letterMatches=new int[count];
                uint available;
                int found=PanelEngine.Initials(initials,count,initial,letterMatches,out available);
                matches=new List<Row>(found);
                for(int i=0;i<found;i++) matches.Add(unfilteredMatches[letterMatches[i]]);
            }
            else matches=unfilteredMatches.Where(row=>row.SortInitial==initial).ToList();
            topRow = 0;
            DisplayTiles(0);
            Get<TextBlock>("ResultSummary").Text = initial == 0 ? unfilteredSummary : matches.Count + " 项";
        }
        private int LastTopRow { get { return Math.Max(0, (matches.Count + columns - 1) / columns - visibleRows); } }
        private PanelEngine.Viewport MeasureTiles(double width=0,double height=0)
        {
            var v=new PanelEngine.Viewport{Width=width,Height=height,RowHeight=width>0 ? (double)Main.Resources["TileRowHeight"] : 0,
                Count=matches.Count,Columns=columns,Rows=visibleRows,Top=topRow};
            if(PanelEngine.Grid!=null) PanelEngine.Grid(ref v);
            else
            {
                if(width>0 && height>0)
                {
                    v.Columns=Math.Max(1,(int)(width/132));
                    v.Rows=Math.Max(1,(int)((height-2)/v.RowHeight));
                }
                v.Last=Math.Max(0,(v.Count+v.Columns-1)/v.Columns-v.Rows);
                v.Top=Math.Max(0,Math.Min(v.Top,v.Last));
                int capacity=v.Rows*v.Columns;
                v.Pages=Math.Max(1,(v.Count+capacity-1)/capacity);
                v.Page=v.Top==v.Last ? v.Pages : v.Top/v.Rows+1;
                v.First=v.Top*v.Columns;
                v.Visible=Math.Min(capacity,v.Count-v.First);
            }
            return v;
        }
        private void LayoutTiles()
        {
            var area = Get<Grid>("TileArea");
            if (area.ActualWidth < 1 || area.ActualHeight < 1) return;
            int anchor = topRow * columns + Math.Max(results.SelectedIndex, 0);
            var view=MeasureTiles(area.ActualWidth,area.ActualHeight);
            if (columns == view.Columns && visibleRows == view.Rows) return;
            columns = view.Columns;
            visibleRows = view.Rows;
            results.Tag = columns;
            area.Tag = visibleRows;
            if(!Navigate(0,anchor,0)) topRow = Math.Min(anchor / columns, LastTopRow);
            DisplayTiles(anchor);
        }
        private void DisplayTiles(int index)
        {
            var view=MeasureTiles();
            topRow=view.Top;
            int start=view.First,count=view.Visible;
            if(results.ItemsSource==null)
            {
                // Bind after the first page is populated, avoiding per-row
                // ListCollectionView, selection and container work on startup.
                for(int i=0;i<count;i++) visibleTiles.Add(matches[start+i]);
                results.ItemsSource=visibleTiles;
                SelectTile(index);
                UpdateTileScroll(view);
                return;
            }
            bool same=visibleTiles.Count==count;
            for(int i=0;same && i<count;i++) same=visibleTiles[i]==matches[start+i];
            if (!same)
            {
                for(int i=0;i<count;i++) wantedTiles.Add(matches[start+i]);
                for (int i = visibleTiles.Count - 1; i >= 0; i--)
                    if (!wantedTiles.Contains(visibleTiles[i])) visibleTiles.RemoveAt(i);
                wantedTiles.Clear();
                for (int i = 0; i < count; i++)
                {
                    var item=matches[start+i];
                    if (i < visibleTiles.Count && visibleTiles[i] == item) continue;
                    int previous = visibleTiles.IndexOf(item);
                    if (previous >= 0) visibleTiles.Move(previous, i);
                    else visibleTiles.Insert(i, item);
                }
            }
            SelectTile(index);
            UpdateTileScroll(view);
        }
        private void SelectTile(int index)
        {
            if (results.Items.Count > 0)
                results.SelectedIndex = Math.Max(0, Math.Min(index - topRow * columns, results.Items.Count - 1));
        }
        private void UpdateTileScroll(PanelEngine.Viewport view)
        {
            int last = view.Last;
            updatingScroll = true;
            try
            {
                tileScroll.Maximum = last;
                tileScroll.ViewportSize = tileScroll.LargeChange = visibleRows;
                tileScroll.Value = topRow;
                tileScroll.IsEnabled = last > 0;
            }
            finally { updatingScroll = false; }
            // A short filtered list still needs its alphabet to switch or clear the filter.
            int flags=ControlBindings.PanelControls(topRow,last,searching,HasInitial);
            var absent=(flags&4)!=0 ? Visibility.Hidden : Visibility.Collapsed;
            tileScroll.Visibility=(flags&2)!=0 ? Visibility.Visible : absent;
            // A small library may never overflow. A later resize or a new group
            // must build the same index before the first click on the rail.
            if((flags&1)!=0 && tileAlphabet==null)
            {
                tileAlphabet=new AlphabetBar((Style)Main.Resources["LetterButton"],initial=>{
                    FilterByInitial(initial);
                    tileArea.Focus();
                },filter:true) {Margin=new Thickness(0)};
                UpdateInitials();
                Get<ContentControl>("TileAlphabet").Content=tileAlphabet;
            }
            Get<Border>("AlphabetFrame").Visibility=(flags&1)!=0 ? Visibility.Visible : absent;
            Get<StackPanel>("Pager").Visibility=(flags&2)!=0 ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("PageNumber").Text = view.Page + " / " + view.Pages;
            Get<Button>("PrevPage").IsEnabled=(flags&8)!=0;
            Get<Button>("NextPage").IsEnabled=(flags&16)!=0;
        }
        private void ScrollTiles(int row, int index)
        {
            int next = Math.Max(0, Math.Min(LastTopRow, row));
            if (next == topRow) { SelectTile(index); return; }
            topRow = next;
            DisplayTiles(index);
        }
        private bool Navigate(int action,int selection,int step)
        {
            if(LauncherEngine.Move==null) return false;
            var grid=new LauncherEngine.GridState { Count=matches.Count,Columns=columns,Rows=visibleRows,Top=topRow,Selection=selection };
            LauncherEngine.Move(ref grid,action,step);
            if(action==0) topRow=grid.Top;
            else ScrollTiles(grid.Top,grid.Selection);
            return true;
        }
        private void TurnPage(int direction)
        {
            if ((direction < 0 && topRow == 0) || (direction > 0 && topRow == LastTopRow)) return;
            if(Navigate(2,0,direction)) return;
            int row = direction > 0 ? (topRow / visibleRows + 1) * visibleRows : (topRow - 1) / visibleRows * visibleRows;
            ScrollTiles(row, Math.Min(row, LastTopRow) * columns);
        }
        private void Empty(string title,string description,string action,Action callback)
        {
            Get<Border>("EmptyView").Visibility=Visibility.Visible; Get<TextBlock>("EmptyTitle").Text=title;
            Get<TextBlock>("EmptyDescription").Text=description; var button=Get<Button>("EmptyAction"); button.Content=action;
            button.Visibility=action==null?Visibility.Collapsed:Visibility.Visible; emptyAction=callback;
        }
        private void PickFiles()
        {
            var dialog=new OpenFileDialog{Title="添加软件",Multiselect=true,DereferenceLinks=false,
                Filter="程序、快捷方式及安装包|"+String.Join(";",AppEntry.FileExtensions.Split(';').Select(ext=>"*."+ext))};
            if(Dialog.ShowAddFiles(Owner,dialog)) ImportFiles(dialog.FileNames,null);
        }
        private void ChooseFolder()
        {
            string folder=Dialog.PickFolder(Owner); if(folder!=null) Import(folder);
        }
        private void Import(string folder)
        {
            Import(folder,null);
        }
        private void Import(string folder,string destination)
        {
            var dialog = new ImportDialog(Owner,folder,data.Entries,destination ?? "");
            if(dialog.Window.ShowDialog()==true) Collect(dialog.Chosen,destination!="");
        }
        private static void AttachFileDrops(UIElement surface, Action<string[], DependencyObject> import)
        {
            surface.AllowDrop = true;
            DragEventHandler drag = (sender, args) =>
            {
                if (!args.Data.GetDataPresent(DataFormats.FileDrop)) return;
                // Explorer retains the source file. Only advertise effects that leave it in place.
                var allowed = args.AllowedEffects & (DragDropEffects.Link | DragDropEffects.Copy);
                args.Effects = (allowed & DragDropEffects.Link) != 0 ? DragDropEffects.Link : allowed;
                args.Handled = true;
                if (args.RoutedEvent != DragDrop.PreviewDropEvent || allowed == DragDropEffects.None) return;
                var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null || paths.Length == 0) { args.Effects = DragDropEffects.None; return; }
                var dropSource = args.OriginalSource as DependencyObject;
                // Release Explorer's drag loop before opening a folder scan or a duplicate notification.
                surface.Dispatcher.BeginInvoke(DispatcherPriority.Normal,new Action(()=>import(paths,dropSource)));
            };
            surface.PreviewDragEnter += drag;
            surface.PreviewDragOver += drag;
            surface.PreviewDrop += drag;
        }
        private void ImportFiles(string[] paths, string destination)
        {
            try
            {
                var files=paths.Where(p=>File.Exists(p) && AppEntry.IsLaunchFile(p)).Select(p=>AppEntry.FromFile(p,destination??"")).ToList();
                if(files.Count>0) Collect(files,destination==null);
                foreach(var folder in paths.Where(Directory.Exists)) Import(folder,destination);
                if(files.Count==0 && !paths.Any(Directory.Exists)) Notify("请选择程序、快捷方式、安装包或文件夹。");
            }
            catch(Exception ex){Notify(ex.Message);}
        }
        private void Add(IEnumerable<AppEntry> items)
        {
            Collect(items,true);
        }
        private void Collect(IEnumerable<AppEntry> items,bool defaultToAll)
        {
            var known=new HashSet<string>(data.Entries.Select(e=>e.Target),StringComparer.OrdinalIgnoreCase);
            var additions=items.Where(e=>known.Add(e.Target)).Select(e=>e.ForCollection(defaultToAll)).ToList();
            if(additions.Count==0) {Notify("所选软件已在收纳库中。");return;}
            var entries=ApplicationCopy.Unique(data.Entries.Concat(additions),true);
            bool showAll=entries.Count>data.Entries.Count && additions.Any(e=>e.AllOnly);
            if(!SaveLibrary(entries,data.Settings,data.CategoryOrder,showAll ? null : group)) return;
            if (showAll && !Global) ResetSearch();
            else QueueSearch();
        }
        private ComboBox GroupPicker(string current)
        {
            return new ComboBox { IsEditable=true, Text=current, ItemsSource=Groups().Where(g=>!String.IsNullOrEmpty(g.Key))
                .Select(g=>g.Name).ToList(), Padding=new Thickness(6,4,6,4) };
        }
        private void MoveToGroup(Window owner, IList<AppEntry> selected)
        {
            if (selected.Count == 0) return;
            var dialog = new Dialog(owner,"移动到分组","移动","\uE8DE");
            dialog.Fields.Children.Add(new TextBlock { Text = "将 " + selected.Count + " 个软件移到同一分组",
                Margin = new Thickness(0,2,0,8) });
            var picker = GroupPicker(selected.Select(entry=>entry.Category).Distinct(StringComparer.CurrentCultureIgnoreCase).Count()==1
                ? selected[0].Category : "");
            picker.Name = "DestinationGroup";
            System.Windows.Automation.AutomationProperties.SetName(picker,"目标分组");
            dialog.Fields.Children.Add(picker);
            dialog.Status.Text = "选择已有分组或输入新名称。留空会移到未分类。";
            dialog.Accept.Name = "ConfirmMove";
            dialog.Accept.Click += (sender,args) => {
                string destination = picker.Text.Trim();
                if (destination.Length > 40 || destination == "全部收纳") {
                    dialog.Status.Text = "请输入最多 40 字的分组名称。「全部收纳」为保留名称。"; return;
                }
                if (destination == "未分类") destination = "";
                if (AssignGroup(selected, destination)) dialog.Window.DialogResult = true;
            };
            dialog.Window.ShowDialog();
        }
        private bool AssignGroup(IEnumerable<AppEntry> selected, string destination)
        {
            var targets = new HashSet<string>(selected.Select(entry=>entry.Target), StringComparer.OrdinalIgnoreCase);
            var entries = data.Entries.Select(entry=>targets.Contains(entry.Target) ? entry.InGroup(destination) : entry).ToList();
            if (!Save(entries,data.Settings)) return false;
            QueueSearch();
            return true;
        }
        private void PopulateGroupMenu(ContextMenu menu)
        {
            var chooser = menu.Items.OfType<MenuItem>().Single(item => item.Name == "ChooseGroup");
            chooser.Items.Clear();
            var tile = menu.PlacementTarget as FrameworkElement;
            var row = tile == null ? null : tile.DataContext as Row;
            var dockPin = menu.Items.OfType<MenuItem>().Single(item=>item.Name=="DockPin");
            dockPin.IsEnabled=row != null;
            bool pinned = row != null && DockPinIndex(row.Entry.Target)>=0;
            dockPin.Header=pinned ? "从 Dock 取消固定" : "固定到 Dock";
            dockPin.Tag=pinned ? "\uE77A" : "\uE718";
            menu.Items.OfType<MenuItem>().Single(item=>item.Name=="EntryAction").Tag =
                row != null && row.Saved ? "\uE70F" : "\uE710";
            if (row == null) { chooser.IsEnabled = false; return; }
            foreach (CategoryItem destination in Get<ListBox>("Groups").Items)
            {
                bool current = row.Saved && String.Equals(row.Entry.GroupKey, destination.Key, StringComparison.CurrentCultureIgnoreCase);
                var option = new MenuItem { Header = destination.Name, ToolTip = destination.Name.Length > 18 ? destination.Name : null, IsChecked = current, IsEnabled = !current };
                option.Click += (s,e) =>
                {
                    if (row.Saved) AssignGroup(new[] {row.Entry}, destination.Key);
                    else Collect(new[] {row.Entry.InGroup(destination.Key)},false);
                };
                chooser.Items.Add(option);
            }
            if (chooser.Items.Count == 0)
                chooser.Items.Add(new MenuItem { Header="可在设置中新增分组", IsEnabled=false });
            chooser.IsEnabled = true;
        }
        private void Edit(AppEntry entry)
        {
            var d=new Dialog(Owner,"编辑软件","保存","\uE70F");
            d.Window.Width=506;
            d.Body.Children.Remove(d.Fields);
            var fieldsScroll = new ScrollViewer { Content=d.Fields, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
            fieldsScroll.Resources[typeof(ScrollBar)] = d.Window.Resources["RailScroll"];
            d.Body.Children.Add(fieldsScroll);
            d.Status.MaxHeight=46;
            d.Status.TextTrimming=TextTrimming.CharacterEllipsis;
            var name=d.Field("软件名称",entry.Name);
            name.Name="AppName";
            d.Fields.Children.Add(new TextBlock{Text="分组（可输入新名称）",FontSize=13,Margin=new Thickness(0,12,0,6)});
            var category = GroupPicker(entry.Category);
            category.Name = "AppGroup";
            d.Fields.Children.Add(category);
            var line=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,16,0,10)};
            var preview=new Image{Name="IconPreview",Width=48,Height=48,Margin=new Thickness(0,0,12,0)};
            var palette=new UniformGrid { Name="IconPalette", Columns=6 };
            string icon=entry.IconPng;
            var original=Discovery.LoadIcon(entry);
            Action updatePreview=async () =>
            {
                var expected=icon;
                foreach(RadioButton option in palette.Children)
                    option.IsChecked=((BuiltInIcon)option.Tag).Png==expected;
                BitmapSource bitmap=CustomIcons.Read(expected);
                if(bitmap==null)try{bitmap=await original;}catch(Exception){bitmap=null;}
                if(icon==expected) preview.Source=bitmap;
            };
            line.Children.Add(preview);
            var change=d.MakeButton("从文件选择…","Action");
            change.Tag="\uE91B";
            change.VerticalAlignment=VerticalAlignment.Center;
            var reset=d.MakeButton("恢复软件图标","Action");
            reset.Name="ResetIcon";
            reset.VerticalAlignment=VerticalAlignment.Center;
            line.Children.Add(change);line.Children.Add(reset);d.Fields.Children.Add(line);
            d.Fields.Children.Add(new TextBlock { Text="内置图标", FontSize=13, Margin=new Thickness(0,4,0,6) });
            d.Fields.Children.Add(palette);
            foreach(var preset in BuiltInIcon.All)
            {
                var label=new StackPanel { HorizontalAlignment=HorizontalAlignment.Center };
                label.Children.Add(new Image { Source=preset.Image, Width=32, Height=32 });
                label.Children.Add(new TextBlock { Text=preset.Name, FontSize=12, Margin=new Thickness(0,2,0,0),
                    HorizontalAlignment=HorizontalAlignment.Center });
                var option=new RadioButton { Content=label, GroupName="IconPresets", Tag=preset,
                    Style=(Style)d.Window.Resources["Preset"], Margin=new Thickness(2) };
                System.Windows.Automation.AutomationProperties.SetName(option,preset.Name);
                option.Checked+=(s,e)=>{ if(icon!=preset.Png) { icon=preset.Png; updatePreview(); } };
                palette.Children.Add(option);
            }
            updatePreview();
            change.Click+=(sender,args)=>{
                var picker=new OpenFileDialog{Title="选择图标图片",Filter="图标与图片|*.ico;*.png;*.jpg;*.jpeg;*.bmp"};
                if(picker.ShowDialog(d.Window)!=true)return;
                try{icon=CustomIcons.Import(picker.FileName);updatePreview();d.Status.Text=entry.Detail;}
                catch(Exception ex){d.Status.Text="无法读取图片。 "+ex.Message;}
            };
            reset.Click+=(sender,args)=>{icon=null;updatePreview();};
            d.Status.Text=entry.Detail;
            d.Accept.Name="SaveEntry";
            d.Accept.Click+=(sender,args)=>{
                if(String.IsNullOrWhiteSpace(name.Text)){d.Status.Text="请输入软件名称。";return;}
                if(category.Text.Trim().Length>40){d.Status.Text="分组名称最多可包含 40 个字符。";return;}
                var replacement=entry.Category==category.Text.Trim() ? entry.Clone() : entry.InGroup(category.Text.Trim());
                replacement.Name=name.Text.Trim(); replacement.IconPng=icon;
                if(Save(data.Entries.Select(x=>x==entry?replacement:x).ToList(),data.Settings))d.Window.DialogResult=true;
            };
            if(d.Window.ShowDialog()==true)QueueSearch();
        }
        private bool Save(List<AppEntry> entries,Preferences prefs)
        {
            return SaveLibrary(entries, prefs, data.CategoryOrder, group);
        }
        private bool SaveLibrary(List<AppEntry> entries, Preferences prefs, List<string> order, string current)
        {
            if (prefs.DockPins != null)
            {
                var known=new HashSet<string>(entries.Select(entry=>entry.Target),StringComparer.OrdinalIgnoreCase);
                var pins=prefs.DockPins.Where(known.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (!pins.SequenceEqual(prefs.DockPins))
                {
                    prefs=prefs.Copy();
                    prefs.DockPins=pins;
                }
            }
            bool namedGroup = !String.IsNullOrEmpty(prefs.DisplayCategory) && order != null &&
                order.Contains(prefs.DisplayCategory, StringComparer.CurrentCultureIgnoreCase);
            if(prefs.DisplayCategory != null && !namedGroup && !entries.Any(entry => String.Equals(entry.GroupKey,prefs.DisplayCategory,StringComparison.CurrentCultureIgnoreCase)))
            {
                prefs = prefs.Copy();
                prefs.DisplayCategory = null;
            }
            var proposed = new LibraryData { Entries = entries, Settings = prefs, CategoryOrder = order };
            try { store.Save(proposed); }
            catch(Exception ex){Notify("无法保存收纳库。 "+ex.Message);return false;}
            if(data.Entries!=proposed.Entries) previewPins=null;
            data = proposed;
            group = current;
            if (main != null || settingsWindow != null) { IndexLibrary(); RebuildGroups(); }
            UpdateDock();
            return true;
        }
        private void ManageGroups()
        {
            var dialog = new GroupDialog(Owner, Groups(), group, (renames, order, created) =>
            {
                var entries = data.Entries.Select(entry =>
                {
                    string name;
                    if (entry.AllOnly) return entry;
                    if (!renames.TryGetValue(entry.Category, out name)) name = "";
                    return name == entry.Category ? entry : entry.InGroup(name);
                }).ToList();
                var prefs = data.Settings.Copy();
                string renamed;
                if (prefs.DisplayCategory != null)
                    prefs.DisplayCategory = renames.TryGetValue(prefs.DisplayCategory, out renamed) ? renamed : null;
                string current = group != null && renames.TryGetValue(group, out renamed) ? renamed : null;
                if (!SaveLibrary(entries, prefs, order, created ?? current)) return false;
                QueueSearch();
                return true;
            });
            dialog.Window.ShowDialog();
        }
        private void ApplyAppearance()
        {
            if(main==null) return;
            var appearance = CurrentVisualSettings.Appearance ?? AppearanceSettings.Default();
            var image = appearance.Opacity > 0 ? appearance.Wallpaper() ?? DefaultWallpaper : null;
            ApplyPanelAppearance(appearance,image);
        }

        private void ApplyPanelAppearance(AppearanceSettings appearance,ImageSource image)
        {
            Get<Border>("Frame").Background = appearance.GlassTint();
            Get<Border>("WallpaperLayer").Background = appearance.ImageBrush(image);
            Get<Grid>("PanelBackdrop").Opacity = appearance.BackdropOpacity;
            double size = appearance.LabelFontSize;
            if (!Main.Resources.Contains("AppLabelSize") || (double)Main.Resources["AppLabelSize"] != size)
            {
                double line = size + 4;
                Main.Resources["AppLabelSize"] = size;
                Main.Resources["AppLabelLine"] = line;
                Main.Resources["AppLabelHeight"] = line * 2;
                Main.Resources["AppLabelSlot"] = line * 2 + 2;
                Main.Resources["TileRowHeight"] = Math.Max(108, 70 + line * 2);
                if (tileScroll != null) LayoutTiles();
            }
            labelContrast.Apply(appearance.FixedLabelColor);
            Main.Resources["Accent"] = new SolidColorBrush(appearance.Accent);
            if (search != null && search.IsKeyboardFocusWithin)
                Get<Border>("SearchFrame").BorderBrush = (Brush)Main.Resources["Accent"];
        }
        internal void Launch(Row row)
        {
            if (row != null) LaunchApp(row.Entry, row.Saved);
        }
        private readonly HashSet<string> launching = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private async void LaunchApp(AppEntry entry, bool saved)
        {
            if (disposed || exiting || !launching.Add(entry.Target)) return;
            try
            {
                if (main != null && main.IsVisible) main.Hide();
                if (dock != null) dock.BeginLaunch(entry);
                await DesktopShell.RunAsync(entry.Clone().Launch);
            }
            catch (Exception ex)
            {
                if (!disposed && !exiting) Notify("无法打开「"+entry.Name+"」。 "+ex.Message);
                return;
            }
            finally { launching.Remove(entry.Target); }
            RecordLaunch(entry, saved);
        }
        private async void RecordLaunch(AppEntry entry, bool saved)
        {
            if (!saved || disposed || exiting) return;
            // The user can edit or remove an entry while Explorer is starting it.
            var opened = data.Entries.FirstOrDefault(item => String.Equals(item.Target,entry.Target,StringComparison.OrdinalIgnoreCase));
            if (opened == null) return;
            opened.LastOpenedUtcTicks = DateTime.UtcNow.Ticks;
            if (opened.IsNew)
            {
                opened.IsNew = false;
                var row = newRows.FirstOrDefault(item => item.Entry == opened);
                if (row != null)
                {
                    newRows.Remove(row);
                    row.RefreshEntry();
                    if (main != null && main.IsVisible && !searching && group == null) QueueSearch();
                }
            }
            try { await store.SaveHistory(data); }
            catch (Exception ex) { if (!disposed && !exiting) Notify("无法保存打开记录。 "+ex.Message); }
        }
        internal async void RevealFile(AppEntry entry,bool resolveShortcut=false)
        {
            try
            {
                await DesktopShell.RunAsync(() =>
                {
                    var path=entry.Target;
                    if(resolveShortcut && path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
                    {
                        var shortcut=LauncherFiles.ReadShortcut(path,true);
                        if(shortcut!=null) path=shortcut.Target;
                    }
                    if (!File.Exists(path)) throw new FileNotFoundException("找不到这个入口文件。它可能已经被移动。");
                    DesktopShell.OpenExplorer("/select,\"" + Path.GetFullPath(path) + "\"");
                });
            }
            catch (Exception ex) { if (!disposed && !exiting) Notify("无法打开文件位置。 " + ex.Message); }
        }

        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SHObjectProperties(IntPtr owner,uint type,string path,string page);

        private async void ShowFileProperties(AppEntry entry)
        {
            if(disposed || exiting || entry==null || entry.IsShellApp) return;
            var path=entry.Target;
            try
            {
                await DesktopShell.RunAsync(()=>{
                    const uint filePath=2; // SHOP_FILEPATH
                    if(!File.Exists(path)) throw new FileNotFoundException("找不到这个文件。");
                    if(!SHObjectProperties(IntPtr.Zero,filePath,Path.GetFullPath(path),null))
                        throw new InvalidOperationException("Windows 无法显示此文件的属性。");
                });
            }
            catch(Exception ex) { if(!disposed && !exiting) Notify("无法打开属性。 "+ex.Message); }
        }

        // Menu construction must not touch a drive or resolve a shortcut on the UI thread.
        private static bool LocalDrivePath(string path)
        {
            return !String.IsNullOrEmpty(path) && path.Length>2 && path[1]==':' &&
                ((path[0]>='A' && path[0]<='Z') || (path[0]>='a' && path[0]<='z')) &&
                (path[2]=='\\' || path[2]=='/') && path.IndexOf(':',2)<0 &&
                path.IndexOfAny(Path.GetInvalidPathChars())<0 && path.IndexOf('*')<0 && path.IndexOf('?')<0;
        }

        internal static bool CanRunAsAdmin(AppEntry entry)
        {
            return entry!=null && LocalDrivePath(entry.Target) &&
                (entry.Target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
                 entry.Target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase));
        }

        private static string LocalAdminPath(string path)
        {
            if(!LocalDrivePath(path) || new DriveInfo(path.Substring(0,1)).DriveType==DriveType.Network)
                throw new InvalidOperationException("管理员启动仅支持本机文件。");
            return Path.GetFullPath(path);
        }

        internal static ProcessStartInfo AdminStartInfo(AppEntry entry)
        {
            if(!CanRunAsAdmin(entry)) throw new InvalidOperationException("请使用本机程序或快捷方式。");
            string file=LocalAdminPath(entry.Target);
            string arguments="",directory=null;
            if(file.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
            {
                var link=LauncherFiles.ReadShortcut(file,false);
                if(link==null) throw new InvalidOperationException("无法解析快捷方式。");
                file=LocalAdminPath(link.Target);
                arguments=link.Arguments;
                if(!String.IsNullOrEmpty(link.WorkingDirectory)) directory=LocalAdminPath(link.WorkingDirectory);
            }
            if(!file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                throw new FileNotFoundException("找不到可执行程序。");
            return new ProcessStartInfo(file,arguments) {
                UseShellExecute=true,Verb="runas",WorkingDirectory=directory ?? Path.GetDirectoryName(file)
            };
        }

        private async void RunAsAdmin(AppEntry entry)
        {
            if(disposed || exiting || !CanRunAsAdmin(entry)) return;
            var app=entry.Clone();
            try
            {
                await DesktopShell.RunAsync(()=>{ using(Process.Start(AdminStartInfo(app))) { } });
                RecordLaunch(app,true);
            }
            catch(Exception ex)
            {
                var error=ex as Win32Exception;
                if(error!=null && error.NativeErrorCode==1223) return; // User cancelled the UAC prompt.
                if(!disposed && !exiting) Notify("无法以管理员身份打开「"+app.Name+"」。 "+ex.Message);
            }
        }

        private bool LeaveQueryEditor()
        {
            return searching && search.Text.Length > 0 && !composing && search.IsKeyboardFocusWithin && tileArea.Focus();
        }
        private void OnKey(object sender,KeyEventArgs e)
        {
            if(PanelEngine.Key!=null)
            {
                DispatchKey(e);
                return;
            }
            if (tileReorder.Dragging)
            {
                if (e.Key == Key.Escape) tileReorder.Cancel();
                e.Handled = true;
                return;
            }
            pointerAtLastKey = Mouse.GetPosition(Main);
            if (e.Key == Key.F5 && e.KeyboardDevice.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                if (!e.IsRepeat) Settings();
                return;
            }
            bool browsing = tileArea.IsKeyboardFocused;
            if (browsing && !composing)
            {
                var modifiers = e.KeyboardDevice.Modifiers;
                RoutedCommand edit = null;
                if (modifiers == ModifierKeys.None && e.Key == Key.Back) edit = EditingCommands.Backspace;
                if (modifiers == ModifierKeys.None && e.Key == Key.Delete) edit = EditingCommands.Delete;
                if ((modifiers == ModifierKeys.Control && e.Key == Key.V) ||
                    (modifiers == ModifierKeys.Shift && e.Key == Key.Insert)) edit = ApplicationCommands.Paste;
                if (edit != null)
                {
                    search.Focus();
                    if (edit.CanExecute(null,search)) edit.Execute(null,search);
                    e.Handled = true;
                    return;
                }
            }
            if ((!searching || browsing) && StartsTextEntry(e.Key, Keyboard.Modifiers))
            {
                RevealSearch();
                search.Focus();
            }
            if (composing || e.Key == Key.ImeProcessed || e.Key == Key.DeadCharProcessed) return;
            if(e.Key==Key.Escape)
            {
                e.Handled=true;
                if (HasInitial) { FilterByInitial(0); tileArea.Focus(); }
                else if(searching) { ResetSearch(); search.Focus(); } else Main.Hide();
                return;
            }
            if (e.KeyboardDevice.Modifiers==ModifierKeys.Control && (e.Key==Key.F || e.Key==Key.O))
            {
                e.Handled=true;
                if (e.IsRepeat) return;
                if (e.Key==Key.O) PickFiles();
                else ToggleSearch();
                return;
            }
            if(e.Key==Key.Enter && (browsing || search.IsKeyboardFocusWithin || (results.IsKeyboardFocusWithin && !(Keyboard.FocusedElement is Button))))
            {e.Handled=true;Launch(results.SelectedItem as Row);return;}
            if ((e.Key == Key.Up || e.Key == Key.Down) && e.KeyboardDevice.Modifiers == ModifierKeys.None && LeaveQueryEditor())
            { e.Handled = true; return; }
            if (!(browsing || search.IsKeyboardFocusWithin || results.IsKeyboardFocusWithin) || matches.Count == 0) return;
            if (e.Key == Key.PageDown || e.Key == Key.PageUp)
            { e.Handled = true; TurnPage(e.Key == Key.PageDown ? 1 : -1); return; }
            bool horizontal = e.Key == Key.Left || e.Key == Key.Right;
            if (horizontal && search.IsKeyboardFocusWithin && search.Text.Length > 0) return;
            if (!horizontal && e.Key != Key.Up && e.Key != Key.Down) return;
            e.Handled = true;
            MoveSelection(horizontal ? (e.Key == Key.Right ? 1 : -1) : (e.Key == Key.Down ? columns : -columns));
        }

        private void DispatchKey(KeyEventArgs e)
        {
            bool dragging=tileReorder.Dragging;
            bool browsing=tileArea.IsKeyboardFocused;
            bool ime=composing || e.Key==Key.ImeProcessed || e.Key==Key.DeadCharProcessed;
            if(!dragging) pointerAtLastKey=Mouse.GetPosition(Main);
            var focus=(browsing ? PanelFocus.Grid : 0) | (search.IsKeyboardFocusWithin ? PanelFocus.Editor : 0) |
                (results.IsKeyboardFocusWithin ? PanelFocus.Results : 0) | (Keyboard.FocusedElement is Button ? PanelFocus.Button : 0) |
                (search.Text.Length>0 ? PanelFocus.Query : 0) | (searching ? PanelFocus.Search : 0) |
                (HasInitial ? PanelFocus.Filter : 0) | (matches.Count==0 ? PanelFocus.Empty : 0) |
                (e.IsRepeat ? PanelFocus.Repeat : 0) | (dragging ? PanelFocus.Drag : 0) | (ime ? PanelFocus.Composing : 0);
            var command=PanelEngine.Key(KeyInterop.VirtualKeyFromKey(e.Key),(int)e.KeyboardDevice.Modifiers,focus);
            if(command==PanelCommand.None)
            {
                if((!searching || browsing) && StartsTextEntry(e.Key,Keyboard.Modifiers))
                {
                    RevealSearch();
                    search.Focus();
                }
                return;
            }
            e.Handled=true;
            switch(command)
            {
                case PanelCommand.CancelDrag: tileReorder.Cancel(); break;
                case PanelCommand.Settings: Settings(); break;
                case PanelCommand.Backspace:
                case PanelCommand.Delete:
                case PanelCommand.Paste:
                    var edit=command==PanelCommand.Paste ? ApplicationCommands.Paste :
                        command==PanelCommand.Delete ? EditingCommands.Delete : EditingCommands.Backspace;
                    search.Focus();
                    if(edit.CanExecute(null,search)) edit.Execute(null,search);
                    break;
                case PanelCommand.ClearLetter: FilterByInitial(0); tileArea.Focus(); break;
                case PanelCommand.ClearSearch: ResetSearch(); search.Focus(); break;
                case PanelCommand.Hide: Main.Hide(); break;
                case PanelCommand.Add: PickFiles(); break;
                case PanelCommand.Search: ToggleSearch(); break;
                case PanelCommand.Launch: Launch(results.SelectedItem as Row); break;
                case PanelCommand.LeaveEditor:
                    if(!LeaveQueryEditor())
                    {
                        if(matches.Count==0) e.Handled=false;
                        else MoveSelection(e.Key==Key.Down ? columns : -columns);
                    }
                    break;
                case PanelCommand.PageDown: TurnPage(1); break;
                case PanelCommand.PageUp: TurnPage(-1); break;
                case PanelCommand.Left: MoveSelection(-1); break;
                case PanelCommand.Right: MoveSelection(1); break;
                case PanelCommand.Up: MoveSelection(-columns); break;
                case PanelCommand.Down: MoveSelection(columns); break;
            }
        }

        private void MoveSelection(int step)
        {
            int current = topRow * columns + Math.Max(0, results.SelectedIndex);
            if(!Navigate(1,current,step))
            {
                int next = Math.Max(0, Math.Min(matches.Count - 1, current + step));
                int row = Math.Max(next / columns - visibleRows + 1, Math.Min(topRow, next / columns));
                ScrollTiles(row, next);
            }
            if (searching && search.Text.Length > 0) tileArea.Focus();
            else search.Focus();
        }
        private void ToggleSearch()
        {
            if (searching) ResetSearch();
            else { RevealSearch(); QueueSearch(); }
            search.Focus();
        }

        private static bool StartsTextEntry(Key key, ModifierKeys modifiers)
        {
            if (key == Key.ImeProcessed || key == Key.DeadCharProcessed) return true;
            if (modifiers == ModifierKeys.Control && key == Key.V) return true;
            if (modifiers == ModifierKeys.Shift && key == Key.Insert) return true;
            if ((modifiers & ~ModifierKeys.Shift) != 0) return false;
            if (key == Key.Space) return !(Keyboard.FocusedElement is ButtonBase);
            return (key >= Key.A && key <= Key.Z) || (key >= Key.D0 && key <= Key.D9) ||
                (key >= Key.NumPad0 && key <= Key.Divide) || (key >= Key.Oem1 && key <= Key.Oem102);
        }
        internal void TogglePanel(bool fromShell=false)
        {
            if (settingsWindow!=null)
            {
                settingsWindow.Activate();
                return;
            }
            // A tray or desktop shortcut click transfers focus to Explorer first.
            if (main!=null && main.IsVisible && main.IsEnabled && main.WindowState!=WindowState.Minimized &&
                (fromShell || main.IsActive) && !main.OwnedWindows.Cast<Window>().Any(child=>child.IsVisible))
                main.Hide();
            else Show();
        }

        public void Show()
        {
            if(settingsWindow!=null) { settingsWindow.Activate(); return; }
            if (main != null && !main.IsEnabled)
            { foreach (Window child in main.OwnedWindows) if (child.IsVisible) child.Activate(); return; }
            pointerAtLastKey = null;
            bool panelExists = main != null;
            var panel = Main;
            if (panelExists) ResetSearch();
            if (!panel.IsVisible) panel.Show();
            if (panel.WindowState == WindowState.Minimized) panel.WindowState = WindowState.Normal;
            panel.Activate();
            var handle=new WindowInteropHelper(panel).Handle;
            if(WindowEvents.Widget!=null) WindowEvents.Widget(handle,2);
            else SetForegroundWindow(handle);
            search.Focus();search.SelectAll();
            foreach (var row in visibleTiles) row.RetryUnavailableIcon();
            if(Global && UpdateIndex()) QueueSearch();
        }
        private void ExitLauncher()
        {
            exiting = true;
            taskbar.Dispose();
            Application.Current.Shutdown();
        }

        private void SetupTray()
        {
            tray=new TrayService(hotkeySource.Handle,command=>{
                if(disposed || exiting) return;
                switch(command)
                {
                    case 1: Show();break;
                    case 2: Settings();break;
                    case 3: ExitLauncher();break;
                    case 4: TogglePanel(true);break;
                }
            });
        }
        private IntPtr Messages(IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled)
        {
            if(message==TrayService.CommandMessage && tray!=null)
            {
                handled=tray.Dispatch(l,unchecked((int)w.ToInt64()));
                return IntPtr.Zero;
            }
            // Keep the draggable strip as quiet as the rest of the panel background.
            const int WM_NCRBUTTONUP = 0x00A5, HTCAPTION = 2;
            if (message == WM_NCRBUTTONUP && w.ToInt32() == HTCAPTION && main != null && main.IsEnabled)
            {
                handled = true;
                return IntPtr.Zero;
            }
            if(message==0x312 && w.ToInt32()==keyId)
            {handled=true;TogglePanel();}
            return IntPtr.Zero;
        }
        private bool BindHotkey(int id, Preferences prefs)
        {return hotkeySource.Register(id,prefs.Modifiers,prefs.Key);}
        private static string ShortcutLabel(uint modifiers, uint virtualKey)
        {
            var key = KeyInterop.KeyFromVirtualKey((int)virtualKey);
            var name = key == Key.Space ? "空格" : new KeyConverter().ConvertToInvariantString(key);
            var prefix = new ModifierKeysConverter().ConvertToInvariantString((ModifierKeys)modifiers);
            return String.IsNullOrEmpty(prefix) ? name : prefix.Replace("+", " + ") + " + " + name;
        }
        private void Settings()
        {
            OpenSettingsPage(null);
        }

        internal void StartDesktop(bool show,string[] args)
        {
            var settings=data.Settings;
            bool workArea=settings.HideWindowsTaskbar || (settings.ShowTopBar && !settings.OverlayTopBar);
            int step=0;
            bool prepared=false;
            var dispatcher=hotkeySource.Dispatcher;
            Action advance=null;
            advance=()=>{
                if(exiting || disposed || dispatcher.HasShutdownStarted) return;
                var phase=PanelEngine.Next(show,workArea,step++);
                if(phase==PanelEngine.Phase.Reserve)
                {
                    // Only these windows set the screen bounds. Scanning pins and
                    // drawing the Dock can wait until after the first panel frame.
                    PrepareWorkArea();
                    prepared=true;
                    phase=PanelEngine.Next(show,workArea,step++);
                }
                switch(phase)
                {
                    case PanelEngine.Phase.Show: Show(); break;
                    case PanelEngine.Phase.Dock:
                        if(prepared) LoadDock();
                        else StartDock();
                        break;
                    case PanelEngine.Phase.Island: StartIsland(); break;
                    case PanelEngine.Phase.Update:
                        StartUpdateChecks();
                        AppUpdate.CleanupAfterRestart(args);
                        dispatcher.BeginInvoke(new Action(RepairLoginTask),DispatcherPriority.ApplicationIdle);
                        return;
                    default: return;
                }
                // User input and ContentRendered take priority over the next desktop surface.
                dispatcher.BeginInvoke(DispatcherPriority.Background,advance);
            };
            advance();
        }

        internal void StartIsland()
        {
            islandStarted = true;
            UpdateIsland();
            schedules.Start(messageReminders.Monitor);
        }

        internal void StartUpdateChecks(Func<CancellationToken,Task<UpdateRelease>> check = null,Func<DateTimeOffset> now=null,
            Func<UpdateRelease,IProgress<UpdateProgress>,CancellationToken,Task<AppUpdate.PreparedUpdate>> download=null)
        {
            if(updateReminder!=null) return;
            backgroundUpdate=new BackgroundUpdate(download);
            backgroundUpdate.Changed+=RefreshUpdate;
            updateReminder=new UpdateReminder(dataDirectory,check,(release,arrived)=>{
                backgroundUpdate.SetRelease(release);
                RefreshUpdate();
            },now);
            updateReminder.SetEnabled(true);
        }

        private void RefreshUpdate()
        {
            var release=updateReminder.Latest;
            if(island!=null) island.SetUpdateNotice(release==null ? null : release.Version,updateReminder.Arrival,backgroundUpdate.State,backgroundUpdate.Transfer);
            if(activeAboutEditor!=null) activeAboutEditor.PresentRelease(release);
            else if(settingsWindow!=null && release!=null) AboutSettings.SetIndicator(settingsWindow,release);
        }

        private async void DownloadUpdate()
        {
            if(backgroundUpdate==null || exiting || (activeAboutEditor!=null && activeAboutEditor.Busy)) return;
            if(!await backgroundUpdate.Prepare() || exiting) return;
            var owner=Owner;
            if(!owner.IsVisible) new WindowInteropHelper(owner).EnsureHandle();
            var prompt=new Dialog(owner,"启格更新已就绪","立即安装","\uE895");
            prompt.Buttons.Children.OfType<Button>().Single(button=>button.IsCancel).Content="稍后";
            prompt.Fields.Children.Add(new TextBlock { Text="启格 v"+updateReminder.Latest.Version+" 已下载并通过校验。安装时会重启启格。",
                TextWrapping=TextWrapping.Wrap });
            var changes=updateReminder.Latest.Changes;
            if(!String.IsNullOrWhiteSpace(changes))
            {
                prompt.Fields.Children.Add(new Expander {
                    Header="更新日志", IsExpanded=false, Margin=new Thickness(0,12,0,0), FontWeight=FontWeights.SemiBold,
                    Foreground=prompt.Window.Foreground, HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Content=new ScrollViewer { MaxHeight=132, Margin=new Thickness(0,4,0,0), VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                        Content=new TextBlock { Text=changes, FontWeight=FontWeights.Normal, LineHeight=22, TextWrapping=TextWrapping.Wrap } }
                });
            }
            prompt.Status.Text="本次运行期间，也可以在「设置 → 关于」中安装。";
            prompt.Accept.Click+=(sender,args)=>prompt.Window.DialogResult=true;
            if(prompt.Window.ShowDialog()!=true || exiting || backgroundUpdate.State!=UpdateState.Ready) return;
            try { backgroundUpdate.Install(); ExitLauncher(); }
            catch(Exception error) { Notify("无法启动安装程序。"+error.GetBaseException().Message); }
        }

        internal void StartDock()
        {
            PrepareWorkArea();
            LoadDock();
        }

        private void PrepareWorkArea()
        {
            if(data.Settings.HideWindowsTaskbar)
            {
                try { taskbar.Apply(true); }
                catch(Exception error) { Trace.TraceError(error.Message); }
            }
            else WindowsTaskbar.Recover();
            ApplyTopBar(data.Settings);
        }

        private void LoadDock()
        {
            dockStarted=true;
            if (!data.Settings.HideDock && data.Settings.DockPins == null)
            {
                var defaults=SuggestedDockPins();
                if (defaults.Count > 0)
                {
                    var prefs=data.Settings.Copy();
                    prefs.DockPins=defaults;
                    if (Save(data.Entries,prefs)) return;
                }
            }
            UpdateDock();
        }

        private void ApplyTopBar(Preferences settings,ContentControl preview=null)
        {
            if(disposed || exiting) return;
            if(!settings.ShowTopBar)
            {
                if(topBar!=null) { topBar.Dispose(); topBar=null; }
                if(messageReminders!=null) messageReminders.Refresh();
                return;
            }
            if(topBar==null) topBar=new DesktopTopBar(()=>TogglePanel(true),move:MoveTopBar,schedules:schedules,
                dock:()=>dock,reorder:ReorderTopBar,launchPin:entry=>OpenDockApp(entry,null),
                revealFile:entry=>RevealFile(entry,true),launchNew:entry=>LaunchApp(entry,true),
                setPinned:SetTopBarPin,properties:ShowFileProperties,runAsAdmin:RunAsAdmin,reorderPins:ReorderDock);
            topBar.Apply(settings,preview);
            UpdateTopBarLibrary(settings);
            topBar.ObserveIsland(island==null ? null : island.HostWindow);
            if(messageReminders!=null) messageReminders.Refresh();
        }

        private void ReorderTopBar(TopBarAppOrder order)
        {
            if(completeSettings!=null) completeSettings();
            if(activeBarEditor!=null) { activeBarEditor.Reorder(order);return; }
            var prefs=data.Settings.Copy();
            prefs.TopBarOrder=order;
            if(Save(data.Entries,prefs)) ApplyTopBar(data.Settings);
        }

        private void MoveTopBar(AppBarEdge edge)
        {
            if(completeSettings!=null) completeSettings();
            if(activeBarEditor!=null)
            {
                activeBarEditor.SelectEdge(edge);
                return;
            }
            var prefs=data.Settings.Copy();
            prefs.TopBarEdge=edge;
            if(Save(data.Entries,prefs)) ApplyTopBar(data.Settings);
        }

        private List<string> SuggestedDockPins()
        {
            return data.Entries.Where(entry=>entry.KeepOnPanel && !entry.Unverified)
                .OrderByDescending(entry=>entry.LastOpenedUtcTicks)
                .Where(entry=>entry.IsShellApp || (DesktopDock.IsDockFile(entry.Target) && File.Exists(entry.Target)))
                .Select(entry=>entry.Target).Take(5).ToList();
        }

        private string[] previewPins;
        private List<AppEntry> previewEntries;
        private List<AppEntry> DockEntries(List<string> pins)
        {
            // Slider events all share the same ordered pin list. Rebuild
            // only on a pin or library change, retaining no unpinned rows.
            var paths=StringComparer.OrdinalIgnoreCase;
            if(pins==null || pins.Count==0)
            {
                previewPins=null;
                if(previewEntries==null || previewEntries.Count>0) previewEntries=new List<AppEntry>();
                return previewEntries;
            }
            if(previewPins!=null && pins.SequenceEqual(previewPins,paths)) return previewEntries;
            var wanted=new Dictionary<string,int>(pins.Count,paths);
            foreach(string path in pins)
                if(path!=null && !wanted.ContainsKey(path)) wanted.Add(path,wanted.Count);
            var found=new AppEntry[wanted.Count];
            foreach(var entry in data.Entries)
            {
                int i;
                if(!wanted.TryGetValue(entry.Target,out i)) continue;
                found[i]=entry;
                wanted.Remove(entry.Target);
                if(wanted.Count==0) break;
            }
            previewPins=pins.ToArray();
            return previewEntries=found.Where(entry=>entry!=null).ToList();
        }
        private List<AppEntry> UpdateTopBarLibrary(Preferences settings)
        {
            if(topBar==null) return null;
            var pins=settings.TopBarRunningApps ? DockEntries(settings.DockPins) : null;
            topBar.SetLibrary(data.Entries,settings,pins);
            return pins;
        }

        private void UpdateDock()
        {
            if (!dockStarted) return;
            var settings=CurrentVisualSettings;
            var pins=UpdateTopBarLibrary(settings);
            if (settings.HideDock)
            {
                if(pins==null) { previewPins=null; previewEntries=null; }
                if (dock != null) { dock.Dispose(); dock=null; }
                dockAnimations.Configure((settings.Dock ?? new DockSettings()).Normalized());
                return;
            }
            if (dock == null) dock=new DesktopDock(OpenDockApp,PinDockAt,ReorderDock,dockAnimations,dataDirectory,
                openDockSettings:()=>OpenSettingsPage("DockTab")) { OpenLauncher=()=>TogglePanel(true),QuitLauncher=ExitLauncher,
                    RunningChanged=apps=>{if(topBar!=null) topBar.ShowRunning(apps);} };
            dock.Apply(pins ?? DockEntries(settings.DockPins),(settings.Appearance ?? AppearanceSettings.Default()).Accent,settings.Dock);
            UpdateDockPreviewLayer();
        }

        private void UpdateDockPreviewLayer()
        {
            if(dock==null) return;
            var w=settingsWindow;
            bool preview=w!=null && w.IsActive && w.WindowState!=WindowState.Minimized &&
                ((RadioButton)w.FindName("DockTab")).IsChecked==true;
            dock.PreviewBehind(preview ? w : null);
        }

        private void ReorderDock(List<string> visible)
        {
            if(activeDockEditor==null && completeSettings!=null) completeSettings();
            if (activeDockEditor!=null)
            {
                activeDockEditor.Reorder(visible);
                return;
            }
            var prefs=data.Settings.Copy();
            prefs.DockPins=DockItemOrder.ReorderPins(prefs.DockPins,visible);
            Save(data.Entries,prefs);
        }

        private int DockPinIndex(string path)
        {
            return data.Settings.DockPins == null ? -1 :
                data.Settings.DockPins.FindIndex(pin=>String.Equals(path,pin,StringComparison.OrdinalIgnoreCase));
        }

        private void PinDock(AppEntry app)
        {
            PinDockAt(app,int.MaxValue);
        }

        private void SetTopBarPin(AppEntry entry,bool pinned)
        {
            if(disposed || exiting || entry==null) return;
            if(pinned) AddDockPin(entry,int.MaxValue,false);
            else EditDockPin(entry.Target,0);
        }

        private void PinDockAt(AppEntry app,int index)
        {
            AddDockPin(app,index,true);
        }

        private void AddDockPin(AppEntry app,int index,bool showDock)
        {
            if(activeDockEditor==null && completeSettings!=null) completeSettings();
            var paths=StringComparer.OrdinalIgnoreCase;
            var existing=data.Entries.FirstOrDefault(entry=>paths.Equals(entry.Target,app.Target))
                ?? data.Entries.FirstOrDefault(entry=>paths.Equals(entry.Target,app.DroppedShortcut) ||
                    paths.Equals(entry.ComparisonTarget,app.ComparisonTarget));
            var entries=data.Entries;
            var prefs=data.Settings.Copy();
            if (existing == null)
            {
                existing=app.ForCollection(true);
                entries=new List<AppEntry>(entries) { existing };
            }
            else if (app.DroppedShortcut!=null && existing.Target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) &&
                !paths.Equals(existing.Target,app.Target))
            {
                // A collected desktop shortcut may be the very file Explorer is about to remove.
                var replacement=existing.WithTarget(app.Target);
                prefs=DockShortcuts.Redirect(prefs,existing.Target,replacement.Target);
                entries=entries.Select(entry=>entry==existing ? replacement : entry).ToList();
                existing=replacement;
            }
            if (activeDockEditor != null)
            {
                if (entries!=data.Entries && !SaveLibrary(entries,prefs,data.CategoryOrder,null)) return;
                activeDockEditor.RefreshEntries(data.Entries,data.Settings.DockPins ?? SuggestedDockPins());
                activeDockEditor.Pin(existing.Target,index);
                if (main!=null) QueueSearch();
                return;
            }
            prefs.DockPins=new List<string>(prefs.DockPins ?? Enumerable.Empty<string>());
            if (!prefs.DockPins.Contains(existing.Target,paths)) prefs.DockPins.Insert(Math.Min(index,prefs.DockPins.Count),existing.Target);
            if(showDock) prefs.HideDock=false;
            if (SaveLibrary(entries,prefs,data.CategoryOrder,entries==data.Entries ? group : null) && main != null) QueueSearch();
        }

        private void EditDockPin(string target,int direction)
        {
            if(activeDockEditor==null && completeSettings!=null) completeSettings();
            if (activeDockEditor!=null)
            {
                activeDockEditor.RefreshEntries(data.Entries,data.Settings.DockPins ?? SuggestedDockPins());
                activeDockEditor.EditPin(target,direction);
                return;
            }
            int index=DockPinIndex(target);
            if (index < 0) return;
            var prefs=data.Settings.Copy();
            prefs.DockPins=new List<string>(prefs.DockPins);
            if (direction == 0)
            {
                prefs.DockPins.RemoveAt(index);
            }
            else
            {
                int next=index+direction;
                if (next < 0 || next >= prefs.DockPins.Count) return;
                prefs.DockPins.RemoveAt(index);
                prefs.DockPins.Insert(next,target);
            }
            Save(data.Entries,prefs);
        }

        private void OpenDockApp(AppEntry entry,IslandNotice window)
        {
            if (window != null)
            {
                var result=IslandNoticeActions.Open(window);
                if (result == IslandNoticeOpen.Application) return;
                if (result == IslandNoticeOpen.ForegroundDenied)
                {
                    if(tray!=null) tray.ShowBalloonTip(3000,"启格 Dock","Windows 拦截了窗口切换，可以从任务栏选择「"+entry.Name+"」。");
                    return;
                }
            }
            LaunchApp(entry, true);
        }

        internal void RepairLoginTask()
        {
            if (disposed || loginTask == null) return;
            try { loginTask.Repair(data.Settings); }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.IO.IOException) { }
        }
        private void UpdateIsland()
        {
            if (!islandStarted) return;
            if (data.Settings.DisableAutoUsbMirror)
            {
                if (usbPhoneWatcher != null) { usbPhoneWatcher.Dispose(); usbPhoneWatcher = null; }
            }
            else if (usbPhoneWatcher == null)
            {
                usbPhoneWatcher = new AndroidPhoneUsbWatcher(phoneTools, () => phone != null && phone.WaitingForUsb, PhoneWindow, PhoneError);
                usbPhoneWatcher.Start(hotkeySource);
            }
            ApplyIslandDisplay(CurrentVisualSettings);
        }

        private async Task<IslandNoticeOpen> OpenReminder(IslandNotice item,CancellationToken token)
        {
            if(item.Schedule==null) return (await IslandNoticeWorker.Run(item,true,token)).Opened;
            ScheduleDialog.Open(schedules,item.Schedule.Start,item.Schedule);
            return IslandNoticeOpen.Application;
        }

        private void ApplyIslandDisplay(Preferences settings)
        {
            if (!islandStarted) return;
            if(messageReminders==null)
                messageReminders=new MessageReminders(new NoticeMonitor(dataDirectory),()=>dock,
                    ()=>topBar==null ? null : topBar.MessageHost,()=>data.Settings,OpenReminder);
            messageReminders.Configure(hotkeySource,settings);
            if (island == null && !settings.HideIsland)
            {
                island = new DesktopIsland(() => OpenSettingsPage("IslandTab"),(channel,clearedThrough) =>
                {
                    var prefs = data.Settings.Copy();
                    prefs.ClearIslandNotices(channel,clearedThrough);
                    if(!Save(data.Entries,prefs)) return null;
                    messageReminders.Observe();
                    return data.Settings;
                },OpenIslandMusic,saveTodos: todos =>
                {
                    var prefs = data.Settings.Copy();
                    prefs.IslandTodos = todos;
                    return Save(data.Entries,prefs);
                }, showPhone: () => PhoneWindow().Show(), noticeDirectory: dataDirectory,
                    wallpaper: new PetWallpaper(dataDirectory),sharedMonitor:messageReminders.Monitor,openNotice:OpenReminder,
                    openUpdate: () => ShowSettingsPage("AboutTab",true),downloadUpdate: DownloadUpdate,
                    saveAlwaysVisible: value =>
                    {
                        var prefs = data.Settings.Copy();
                        prefs.IslandAlwaysVisible = value;
                        if (!Save(data.Entries,prefs)) return false;
                        if (settingsWindow!=null && completeSettings==null)
                            ((CheckBox)settingsWindow.FindName("IslandAlwaysVisible")).IsChecked=value;
                        return true;
                    }, savePosition: position =>
                    {
                        var prefs = data.Settings.Copy();
                        prefs.IslandPosition = position;
                        return Save(data.Entries,prefs);
                    });
            }
            if(island==null) return;
            island.Apply(settings);
            if(topBar!=null) topBar.ObserveIsland(island.HostWindow);
            if(!settings.HideIsland && updateReminder!=null && updateReminder.Latest!=null)
                island.SetUpdateNotice(updateReminder.Latest.Version,updateReminder.Arrival,backgroundUpdate.State,backgroundUpdate.Transfer);
        }

        private AndroidPhoneWindow PhoneWindow()
        {
            return phone ?? (phone = new AndroidPhoneWindow(phoneTools, manualUsb: () =>
            {
                if (usbPhoneWatcher != null) usbPhoneWatcher.ClaimManualUsb();
            }));
        }

        private void PhoneError(string message)
        {
            if (!disposed && tray!=null) tray.ShowBalloonTip(4000, "USB 手机投屏", message);
        }

        private async Task<string> OpenIslandMusic(MusicWindowAction action)
        {
            string target = CurrentVisualSettings.IslandMusicTarget;
            try
            {
                if (target == WindowsMusicTarget)
                {
                    if (action!=MusicWindowAction.Hide) await DesktopShell.RunAsync(()=>DesktopShell.Open(WindowsMusicTarget,
                        style: action==MusicWindowAction.Show ? ProcessWindowStyle.Normal : ProcessWindowStyle.Minimized));
                    return null;
                }

                bool useDefault = String.IsNullOrEmpty(target);
                var entry = useDefault ? data.Entries.Where(item => IsNetEaseMusic(item) && IsAvailableMusicEntry(item))
                    .OrderBy(item => AlphabetBar.Initial(item.Name)).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault() :
                    data.Entries.FirstOrDefault(item => String.Equals(item.Target,target,StringComparison.OrdinalIgnoreCase));
                if (entry != null)
                {
                    if (await ApplyIslandMusicWindow(entry,action)) RecordLaunch(entry, true);
                    return null;
                }
                if (!useDefault)
                {
                    await ApplyIslandMusicWindow(AppEntry.FromFile(target,"",false),action);
                    return null;
                }

                string registered = RegisteredNetEaseMusic();
                if (registered != null)
                {
                    await ApplyIslandMusicWindow(AppEntry.FromFile(registered,"",false),action);
                    return null;
                }
                if (await IslandPlayback.SetNetEaseWindow(null,action==MusicWindowAction.Show) || action==MusicWindowAction.Hide) return null;
                var menu = await Discovery.StartMenu(CancellationToken.None);
                if (disposed) return null;
                var player = menu.Entries.FirstOrDefault(item => IsNetEaseMusic(item) && IsAvailableMusicEntry(item));
                if (player == null) return "未找到网易云音乐。可在设置中选择其他播放器。";
                await ApplyIslandMusicWindow(player,action);
                return null;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is Win32Exception || error is ArgumentException ||
                    error is UnauthorizedAccessException || error is SecurityException || error is InvalidOperationException || error is COMException)) throw;
                return "无法打开音乐播放器。可在设置中重新选择。";
            }
        }

        private static async Task<bool> ApplyIslandMusicWindow(AppEntry entry,MusicWindowAction action)
        {
            string executable=IslandPlayback.MusicExecutable(entry.Target);
            bool netEase=IslandPlayback.Matches("cloudmusic",IslandPlayback.PlayerKey(entry.Target));
            bool show=action==MusicWindowAction.Show;
            if (netEase && await IslandPlayback.SetNetEaseWindow(executable,show)) return false;
            if (!netEase && !show && IslandPlayback.MinimizeRunningPlayer(executable)) return false;
            if (action==MusicWindowAction.Hide) return false;
            if (netEase && !show && File.Exists(executable))
            {
                var shortcut=entry.Target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) ? LauncherFiles.ReadShortcut(entry.Target,false) : null;
                string arguments=shortcut==null ? "--min" : (shortcut.Arguments+" --min").Trim();
                string folder=shortcut!=null && Directory.Exists(shortcut.WorkingDirectory) ? shortcut.WorkingDirectory : Path.GetDirectoryName(executable);
                await DesktopShell.RunAsync(()=>DesktopShell.Open(executable,arguments,folder,ProcessWindowStyle.Hidden));
            }
            else await DesktopShell.RunAsync(()=>entry.Clone().Launch(show ? ProcessWindowStyle.Normal : ProcessWindowStyle.Minimized));
            return true;
        }

        private static bool IsAvailableMusicEntry(AppEntry entry) { return entry.IsShellApp || File.Exists(entry.Target); }

        private static bool IsNetEaseMusic(AppEntry entry)
        {
            return String.Equals(entry.Name,"网易云音乐",StringComparison.Ordinal) || entry.SearchFileNames()
                .Any(file => String.Equals(file,"cloudmusic.exe",StringComparison.OrdinalIgnoreCase));
        }

        private static string RegisteredNetEaseMusic()
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser,RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64,RegistryView.Registry32 })
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(hive,view))
                    using (var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\cloudmusic.exe"))
                    {
                        string value = key == null ? null : key.GetValue("") as string;
                        if (String.IsNullOrWhiteSpace(value)) continue;
                        string candidate = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                        if (Path.IsPathRooted(candidate) && File.Exists(candidate)) return candidate;
                    }
                }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
                catch (IOException) { }
            }
            return null;
        }

        private IEnumerable<Row> IslandMusicPlayers()
        {
            string[] names = { "音乐", "酷狗", "酷我", "QQMusic", "CloudMusic", "MusicFree", "Spotify", "AIMP", "foobar2000", "Apple Music" };
            // Avoid probing every executable (including disconnected shares) when
            // opening settings. The searchable names are already in memory.
            foreach(var row in libraryRows)
            {
                string[] files=null;
                foreach(string name in names)
                {
                    if(row.Name.IndexOf(name,StringComparison.OrdinalIgnoreCase)<0)
                    {
                        if(files==null) files=row.SearchFileNames;
                        bool matched=false;
                        foreach(string file in files)
                            if(file!=null && file.IndexOf(name,StringComparison.OrdinalIgnoreCase)>=0) { matched=true; break; }
                        if(!matched) continue;
                    }
                    if(IsAvailableMusicEntry(row.Entry)) yield return row;
                    break;
                }
            }
        }

        private void FillIslandMusicChoices(ComboBox combo,string target)
        {
            target = target ?? "";
            var choices = new List<ComboBoxItem>
            {
                new ComboBoxItem { Tag="", Content="网易云音乐（默认）" },
                new ComboBoxItem { Tag=WindowsMusicTarget, Content="Windows 音乐" }
            };
            choices.AddRange(IslandMusicPlayers().Where(row => !IsNetEaseMusic(row.Entry))
                .Select(row => new ComboBoxItem { Tag=row.Entry.Target, Content=row.Name }));
            var selected = choices.FirstOrDefault(choice => String.Equals((string)choice.Tag,target,StringComparison.OrdinalIgnoreCase));
            if (selected == null)
            {
                var row = libraryRows.FirstOrDefault(item => String.Equals(item.Entry.Target,target,StringComparison.OrdinalIgnoreCase));
                string name = row != null ? row.Name : Path.GetFileNameWithoutExtension(target);
                selected = new ComboBoxItem { Tag=target, Content=name };
                choices.Add(selected);
            }
            combo.ItemsSource = choices;
            combo.SelectedItem = selected;
        }

        private void OpenSettingsPage(string tab)
        {
            ShowSettingsPage(tab,false);
        }

        // ShowDialog disables the thread's visible windows before raising SourceInitialized.
        // Restore only previously interactive desktop widgets, once. Nested dialogs stay modal.
        private static void KeepWidgetInteractive(Window dialog,Window widget)
        {
            if(widget==null || !widget.IsVisible) return;
            var native=new WindowInteropHelper(widget);
            var handle=native.Handle;
            if(WindowEvents.Widget!=null ? WindowEvents.Widget(handle,0)==0 : !IsWindowEnabled(handle)) return;
            dialog.SourceInitialized+=(s,e)=>{
                if(!widget.IsVisible || native.Handle!=handle) return;
                if(WindowEvents.Widget!=null) WindowEvents.Widget(handle,1);
                else EnableWindow(handle,true);
            };
        }

        private void ShowSettingsPage(string tab,bool startUpdate)
        {
            if(settingsWindow!=null)
            {
                if(tab!=null) ((RadioButton)settingsWindow.FindName(tab)).IsChecked = true;
                if(settingsWindow.WindowState==WindowState.Minimized) settingsWindow.WindowState=WindowState.Normal;
                settingsWindow.Activate();
                if(startUpdate) activeAboutEditor.StartUpdateFromNotice();
                return;
            }
            bool dockFirst=tab=="DockTab";
            var pins=dockFirst && data.Settings.DockPins==null ? Task.Run(()=>SuggestedDockPins()) : null;
            bool libraryFirst=tab==null || tab=="LibraryTab";
            var w=Views.Load<Window>(dockFirst ? "DockSettingsView.xaml" :
                libraryFirst ? "LibrarySettingsView.xaml" : "Settings.xaml");
            // A settings-only session needs the shared styles and library rows,
            // but no panel HWND, wallpaper, grid, hot tiles or keyboard hooks.
            if(main==null)
            {
                w.Resources.MergedDictionaries.Add(Views.Load<ResourceDictionary>("PanelStyles.xaml"));
            }
            else w.Resources.MergedDictionaries.Add(main.Resources);
            w.Resources.MergedDictionaries.Add(Views.Load<ResourceDictionary>("QigeLogo.xaml"));
            if (main==null || !main.IsVisible)
            {
                if(main!=null) new WindowInteropHelper(main).EnsureHandle();
                w.WindowStartupLocation=WindowStartupLocation.CenterScreen;
            }
            if(main!=null) w.Owner=main;
            settingsWindow=w;
            try
            {
                ConfigureSettings(w,tab,pins);
                if(startUpdate) w.Loaded+=(s,e)=>activeAboutEditor.StartUpdateFromNotice();
                if(island!=null) KeepWidgetInteractive(w,island.HostWindow);
                if(dock!=null) KeepWidgetInteractive(w,dock.HostWindow);
                if(topBar!=null) KeepWidgetInteractive(w,topBar.HostWindow);
                w.Activated+=(s,e)=>UpdateDockPreviewLayer();
                w.Deactivated+=(s,e)=>{if(dock!=null) dock.PreviewBehind(null);};
                w.ShowDialog();
            }
            finally
            {
                var finish=finishVisualPreview;
                finishVisualPreview=null;
                visualSettings=null;
                activeDockEditor=null;
                completeSettings=null;
                librarySearch=null;
                activeBarEditor=null;
                activeAboutEditor=null;
                if(finish!=null) finish();
                settingsWindow=null;
                if(main==null)
                {
                    if(ReferenceEquals(Application.Current.MainWindow,w)) Application.Current.MainWindow=null;
                    ReleaseLibraryRows();
                }
                if(dock!=null) dock.PreviewBehind(null);
                if(!disposed && !exiting && main!=null)
                {
                    if(main.IsVisible) search.Focus();
                    else releasePanel.Start();
                }
            }
        }

        // One draft for the desktop Dock and the settings window, including
        // changes made before the first visit to another page.
        private sealed class SettingsSession
        {
            internal DockSettingsEditor Dock;
            internal AppearanceEditor Appearance;
            internal bool DockEdited;
            internal bool PanelEdited,GroupPreviewed,Committed;
            internal Action<Preferences> ReadPanel;
            internal Action RestorePanel,RefreshMusic;
            internal List<Row> DockRows;
            internal RoutedEventHandler Navigate,Apply;
            internal void ReadDock(Preferences draft,Launcher launcher)
            {
                if(!DockEdited) return;
                draft.Dock=Dock.Settings;
                draft.HideDock=!Dock.Visible;
                if(Dock.PinsChanged) draft.DockPins=Dock.Pins;
                else if(Dock.Visible && draft.DockPins==null)
                    draft.DockPins=DockRows==null ? launcher.SuggestedDockPins() : Dock.Pins;
            }
        }

        private static void AttachSettingsBody(Window w,string name)
        {
            var body=(FrameworkElement)((DataTemplate)w.Resources[name+"Body"]).LoadContent();
            var pane=(FrameworkElement)w.FindName(name+"Pane");
            // Keep search, keyboard navigation and control bindings in the
            // window's original name scope on the first switch.
            RegisterSettingsControls(w,body);
            body.ClearValue(NameScope.NameScopeProperty);
            if(pane is ScrollViewer) ((ScrollViewer)pane).Content=body;
            else ((System.Windows.Controls.Panel)pane).Children.Add(body);
        }
        private static void RegisterSettingsControls(Window window,FrameworkElement parent)
        {
            if(!String.IsNullOrEmpty(parent.Name)) window.RegisterName(parent.Name,parent);
            foreach(object child in LogicalTreeHelper.GetChildren(parent))
                if(child is FrameworkElement) RegisterSettingsControls(window,(FrameworkElement)child);
        }
        private void ConfigureSettings(Window w,string initialPage,Task<List<string>> pins)
        {
            var session=new SettingsSession();
            var names=new[]{"Library","Options","Island","Dock","Appearance","Cursor","About"};
            var tabs=Array.ConvertAll(names,n=>(RadioButton)w.FindName(n+"Tab"));
            var panes=Array.ConvertAll(names,n=>(FrameworkElement)w.FindName(n+"Pane"));
            var switches=(StackPanel)w.FindName("DockVisibility");
            ((Border)w.FindName("SettingsContent")).SizeChanged+=(s,e)=>{
                double width=e.NewSize.Width,height=e.NewSize.Height;
                int size=SettingsEngine.Resize!=null ? SettingsEngine.Resize(width,height) :
                    (height<530 ? 31 : 40) | (width<730 ? 256 : 0);
                if(e.WidthChanged) switches.Orientation=(size&256)!=0 ? Orientation.Vertical : Orientation.Horizontal;
                if(e.HeightChanged) foreach(var tab in tabs) tab.Height=size&255;
            };
            ((Button)w.FindName("HideButton")).Click += (sender, args) => { w.Close(); if(main!=null) main.Hide(); };
            ((Button)w.FindName("ExitButton")).Click += (sender, args) => ExitLauncher();
            w.PreviewKeyDown+=(sender,args)=>{
                if(args.Key!=Key.F5 || args.KeyboardDevice.Modifiers!=ModifierKeys.None) return;
                var shortcut=w.FindName("Hotkey") as TextBox;
                if(shortcut!=null && (args.OriginalSource==shortcut || shortcut.IsKeyboardFocusWithin)) return;
                args.Handled=true;
                if(!args.IsRepeat) w.Close();
            };
            foreach(var pane in panes)
                if(pane is ScrollViewer) pane.Resources[typeof(ScrollBar)]=w.Resources["RailScroll"];
            ((ScrollViewer)w.FindName("SettingsNavigationScroll")).Resources[typeof(ScrollBar)]=w.Resources["RailScroll"];
            ((ListBox)w.FindName("SettingMatches")).Resources[typeof(ScrollBar)]=w.Resources["RailScroll"];
            if(w.Resources.Contains("AboutBody"))
            {
                if(updateReminder!=null && updateReminder.Latest!=null) AboutSettings.SetIndicator(w,updateReminder.Latest);
            }
            else activeAboutEditor=new AboutSettings(w,ExitLauncher,updateReminder,backgroundUpdate);
            bool libraryFirst=initialPage==null || initialPage=="LibraryTab";
            session.Appearance=new AppearanceEditor(w,data.Settings.Appearance,()=>DefaultWallpaper,deferControls:libraryFirst);
            Action bindDock=()=>{
                activeDockEditor=session.Dock=new DockSettingsEditor(w,data.Settings,data.Settings.DockPins ?? new List<string>(),deferPreview:true);
                session.Dock.Changed+=()=>{session.DockEdited=true;UpdateDock();};
            };
            Action bindLibrary=()=>{
                if(main==null) IndexLibrary();
                BindLibraryPage(w,session);
            };
            if(!libraryFirst) bindDock();
            if(!hotkey) ((TextBlock)w.FindName("Feedback")).Text="快捷键被占用，可在「面板与启动」中更换。";
            Action complete=()=>{
                if(session.Navigate!=null) return;
                completeSettings=null;
                if(activeAboutEditor==null)
                {
                    AttachSettingsBody(w,"About");
                    activeAboutEditor=new AboutSettings(w,ExitLauncher,updateReminder,backgroundUpdate);
                }
                if(initialPage=="DockTab")
                    foreach(string page in new[]{"Library","Options","Island","Cursor"}) AttachSettingsBody(w,page);
                if(libraryFirst)
                {
                    foreach(string page in new[]{"Dock","Options","Island","Cursor","Appearance"})
                        AttachSettingsBody(w,page);
                    session.Appearance.BindControls(session.Appearance.Settings);
                    bindDock();
                }
                else bindLibrary();
                if(session.DockRows!=null) session.DockRows=libraryRows;
                BindSettingsPages(w,session,tabs);
            };
            completeSettings=complete;
            ((TextBox)w.FindName("FindSetting")).TextChanged+=(s,e)=>complete();
            new SettingsFinder(w);
            ((Button)w.FindName("Apply")).Click+=(s,e)=>{complete();session.Apply(s,e);};
            RoutedEventHandler navigate=(sender,args)=>{
                int page=Array.IndexOf(tabs,(RadioButton)sender);
                int mask=SettingsEngine.PageMask(page,libraryFirst,session.Navigate!=null);
                if((mask&SettingsEngine.FullEditor)!=0) complete();
                for(int i=0;i<panes.Length;i++)
                {
                    var next=(mask&(1<<i))!=0 ? Visibility.Visible : Visibility.Collapsed;
                    if(panes[i].Visibility!=next) panes[i].Visibility=next;
                }
                ((TextBlock)w.FindName("PageTitle")).Text=(string)tabs[page].Content;
                if((mask&SettingsEngine.DockOnly)==0) {session.Navigate(sender,args);return;}
                session.Appearance.PrepareBackdrop();
                session.Dock.PreparePreview(w);
                session.Dock.RefreshEntries(data.Entries,data.Settings.DockPins ??
                    (pins==null ? SuggestedDockPins() : pins.GetAwaiter().GetResult()));
                pins=null;
                session.DockRows=libraryRows;
                if(island!=null) island.EndWidgetPreview();
                visualSettings=()=>{var draft=data.Settings.Copy();session.ReadDock(draft,this);return draft;};
                finishVisualPreview=()=>{if(session.DockEdited && !disposed && !exiting) UpdateDock();};
            };
            foreach(var tab in tabs) tab.Checked+=navigate;
            if(libraryFirst)
            {
                bindLibrary();
                visualSettings=()=>{var draft=data.Settings.Copy();session.ReadPanel(draft);return draft;};
                finishVisualPreview=()=>{if(!disposed && !exiting) session.RestorePanel();};
            }
            else ((RadioButton)w.FindName(initialPage)).IsChecked=true;
        }

        private void BindLibraryPage(Window w,SettingsSession session)
        {
            var status=(TextBlock)w.FindName("Feedback");
            bool fillingGroups=false;
            var originalGroup=group;
            var entries=(ListBox)w.FindName("Entries");
            ((ScrollViewer)w.FindName("LibraryScroll")).Resources[typeof(ScrollBar)]=w.Resources["RailScroll"];
            entries.Resources[typeof(ScrollBar)] = w.Resources["RailScroll"];
            var filter=(TextBox)w.FindName("Filter");
            w.PreviewKeyDown+=(s,e)=>{
                if(!filter.IsVisible) return;
                if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control)
                {
                    filter.Focus();
                    filter.SelectAll();
                    e.Handled=true;
                }
                else if(e.Key==Key.Escape && filter.IsKeyboardFocused && filter.Text.Length>0)
                {
                    filter.Clear();
                    e.Handled=true;
                }
            };
            var edit=(Button)w.FindName("EditEntry");
            var move=(Button)w.FindName("MoveEntries");
            var remove=(Button)w.FindName("RemoveEntry");
            var selectAll=(Button)w.FindName("SelectEntries");
            var manageGroups=(Button)w.FindName("ManageGroups");
            var count=(TextBlock)w.FindName("EntryCount");
            var alphabet = new AlphabetBar((Style)w.Resources["LetterButton"], initial =>
            {
                var row = entries.Items.Cast<Row>().FirstOrDefault(item => item.SortInitial == initial);
                if (row != null) AlphabetBar.JumpTo(entries, row);
            });
            ((ContentControl)w.FindName("EntryAlphabet")).Content = alphabet;
            foreach (Button letter in alphabet.Children)
                letter.SetResourceReference(Control.ForegroundProperty,"SettingsBody");
            var groupChoice=(ComboBox)w.FindName("DefaultGroup");
            var modes=(ListBox)w.FindName("TabStyle");
            modes.ItemsSource=new[]{"自动","顶部","左侧","隐藏","底部"};
            modes.SelectedIndex=Math.Max(0,Math.Min(4,data.Settings.TabMode));
            var showSettingsButton=(CheckBox)w.FindName("ShowSettingsButton");
            showSettingsButton.IsChecked=!data.Settings.HideSettingsButton;
            Action fillGroups=()=>{
                var groups=Groups();
                groups.Insert(0, new CategoryItem { Key=null, Name="全部收纳", Count=data.Entries.Count });
                var previous=groupChoice.SelectedItem as CategoryItem;
                string selectedKey=session.GroupPreviewed && previous!=null ? previous.Key : data.Settings.DisplayCategory;
                fillingGroups=true;
                try
                {
                    groupChoice.ItemsSource=groups;
                    groupChoice.SelectedItem=groups.FirstOrDefault(g=>String.Equals(g.Key,selectedKey,StringComparison.CurrentCultureIgnoreCase))??groups[0];
                }
                finally { fillingGroups=false; }
            };
            Action updateSelection=()=>{
                int selected = entries.SelectedItems.Count;
                int buttons=SettingsEngine.Select!=null ? SettingsEngine.Select(entries.Items.Count,selected) :
                    (selected==1 ? 1 : 0) | (selected>0 ? 2 : 0) | (selected<entries.Items.Count ? 4 : 0);
                edit.IsEnabled=(buttons&1)!=0;
                move.IsEnabled=remove.IsEnabled=(buttons&2)!=0;
                selectAll.IsEnabled=(buttons&4)!=0;
                ((Grid)w.FindName("LibraryPane")).Tag=entries.HasItems;
                count.Text = entries.Items.Count + " 项" + (selected == 0 ? "" : "  ·  已选 " + selected + " 项");
            };
            Action<bool> fillList=keepSelection=>{
                var previous=keepSelection && entries.SelectedItems.Count!=0 ?
                    new HashSet<string>(entries.SelectedItems.Cast<Row>().Select(row=>row.Entry.Target),StringComparer.OrdinalIgnoreCase) : null;
                var filtered=FilterLibrary(filter.Text, includeEntryDetails: true);
                var rows=filtered as List<Row> ?? filtered.ToList();
                entries.ItemsSource=rows;
                uint available=0;
                foreach(var row in rows)
                {
                    if(previous!=null && previous.Contains(row.Entry.Target)) entries.SelectedItems.Add(row);
                    if(row.SortInitial>0 && row.SortInitial<=26) available|=1u<<(row.SortInitial-1);
                }
                alphabet.SetAvailable(available);
                updateSelection();
            };
            Action refresh=()=>{
                fillGroups();
                fillList(true);
                if(session.RefreshMusic!=null) session.RefreshMusic();
            };
            AttachFileDrops((Grid)w.FindName("LibraryPane"), (paths, sourceElement) =>
            {
                int before = data.Entries.Count;
                ImportFiles(paths,null);
                refresh();
                int added = data.Entries.Count - before;
                if (added > 0) status.Text = "已收纳 " + added + " 个软件。";
            });
            refresh();
            session.ReadPanel=draft=>{
                if(session.PanelEdited)
                {
                    draft.TabMode=modes.SelectedIndex;
                    draft.HideSettingsButton=showSettingsButton.IsChecked!=true;
                    if(session.GroupPreviewed)
                    {
                        var selected=groupChoice.SelectedItem as CategoryItem;
                        draft.DisplayCategory=selected==null?null:selected.Key;
                    }
                }
            };
            session.RestorePanel=()=>{
                if(session.GroupPreviewed && !session.Committed)
                {
                    group=originalGroup;
                    RebuildGroups();
                    QueueSearch();
                }
                else if(session.PanelEdited) UpdateTabs();
            };
            Action previewPanel=()=>{session.PanelEdited=true;UpdateTabs();};
            modes.SelectionChanged+=(s,e)=>previewPanel();
            showSettingsButton.Checked+=(s,e)=>previewPanel();
            showSettingsButton.Unchecked+=(s,e)=>previewPanel();
            groupChoice.SelectionChanged+=(s,e)=>{
                if(fillingGroups || groupChoice.SelectedItem==null) return;
                session.PanelEdited=true;
                session.GroupPreviewed=true;
                group=((CategoryItem)groupChoice.SelectedItem).Key;
                RebuildGroups();
                QueueSearch();
            };
            filter.TextChanged+=(s,e)=>fillList(false);
            entries.SelectionChanged+=(s,e)=>updateSelection();
            w.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>{
                var source=e.OriginalSource as Button;
                if(source==null || !source.IsEnabled || source.Name.Length==0 || w.FindName(source.Name)!=source) return;
                switch(ControlBindings.Button(ControlBindings.Surface.Library,source.Name,entries.SelectedItems.Count))
                {
                    case ButtonAction.ClearFilter: filter.Clear();filter.Focus();return;
                    case ButtonAction.SelectEntries: entries.SelectAll();entries.Focus();return;
                    case ButtonAction.ManageGroups: ManageGroups();refresh();return;
                    case ButtonAction.EditEntry:
                        var row=entries.SelectedItem as Row;
                        if(row!=null) {Edit(row.Entry);refresh();}
                        return;
                    case ButtonAction.MoveEntries:
                        MoveToGroup(w,entries.SelectedItems.Cast<Row>().Select(item=>item.Entry).ToList());
                        refresh();return;
                    case ButtonAction.ScanFolder: ChooseFolder();refresh();return;
                    case ButtonAction.AddFile: PickFiles();refresh();return;
                    case ButtonAction.ImportMenu: Import(null);refresh();return;
                    case ButtonAction.RemoveEntry: break;
                    default: return;
                }
                var selected = entries.SelectedItems.Cast<Row>().ToList();
                if (selected.Count == 0) return;
                var confirm = new Dialog(w, "移出软件", "移出收纳库", "\uE74D", destructive:true);
                string selection = selected.Count == 1 ? "「" + selected[0].Name + "」" : selected.Count + " 项软件";
                confirm.Fields.Children.Add(new TextBlock { Text = "将" + selection + "移出收纳库？", TextWrapping = TextWrapping.Wrap });
                confirm.Status.Text = "只移除收纳记录，原文件将保留。";
                var targets = new HashSet<string>(selected.Select(row => row.Entry.Target), StringComparer.OrdinalIgnoreCase);
                confirm.Accept.Click += (sender,args) =>
                {
                    if (Save(data.Entries.Where(item => !targets.Contains(item.Target)).ToList(), data.Settings))
                        confirm.Window.DialogResult = true;
                };
                if (confirm.Window.ShowDialog() == true)
                {
                    refresh();
                    QueueSearch();
                    status.Text = "已移出" + selection + "。";
                }
            }));
        }

        private void BindSettingsPages(Window w,SettingsSession session,RadioButton[] tabs)
        {
            bool islandEdited=false, animationsEdited=false, appearanceEdited=false;
            bool topBarEdited=false, refreshingSettings=false;
            ((ScrollViewer)w.FindName("CursorGalleryScroll")).Resources[typeof(ScrollBar)]=w.Resources["RailScroll"];
            TopBarSettings barEditor=null;
            activeBarEditor=barEditor=new TopBarSettings(w,data.Settings,()=>{
                topBarEdited=true;
                ApplyTopBar(CurrentVisualSettings,barEditor.Preview);
            });
            var showIsland=(CheckBox)w.FindName("ShowIsland");
            showIsland.IsChecked=!data.Settings.HideIsland;
            var messageSwitch=(CheckBox)w.FindName("MessageReminders");
            messageSwitch.IsChecked=!data.Settings.DisableMessageReminders;
            var islandAlwaysVisible=(CheckBox)w.FindName("IslandAlwaysVisible");
            islandAlwaysVisible.IsChecked=data.Settings.IslandAlwaysVisible;
            var petWallpaper=(CheckBox)w.FindName("PetClickWallpaper");
            petWallpaper.IsChecked=!data.Settings.DisablePetWallpaper;
            var wallpaperSource=(ListBox)w.FindName("PetWallpaperSource");
            wallpaperSource.ItemsSource=new[]{"哲风壁纸","Wallpaper Engine"};
            wallpaperSource.SelectedIndex=data.Settings.UseWallpaperEngine ? 1 : 0;
            var dockEditor=session.Dock;
            var hideTaskbar=(CheckBox)w.FindName("HideWindowsTaskbar");
            hideTaskbar.IsChecked=data.Settings.HideWindowsTaskbar;
            var autoUsbMirror=(CheckBox)w.FindName("AutoUsbMirror");
            autoUsbMirror.IsChecked=!data.Settings.DisableAutoUsbMirror;
            var islandCity=(TextBox)w.FindName("IslandCity");
            islandCity.Text=data.Settings.IslandCity ?? "";
            var widgetChoice=(ListBox)w.FindName("IslandWidgetChoice");
            widgetChoice.ItemsSource=new[]{"天气","待办","新闻","关闭组件"};
            widgetChoice.SelectedIndex=(int)data.Settings.EffectiveWidget;
            var islandMascot=(ComboBox)w.FindName("IslandMascotChoice");
            islandMascot.ItemsSource=IslandMascot.Names;
            islandMascot.SelectedIndex=IslandMascot.NormalizeChoice(data.Settings.IslandMascot);
            var islandMusic=(ComboBox)w.FindName("IslandMusicChoice");
            session.RefreshMusic=()=>{
                if(islandMusic.ItemsSource==null) return;
                refreshingSettings=true;
                try {FillIslandMusicChoices(islandMusic,(string)islandMusic.SelectedValue ?? data.Settings.IslandMusicTarget);}
                finally {refreshingSettings=false;}
            };
            ((Button)w.FindName("PickIslandMusic")).Click+=(sender,args)=>{
                var picker=new OpenFileDialog { Title="选择音乐播放器",Filter="程序或快捷方式|*.exe;*.lnk",CheckFileExists=true };
                if(picker.ShowDialog(w)==true) FillIslandMusicChoices(islandMusic,picker.FileName);
            };
            string mascotGif=data.Settings.IslandMascotGif;
            var previewHost=(ContentControl)w.FindName("IslandPetPreview");
            var missingGif=(TextBlock)w.FindName("MissingPetGif");
            var petPreview=new IslandMascot(previewHost);
            Action previewPet=()=>{
                bool missing=islandMascot.SelectedIndex==IslandMascot.GifChoice && String.IsNullOrEmpty(mascotGif);
                previewHost.Visibility=missing ? Visibility.Hidden : Visibility.Visible;
                missingGif.Visibility=missing ? Visibility.Visible : Visibility.Collapsed;
                if (!missing) petPreview.Apply(islandMascot.SelectedIndex,mascotGif);
            };
            islandMascot.SelectionChanged+=(sender,args)=>previewPet();
            w.Closed+=(sender,args)=>petPreview.Dispose();
            var shortcut=(TextBox)w.FindName("Hotkey");
            uint shortcutKey=data.Settings.Key, shortcutModifiers=data.Settings.Modifiers;
            shortcut.Text=ShortcutLabel(shortcutModifiers,shortcutKey);
            var scope=(ListBox)w.FindName("DefaultScope");scope.ItemsSource=new[]{"仅已收纳","全盘搜索"};scope.SelectedIndex=data.Settings.SearchEntireIndex?1:0;
            var instance=(TextBox)w.FindName("Instance");instance.Text=data.Settings.EverythingInstance;
            var connection=(TextBlock)w.FindName("Connection");
            Action indexState=()=>{connection.Text=Everything.IsAvailable(instance.Text.Trim())?"Everything 已连接":"Everything 未连接";};
            var status=(TextBlock)w.FindName("Feedback");
            Action previewImportedPet=null;
            Action<string> importPet=path=>{
                try
                {
                    mascotGif=IslandMascot.ImportGif(path);
                    if(islandMascot.SelectedIndex==IslandMascot.GifChoice)
                    {
                        previewPet();
                        if(previewImportedPet!=null)previewImportedPet();
                    }
                    else islandMascot.SelectedIndex=IslandMascot.GifChoice;
                    status.Text="";
                }
                catch(Exception error)
                {
                    status.Text="无法读取动图。请使用 2 MB 内、512 × 512 以内且不超过 120 帧的 GIF。";
                    if (!(error is IOException || error is ArgumentException || error is UnauthorizedAccessException ||
                        error is ExternalException || error is OutOfMemoryException)) throw;
                }
            };
            ((Button)w.FindName("ImportIslandGif")).Click+=(sender,args)=>{
                var picker=new OpenFileDialog { Title="选择灵动岛动图",Filter="GIF 动图|*.gif" };
                if(picker.ShowDialog(w)==true) importPet(picker.FileName);
            };
            AttachFileDrops((Border)w.FindName("IslandDrop"),(paths,source)=>{
                if(paths.Length==1 && String.Equals(Path.GetExtension(paths[0]),".gif",StringComparison.OrdinalIgnoreCase))
                    importPet(paths[0]);
                else status.Text="请拖入一张 GIF 动图。";
            });
            shortcut.PreviewKeyDown+=(sender,args)=>{
                var pressed = args.Key == Key.System ? args.SystemKey : args.Key;
                var modifiers = args.KeyboardDevice.Modifiers;
                if (pressed == Key.Tab && (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift)) return;
                if (pressed == Key.Escape && modifiers == ModifierKeys.None) return;
                args.Handled = true;
                if (pressed == Key.LWin || pressed == Key.RWin || (pressed >= Key.LeftShift && pressed <= Key.RightAlt)) return;
                uint virtualKey = (uint)KeyInterop.VirtualKeyFromKey(pressed);
                if (!Preferences.IsValidShortcut((uint)modifiers,virtualKey))
                {
                    status.Text=pressed==Key.F5 && modifiers==ModifierKeys.None
                        ? "F5 固定用于打开设置，请选择其他呼出键。"
                        : "请按带修饰键的组合，或使用可用的 F 键。";
                    return;
                }
                shortcutKey=virtualKey;
                shortcutModifiers=(uint)modifiers;
                shortcut.Text=ShortcutLabel(shortcutModifiers,shortcutKey);
                status.Text="";
            };
            var autoStart=(CheckBox)w.FindName("AutoStart");
            bool scheduled=false;
            try
            {
                autoStart.IsEnabled=loginTask!=null;
                scheduled=autoStart.IsEnabled && loginTask.IsEnabled();
            }
            catch(Exception ex)
            {
                autoStart.IsEnabled=false;
                ((TextBlock)w.FindName("StartState")).Text="无法读取登录任务。 "+ex.Message;
            }
            autoStart.IsChecked=scheduled;
            var apply=(Button)w.FindName("Apply");
            var options=(RadioButton)w.FindName("OptionsTab");
            var islandTab=(RadioButton)w.FindName("IslandTab");
            var cursorEditor=new CursorSettings(w);
            var appearance=session.Appearance;
            var showBar=(CheckBox)w.FindName("ShowTopBar");
            showBar.Checked+=(s,e)=>{ if(options.IsChecked==true) appearance.PrepareBackdrop(); };
            AttachFileDrops((Border)w.FindName("WallpaperDrop"),(paths,source)=>{
                if(paths.Length==1 && new[]{".png",".jpg",".jpeg",".bmp"}.Contains(Path.GetExtension(paths[0]),StringComparer.OrdinalIgnoreCase))
                    appearance.ImportImage(paths[0]);
                else status.Text="请拖入一张 PNG、JPG 或 BMP 图片。";
            });
            Func<SettingsEngine.Page,SettingsAction> plan=page=>{
                var original=data.Settings;
                string requested=instance.Text.Trim();
                bool missing=islandEdited && islandMascot.SelectedIndex==IslandMascot.GifChoice && String.IsNullOrEmpty(mascotGif);
                bool visual=session.PanelEdited || topBarEdited || islandEdited || session.DockEdited || animationsEdited ||
                    appearanceEdited || appearance.ThemeChanged;
                var draft=new SettingsEngine.Draft {
                    Original=(scheduled ? 1 : 0) | (original.SearchEntireIndex ? 2 : 0) |
                        (original.DisableAutoUsbMirror ? 4 : 0) | (original.HideWindowsTaskbar ? 8 : 0),
                    Current=(autoStart.IsChecked==true ? 1 : 0) | (scope.SelectedIndex==1 ? 2 : 0) |
                        (autoUsbMirror.IsChecked!=true ? 4 : 0) | (hideTaskbar.IsChecked==true ? 8 : 0),
                    Events=(visual ? 1 : 0) | (autoStart.IsEnabled ? 2 : 0) |
                        (requested!=(original.EverythingInstance ?? "") ? 4 : 0) | (missing ? 8 : 0) |
                        (session.GroupPreviewed ? 16 : 0) | (requested.IndexOf('"')>=0 || requested.IndexOf('\\')>=0 ? 32 : 0) |
                        (session.DockRows!=libraryRows ? 64 : 0),
                    OldKey=original.Key, Key=shortcutKey, OldModifiers=original.Modifiers, Modifiers=shortcutModifiers
                };
                return draft.Plan(page);
            };
            session.Navigate=(sender,args)=>{
                var selected=(RadioButton)sender;
                var actions=plan((SettingsEngine.Page)Array.IndexOf(tabs,selected));
                if((actions&SettingsAction.Backdrop)!=0 && (selected!=options || showBar.IsChecked==true))
                    appearance.PrepareBackdrop();
                apply.Visibility=(actions&SettingsAction.Apply)!=0 ? Visibility.Visible : Visibility.Collapsed;
                if((actions&SettingsAction.Cursor)!=0) cursorEditor.Open();
                if((actions&SettingsAction.Index)!=0) indexState();
                if(selected==islandTab && islandMusic.ItemsSource==null)
                {
                    refreshingSettings=true;
                    try
                    {
                        FillIslandMusicChoices(islandMusic,data.Settings.IslandMusicTarget);
                        previewPet();
                    }
                    finally { refreshingSettings=false; }
                }
                // IndexLibrary replaces the list when the library changes. Keep the existing
                // filtered Dock grid and its scroll position across unrelated tab changes.
                if((actions&SettingsAction.Pins)!=0)
                {
                    dockEditor.PreparePreview(w);
                    dockEditor.RefreshEntries(data.Entries,data.Settings.DockPins ?? SuggestedDockPins());
                    session.DockRows=libraryRows;
                }
                UpdateDockPreviewLayer();
                if((actions&SettingsAction.EndPreview)!=0 && island!=null) island.EndWidgetPreview();
            };
            visualSettings=()=>{
                var draft=data.Settings.Copy();
                if(topBarEdited) barEditor.Read(draft);
                session.ReadPanel(draft);
                if(islandEdited)
                {
                    draft.HideIsland=showIsland.IsChecked!=true;
                    draft.DisableMessageReminders=messageSwitch.IsChecked!=true;
                    draft.IslandAlwaysVisible=islandAlwaysVisible.IsChecked==true;
                    draft.DisablePetWallpaper=petWallpaper.IsChecked!=true;
                    draft.UseWallpaperEngine=wallpaperSource.SelectedIndex==1;
                    draft.IslandCity=islandCity.Text.Trim();
                    draft.IslandWidgetMode=(IslandWidget)widgetChoice.SelectedIndex;
                    if(islandMascot.SelectedIndex!=IslandMascot.GifChoice || !String.IsNullOrEmpty(mascotGif))
                    {
                        draft.IslandMascot=islandMascot.SelectedIndex;
                        draft.IslandMascotGif=mascotGif;
                    }
                    var target=islandMusic.ItemsSource==null ? data.Settings.IslandMusicTarget : (string)islandMusic.SelectedValue;
                    draft.IslandMusicTarget=String.IsNullOrEmpty(target)?null:target;
                }
                session.ReadDock(draft,this);
                if(animationsEdited && !session.DockEdited) draft.Dock=dockEditor.Settings;
                if(appearanceEdited) draft.Appearance=appearance.Settings;
                return draft;
            };
            if(data.Settings.ShowTopBar) ApplyTopBar(CurrentVisualSettings,barEditor.Preview);
            dockEditor.AnimationsChanged+=()=>{animationsEdited=true;UpdateDock();};
            appearance.Changed+=()=>{
                appearanceEdited=true;
                if(main!=null) ApplyPanelAppearance(appearance.Settings,appearance.Wallpaper);
                UpdateDock();
            };
            var cityPreview=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(350) };
            Action<bool> previewIsland=expand=>{
                if(refreshingSettings) return;
                cityPreview.Stop();
                islandEdited=true;
                ApplyIslandDisplay(CurrentVisualSettings);
                if(expand && islandTab.IsChecked==true && island!=null) island.ShowWidgetPreview();
            };
            previewImportedPet=()=>previewIsland(false);
            cityPreview.Tick+=(s,e)=>previewIsland(widgetChoice.SelectedIndex==(int)IslandWidget.Weather);
            showIsland.Checked+=(s,e)=>previewIsland(false);
            showIsland.Unchecked+=(s,e)=>previewIsland(false);
            messageSwitch.Checked+=(s,e)=>previewIsland(false);
            messageSwitch.Unchecked+=(s,e)=>previewIsland(false);
            islandAlwaysVisible.Checked+=(s,e)=>previewIsland(false);
            islandAlwaysVisible.Unchecked+=(s,e)=>previewIsland(false);
            petWallpaper.Checked+=(s,e)=>previewIsland(false);
            petWallpaper.Unchecked+=(s,e)=>previewIsland(false);
            wallpaperSource.SelectionChanged+=(s,e)=>previewIsland(false);
            widgetChoice.SelectionChanged+=(s,e)=>previewIsland(true);
            islandMascot.SelectionChanged+=(s,e)=>previewIsland(false);
            islandMusic.SelectionChanged+=(s,e)=>previewIsland(false);
            islandCity.TextChanged+=(s,e)=>{
                islandEdited=true;
                cityPreview.Stop();
                cityPreview.Start();
            };
            finishVisualPreview=()=>{
                cityPreview.Stop();
                if(disposed || exiting) return;
                session.RestorePanel();
                if(appearanceEdited) ApplyAppearance();
                if(session.DockEdited || animationsEdited || appearanceEdited) UpdateDock();
                if(islandEdited) ApplyIslandDisplay(data.Settings);
                if(topBarEdited || topBar!=null) ApplyTopBar(data.Settings);
                if(island!=null) island.EndWidgetPreview();
            };
            ((Button)w.FindName("StartIndex")).Click+=(s,e)=>{StartEverything(instance.Text.Trim());indexState();};
            session.Apply=(s,e)=>{
                var actions=plan(SettingsEngine.Page.Options);
                if ((actions&SettingsAction.MissingGif)!=0)
                {
                    islandTab.IsChecked=true;
                    islandMascot.Focus();
                    islandMascot.BringIntoView();
                    status.Text="请先导入 GIF，或选择一个内置桌宠。";
                    return;
                }
                var prefs=CurrentVisualSettings;
                prefs.HideWindowsTaskbar=hideTaskbar.IsChecked==true;
                if(appearanceEdited || appearance.ThemeChanged) prefs.Appearance=appearance.Settings.Copy();
                prefs.Key=shortcutKey;prefs.Modifiers=shortcutModifiers;prefs.EverythingInstance=instance.Text.Trim();
                prefs.SearchEntireIndex=scope.SelectedIndex==1;
                prefs.DisableAutoUsbMirror=autoUsbMirror.IsChecked!=true;
                bool desired=autoStart.IsChecked==true;
                // An occupied, unchanged shortcut must not block unrelated saves.
                bool rebind=(actions&SettingsAction.Rebind)!=0;
                if((actions&SettingsAction.InvalidInstance)!=0)
                {options.IsChecked=true;status.Text="实例名不能包含引号或反斜杠。";return;}
                int altId=keyId==7270?7271:7270;
                if(rebind && !BindHotkey(altId,prefs)){options.IsChecked=true;status.Text="无法注册此快捷键，可能已被占用。请更换组合。";return;}
                bool changeTask=(actions&SettingsAction.Schedule)!=0;
                bool appliedTask=false;
                try
                {
                    if(changeTask){loginTask.Configure(desired,prefs);appliedTask=true;}
                    if(!WindowsTaskbar.Save(data.Settings.HideWindowsTaskbar,prefs.HideWindowsTaskbar,taskbar.Apply,()=>Save(data.Entries,prefs)))
                    {
                        if(appliedTask)loginTask.Configure(scheduled,data.Settings);
                        return;
                    }
                    if(rebind){if(hotkey)hotkeySource.Unregister(keyId);keyId=altId;hotkey=true;rebind=false;}
                    session.Committed=true;
                    if((actions&SettingsAction.Usb)!=0) UpdateIsland();
                    if((actions&SettingsAction.Reset)!=0)
                    {
                        group=data.Settings.DisplayCategory;
                        RebuildGroups();
                        ResetSearch();
                    }
                    w.DialogResult=true;
                }
                catch(Exception ex)
                {
                    if(appliedTask && !session.Committed)
                    {
                        try { loginTask.Configure(scheduled,data.Settings); }
                        catch(Exception rollback) { status.Text=ex.Message+" "+rollback.Message;return; }
                    }
                    status.Text="保存设置失败。 "+ex.GetBaseException().Message;
                }
                finally{if(rebind)hotkeySource.Unregister(altId);}
            };
        }
        private async void StartEverything(string requestedInstance = null)
        {
            try{
                var paths=new List<string>();
                foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
                foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
                using(var root=RegistryKey.OpenBaseKey(hive,view))
                using(var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Everything"))
                {
                    string folder=key==null?null:key.GetValue("InstallLocation") as string;
                    if(!String.IsNullOrEmpty(folder))paths.Add(Path.Combine(folder,"Everything.exe"));
                }
                paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Everything","Everything.exe"));
                string exe=paths.FirstOrDefault(File.Exists);
                if(exe==null){
                    var picker=new OpenFileDialog{Title="选择已安装的 Everything.exe",Filter="Everything|Everything.exe",FileName="Everything.exe"};
                    if(picker.ShowDialog(Owner)!=true)return;exe=picker.FileName;
                }
                string instance=requestedInstance ?? data.Settings.EverythingInstance;
                if(instance.Contains("\"") || instance.Contains("\\")){Notify("实例名不能包含引号或反斜杠。");return;}
                int request=revision;
                await DesktopShell.RunAsync(()=>DesktopShell.Open(exe,"-startup"+(instance==""?"":" -instance \""+instance+"\""),Path.GetDirectoryName(exe)));
                if (!disposed && main!=null && request==revision && !available)
                    Get<TextBlock>("EmptyDescription").Text="已请求启动 Everything，连接就绪后将自动刷新。";
            }catch(Exception ex){if(!disposed && !exiting) Notify("无法启动 Everything。 "+ex.Message);}
        }
        private void Notify(string message)
        {
            var owner = settingsWindow ?? main;
            while (owner != null && !owner.IsEnabled)
            {
                var child = owner.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.IsActive);
                if (child == null) break;
                owner = child;
            }
            Dialog.Message(owner != null && owner.IsVisible ? owner : null,message);
        }
        public void Dispose()
        {
            disposed=true;revision++;exiting=true;debounce.Stop();checkIndex.Stop();releasePanel.Stop();
            if(firstPanel!=null) { firstPanel.Close(); firstPanel=null; }
            taskbar.Dispose();
            if(updateReminder!=null) updateReminder.Dispose();
            if(backgroundUpdate!=null) backgroundUpdate.Dispose();
            if(island != null) island.Dispose();
            schedules.Dispose();
            if(messageReminders!=null) messageReminders.Dispose();
            if(topBar != null) topBar.Dispose();
            if(dock != null) dock.Dispose();
            dockAnimations.Dispose();
            if(usbPhoneWatcher != null) usbPhoneWatcher.Dispose();
            if(phone != null) phone.Dispose();
            if(tray!=null) tray.Dispose();
            if(hotkey)hotkeySource.Unregister(keyId);
            hotkeySource.Dispose();
            var source = main == null ? null : PresentationSource.FromVisual(main) as HwndSource;
            if (source != null && !source.IsDisposed) source.RemoveHook(Messages);
            if (everything != null) everything.Dispose();
            // The writer never waits on the dispatcher. Finish accepted launches before exiting.
            try { store.PendingHistory.GetAwaiter().GetResult(); }
            catch (Exception error) { Trace.TraceError("Saving launch history: {0}", error.Message); }
        }
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool K32EmptyWorkingSet(IntPtr process);
        [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr hwnd,bool enable);
    }
}
