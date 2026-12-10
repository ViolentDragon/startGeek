using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class IslandUsb : IDisposable
    {
        private readonly Window window;
        private readonly Action expand;
        private readonly Func<UsbVolume[]> discover;
        private readonly Action<string> openFolder;
        private readonly FrameworkElement section, choiceList;
        private readonly TextBlock badge, title, status;
        private readonly WrapPanel choices;
        private readonly Button cancel, openSingle;
        private readonly DispatcherTimer rescan = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        private readonly DispatcherTimer deviceSettled = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        private HwndSource source;
        private UsbVolume[] drives = new UsbVolume[0];
        private Task<UsbVolume[]> scan;
        private CancellationTokenSource transfer;
        private string[] pendingFiles;
        private bool dragging, resolving, opening, disposed;
        private int selectionVersion;
        private string feedback;
        private DateTime feedbackUntil;

        internal bool KeepExpanded { get { return dragging || resolving || pendingFiles != null; } }
        private bool Busy { get { return resolving || pendingFiles != null || transfer != null; } }

        internal IslandUsb(Window window,Action expand,Func<UsbVolume[]> discover,Action<string> openFolder)
        {
            this.window = window;
            this.expand = expand;
            this.discover = discover;
            this.openFolder = openFolder ?? OpenInExplorer;
            section = (FrameworkElement)window.FindName("UsbSection");
            choiceList = (FrameworkElement)window.FindName("UsbChoiceList");
            choices = (WrapPanel)window.FindName("UsbChoices");
            badge = (TextBlock)window.FindName("UsbBadge");
            title = (TextBlock)window.FindName("UsbTitle");
            status = (TextBlock)window.FindName("UsbStatus");
            cancel = (Button)window.FindName("CancelUsb");
            openSingle = (Button)window.FindName("UsbOpenSingle");
            openSingle.Click += (s,e) => OpenDrive(openSingle.Tag as UsbVolume);
            cancel.Click += (s,e) => { if (transfer != null) transfer.Cancel(); else CancelSelection(); };
            window.AllowDrop = true;
            window.PreviewDragEnter += OnDrag;
            window.PreviewDragOver += OnDrag;
            window.PreviewDrop += OnDrag;
            window.PreviewDragLeave += (s,e) => { if (dragging) { dragging = false; Render(); } };
            window.SourceInitialized += (s,e) => {
                source = (HwndSource)PresentationSource.FromVisual(window);
                source.AddHook(DeviceChange);
            };
            window.IsVisibleChanged += (s,e) => {
                if (disposed) return;
                if (window.IsVisible) { rescan.Start(); Refresh(); }
                else { rescan.Stop(); deviceSettled.Stop(); CancelSelection(); }
            };
            rescan.Tick += (s,e) => Refresh();
            deviceSettled.Tick += async (s,e) => {
                deviceSettled.Stop();
                if (scan != null) await UpdateDrives();
                if (!disposed && window.IsVisible) await UpdateDrives();
            };
        }

        private IntPtr DeviceChange(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if (message == 0x219 && window.IsVisible && !disposed) { deviceSettled.Stop(); deviceSettled.Start(); } // WM_DEVICECHANGE
            return IntPtr.Zero;
        }

        private async void Refresh() { await UpdateDrives(); }

        private static void OpenInExplorer(string mount)
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
            using (Process.Start(new ProcessStartInfo(explorer,mount) { UseShellExecute = false })) { }
        }

        private async void OpenDrive(UsbVolume selected)
        {
            if (selected == null || opening || Busy || dragging) return;
            opening = true;
            int version = selectionVersion;
            try
            {
                await UpdateDrives(true);
                if (disposed || !window.IsVisible || Busy || dragging || version != selectionVersion) return;
                var current = drives.FirstOrDefault(d => String.Equals(d.VolumePath,selected.VolumePath,StringComparison.OrdinalIgnoreCase));
                if (current == null) { Finish(selected.Display + " 已拔出"); return; }
                openFolder(current.Mount);
            }
            catch (Exception ex) { if (!disposed) Finish("无法打开 U 盘：" + ex.GetBaseException().Message); }
            finally { opening = false; }
        }

        private async Task UpdateDrives(bool fresh = false)
        {
            if (fresh || scan == null) scan = Task.Run(discover);
            var currentScan = scan;
            UsbVolume[] next;
            try { next = await currentScan; }
            catch (Exception) { next = new UsbVolume[0]; }
            if (scan != currentScan || disposed) return;
            scan = null;
            bool changed = next.Length != drives.Length || !next.Zip(drives,(a,b) =>
                a.VolumePath == b.VolumePath && a.Mount == b.Mount && a.Label == b.Label).All(equal => equal);
            drives = next;
            if (pendingFiles != null && drives.Length == 0) { CancelSelection(); Finish("U 盘已拔出，文件未复制"); }
            if (changed || (feedback != null && transfer == null && DateTime.UtcNow >= feedbackUntil)) Render();
        }

        private void OnDrag(object sender,DragEventArgs args)
        {
            if (!args.Data.GetDataPresent(DataFormats.FileDrop)) return;
            args.Handled = true;
            args.Effects = DragDropEffects.None;
            if (Busy || (args.AllowedEffects & DragDropEffects.Copy) == 0)
            {
                if (dragging) { dragging = false; Render(); }
                return;
            }
            if (!dragging) { dragging = true; expand(); Render(); if (drives.Length == 0) Refresh(); }
            if (drives.Length > 0) args.Effects = DragDropEffects.Copy;
            if (args.RoutedEvent != DragDrop.PreviewDropEvent) return;
            dragging = false;
            if (args.Effects == DragDropEffects.None) { Finish("请先插入 U 盘"); return; }
            string[] paths;
            try { paths = args.Data.GetData(DataFormats.FileDrop) as string[]; }
            catch (ExternalException) { paths = null; }
            if (paths == null || paths.Length == 0) { args.Effects = DragDropEffects.None; Render(); return; }
            ResolveDrop(paths.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        }

        private async void ResolveDrop(string[] paths)
        {
            var before = drives;
            int version = ++selectionVersion;
            resolving = true;
            feedback = null;
            Render();
            await UpdateDrives(true);
            if (disposed || selectionVersion != version) return;
            resolving = false;
            if (drives.Length == 0) { Finish("U 盘已拔出，文件未复制"); return; }
            if (drives.Length == 1 && before.Length == 1 && drives[0].VolumePath == before[0].VolumePath)
            {
                CopyTo(drives[0],paths);
                return;
            }
            pendingFiles = paths;
            Render();
        }

        internal void CancelSelection()
        {
            selectionVersion++;
            dragging = false;
            resolving = false;
            pendingFiles = null;
            Render();
        }

        private async void CopyTo(UsbVolume target,string[] paths)
        {
            pendingFiles = null;
            var request = new CancellationTokenSource();
            transfer = request;
            int completed = 0;
            string result;
            try
            {
                foreach (string path in paths)
                {
                    feedback = String.Format("正在复制 {0}/{1} · {2}",completed + 1,paths.Length,Path.GetFileName(path));
                    Render();
                    await Task.Run(() => target.CopyFile(path,request.Token));
                    completed++;
                }
                result = "已复制 " + completed + " 个文件到 " + target.Display;
            }
            catch (OperationCanceledException) { result = "已取消，已复制 " + completed + "/" + paths.Length + " 个文件"; }
            catch (Exception ex)
            {
                result = String.Format("已复制 {0}/{1} 个文件。{2}：{3}",completed,paths.Length,
                    Path.GetFileName(paths[completed]),ex.GetBaseException().Message);
            }
            finally { transfer = null; request.Dispose(); }
            if (!disposed) Finish(result);
        }

        private void Finish(string message)
        {
            feedback = message;
            feedbackUntil = DateTime.UtcNow.AddSeconds(15);
            Render();
        }

        private void Render()
        {
            if (disposed) return;
            if (transfer == null && DateTime.UtcNow >= feedbackUntil) feedback = null;
            badge.Text = drives.Length <= 1 ? "U 盘" : "U 盘 ×" + drives.Length;
            badge.Visibility = drives.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            string names = String.Join("、",drives.Select(d => d.Display));
            badge.ToolTip = names;
            section.Visibility = drives.Length > 0 || KeepExpanded || feedback != null || transfer != null ? Visibility.Visible : Visibility.Collapsed;
            title.Text = pendingFiles != null ? "选择目标 U 盘" : drives.Length == 1 ? drives[0].Display : drives.Length > 1 ? drives.Length + " 个 U 盘已连接" : "U 盘";
            title.ToolTip = names;
            bool browsing = !Busy && !dragging;
            var single = browsing && drives.Length == 1 ? drives[0] : null;
            openSingle.Tag = single;
            openSingle.Visibility = single != null ? Visibility.Visible : Visibility.Collapsed;
            string openLabel = single == null ? "" : "在文件资源管理器中打开 " + single.Display;
            openSingle.ToolTip = openLabel;
            AutomationProperties.SetName(openSingle,openLabel);
            status.Text = pendingFiles != null ? pendingFiles.Length + " 个文件将复制到所选盘的根目录" :
                resolving ? "正在确认目标 U 盘…" : dragging ? (drives.Length == 0 ? "请先插入 U 盘" :
                drives.Length == 1 ? "松开即可复制到根目录" : "松开后选择目标 U 盘") :
                feedback ?? (drives.Length > 1 ? "点击盘名打开，拖入文件后选择目标盘" : "点击打开根目录，拖入文件即可复制");
            cancel.Visibility = Busy ? Visibility.Visible : Visibility.Collapsed;
            bool choosing = pendingFiles != null;
            bool showChoices = choosing || (browsing && drives.Length > 1);
            choiceList.Visibility = showChoices ? Visibility.Visible : Visibility.Collapsed;
            choices.Children.Clear();
            if (!showChoices) return;
            foreach (var drive in drives)
            {
                string action = (choosing ? "复制到 " : "在文件资源管理器中打开 ") + drive.Display;
                var button = new Button { Content = drive.Display, ToolTip = action, MaxWidth = 300,
                    Style = (Style)window.FindResource("IslandButton"), Background = (System.Windows.Media.Brush)window.FindResource("MusicSelected"),
                    Margin = new Thickness(0,0,5,3) };
                AutomationProperties.SetName(button,action);
                button.Click += (s,e) => {
                    if (!choosing) OpenDrive(drive);
                    else if (pendingFiles != null) CopyTo(drive,pendingFiles);
                };
                choices.Children.Add(button);
            }
        }

        public void Dispose()
        {
            disposed = true;
            rescan.Stop();
            deviceSettled.Stop();
            if (source != null) source.RemoveHook(DeviceChange);
            if (transfer != null) transfer.Cancel();
        }
    }
}
