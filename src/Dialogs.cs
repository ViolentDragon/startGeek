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
        public readonly TextBlock Status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,8,0,6) };
        public readonly Button Accept;
        public Dialog(Window owner, string title, string action, bool large = false)
        {
            Window = new Window { Owner = owner, Title = title, Width = large ? 690 : 460,
                Height = large ? 590 : 360, MinWidth = large ? 520 : 400, MinHeight = large ? 450 : 280,
                ResizeMode = large ? ResizeMode.CanResize : ResizeMode.NoResize,
                Background = (Brush)owner.Resources["Panel"], Foreground = owner.Foreground, FontFamily = owner.FontFamily,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            Window.Resources.MergedDictionaries.Add(owner.Resources);
            GlassSurface.ConfigureDialog(Window);
            Window.Content = Body;
            Body.Margin = new Thickness(22,16,22,16);
            DockPanel.SetDock(Buttons,Dock.Bottom); Body.Children.Add(Buttons);
            DockPanel.SetDock(Status,Dock.Bottom); Body.Children.Add(Status);
            Status.Foreground = (Brush)owner.Resources["Muted"];
            DockPanel.SetDock(Fields,Dock.Top); Body.Children.Add(Fields);
            var header = new DockPanel { Margin = new Thickness(0,2,0,12) };
            header.Children.Add(new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeights.SemiBold });
            header.Children.Add(new Border { Background = (Brush)Window.Resources["Stroke"], Height = 1,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14,4,0,0) });
            Fields.Children.Add(header);
            var cancel = MakeButton("取消","Outline"); cancel.IsCancel = true; Buttons.Children.Add(cancel);
            Accept = MakeButton(action,"Primary"); Buttons.Children.Add(Accept);
        }
        public Button MakeButton(string name, string style)
        {
            return new Button { Content = name, Style = (Style)Window.Resources[style], MinHeight = 32, Margin = new Thickness(4,2,0,2) };
        }
        public TextBox Field(string label, string value, int max = 200)
        {
            Fields.Children.Add(new TextBlock { Text = label, Foreground = (Brush)Window.Resources["Muted"], Margin = new Thickness(0,6,0,4) });
            var box = new TextBox { Text = value, MaxLength = max, Padding = new Thickness(8,5,8,5), Background = (Brush)Window.Resources["Panel"],
                Foreground = Window.Foreground, BorderBrush = (Brush)Window.Resources["Stroke"], CaretBrush = Window.Foreground };
            AutomationProperties.SetName(box,label); Fields.Children.Add(box); return box;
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
        private readonly AlphabetBar alphabet;
        private readonly ObservableCollection<Candidate> candidates = new ObservableCollection<Candidate>();
        private readonly ListCollectionView visible;
        private CancellationTokenSource scan;
        private bool bulk;
        private int selected, duplicates, skipped;
        public List<AppEntry> Chosen = new List<AppEntry>();

        public ImportDialog(Window owner, string path, IEnumerable<AppEntry> existing, string group)
            : base(owner, path == null ? "从开始菜单添加" : "扫描文件夹", "收纳所选", true)
        {
            folder = path;
            known = new HashSet<string>(existing.Select(x => x.Target), StringComparer.OrdinalIgnoreCase);
            savedByFilename = existing.ToLookup(ApplicationCopy.FileName, StringComparer.OrdinalIgnoreCase);
            if (path != null)
            {
                Fields.Children.Add(new TextBlock {Text=path, TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=path, Foreground=(Brush)Window.Resources["Muted"]});
                recursive.Foreground = Window.Foreground; recursive.Margin = new Thickness(0,8,0,0);
                unverified.Foreground = Window.Foreground;
                var options = new WrapPanel();
                options.Children.Add(recursive); options.Children.Add(unverified);
                Fields.Children.Add(options);
                recursive.Click += async (s,e) => await Refresh();
                unverified.Click += async (s,e) => await Refresh();
            }
            category = Field("分组（留空则在全部软件中显示）", group, 40);
            category.Name = "ImportCategory";
            filter = Field("筛选扫描结果", "");
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,5,0,5) };
            var all = MakeButton("全选当前结果","ButtonBase");
            var none = MakeButton("取消当前勾选","ButtonBase");
            toolbar.Children.Add(all); toolbar.Children.Add(none); Fields.Children.Add(toolbar);
            all.Click += (s,e) => SetSelection(true); none.Click += (s,e) => SetSelection(false);
            list.Background = (Brush)Window.Resources["Panel"]; list.Foreground = Window.Foreground;
            list.BorderBrush = (Brush)Window.Resources["Stroke"]; list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Visible);
            list.ItemContainerStyle = (Style)Window.Resources["ResultContainer"];
            list.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = Window.Resources["RailScroll"];
            list.ItemTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(
                @"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><CheckBox Foreground='{DynamicResource Ink}' HorizontalContentAlignment='Stretch' VerticalContentAlignment='Center' IsChecked='{Binding Selected, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}' AutomationProperties.Name='{Binding Name}'><StackPanel Margin='5,0,0,0' ToolTip='{Binding Detail}'><TextBlock Text='{Binding Name}' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/><TextBlock Text='{Binding Detail}' Foreground='{DynamicResource Muted}' FontSize='11' TextTrimming='CharacterEllipsis'/></StackPanel></CheckBox></DataTemplate>");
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
            Body.Children.Add(list);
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
            catch(Exception error) { if (!operation.IsCancellationRequested) Status.Text = "扫描失败。 " + error.Message; }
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
