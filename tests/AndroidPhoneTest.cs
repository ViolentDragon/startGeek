using System;
using System.Diagnostics;
using System.IO;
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
    static string root;
    static void Check(bool ok, string name) { if (!ok) throw new Exception(name); Console.WriteLine("PASS " + name); }

    [STAThread]
    static int Main(string[] args)
    {
        var exe = Path.GetFileNameWithoutExtension(Environment.GetCommandLineArgs()[0]);
        if (exe == "adb" || exe == "scrcpy") return Fixture(exe, args);
        root = Path.Combine(args[0], Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (s,e) =>
        {
            try { await Run(args.Length > 1 ? args[1] : null); app.Shutdown(0); }
            catch (Exception error) { Console.Error.WriteLine(error); app.Shutdown(1); }
        };
        return app.Run();
    }

    // The children replace only adb and scrcpy in the isolated test package.
    static int Fixture(string exe, string[] args)
    {
        string log = Path.Combine(Environment.CurrentDirectory, "calls");
        File.AppendAllText(log, exe + " " + string.Join(" ", args) + "\n");
        if (exe == "scrcpy") { if (File.Exists("hold")) Thread.Sleep(20000); return 0; }
        if (args[0] == "pair")
        {
            bool ok = args.Length == 2 && args[1] == pairing && Console.ReadLine() == "012345";
            Console.WriteLine(ok ? "Successfully paired to " + pairing : "Failed");
            return ok ? 0 : 1;
        }
        if (args[0] == "connect") { Console.WriteLine(File.Exists("refuse") ? "cannot connect" : "already connected to " + args[1]); return 0; }
        if (args[0] == "-s") { Console.WriteLine(File.Exists("offline") ? "offline" : "device"); return 0; }
        return args[0] == "disconnect" && args.Length == 2 && args[1] == address ? 0 : 1;
    }

    static async Task Run(string archive)
    {
        Check(AndroidPhoneSession.Endpoint(" [2001:db8::1]:5555 ") == "[2001:db8::1]:5555", "bracketed IPv6");
        foreach (var invalid in new[] { "--help", "192.0.2.1", "192.0.2.1:0", "192.0.2.1:65536", "192.0.2.1:55 -d", "300.0.0.1:12", "192.0.2.010:5555" })
        {
            try { AndroidPhoneSession.Endpoint(invalid); throw new Exception("Accepted " + invalid); }
            catch (ArgumentException) { }
        }
        var tools = new AndroidPhoneTools(root);
        string corrupt = Path.Combine(root, "corrupt.zip");
        File.WriteAllText(corrupt, "fixture");
        try { await tools.Install(corrupt, CancellationToken.None); throw new Exception("Bad archive was accepted"); }
        catch (InvalidDataException) { Check(!tools.Ready && !Directory.GetDirectories(root).Any(), "corrupt archive rejected and staging removed"); }

        if (!string.IsNullOrEmpty(archive))
        {
            var official = new AndroidPhoneTools(Path.Combine(root, "official"));
            await official.Install(archive == "--online" ? null : archive, CancellationToken.None);
            Check(official.Ready, "verified official archive installs");
            foreach (string name in new[] { "adb", "scrcpy" })
            {
                var start = new ProcessStartInfo(Path.Combine(official.DirectoryPath, name + ".exe"), name == "adb" ? "version" : "--version") {
                    WorkingDirectory = official.DirectoryPath, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                };
                using (var process = Process.Start(start))
                {
                    string output = process.StandardOutput.ReadToEnd();
                    Check(process.WaitForExit(6000) && process.ExitCode == 0 && output.Contains(name == "adb" ? "Android Debug Bridge" : AndroidPhoneTools.Version), "official " + name + " runs");
                }
            }
        }

        Directory.CreateDirectory(tools.DirectoryPath);
        foreach (var name in new[] { "adb.exe", "scrcpy.exe" })
            File.Copy(Environment.GetCommandLineArgs()[0], Path.Combine(tools.DirectoryPath, name));
        File.WriteAllText(Path.Combine(tools.DirectoryPath, "scrcpy-server"), "fixture");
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

        File.WriteAllText(Path.Combine(tools.DirectoryPath, "hold"), "");
        using (var controller = new AndroidPhoneWindow(tools))
        {
            controller.Show();
            var window = Application.Current.Windows.Cast<Window>().Single(w => w.Title == "手机投屏 · 启格");
            ((Expander)window.FindName("PairSection")).IsExpanded = true;
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create(Path.Combine(Path.GetDirectoryName(root), "phone.png"))) encoder.Save(output);
            ((TextBox)window.FindName("Address")).Text = address;
            File.WriteAllText(log, "");
            ((Button)window.FindName("Connect")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(() => File.ReadAllText(log).Contains("scrcpy --serial=" + address));
            window.Close();
            await Until(() => File.ReadAllText(log).Contains("adb disconnect " + address));
            controller.Show();
            await Until(() => ((Button)window.FindName("Connect")).IsEnabled);
            Check(window.IsVisible && (string)((TextBox)window.FindName("Address")).Text == address, "close cancels the mirror and dialog reopens for reconnection");
        }
    }

    static async Task Until(Func<bool> predicate)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            try { if (predicate()) return; } catch (IOException) { }
            await Task.Delay(45);
        }
        throw new TimeoutException("Phone UI did not reach expected state");
    }
}
