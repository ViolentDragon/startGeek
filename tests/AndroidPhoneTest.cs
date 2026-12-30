using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Qige;

class AndroidPhoneTest
{
    const string address = "192.0.2.1:37999";
    const string pairing = "192.0.2.1:38999";
    const string pan = "192.0.2.5";
    static string root;
    static void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }

    [STAThread]
    static int Main(string[] args)
    {
        root = Path.Combine(args[0], Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (s,e) =>
        {
            try { await Run(); app.Shutdown(0); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    static Stream FixtureArchive(string resourceName)
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            string prefix = Path.GetFileNameWithoutExtension(resourceName) + "/";
            foreach (var name in new[] { "adb.exe", "scrcpy.exe" })
            {
                using (var file = File.OpenRead(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "AndroidPhoneFixture.exe")))
                using (var entry = zip.CreateEntry(prefix + name).Open()) file.CopyTo(entry);
            }
        }
        stream.Position = 0;
        return stream;
    }

    static async Task Run()
    {
        Check(AndroidPhoneSession.Endpoint(" [2001:db8::1]:5555 ") == "[2001:db8::1]:5555", "bracketed IPv6");
        try { AndroidPhoneBluetooth.Endpoint("65536", () => { throw new Exception("Unexpected gateway lookup"); }); throw new Exception("Accepted invalid PAN port"); }
        catch (ArgumentException) { }
        try
        {
            System.Net.IPAddress ip;
            Check(System.Net.IPAddress.TryParse(AndroidPhoneBluetooth.Gateway(), out ip), "Windows PAN lookup returns the routed gateway");
        }
        catch (IOException error) { Check(error.Message.Contains("蓝牙网络"), "Windows PAN lookup explains an absent or ambiguous route"); }
        foreach (var invalid in new[] { "--help", "192.0.2.1", "192.0.2.1:0", "192.0.2.1:65536", "192.0.2.1:55 -d", "300.0.0.1:12", "192.0.2.010:5555" })
        {
            try { AndroidPhoneSession.Endpoint(invalid); throw new Exception("Accepted " + invalid); }
            catch (ArgumentException) { }
        }
        foreach (var platform in new[] { "win32", "win64", "winarm64" })
        {
            string package = "scrcpy-" + platform + "-v" + AndroidPhoneTools.Version;
            using (var stream = typeof(AndroidPhoneTools).Assembly.GetManifestResourceStream(package + ".zip"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                Check(new[] { "scrcpy.exe", "adb.exe", "scrcpy-server", "LICENSE.txt" }.All(n => zip.GetEntry(package + "/" + n) != null),
                    "complete embedded package for " + platform);
        }
        var official = new AndroidPhoneTools(Path.Combine(root, "official"));
        // Refuse external HTTP for the runtime test. Build resources have already been verified.
        System.Net.WebRequest.DefaultWebProxy = new System.Net.WebProxy("http://127.0.0.1:1");
        using (var initial = new AndroidPhoneWindow(official))
        {
            initial.Show();
            var first = Application.Current.Windows.Cast<Window>().Single(w => w.Title == "手机投屏 · 启格");
            var begin = (Button)first.FindName("Connect");
            Check(begin.IsEnabled && first.FindName("Import") == null && first.FindName("FirstUse") == null &&
                !((Expander)first.FindName("Advanced")).IsVisible, "clean USB window has no download or import step");
            Render(first, "phone-first-use");
            // Exercise the normal button while stopping before a connection to any physical device.
            ((RadioButton)first.FindName("LanMode")).IsChecked = true;
            ((PasswordBox)first.FindName("QuickCode")).Password = "1";
            begin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => begin.IsEnabled);
            Check(((TextBlock)first.FindName("Status")).Text.Contains("六位"), "offline first launch reaches pairing");
        }
        string server = Path.Combine(official.DirectoryPath, "scrcpy-server");
        byte[] original = File.ReadAllBytes(server);
        var damaged = (byte[])original.Clone();
        damaged[0] ^= 0xff;
        File.WriteAllBytes(server, damaged);
        string usbDll = Path.Combine(official.DirectoryPath, "AdbWinUsbApi.dll");
        File.Delete(usbDll);
        string license = Path.Combine(official.DirectoryPath, "LICENSE.txt");
        var lastWrite = File.GetLastWriteTimeUtc(license);
        var automatic=new AndroidPhoneTools(Path.Combine(root,"official"));
        await Task.WhenAll(official.Prepare(CancellationToken.None), automatic.Prepare(CancellationToken.None));
        Check(File.Exists(usbDll) && File.ReadAllBytes(server).SequenceEqual(original) && File.Exists(license) &&
            File.GetLastWriteTimeUtc(license) == lastWrite, "missing and damaged files are repaired offline and verified files are reused");
        foreach (string name in new[] { "adb", "scrcpy" })
        {
            var start = new ProcessStartInfo(Path.Combine(official.DirectoryPath, name + ".exe"), name == "adb" ? "version" : "--version") {
                WorkingDirectory = official.DirectoryPath, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
            };
            using (var process = Process.Start(start))
            {
                string output = process.StandardOutput.ReadToEnd();
                Check(process.WaitForExit(6000) && process.ExitCode == 0 && output.Contains(name == "adb" ? "Android Debug Bridge" : AndroidPhoneTools.Version), "embedded " + name + " runs");
            }
        }

        var tools = new AndroidPhoneTools(root, FixtureArchive);
        await TestUsbInsertion();
        await tools.Prepare(CancellationToken.None);
        var session = new AndroidPhoneSession(tools.DirectoryPath);
        await session.Pair(pairing, "012345", CancellationToken.None);
        try { await session.Pair(pairing, "123456", CancellationToken.None); throw new Exception("Bad code accepted"); }
        catch (IOException) { }
        string log = Path.Combine(tools.DirectoryPath, "calls");
        Check(File.ReadAllLines(log).All(line => line == "adb pair " + pairing), "pairing code passed on stdin only");
        foreach (var fail in new[] { "refuse", "offline" })
        {
            string marker = Path.Combine(tools.DirectoryPath, fail); File.WriteAllText(marker, "");
            try { await session.Mirror(address, () => { throw new Exception("unexpected connection"); }, CancellationToken.None); throw new Exception("Unexpected success"); }
            catch (IOException) { }
            File.Delete(marker);
        }
        Check(!File.ReadAllText(log).Contains("scrcpy "), "failed or offline connection cannot launch mirror");
        await session.Mirror(address, () => {}, CancellationToken.None);
        var calls = File.ReadAllLines(log);
        Check(calls.Skip(calls.Length-4).SequenceEqual(new[] { "adb connect " + address, "adb -s " + address + " get-state",
            "scrcpy --serial=" + address + " --window-title=启格 · 手机投屏", "adb disconnect " + address }), "one selected device from connect through mirror and disconnect");

        string usbState = Path.Combine(tools.DirectoryPath, "usb-state");
        File.WriteAllText(usbState, "more than one device");
        File.WriteAllText(log, "");
        try { await session.MirrorUsb(h => {}, () => {}, CancellationToken.None); throw new Exception("Selected ambiguous USB phone"); }
        catch (IOException error) { Check(error.Message.Contains("多部") && !File.ReadAllText(log).Contains("scrcpy"), "multiple USB devices never auto-select a phone"); }
        File.WriteAllText(usbState, "no devices found");
        using (var cancel = new CancellationTokenSource())
        {
            try { await session.MirrorUsb(h => cancel.Cancel(), () => {}, cancel.Token); throw new Exception("USB waiting ignored cancellation"); }
            catch (OperationCanceledException) { Check(!File.ReadAllText(log).Contains("scrcpy"), "waiting for a cable is cancellable"); }
        }
        bool hasPan = false;
        File.WriteAllText(Path.Combine(tools.DirectoryPath, "hold"), "");
        using (var controller = new AndroidPhoneWindow(tools, () => {
            if (!hasPan) throw new IOException("未加入蓝牙个人区域网");
            return pan;
        }))
        {
            controller.Show();
            var window = Application.Current.Windows.Cast<Window>().Single(w => w.Title == "手机投屏 · 启格");
            var connect = (Button)window.FindName("Connect");
            var stop = (Button)window.FindName("Stop");
            var status = (TextBlock)window.FindName("Status");
            var input = (TextBox)window.FindName("Address");
            Check(((RadioButton)window.FindName("UsbMode")).IsChecked == true && !input.IsVisible, "USB opens without network fields");
            Render(window, "phone-usb");
            File.WriteAllText(log, "");
            File.WriteAllText(usbState, "device unauthorized.");
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => status.Text.Contains("解锁"));
            File.WriteAllText(usbState, "device");
            await Until(() =>
            {
                if (connect.IsEnabled) throw new InvalidOperationException(status.Text);
                return File.ReadAllText(log).Contains("scrcpy --select-usb");
            });
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => connect.IsEnabled);
            Check(!File.ReadAllText(log).Contains("connect ") && !File.ReadAllText(log).Contains("adb -s "), "USB authorization resumes without network commands");
            ((RadioButton)window.FindName("LanMode")).IsChecked = true;
            Check(!input.IsVisible && ((PasswordBox)window.FindName("QuickCode")).IsVisible, "LAN needs only the pairing code and hides manual addresses");
            Render(window, "phone-lan");
            string discovery = Path.Combine(tools.DirectoryPath, "mdns");
            string devices = Path.Combine(tools.DirectoryPath, "devices");
            string pairRow = "adb-mine _adb-tls-pairing._tcp " + pairing + "\n";
            File.WriteAllText(discovery, pairRow + "adb-other _adb-tls-pairing._tcp 192.0.2.2:38990\n");
            File.WriteAllText(log, "");
            ((PasswordBox)window.FindName("QuickCode")).Password = "012345";
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => connect.IsEnabled && status.Text.Contains("多个"));
            Check(!File.ReadAllText(log).Contains("adb pair"), "ambiguous discovery never submits the code");
            File.WriteAllText(discovery, pairRow + "studio-qr _adb-tls-pairing._tcp 192.0.2.3:38991\n" +
                "adb-neighbor _adb-tls-connect._tcp 192.0.2.2:37990\nadb-mine _adb-tls-connect._tcp " + address + "\n");
            ((PasswordBox)window.FindName("QuickCode")).Password = "012345";
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => File.ReadAllText(log).Contains("scrcpy --serial=" + address));
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => connect.IsEnabled);
            Check(File.ReadAllText(log).Contains("adb pair " + pairing) && !File.ReadAllText(log).Contains("adb connect 192.0.2.2"),
                "one code pairs and mirrors only the matching host");
            File.Delete(Path.Combine(tools.DirectoryPath, "hold"));
            File.WriteAllText(log, "");
            File.WriteAllText(discovery, "adb-neighbor _adb-tls-connect._tcp 192.0.2.2:37990\nadb-mine _adb-tls-connect._tcp 192.0.2.8:43210\n");
            var reopened = new AndroidPhoneSession(tools.DirectoryPath);
            Check(await reopened.MirrorPaired(() => {}, CancellationToken.None) &&
                File.ReadAllText(log).Contains("scrcpy --serial=192.0.2.8:43210") && !File.ReadAllText(log).Contains("adb pair"),
                "a new session resolves the remembered phone after its IP and port change");
            File.WriteAllText(Path.Combine(tools.DirectoryPath, "hold"), "");
            const string alias = "adb-mine._adb-tls-connect._tcp";
            File.WriteAllText(devices, "usb-device\tdevice\n" + alias + "\tdevice\n192.0.2.2:2222\toffline\n");
            File.WriteAllText(log, "");
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => File.ReadAllText(log).Contains("scrcpy --serial=" + alias));
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => connect.IsEnabled);
            Check(!File.ReadAllText(log).Contains("adb pair"), "an authorized wireless phone mirrors with no input");
            input.Text = address;
            ((RadioButton)window.FindName("BluetoothMode")).IsChecked = true;
            Render(window, "phone-bluetooth");
            ((TextBox)window.FindName("BluetoothPort")).Text = address;
            File.WriteAllText(log, "");
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => connect.IsEnabled && status.Text.Contains("个人区域网"));
            Check(File.ReadAllText(log) == "", "missing PAN cannot fall back to Wi-Fi");
            hasPan = true;
            ((Expander)window.FindName("Advanced")).IsExpanded = true;
            ((Expander)window.FindName("PairSection")).IsExpanded = true;
            ((TextBox)window.FindName("PairAddress")).Text = "38999";
            ((PasswordBox)window.FindName("Code")).Password = "012345";
            ((Button)window.FindName("Pair")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => connect.IsEnabled && status.Text.Contains("配对成功"));
            Check(File.ReadAllText(log).Contains("adb pair " + pan + ":38999"), "Bluetooth pairing uses the PAN gateway and pairing port");
            connect.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => File.ReadAllText(log).Contains("scrcpy --serial=" + pan + ":37999 --max-size=640 --max-fps=15 --video-bit-rate=500K --no-audio"));
            stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => connect.IsEnabled);
            Check(File.ReadAllText(log).Contains("adb disconnect " + pan + ":37999") && !File.ReadAllText(log).Contains(address),
                "Bluetooth streams and disconnects on the PAN even when the user pastes a Wi-Fi IP");
            ((RadioButton)window.FindName("LanMode")).IsChecked = true;
            Check(input.Text == address, "LAN address survives switching to Bluetooth");
            ((Expander)window.FindName("Advanced")).IsExpanded = true;
            ((Expander)window.FindName("PairSection")).IsExpanded = true;
            Render(window, "phone");
            ((TextBox)window.FindName("Address")).Text = address;
            File.WriteAllText(log, "");
            ((Button)window.FindName("ManualConnect")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => File.ReadAllText(log).Contains("scrcpy --serial=" + address));
            window.Close();
            await Until(() => File.ReadAllText(log).Contains("adb disconnect " + address));
            controller.Show();
            await Until(() => ((Button)window.FindName("Connect")).IsEnabled);
            Check(window.IsVisible && (string)((TextBox)window.FindName("Address")).Text == address, "close cancels the mirror and dialog reopens for reconnection");
        }
    }

    static async Task TestUsbInsertion()
    {
        var tools = new AndroidPhoneTools(Path.Combine(root, "auto-usb"), FixtureArchive);
        string dir = tools.DirectoryPath, log = Path.Combine(dir, "calls"), state = Path.Combine(dir, "usb-state");
        string hold = Path.Combine(dir, "hold");
        Directory.CreateDirectory(dir);
        Func<string,int> calls = prefix => File.Exists(log) ? File.ReadAllLines(log).Count(row => row.StartsWith(prefix)) : 0;
        File.WriteAllText(state, "unauthorized");
        AndroidPhoneWindow phone = null;
        string failure = null;
        using (var watcher = new AndroidPhoneUsbWatcher(tools, () => phone != null && phone.WaitingForUsb,
            () => phone ?? (phone = new AndroidPhoneWindow(tools)), msg => failure = msg))
        {
            watcher.SetPresent("USB-A", true);
            watcher.SetPresent("USB-A", true);
            await Until(() => calls("adb -d wait-for-device") == 1);
            Check(phone == null && calls("scrcpy ") == 0, "plugging in waits for phone authorization without opening a desktop window");
            watcher.SetPresent("USB-A", false);
            watcher.SetPresent("USB-A", true);
            await Until(() => calls("adb -d wait-for-device") == 2);
            File.WriteAllText(hold, "");
            File.WriteAllText(state, "device");
            await Until(() => calls("scrcpy --select-usb") == 1);
            Check(!Application.Current.Windows.Cast<Window>().Any(w => w.Title == "手机投屏 · 启格" && w.IsVisible),
                "granting permission starts USB mirroring directly with the setup window hidden");
            File.Delete(hold);
            await Until(() => !phone.WaitingForUsb);
            watcher.SetPresent("usb-a", true);
            await Task.Delay(150);
            Check(calls("scrcpy ") == 1 && calls("adb -d wait-for-device") == 2,
                "closing scrcpy and repeated notifications leave this insertion dismissed");
            watcher.SetPresent("USB-A", false);
            watcher.SetPresent("USB-A", true);
            await Until(() => calls("scrcpy ") == 2 && !phone.WaitingForUsb);
            Check(failure == null, "an already authorized phone mirrors again after a physical replug");
            watcher.SetPresent("USB-A", false);
            File.WriteAllText(state, "unauthorized");
            watcher.SetPresent("USB-B", true);
            await Until(() => calls("adb -d wait-for-device") == 4);
            watcher.SetPresent("USB-A", true);
            File.WriteAllText(state, "device");
            await Task.Delay(400);
            Check(calls("scrcpy ") == 2, "two attached phones do not start an ambiguous session");
            watcher.SetPresent("USB-B", false);
            await Until(() => calls("scrcpy ") == 3 && !phone.WaitingForUsb);
            watcher.SetPresent("USB-A", false);
            File.WriteAllText(state, "unauthorized");
            watcher.SetPresent("USB-A", true);
            await Until(() => calls("adb -d wait-for-device") == 6);
            watcher.ClaimManualUsb();
            File.WriteAllText(state, "device");
            await Task.Delay(220);
            Check(calls("scrcpy ") == 3, "manual USB connection takes over the pending automatic request");
            watcher.SetPresent("USB-A", false);
            File.WriteAllText(state, "unauthorized");
            watcher.SetPresent("USB-C", true);
            await Until(() => calls("adb -d wait-for-device") == 7);
        }
        File.WriteAllText(state, "device");
        await Task.Delay(200);
        Check(calls("scrcpy ") == 3 && failure == null, "exiting or switching off detection cancels the authorization wait");
        if (phone != null) phone.Dispose();
    }

    static async Task Until(Func<bool> predicate, int seconds = 8)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            try { if (predicate()) return; } catch (IOException) { }
            await Task.Delay(45);
        }
        throw new TimeoutException("Phone UI did not reach expected state");
    }

    static void Render(Window window, string name)
    {
        window.UpdateLayout();
        var view = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var drawing = background.RenderOpen()) drawing.DrawRectangle(window.Background, null, new Rect(view.RenderSize));
        bitmap.Render(background);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(Path.Combine(Path.GetDirectoryName(root), name + ".png"))) encoder.Save(output);
    }
}
