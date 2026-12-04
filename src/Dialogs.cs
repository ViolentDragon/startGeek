using System;
using System.Collections.Generic;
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
            UseDarkTitleBar(Window);
            Window.Content = Body;
            Body.Margin = new Thickness(22,16,22,16);
            DockPanel.SetDock(Buttons,Dock.Bottom); Body.Children.Add(Buttons);
            DockPanel.SetDock(Status,Dock.Bottom); Body.Children.Add(Status);
            Status.Foreground = (Brush)owner.Resources["Muted"];
            DockPanel.SetDock(Fields,Dock.Top); Body.Children.Add(Fields);
            var heading = new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,0,10) };
            Fields.Children.Add(heading);
            var cancel = MakeButton("取消","Outline"); cancel.IsCancel = true; Buttons.Children.Add(cancel);
            Accept = MakeButton(action,"Primary"); Buttons.Children.Add(Accept);
        }
        public Button MakeButton(string name, string style)
        {
            return new Button { Content = name, Style = (Style)Window.Resources[style], MinHeight = 32, Margin = new Thickness(4,2,0,2) };
        }
        public TextBox Field(string label, string value, int max = 200)
        {
            Fields.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0,6,0,4) });
            var box = new TextBox { Text = value, MaxLength = max, Padding = new Thickness(8,5,8,5), Background = (Brush)Window.Resources["Panel"],
                Foreground = Window.Foreground, BorderBrush = (Brush)Window.Resources["Stroke"], CaretBrush = Window.Foreground };
            AutomationProperties.SetName(box,label); Fields.Children.Add(box); return box;
        }

        public static string PickFolder(Window owner)
        {
            using (var picker = new Forms.FolderBrowserDialog { Description = "选择要收纳软件的文件夹", ShowNewFolderButton = false })
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                return picker.ShowDialog(new OwnerHandle(handle)) == Forms.DialogResult.OK ? picker.SelectedPath : null;
            }
        }
        public static void UseDarkTitleBar(Window window)
        {
            window.SourceInitialized += (sender, args) =>
            {
                IntPtr handle = new WindowInteropHelper(window).Handle;
                int enabled = 1;
                if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
            };
        }
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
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
        public string Detail { get { return Entry.Detail; } }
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
        private readonly string folder;
        private readonly TextBox category, filter;
        private readonly CheckBox recursive = new CheckBox { Content = "包含子文件夹", IsChecked = true };
        private readonly ListBox list = new ListBox();
        private readonly AlphabetBar alphabet;
        private List<Candidate> candidates = new List<Candidate>();
        private List<Candidate> visible = new List<Candidate>();
        private CancellationTokenSource scan;
        private bool bulk;
        private int selected, duplicates, skipped;
        public List<AppEntry> Chosen = new List<AppEntry>();

        public ImportDialog(Window owner, string path, IEnumerable<AppEntry> existing, string group)
            : base(owner, path == null ? "从开始菜单添加" : "扫描文件夹", "收纳所选", true)
        {
            folder = path;
            known = new HashSet<string>(existing.Select(x => x.Target), StringComparer.OrdinalIgnoreCase);
            if (path != null)
            {
                Fields.Children.Add(new TextBlock {Text=path, TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=path, Foreground=(Brush)Window.Resources["Muted"]});
                recursive.Foreground = Window.Foreground; recursive.Margin = new Thickness(0,8,0,0);
                Fields.Children.Add(recursive); recursive.Click += async (s,e) => await Refresh();
            }
            category = Field("收纳到分类（可留空）", group, 40);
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
                @"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><CheckBox Foreground='#F2F3FC' HorizontalContentAlignment='Stretch' VerticalContentAlignment='Center' IsChecked='{Binding Selected, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}' AutomationProperties.Name='{Binding Name}'><StackPanel Margin='5,0,0,0' ToolTip='{Binding Detail}'><TextBlock Text='{Binding Name}' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/><TextBlock Text='{Binding Detail}' Foreground='#ADB3CD' FontSize='11' TextTrimming='CharacterEllipsis'/></StackPanel></CheckBox></DataTemplate>");
            alphabet = new AlphabetBar((Style)Window.Resources["LetterButton"], initial =>
            {
                var item = visible.FirstOrDefault(candidate => candidate.SortInitial == initial);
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
            foreach(var item in visible) item.Selected = value;
            bulk = false; UpdateStatus();
        }
        private void ApplyFilter()
        {
            visible = candidates.Where(c => c.Entry.Matches(filter.Text)).ToList();
            list.ItemsSource = visible;
            alphabet.SetAvailable(visible.Select(candidate => candidate.SortInitial));
            if (scan == null) UpdateStatus();
        }
        private async Task Refresh()
        {
            if (scan != null) scan.Cancel();
            var operation = new CancellationTokenSource();
            scan = operation;
            candidates.Clear(); visible.Clear(); list.ItemsSource = null; selected = 0;
            alphabet.SetAvailable(new int[0]);
            Accept.IsEnabled = false; Status.Text = "正在查找软件启动器…";
            try
            {
                bool deep = recursive.IsChecked == true;
                var found = folder == null ? await Discovery.StartMenu(operation.Token) :
                    await Task.Run(() => Discovery.Scan(folder,deep,operation.Token));
                if(operation.IsCancellationRequested) return;
                var seen = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
                duplicates = 0; skipped = found.Skipped;
                var ordered = found.Entries.Select(entry => new Candidate { Entry = entry, SortInitial = AlphabetBar.Initial(entry.Name) })
                    .OrderBy(item => item.SortInitial).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase);
                foreach(var item in ordered)
                {
                    if (!seen.Add(item.Entry.Target)) { duplicates++; continue; }
                    item.Selected = folder != null;
                    if(item.Selected) selected++;
                    item.PropertyChanged += (s,e) => { selected += ((Candidate)s).Selected ? 1 : -1; if(!bulk) UpdateStatus(); };
                    candidates.Add(item);
                }
                scan = null; ApplyFilter();
            }
            catch(OperationCanceledException) { }
            catch(Exception error) { if (!operation.IsCancellationRequested) Status.Text = "扫描失败。 " + error.Message; }
            finally { if(scan == operation) scan = null; operation.Dispose(); }
        }
        private void UpdateStatus()
        {
            Accept.IsEnabled = selected > 0 && scan == null;
            Status.Text = (candidates.Count == 0 ? "没有可收纳的软件启动器" : String.Format("可收纳 {0} 项   ·   已选 {1} 项",candidates.Count,selected))
                + (duplicates > 0 ? "   ·   已跳过重复项 " + duplicates : "")
                + (skipped > 0 ? "   ·   无法读取 " + skipped + " 项" : "");
        }
    }
}
