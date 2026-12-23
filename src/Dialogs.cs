using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Qige
{
    internal class Dialog
    {
        public readonly Window Window;
        public readonly DockPanel Body = new DockPanel();
        public readonly StackPanel Fields = new StackPanel();
        public readonly StackPanel Buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        public readonly TextBlock Status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24,9,24,0) };
        public readonly Button Accept;
        public Dialog(Window owner, string title, string action, string glyph, bool large = false, bool destructive = false)
        {
            Window = new Window { Title = title, Width = large ? 736 : 456,
                MinWidth = large ? 560 : 380, MinHeight = large ? 500 : 0, MaxHeight = SystemParameters.WorkArea.Height - 12,
                SizeToContent = large ? SizeToContent.Manual : SizeToContent.Height, UseLayoutRounding = true,
                ResizeMode = large ? ResizeMode.CanResize : ResizeMode.NoResize,
                Background = BrushFrom("#F3F6FB"), Foreground = BrushFrom("#162C49"), FontSize = 14,
                FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"), ShowInTaskbar = false,
                WindowStartupLocation = owner != null && owner.IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen };
            if (owner != null) Window.Owner = owner;
            if (large) Window.Height = 628;
            PopupUi.Apply(Window,owner);

            var root = new DockPanel();
            Window.Content = root;
            Buttons.Margin = new Thickness(22,13,22,16);
            DockPanel.SetDock(Buttons,Dock.Bottom); root.Children.Add(Buttons);
            var hint = new Style(typeof(TextBlock),(Style)Window.Resources["Hint"]);
            var blank = new Trigger { Property=TextBlock.TextProperty, Value="" };
            blank.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
            hint.Triggers.Add(blank);
            Status.Style = hint;
            Status.SetBinding(FrameworkElement.ToolTipProperty,new Binding("Text") { Source = Status });
            DockPanel.SetDock(Status,Dock.Bottom); root.Children.Add(Status);

            var header = new DockPanel { Margin = new Thickness(22,18,22,14) };
            header.Children.Add(new Border { Width=36, Height=36, CornerRadius=new CornerRadius(10), Margin=new Thickness(0,0,11,0),
                Background=BrushFrom(destructive ? "#FCECEF" : "#E6EFFF"),
                Child=glyph == "\uE8B7" ? (UIElement)new System.Windows.Shapes.Path {
                    Data=(Geometry)Window.Resources["FolderMark"], Stroke=(Brush)Window.Resources["SettingsAccent"],
                    StrokeThickness=1.5, Width=20, Height=16, Stretch=Stretch.Uniform } :
                    new TextBlock { Text=glyph, FontFamily=new FontFamily("Segoe MDL2 Assets"), FontSize=19,
                    Foreground=destructive ? BrushFrom("#B33448") : (Brush)Window.Resources["SettingsAccent"],
                    VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Center } });
            header.Children.Add(new TextBlock { Text=title, FontSize=22, FontWeight=FontWeights.SemiBold, VerticalAlignment=VerticalAlignment.Center });
            DockPanel.SetDock(header,Dock.Top); root.Children.Add(header);
            root.Children.Add(new Border { Style=(Style)Window.Resources["SettingsGroup"], Margin=new Thickness(22,0,22,0), Child=Body });
            DockPanel.SetDock(Fields,Dock.Top); Body.Children.Add(Fields);
            var cancel = MakeButton("取消","Action"); cancel.IsCancel = true; cancel.MinWidth=74; Buttons.Children.Add(cancel);
            Accept = MakeButton(action,"Confirm"); Accept.MinWidth=86; Buttons.Children.Add(Accept);
            if (destructive)
            {
                Accept.Background = Accept.BorderBrush = BrushFrom("#B33448");
                cancel.IsDefault = true;
            }
        }
        protected static Brush BrushFrom(string hex)
        {
            return (Brush)new BrushConverter().ConvertFromInvariantString(hex);
        }
        public Button MakeButton(string name, string style)
        {
            return new Button { Content = name, Style = (Style)Window.Resources[style], Margin = new Thickness(8,0,0,0) };
        }
        public TextBox Field(string label, string value, int max = 200, Panel host = null)
        {
            host = host ?? Fields;
            host.Children.Add(new TextBlock { Text = label, FontSize=13, Foreground=BrushFrom("#405875"), Margin=new Thickness(0,0,0,6) });
            var box = new TextBox { Text=value, MaxLength=max, MinHeight=36 };
            AutomationProperties.SetName(box,label); host.Children.Add(box); return box;
        }

        protected void AddList(ListBox list, TextBlock empty)
        {
            list.BorderThickness = new Thickness(0);
            list.Foreground = Window.Foreground;
            list.ItemContainerStyle = (Style)Window.Resources["ListRow"];
            list.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = Window.Resources["RailScroll"];
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Auto);
            empty.Style = (Style)Window.Resources["Hint"];
            empty.HorizontalAlignment=HorizontalAlignment.Center;
            empty.VerticalAlignment=VerticalAlignment.Center;
            empty.IsHitTestVisible=false;
            var area = new Grid();
            area.Children.Add(list);
            area.Children.Add(empty);
            Body.Children.Add(area);
        }

        public static void Message(Window owner, string message)
        {
            var dialog = new Dialog(owner,"启格提示","知道了","\uE946");
            dialog.Buttons.Children.RemoveAt(0);
            dialog.Accept.IsDefault = dialog.Accept.IsCancel = true;
            dialog.Accept.Click += (s,e) => dialog.Window.Close();
            dialog.Fields.Children.Add(new ScrollViewer { MaxHeight=Math.Min(270, SystemParameters.WorkArea.Height/2),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto, Content=new TextBlock { Text=message, LineHeight=23, TextWrapping=TextWrapping.Wrap } });
            AutomationProperties.SetName(dialog.Fields,message);
            dialog.Window.ShowDialog();
        }

        // The system file picker runs its own modal loop, outside WPF's PreviewKeyDown.
        // Route Ctrl+O only while this thread is showing the directly owned picker.
        internal static bool ShowAddFiles(Window owner,Microsoft.Win32.OpenFileDialog dialog)
        {
            const int modalFilter=-1, dialogMessage=0, keyDown=0x100, close=0x10;
            var parent=new WindowInteropHelper(owner).EnsureHandle();
            MessageFilter filter=(code,param,data)=>{
                if (code==dialogMessage && Marshal.ReadInt32(data,IntPtr.Size)==keyDown)
                {
                    var message=(MSG)Marshal.PtrToStructure(data,typeof(MSG));
                    var picker=GetActiveWindow();
                    if (message.wParam.ToInt32()=='O' && Forms.Control.ModifierKeys==Forms.Keys.Control &&
                        picker!=IntPtr.Zero && GetWindow(picker,4)==parent)
                    {
                        if ((message.lParam.ToInt64() & (1L<<30))==0)
                            PostMessage(picker,close,IntPtr.Zero,IntPtr.Zero);
                        return new IntPtr(1);
                    }
                }
                return CallNextHookEx(IntPtr.Zero,code,param,data);
            };
            var hook=SetWindowsHookEx(modalFilter,filter,IntPtr.Zero,GetCurrentThreadId());
            try { return dialog.ShowDialog(owner)==true; }
            finally
            {
                if (hook!=IntPtr.Zero) UnhookWindowsHookEx(hook);
                GC.KeepAlive(filter);
            }
        }

        private delegate IntPtr MessageFilter(int code,IntPtr param,IntPtr data);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window,uint command);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);
        [DllImport("user32.dll")] private static extern IntPtr SetWindowsHookEx(int hook,MessageFilter filter,IntPtr module,uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr param,IntPtr data);

        public static string PickFolder(Window owner)
        {
            using (var picker = new Forms.FolderBrowserDialog { Description = "选择要收纳软件的文件夹", ShowNewFolderButton = false })
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                return picker.ShowDialog(new OwnerHandle(handle)) == Forms.DialogResult.OK ? picker.SelectedPath : null;
            }
        }
        public static Color? PickColor(Window owner, Color initial)
        {
            using (var picker = new Forms.ColorDialog { FullOpen = true, Color = System.Drawing.Color.FromArgb(initial.R, initial.G, initial.B) })
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                if (picker.ShowDialog(new OwnerHandle(handle)) != Forms.DialogResult.OK) return null;
                return Color.FromRgb(picker.Color.R, picker.Color.G, picker.Color.B);
            }
        }
        private sealed class OwnerHandle : Forms.IWin32Window
        {
            public IntPtr Handle {get; private set;}
            public OwnerHandle(IntPtr handle) { Handle = handle; }
        }
    }

    public class Candidate : INotifyPropertyChanged
    {
        public AppEntry Entry { get; set; }
        public string Name { get { return Entry.Name; } }
        public string Detail { get { return Entry.Unverified ? "待核对  ·  " + Entry.Detail : Entry.Detail; } }
        internal void ReplaceEntry(AppEntry entry)
        {
            Entry = entry;
            SortInitial = AlphabetBar.Initial(entry.Name);
            if (PropertyChanged != null) PropertyChanged(this,new PropertyChangedEventArgs(""));
        }
        internal int SortInitial { get; set; }
        private bool selected;
        public bool Selected
        {
            get { return selected; }
            set { if(selected == value) return; selected = value; if(PropertyChanged != null) PropertyChanged(this,new PropertyChangedEventArgs("Selected")); }
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    internal sealed class ImportDialog : Dialog
    {
        private readonly HashSet<string> known;
        private readonly ILookup<string, AppEntry> savedByFilename;
        private readonly string folder;
        private readonly TextBox category, filter;
        private readonly CheckBox recursive = new CheckBox { Content = "包含子文件夹", IsChecked = true };
        private readonly CheckBox unverified = new CheckBox { Content = "包含未登记程序（手动勾选）", Margin = new Thickness(16,8,0,0) };
        private readonly ListBox list = new ListBox();
        private readonly TextBlock count = new TextBlock { FontWeight=FontWeights.SemiBold, VerticalAlignment=VerticalAlignment.Center };
        private readonly TextBlock empty = new TextBlock();
        private readonly Button all, none;
        private readonly AlphabetBar alphabet;
        private readonly ObservableCollection<Candidate> candidates = new ObservableCollection<Candidate>();
        private readonly ListCollectionView visible;
        private CancellationTokenSource scan;
        private bool bulk;
        private int selected, duplicates, skipped;
        public List<AppEntry> Chosen = new List<AppEntry>();

        public ImportDialog(Window owner, string path, IEnumerable<AppEntry> existing, string group)
            : base(owner, path == null ? "从开始菜单添加" : "扫描文件夹", "收纳所选", path == null ? "\uE71D" : "\uE8B7", true)
        {
            folder = path;
            known = new HashSet<string>(existing.Select(x => x.Target), StringComparer.OrdinalIgnoreCase);
            savedByFilename = existing.ToLookup(ApplicationCopy.FileName, StringComparer.OrdinalIgnoreCase);
            if (path != null)
            {
                Fields.Children.Add(new TextBlock { Text=path, TextTrimming=TextTrimming.CharacterEllipsis, ToolTip=path,
                    Foreground=BrushFrom("#405875"), FontSize=13 });
                var options = new WrapPanel { Margin=new Thickness(0,0,0,10) };
                recursive.Margin = new Thickness(0,8,0,0);
                options.Children.Add(recursive); options.Children.Add(unverified);
                Fields.Children.Add(options);
                recursive.Click += async (s,e) => await Refresh();
                unverified.Click += async (s,e) => await Refresh();
            }
            var inputs = new Grid();
            inputs.ColumnDefinitions.Add(new ColumnDefinition());
            inputs.ColumnDefinitions.Add(new ColumnDefinition());
            var groupField = new StackPanel { Margin=new Thickness(0,0,8,0) };
            var filterField = new StackPanel { Margin=new Thickness(8,0,0,0) };
            Grid.SetColumn(filterField,1); inputs.Children.Add(groupField); inputs.Children.Add(filterField); Fields.Children.Add(inputs);
            category = Field("分组（留空则在全部软件中显示）", group, 40, groupField);
            category.Name = "ImportCategory";
            filter = Field("筛选扫描结果", "", 200, filterField);
            filter.Name = "ImportFilter";
            var toolbar = new DockPanel { Margin = new Thickness(0,14,0,10) };
            all = MakeButton("全选当前结果","Action");
            none = MakeButton("取消当前勾选","Action");
            DockPanel.SetDock(none,Dock.Right); DockPanel.SetDock(all,Dock.Right);
            toolbar.Children.Add(none); toolbar.Children.Add(all); toolbar.Children.Add(count); Fields.Children.Add(toolbar);
            all.Click += (s,e) => SetSelection(true); none.Click += (s,e) => SetSelection(false);
            list.ItemTemplate = (DataTemplate)Window.Resources["CandidateRow"];
            visible = new ListCollectionView(candidates);
            visible.CustomSort = Comparer<Candidate>.Create((left, right) =>
            {
                int initial = left.SortInitial.CompareTo(right.SortInitial);
                return initial != 0 ? initial : StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
            });
            list.ItemsSource = visible;
            alphabet = new AlphabetBar((Style)Window.Resources["LetterButton"], initial =>
            {
                var item = visible.Cast<Candidate>().FirstOrDefault(candidate => candidate.SortInitial == initial);
                if (item != null) AlphabetBar.JumpTo(list, item);
            });
            DockPanel.SetDock(alphabet, Dock.Right);
            Body.Children.Add(alphabet);
            AddList(list,empty);
            filter.TextChanged += (s,e) => ApplyFilter();
            Window.Loaded += async (s,e) => await Refresh();
            Window.Closed += (s,e) => { if(scan != null) scan.Cancel(); };
            Accept.Click += (s,e) =>
            {
                foreach(var item in candidates.Where(c => c.Selected))
                { item.Entry.Category = category.Text.Trim(); Chosen.Add(item.Entry); }
                Window.DialogResult = true;
            };
        }
        private void SetSelection(bool value)
        {
            bulk = true;
            foreach(Candidate item in visible) item.Selected = value;
            bulk = false; UpdateStatus();
        }
        private void ApplyFilter()
        {
            var terms = filter.Text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0) visible.Filter = null;
            else visible.Filter = item => AppEntry.MatchesTerms(((Candidate)item).Entry.SearchText, terms);
            UpdateResults();
        }
        private void UpdateResults()
        {
            count.Text = "扫描结果   " + visible.Count;
            all.IsEnabled = none.IsEnabled = visible.Count > 0;
            empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = candidates.Count > 0 ? "没有匹配项，换个关键词试试" :
                scan != null ? "正在扫描…" : "没有可添加的软件";
            alphabet.Visibility = visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            alphabet.SetAvailable(visible.Cast<Candidate>().Select(candidate => candidate.SortInitial));
            UpdateStatus();
        }
        private void AddCandidate(AppEntry entry, Dictionary<string, Candidate> seen)
        {
            if (known.Contains(entry.Target) || savedByFilename[ApplicationCopy.FileName(entry)].Any(saved =>
                String.Equals(saved.Copy.Key, entry.Copy.Key, StringComparison.OrdinalIgnoreCase) &&
                entry.Copy.Version.CompareTo(saved.Copy.Version) <= 0)) { duplicates++; return; }
            Candidate prior;
            if (seen.TryGetValue(entry.Copy.Key, out prior))
            {
                duplicates++;
                if (ApplicationCopy.Prefer(entry, prior.Entry))
                {
                    prior.ReplaceEntry(entry);
                    visible.Refresh();
                }
                return;
            }
            var item = new Candidate { Entry = entry, SortInitial = AlphabetBar.Initial(entry.Name), Selected = folder != null && !entry.Unverified };
            if (item.Selected) selected++;
            item.PropertyChanged += (s,e) => {
                if (e.PropertyName != "Selected") return;
                selected += item.Selected ? 1 : -1;
                if (!bulk) UpdateStatus();
            };
            seen.Add(entry.Copy.Key, item);
            candidates.Add(item);
        }
        private void DrainCandidates(ConcurrentQueue<AppEntry> pending, Dictionary<string, Candidate> seen)
        {
            AppEntry entry;
            while (pending.TryDequeue(out entry)) AddCandidate(entry, seen);
        }
        private async Task Refresh()
        {
            if (scan != null) scan.Cancel();
            var operation = new CancellationTokenSource();
            scan = operation;
            candidates.Clear(); selected = duplicates = skipped = 0;
            UpdateResults();
            DispatcherTimer updates = null;
            try
            {
                var seen = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
                Discovery found;
                if (folder == null)
                {
                    found = await Discovery.StartMenu(operation.Token);
                    if (operation.IsCancellationRequested) return;
                    foreach (var entry in found.Entries) AddCandidate(entry, seen);
                }
                else
                {
                    bool deep = recursive.IsChecked == true;
                    bool includeUnverified = unverified.IsChecked == true;
                    var pending = new ConcurrentQueue<AppEntry>();
                    updates = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
                    updates.Tick += (s,e) =>
                    {
                        if (operation.IsCancellationRequested || pending.IsEmpty) return;
                        DrainCandidates(pending, seen);
                        UpdateResults();
                    };
                    updates.Start();
                    found = await Task.Run(() => Discovery.Scan(folder, deep, operation.Token, pending.Enqueue, includeUnverified));
                    if (operation.IsCancellationRequested) return;
                    DrainCandidates(pending, seen);
                }
                skipped = found.Skipped;
                scan = null;
                UpdateResults();
            }
            catch(OperationCanceledException) { }
            catch(Exception error) { if (!operation.IsCancellationRequested) { empty.Text="扫描中断"; Status.Text = "扫描失败。 " + error.Message; } }
            finally
            {
                if (updates != null) updates.Stop();
                if (scan == operation) scan = null;
                operation.Dispose();
            }
        }
        private void UpdateStatus()
        {
            Accept.IsEnabled = selected > 0;
            if (scan != null && candidates.Count == 0)
            {
                Status.Text = "正在查找软件启动器…";
                return;
            }
            Status.Text = (candidates.Count == 0 && folder != null && !unverified.IsChecked.GetValueOrDefault() && duplicates == 0
                    ? "没有找到主程序入口。可勾选「包含未登记程序」手动核对。"
                    : candidates.Count == 0 ? "没有可收纳的软件启动器" : String.Format("可收纳 {0} 项   ·   已选 {1} 项",candidates.Count,selected))
                + (scan != null ? "   ·   正在扫描…" : "")
                + (duplicates > 0 ? "   ·   已跳过重复项 " + duplicates : "")
                + (skipped > 0 ? "   ·   无法读取 " + skipped + " 项" : "");
        }
    }
}
