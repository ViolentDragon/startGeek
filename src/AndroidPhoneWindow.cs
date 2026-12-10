using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace Qige
{
    internal sealed class AndroidPhoneWindow : IDisposable
    {
        private readonly Window window;
        private readonly AndroidPhoneTools tools;
        private readonly AndroidPhoneSession session;
        private readonly TextBox address, pairAddress;
        private readonly PasswordBox code;
        private readonly TextBlock status;
        private readonly Expander pairSection;
        private readonly Button stop;
        private CancellationTokenSource operation;
        private Task pending;
        private bool disposed;

        internal AndroidPhoneWindow() : this(new AndroidPhoneTools()) { }

        internal AndroidPhoneWindow(AndroidPhoneTools tools)
        {
            this.tools = tools;
            session = new AndroidPhoneSession(tools.DirectoryPath);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AndroidPhone.xaml"))
                window = (Window)XamlReader.Load(stream);
            window.MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 24);
            address = Find<TextBox>("Address");
            pairAddress = Find<TextBox>("PairAddress");
            code = Find<PasswordBox>("Code");
            status = Find<TextBlock>("Status");
            pairSection = Find<Expander>("PairSection");
            stop = Find<Button>("Stop");
            pairSection.IsExpanded = !tools.Ready;
            Find<Button>("Download").Click += (s,e) => Install(null);
            Find<Button>("Import").ToolTip = tools.ArchiveName;
            Find<Button>("Import").Click += (s,e) =>
            {
                var picker = new OpenFileDialog { Title = "选择 " + tools.ArchiveName, Filter = "scrcpy 官方压缩包 (*.zip)|*.zip" };
                if (picker.ShowDialog(window) == true) Install(picker.FileName);
            };
            Find<Button>("Pair").Click += (s,e) =>
            {
                string secret = code.Password;
                code.Clear();
                Run(t => session.Pair(pairAddress.Text, secret, t), "正在配对…", "配对成功。请返回无线调试主页，输入连接 IP 和端口。",
                    () => { pairSection.IsExpanded = false; address.Focus(); });
            };
            Find<Button>("Connect").Click += (s,e) =>
            {
                Run(t => session.Mirror(address.Text, () => window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (disposed || t.IsCancellationRequested) return;
                    Message("手机已连接。在投屏窗口内用鼠标和键盘操作，关闭投屏窗口即可断开。", false);
                    stop.Content = "断开投屏";
                })), t), "正在连接手机…", "投屏已结束，手机已断开。");
            };
            stop.Click += (s,e) => Cancel();
            window.Closing += (s,e) =>
            {
                if (disposed) return;
                e.Cancel = true;
                code.Clear();
                Cancel();
                window.Hide();
            };
            Refresh();
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        internal void Show()
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Show();
            window.Activate();
        }

        private void Install(string archive)
        {
            Run(t => tools.Install(archive, t), archive == null ? "正在下载并校验官方组件…" : "正在校验并导入组件…",
                "投屏组件已就绪。", () => { pairSection.IsExpanded = true; pairAddress.Focus(); });
        }

        private void Cancel()
        {
            if (operation == null || operation.IsCancellationRequested) return;
            stop.IsEnabled = false;
            Message("正在结束操作…", false);
            operation.Cancel();
        }

        private async void Run(Func<CancellationToken,Task> action, string working, string complete, Action onSuccess = null)
        {
            if (operation != null || disposed) return;
            using (var request = new CancellationTokenSource())
            {
                bool succeeded = false;
                operation = request;
                stop.Content = "取消";
                Refresh();
                Message(working, false);
                try
                {
                    pending = action(request.Token);
                    await pending;
                    request.Token.ThrowIfCancellationRequested();
                    if (disposed) return;
                    Message(complete, false);
                    succeeded = true;
                }
                catch (Exception error)
                {
                    if (!disposed) Message(request.IsCancellationRequested ? "操作已结束。" : error.Message, !request.IsCancellationRequested);
                }
                finally
                {
                    operation = null;
                    pending = null;
                    if (!disposed) Refresh();
                }
                if (!disposed && succeeded && onSuccess != null) onSuccess();
            }
        }

        private void Refresh()
        {
            bool idle = operation == null, ready = tools.Ready;
            Find<Border>("Setup").Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            Find<Border>("Setup").IsEnabled = idle;
            pairSection.IsEnabled = ready && idle;
            address.IsEnabled = ready && idle;
            Find<Button>("Connect").IsEnabled = ready && idle;
            stop.IsEnabled = !idle;
            stop.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Message(string text, bool failed)
        {
            if (failed) status.Foreground = Brushes.LightSalmon;
            else status.ClearValue(TextBlock.ForegroundProperty);
            status.Text = text;
            status.Visibility = Visibility.Visible;
        }

        public void Dispose()
        {
            disposed = true;
            if (operation != null)
            {
                operation.Cancel();
                // adb disconnect runs off the dispatcher. Allow it to finish before the application exits.
                try { if (pending != null) pending.Wait(6500); }
                catch (AggregateException) { }
            }
            window.Close();
        }
    }
}
