using System;
using System.Diagnostics;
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
        private enum Link { Usb, Lan, Bluetooth }
        private Link mode;
        private readonly Func<string> bluetoothGateway;
        private readonly string[] addresses = new string[3], pairAddresses = new string[3];
        private CancellationTokenSource operation;
        private Task pending;
        private bool disposed;

        internal AndroidPhoneWindow() : this(new AndroidPhoneTools()) { }

        internal AndroidPhoneWindow(AndroidPhoneTools tools, Func<string> bluetoothGateway = null)
        {
            this.tools = tools;
            this.bluetoothGateway = bluetoothGateway ?? AndroidPhoneBluetooth.Gateway;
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
            Find<RadioButton>("UsbMode").Checked += (s,e) => ChangeMode(Link.Usb);
            Find<RadioButton>("LanMode").Checked += (s,e) => ChangeMode(Link.Lan);
            Find<RadioButton>("BluetoothMode").Checked += (s,e) => ChangeMode(Link.Bluetooth);
            Find<Button>("BluetoothSettings").Click += (s,e) =>
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { Message("请在 Windows 设置中打开「蓝牙和设备」。", true); }
            };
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
                Run(t => session.Pair(NetworkEndpoint(pairAddress.Text), secret, t), "正在配对…", "配对成功。请返回无线调试主页填写连接信息。",
                    () => { pairSection.IsExpanded = false; address.Focus(); });
            };
            Find<Button>("Connect").Click += (s,e) =>
            {
                Run(t =>
                {
                    Action connected = () => Report(t, "手机已就绪，正在打开投屏窗口。可使用鼠标和键盘操作。", true);
                    if (mode == Link.Usb) return session.MirrorUsb(hint => Report(t, hint, false), connected, t);
                    return session.Mirror(NetworkEndpoint(address.Text), connected, t, mode == Link.Bluetooth);
                }, "正在连接手机…", "投屏已结束。");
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
            ChangeMode(Link.Usb);
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        private void ChangeMode(Link next)
        {
            addresses[(int)mode] = address.Text;
            pairAddresses[(int)mode] = pairAddress.Text;
            mode = next;
            address.Text = addresses[(int)next] ?? "";
            pairAddress.Text = pairAddresses[(int)next] ?? "";
            code.Clear();
            bool usb = next == Link.Usb, bluetooth = next == Link.Bluetooth;
            Find<StackPanel>("NetworkFields").Visibility = usb ? Visibility.Collapsed : Visibility.Visible;
            Find<Button>("BluetoothSettings").Visibility = bluetooth ? Visibility.Visible : Visibility.Collapsed;
            Find<TextBlock>("ModeHint").Text = usb ? "用数据线连接手机，在开发者选项中开启「USB 调试」。首次连接时，请在手机上允许这台电脑调试。" :
                bluetooth ? "在手机上开启「蓝牙网络共享」，与电脑配对后，在 Windows 中加入该手机的个人区域网（接入点）。手机需支持并开启「无线调试」；若系统要求，请保持手机已连接 Wi-Fi。" :
                "将手机与电脑接入同一局域网，在 Android 11 或更高版本手机的开发者选项中开启「无线调试」。";
            Find<TextBlock>("PairLabel").Text = bluetooth ? "配对端口" : "配对 IP 和端口";
            Find<TextBlock>("AddressLabel").Text = bluetooth ? "连接端口" : "连接 IP 和端口";
            Find<TextBlock>("AddressHint").Text = bluetooth ? "使用「无线调试」主页的端口，也可粘贴完整地址。手机 IP 从蓝牙网络自动读取。"
                : "使用「无线调试」主页上的地址，例如 192.168.1.20:37845。";
            Find<Button>("Connect").Content = usb ? "USB 快速投屏" : bluetooth ? "通过蓝牙投屏" : "连接并投屏";
            status.Visibility = Visibility.Collapsed;
            Refresh();
        }

        private string NetworkEndpoint(string text)
        {
            return mode == Link.Bluetooth ? AndroidPhoneBluetooth.Endpoint(text, bluetoothGateway) : text;
        }

        private void Report(CancellationToken token, string message, bool connected)
        {
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (disposed || operation == null || operation.Token != token || token.IsCancellationRequested) return;
                Message(message, false);
                if (connected) stop.Content = "停止投屏";
            }));
        }

        internal void Show()
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Show();
            window.Activate();
        }

        private void Install(string archive)
        {
            Run(t => tools.Install(archive, t), archive == null ? "正在下载并校验官方组件…" : "正在校验并导入组件…",
                "投屏组件已就绪。", () => {
                    if (mode == Link.Usb) Find<Button>("Connect").Focus();
                    else { pairSection.IsExpanded = true; pairAddress.Focus(); }
                });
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
            Find<System.Windows.Controls.Primitives.UniformGrid>("Modes").IsEnabled = idle;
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
