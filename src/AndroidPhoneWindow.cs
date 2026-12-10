using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace Qige
{
    internal sealed class AndroidPhoneWindow : IDisposable
    {
        private readonly Window window;
        private readonly AndroidPhoneTools tools;
        private readonly AndroidPhoneSession session;
        private readonly TextBox address, pairAddress;
        private readonly PasswordBox code, quickCode;
        private readonly TextBlock status;
        private readonly Expander pairSection;
        private readonly Button stop;
        private enum Link { Usb, Lan, Bluetooth }
        private Link mode;
        private readonly Func<string> bluetoothGateway;
        private readonly Action manualUsb;
        private readonly string[] addresses = new string[3], pairAddresses = new string[3];
        private CancellationTokenSource operation;
        private Task pending;
        private bool disposed;

        internal AndroidPhoneWindow() : this(new AndroidPhoneTools()) { }

        internal AndroidPhoneWindow(AndroidPhoneTools tools, Func<string> bluetoothGateway = null, Action manualUsb = null)
        {
            this.tools = tools;
            this.manualUsb = manualUsb;
            this.bluetoothGateway = bluetoothGateway ?? AndroidPhoneBluetooth.Gateway;
            session = new AndroidPhoneSession(tools.DirectoryPath);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AndroidPhone.xaml"))
                window = (Window)XamlReader.Load(stream);
            window.MaxHeight = Math.Max(200, SystemParameters.WorkArea.Height - 24);
            address = Find<TextBox>("Address");
            pairAddress = Find<TextBox>("PairAddress");
            code = Find<PasswordBox>("Code");
            quickCode = Find<PasswordBox>("QuickCode");
            status = Find<TextBlock>("Status");
            pairSection = Find<Expander>("PairSection");
            stop = Find<Button>("Stop");
            Find<RadioButton>("UsbMode").Checked += (s,e) => ChangeMode(Link.Usb);
            Find<RadioButton>("LanMode").Checked += (s,e) => ChangeMode(Link.Lan);
            Find<RadioButton>("BluetoothMode").Checked += (s,e) => ChangeMode(Link.Bluetooth);
            Find<Button>("BluetoothSettings").Click += (s,e) =>
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); }
                catch (System.ComponentModel.Win32Exception) { Message("请在 Windows 设置中打开「蓝牙和设备」。", true); }
            };
            Find<Button>("Pair").Click += async (s,e) =>
            {
                string secret = code.Password;
                code.Clear();
                await Run(t => session.Pair(NetworkEndpoint(pairAddress.Text), secret, t), "正在配对…", "配对成功。请返回无线调试主页填写连接信息。",
                    () => { pairSection.IsExpanded = false; if (mode == Link.Bluetooth) Find<TextBox>("BluetoothPort").Focus(); else address.Focus(); });
            };
            Find<Button>("Connect").Click += (s,e) => Connect(false);
            Find<Button>("ManualConnect").Click += (s,e) => Connect(true);
            stop.Click += (s,e) => Cancel();
            window.Closing += (s,e) =>
            {
                if (disposed) return;
                e.Cancel = true;
                code.Clear();
                quickCode.Clear();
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
            quickCode.Clear();
            bool usb = next == Link.Usb, bluetooth = next == Link.Bluetooth;
            Find<StackPanel>("NetworkFields").Visibility = usb ? Visibility.Collapsed : Visibility.Visible;
            Find<StackPanel>("QuickPair").Visibility = next == Link.Lan ? Visibility.Visible : Visibility.Collapsed;
            Find<StackPanel>("BluetoothFields").Visibility = Find<StackPanel>("BluetoothHelp").Visibility = bluetooth ? Visibility.Visible : Visibility.Collapsed;
            Find<Border>("ManualAddress").Visibility = next == Link.Lan ? Visibility.Visible : Visibility.Collapsed;
            Find<Expander>("Advanced").IsExpanded = false;
            pairSection.IsExpanded = false;
            Find<TextBlock>("ModeHint").Text = usb ? "用数据线连接手机，开启开发者选项里的「USB 调试」。首次连接时在手机上点「允许」。" :
                bluetooth ? "加入手机的蓝牙个人区域网后，开启手机的「无线调试」。首次设置见「更多选项」。" :
                "手机和电脑连同一局域网。首次连接，在手机的「无线调试」中点「使用配对码配对设备」。";
            Find<TextBlock>("PairLabel").Text = bluetooth ? "配对端口" : "配对 IP 和端口";
            Find<TextBlock>("AddressHint").Text = "填写「无线调试」主页上的 IP 和端口。";
            status.Visibility = Visibility.Collapsed;
            Refresh();
        }

        private async void Connect(bool manual)
        {
            if (operation != null || disposed) return;
            if (mode == Link.Usb && manualUsb != null) manualUsb();
            bool needsPair = false;
            string secret = quickCode.Password;
            quickCode.Clear();
            await Run(async t =>
            {
                Action connected = () => Report(t, "手机已就绪，正在打开投屏窗口。", true);
                if (mode == Link.Usb)
                    await session.MirrorUsb(hint => Report(t, hint, false), connected, t).ConfigureAwait(false);
                else if (mode == Link.Bluetooth)
                    await session.Mirror(NetworkEndpoint(Find<TextBox>("BluetoothPort").Text), connected, t, true).ConfigureAwait(false);
                else if (manual)
                    await session.Mirror(address.Text, connected, t).ConfigureAwait(false);
                else if (secret.Length != 0)
                    await session.PairAndMirror(secret, connected, t).ConfigureAwait(false);
                else
                    needsPair = !await session.MirrorPaired(connected, t).ConfigureAwait(false);
            }, mode == Link.Lan && !manual ? "正在查找手机…" : "正在连接手机…", "投屏已结束。", () =>
            {
                if (!needsPair) return;
                Message("未找到已授权的无线手机。请打开手机的配对码弹窗，填入六位码后再点「开始投屏」。", false);
                quickCode.Focus();
            });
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

        internal bool WaitingForUsb { get { return operation != null && mode == Link.Usb; } }

        internal Task MirrorInsertedUsb(CancellationToken cable, Action<string> error)
        {
            if (disposed || operation != null || cable.IsCancellationRequested) return Task.FromResult(false);
            Find<RadioButton>("UsbMode").IsChecked = true;
            return Run(t => session.MirrorUsb(hint => Report(t, hint, false),
                () => Report(t, "手机已就绪，正在打开投屏窗口。", true), t),
                "正在连接 USB 手机…", "投屏已结束。", cable: cable, hiddenError: error);
        }

        internal void Show()
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Show();
            window.Activate();
        }

        private void Cancel()
        {
            if (operation == null || operation.IsCancellationRequested) return;
            stop.IsEnabled = false;
            Message("正在结束操作…", false);
            operation.Cancel();
        }

        private async Task Run(Func<CancellationToken,Task> action, string working, string complete, Action onSuccess = null,
            CancellationToken cable = default(CancellationToken), Action<string> hiddenError = null)
        {
            if (operation != null || disposed) return;
            using (var request = CancellationTokenSource.CreateLinkedTokenSource(cable))
            {
                bool succeeded = false;
                operation = request;
                stop.Content = "取消";
                Refresh();
                try
                {
                    Message(working, false);
                    // The cable watcher prepares adb before it can observe phone authorization.
                    if (!cable.CanBeCanceled)
                    {
                        pending = tools.Prepare(request.Token);
                        await pending;
                    }
                    request.Token.ThrowIfCancellationRequested();
                    if (disposed) return;
                    pending = action(request.Token);
                    await pending;
                    request.Token.ThrowIfCancellationRequested();
                    if (disposed) return;
                    Message(complete, false);
                    succeeded = true;
                }
                catch (Exception error)
                {
                    if (!disposed)
                    {
                        Message(request.IsCancellationRequested ? "操作已结束。" : error.Message, !request.IsCancellationRequested);
                        if (!request.IsCancellationRequested && !window.IsVisible && hiddenError != null) hiddenError(error.Message);
                    }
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
            bool idle = operation == null;
            var advanced = Find<Expander>("Advanced");
            advanced.Visibility = mode != Link.Usb ? Visibility.Visible : Visibility.Collapsed;
            advanced.IsEnabled = idle;
            Find<System.Windows.Controls.Primitives.UniformGrid>("Modes").IsEnabled = idle;
            quickCode.IsEnabled = idle;
            Find<TextBox>("BluetoothPort").IsEnabled = idle;
            Find<Button>("Connect").IsEnabled = idle;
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
