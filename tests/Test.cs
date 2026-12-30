using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Qige;

class Test
{
    const int RemoveFixtureTrayIcon=0x8000+42;
    static string root, dir, instance;
    static Application app;
    static bool exitClosedWindow;
    static void Assert(bool ok, string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);}
    [STAThread] static int Main(string[] args)
    {
        if (args.Length==3 && args[0]=="--panel-exit")
        {
            var session=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            using(var launcher=new Launcher(args[1]))
            {
                bool closed=false;
                var panel=launcher.Main;
                panel.Closed+=(s,e)=>closed=true;
                panel.WindowStartupLocation=WindowStartupLocation.Manual;
                panel.Left=-4800;
                launcher.Show();
                session.Dispatcher.BeginInvoke(new Action(()=>{
                    if (args[2]=="tray")
                    {
                        TrayCommand(launcher,3);
                    }
                    else PostMessage(new WindowInteropHelper(panel).Handle,0x112,new IntPtr(0xF060),IntPtr.Zero);
                }));
                int result=session.Run();
                return closed ? result : 1;
            }
        }
        if (args.Length == 2 && (args[0] == "--dock-window" || args[0]=="--dock-tray"))
        {
            var fixture = new Application();
            var target=new Window { Title="Dock window fixture", Width=320, Height=220,
                ShowActivated=false, WindowState=WindowState.Minimized };
            // Synthetic WPF clicks do not give the driver the foreground rights of a real mouse click.
            int driver=Int32.Parse(args[1]);
            target.Activated+=(s,e)=>AllowSetForegroundWindow(driver);
            if (args[0]=="--dock-tray")
            {
                using(var icon=new System.Windows.Forms.NotifyIcon { Icon=System.Drawing.SystemIcons.Application,
                    Text="Qige tray fixture", Visible=true })
                {
                    target.SourceInitialized+=(s,e)=>HwndSource.FromHwnd(new WindowInteropHelper(target).Handle)
                        .AddHook(delegate(IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled){
                            if(message==RemoveFixtureTrayIcon) { icon.Visible=false; handled=true; }
                            return IntPtr.Zero;
                        });
                    return fixture.Run(target);
                }
            }
            return fixture.Run(target);
        }
        if (args.Length == 1 && args[0] == IslandNoticeWorker.Argument)
        {
            string stalled = Environment.GetEnvironmentVariable("QIGE_TEST_STALLED_NOTICE");
            if (!String.IsNullOrEmpty(stalled))
            {
                File.WriteAllText(stalled,Process.GetCurrentProcess().Id.ToString());
                Thread.Sleep(Timeout.Infinite);
            }
            return IslandNoticeWorker.Serve();
        }
        root=args[0]; dir=Path.Combine(root,"fixture"); instance=args[1];
        app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.DispatcherUnhandledException+=(s,e)=>{Console.WriteLine(e.Exception);e.Handled=true;app.Shutdown(1);};
        app.Dispatcher.BeginInvoke(new Action(Run));
        int status=app.Run();
        if(status==0)Assert(exitClosedWindow,"explicit exit closes the launcher and ends the message loop");
        return status;
    }
    static T Find<T>(Window w,string name) where T:class {return (T)w.FindName(name);}
    static void Render(FrameworkElement w,string name)
    {
        w.UpdateLayout();var v=(FrameworkElement)w;
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(v.ActualWidth),(int)Math.Ceiling(v.ActualHeight),96,96,PixelFormats.Pbgra32);
        bmp.Render(v); var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(Path.Combine(root,name+".png"))) enc.Save(f);
    }
    static void CheckOpaqueWallpaper(FrameworkElement surface,Border wallpaper,string message)
    {
        byte[] expected={24,72,131,255};
        var image=BitmapSource.Create(1,1,96,96,PixelFormats.Bgra32,null,expected,4);
        var background=wallpaper.Background;
        try
        {
            wallpaper.Background=new AppearanceSettings{Fit=2,Opacity=100}.ImageBrush(image);
            surface.UpdateLayout();
            int width=(int)Math.Ceiling(surface.ActualWidth), height=(int)Math.Ceiling(surface.ActualHeight);
            var render=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            render.Render(surface);
            var actual=new byte[4];
            render.CopyPixels(new Int32Rect(width*3/4,height/2,1,1),actual,4,0);
            Assert(actual.SequenceEqual(expected),message);
        }
        finally {wallpaper.Background=background;}
    }
    private delegate IntPtr CreateTrayMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetMenuString(IntPtr menu,int command,StringBuilder name,int length,uint flags);
    static TrayService LauncherTray(Launcher launcher)
    {
        return (TrayService)typeof(Launcher).GetField("tray",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(launcher);
    }
    static void TrayCommand(Launcher launcher,int command)
    {
        var tray=LauncherTray(launcher);
        var source=(WindowEvents)typeof(Launcher).GetField("hotkeySource",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(launcher);
        SendMessage(source.Handle,TrayService.CommandMessage,new IntPtr(command),tray.Handle);
    }
    static bool CheckTrayMenu()
    {
        var make=NativeCore.Bind<CreateTrayMenu>("qige_tray_menu");
        if(make==null) return false;
        var menu=make();
        if(menu==IntPtr.Zero) return false;
        try
        {
            if(GetMenuItemCount(menu)!=3) return false;
            var name=new StringBuilder(40);
            var labels=new[]{"打开启格","设置","退出"};
            for(int i=0;i<3;i++)
                if(GetMenuString(menu,i+1,name,name.Capacity,0)==0 || name.ToString()!=labels[i])return false;
            return true;
        }
        finally { DestroyMenu(menu); }
    }
    static async Task CheckPanelLifetime()
    {
        Assert(CheckTrayMenu(),"native tray menu exposes all three accessible labels and commands");
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        string folder = Path.Combine(root, "lifetime-" + Guid.NewGuid().ToString("N"));
        foreach(var command in new[]{"tray","system"})
        using(var child=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            "--panel-exit \""+folder+"\" "+command){ UseShellExecute=false,CreateNoWindow=true }))
        {
            if(!child.WaitForExit(8000)) { child.Kill(); throw new Exception("panel close left the app running: "+command); }
            Assert(child.ExitCode==0,command+" exit ends the application even with explicit shutdown mode");
        }
        var store = new LibraryStore(folder);
        var data = store.Load();
        data.Settings.HideIsland = true;
        data.Entries.Add(AppEntry.FromFile(Path.Combine(dir, "QigeMarker.exe"), ""));
        for (int i = 0; i < 47; i++)
            data.Entries.Add(new AppEntry { Name = "测试软件 " + i, Target = Path.Combine(folder, "App" + i + ".exe") });
        store.Save(data);
        var launcher = new Launcher(folder);
        var panelField = typeof(Launcher).GetField("main", members);
        try
        {
            launcher.StartIsland();
            launcher.StartUpdateChecks(token=>Task.FromResult(AppUpdate.FromMetadata(new Version(65000,0,0),1024,new string('a',64))));
            var reminder=(UpdateReminder)typeof(Launcher).GetField("updateReminder",members).GetValue(launcher);
            await reminder.CheckNow();
            Assert(reminder.Arrival.HasValue,"hiding the island keeps startup update checks enabled");
            Assert(panelField.GetValue(launcher) == null && typeof(Launcher).GetField("island", members).GetValue(launcher) == null,
                "tray startup defers both windows when the desktop island is disabled");
            var idleTimer=(DispatcherTimer)typeof(Launcher).GetField("releasePanel",members).GetValue(launcher);
            Assert(!idleTimer.IsEnabled && idleTimer.Interval==TimeSpan.FromSeconds(30),
                "tray-only startup has no panel to release and repeated launches retain a warm panel");
            var watcherField = typeof(Launcher).GetField("usbPhoneWatcher", members);
            var watcher = (AndroidPhoneUsbWatcher)watcherField.GetValue(launcher);
            Assert(watcher != null && (IntPtr)typeof(AndroidPhoneUsbWatcher).GetField("registration", members).GetValue(watcher) != IntPtr.Zero,
                "tray-only startup registers for Android USB notifications without creating a window");
            var activeData = (LibraryData)typeof(Launcher).GetField("data", members).GetValue(launcher);
            activeData.Settings.DisableAutoUsbMirror = true;
            launcher.StartIsland();
            Assert(watcherField.GetValue(launcher) == null, "disabling automatic USB mirroring stops the tray watcher");
            var first = launcher.Main;
            var unused = (Row)typeof(Launcher).GetMethod("MakeRow",members).Invoke(launcher,new object[]{activeData.Entries[0],true});
            Assert(new[]{"state","searchText"}.All(key=>typeof(Row).GetField(key,members).GetValue(unused)==null),
                "unseen library entries defer commands and detailed search text");
            Assert(unused.Open!=null && unused.Action!=null && unused.RevealFile!=null &&
                unused.Open==unused.Open && unused.Action==unused.Action && unused.RevealFile==unused.RevealFile &&
                unused.SearchText==unused.Entry.SearchText && Object.ReferenceEquals(unused.SearchText,unused.SearchText),
                "tile and menu bindings reuse the same commands and search string");
            first.WindowStartupLocation = WindowStartupLocation.Manual;
            first.Left = -4800; first.Top = 20; first.Width = 1180; first.Height = 686;
            launcher.Show();
            PostMessage(new WindowInteropHelper(first).Handle,0x112,new IntPtr(0xF020),IntPtr.Zero);
            for(int i=0;i<40 && first.IsVisible;i++) await Task.Delay(25);
            Assert(!first.IsVisible && idleTimer.IsEnabled,"system minimize hides the launcher in the tray");
            launcher.Show();
            Assert(first.IsVisible && first.WindowState!=WindowState.Minimized && ReferenceEquals(launcher.Main, first),
                "quick reopening restores the same panel from the tray");
            Assert(!idleTimer.IsEnabled,"showing the panel cancels the pending idle cleanup");
            first.UpdateLayout();
            var initialResults = Find<ListBox>(first, "Results");
            int expectedColumns = (int)initialResults.Tag;
            int expectedTiles = initialResults.Items.Count;
            Assert(expectedColumns > 6 && expectedTiles > expectedColumns, "the panel recreation fixture fills multiple rows at a non-default column count");
            var bounds = first.RestoreBounds;
            bool closed = false;
            first.Closed += (sender, args) => closed = true;
            Click(Find<Button>(first,"CloseButton"));
            Assert(!first.IsVisible && !closed && idleTimer.IsEnabled,"the close badge hides the panel and schedules normal tray cleanup");
            typeof(Launcher).GetMethod("ReleasePanel", members).Invoke(launcher, null);
            Assert(closed && panelField.GetValue(launcher) == null, "tray idle closes the panel and drops its reference");

            var hotkeySource = (WindowEvents)typeof(Launcher).GetField("hotkeySource", members).GetValue(launcher);
            Assert(hotkeySource.Native && WindowEvents.Shell!=null && WindowEvents.Device!=null && WindowEvents.Widget!=null,
                "launcher uses a native message-only window and shell, USB and activation handlers");
            PostMessage(hotkeySource.Handle, 0x0312, new IntPtr(7270), IntPtr.Zero);
            for (int attempt = 0; attempt < 30 && panelField.GetValue(launcher) == null; attempt++) await Task.Delay(20);
            var reopened = (Window)panelField.GetValue(launcher);
            Assert(reopened != null && reopened.IsVisible && reopened.Left == bounds.Left && reopened.Width == bounds.Width &&
                Find<ListBox>(reopened, "Results").Items.Count == expectedTiles, "tray hotkey recreates the panel with its size, position and collection");
            reopened.UpdateLayout();
            var reopenedResults = Find<ListBox>(reopened, "Results");
            var tile = (ListBoxItem)reopenedResults.ItemContainerGenerator.ContainerFromIndex(0);
            double rowHeight = (double)reopened.Resources["TileRowHeight"];
            Assert(Convert.ToInt32(reopenedResults.Tag) == expectedColumns &&
                LayoutInformation.GetLayoutSlot(tile).Height >= rowHeight - 1,
                "reopening a released panel retains its measured column count and full-height tile rows");
        }
        finally
        {
            var remaining = (Window)panelField.GetValue(launcher);
            launcher.Dispose();
            if (remaining != null) remaining.Close();
        }
    }

    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);

    static async Task AwaitLaunch(Launcher launcher)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var pending=(HashSet<string>)typeof(Launcher).GetField("launching",flags).GetValue(launcher);
        for(int i=0;i<150 && pending.Count!=0;i++) await Task.Delay(20);
        Assert(pending.Count==0,"the shell launch completed");
        await ((LibraryStore)typeof(Launcher).GetField("store",flags).GetValue(launcher)).PendingHistory;
    }

    static async Task CheckLaunchResponsiveness()
    {
        int caller=Thread.CurrentThread.ManagedThreadId;
        bool worker=false;
        await DesktopShell.RunAsync(()=>worker=caller!=Thread.CurrentThread.ManagedThreadId &&
            Thread.CurrentThread.GetApartmentState()==ApartmentState.STA);
        Assert(worker,"Explorer automation uses a separate STA");
        bool failed=false;
        try { await DesktopShell.RunAsync(()=>{throw new FileNotFoundException();}); }
        catch(FileNotFoundException) { failed=true; }
        Assert(failed,"shell failures reach the caller");

        var folder=Path.Combine(root,"launch-history-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        var item=new AppEntry { Name="Test",Target=Path.Combine(folder,"test.exe"),KeepOnPanel=true,IsNew=true };
        data.Entries.Add(item);
        store.Save(data);
        item.IsNew=false;
        item.LastOpenedUtcTicks=1;
        var first=store.SaveHistory(data);
        item.LastOpenedUtcTicks=2;
        await first;
        Assert(store.Load().Entries.Single().LastOpenedUtcTicks==1,"history captures a stable snapshot");
        var writes=new List<Task>();
        for (int i=2;i<=24;i++)
        {
            item.LastOpenedUtcTicks=i;
            writes.Add(store.SaveHistory(data));
        }
        data.Settings.HideDock=true;
        item.Name="Renamed";
        store.Save(data);
        await Task.WhenAll(writes);
        var saved=store.Load();
        Assert(saved.Settings.HideDock && saved.Entries.Single().Name=="Renamed" && saved.Entries.Single().LastOpenedUtcTicks==24 &&
            !saved.Entries.Single().IsNew && !Directory.EnumerateFiles(folder,"*.tmp").Any(),
            "rapid history saves cannot overwrite a later settings or collection edit");

        using(var launcher=new Launcher(folder))
        {
            const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
            var record=typeof(Launcher).GetMethod("RecordLaunch",flags);
            record.Invoke(launcher,new object[]{item,true});
            record.Invoke(launcher,new object[]{new AppEntry { Target="removed.exe" },true});
        }
        saved=store.Load();
        Assert(saved.Entries.Single().LastOpenedUtcTicks>24 && saved.Entries.Single().Name=="Renamed",
            "exit flushes accepted launches without restoring deleted entries or undoing renames");
    }

    static async Task CheckExternalLaunch(string folder,string source,params string[] arguments)
    {
        string marker=Path.Combine(folder,"opened.ok");
        for(int i=0;i<60 && (!File.Exists(marker) || new FileInfo(marker).Length==0);i++) await Task.Delay(40);
        Assert(File.Exists(marker) && File.ReadAllText(marker)=="ok",source+" starts the test application");
        var details=File.ReadAllLines(Path.Combine(folder,"opened.info"));
        uint explorer;
        GetWindowThreadProcessId(GetShellWindow(),out explorer);
        Assert(explorer!=0 && UInt32.Parse(details[0])==explorer,source+" launches under desktop Explorer, outside Qige");
        Assert(String.Equals(details[1].TrimEnd('\\'),folder.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase) &&
            details.Skip(2).SequenceEqual(arguments),source+" preserves the working directory and arguments");
    }

    private sealed class UpdateResponse : HttpMessageHandler
    {
        private readonly byte[] bytes,delta;
        internal readonly List<Uri> Requests=new List<Uri>();
        internal UpdateResponse(byte[] bytes,byte[] delta=null) { this.bytes=bytes; this.delta=delta; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri);
            var data=request.RequestUri.AbsolutePath.EndsWith(".delta") ? delta : bytes;
            return Task.FromResult(data==null ? new HttpResponseMessage(HttpStatusCode.NotFound) :
                new HttpResponseMessage(HttpStatusCode.OK) { Content=new ByteArrayContent(data) });
        }
    }

    static UpdateRelease ParseUpdate(string json,Version installed=null)
    {
        using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(json))) return AppUpdate.ReadRelease(stream,installed);
    }

    static async Task CheckAppUpdate()
    {
        string folder=Path.Combine(root,"update-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string target=Path.Combine(folder,"启格 test.exe");
        File.Copy(Path.Combine(root,"UpdateBase.exe"),target);
        var candidateFile=Path.Combine(root,"UpdateCandidate.exe");
        byte[] candidate=File.ReadAllBytes(candidateFile);
        var current=AppUpdate.CurrentVersion;
        var next=new Version(current.Major,current.Minor,current.Build+3);
        var assistant=UpgradeAssistant.InstallWindow(target);
        assistant.WindowStartupLocation=WindowStartupLocation.Manual;
        assistant.Left=-5000;
        assistant.ShowActivated=false;
        assistant.ShowInTaskbar=false;
        assistant.Show();
        try
        {
            Assert(Find<TextBlock>(assistant,"Installed").Text.Contains(current.ToString()) &&
                Find<TextBlock>(assistant,"Location").Text==target &&
                Find<ProgressBar>(assistant,"Progress").IsIndeterminate &&
                new[]{"Choose","Cancel","Upgrade"}.All(name=>!Find<Button>(assistant,name).IsVisible),
                "embedded assistant shows the chosen path without another file picker or install confirmation");
            Assert(Find<Image>(assistant,"AssistantLogo").Source is DrawingImage,
                "the embedded assistant loads the shared vector logo");
            Render(assistant,"embedded-upgrade");
        }
        finally { assistant.Close(); }
        string hash;
        using(var sha=SHA256.Create()) hash=BitConverter.ToString(sha.ComputeHash(candidate)).Replace("-","").ToLowerInvariant();
        string url=AppUpdate.ProjectUrl+"/releases/download/v"+next+"/Qige.exe";
        string json="{\"tag_name\":\"v"+next+"\",\"draft\":false,\"prerelease\":false,\"assets\":[{"+
            "\"name\":\"Qige.exe\",\"state\":\"uploaded\",\"size\":"+candidate.Length+",\"digest\":\"sha256:"+hash+
            "\",\"browser_download_url\":\""+url+"\"}]}";
        var release=ParseUpdate(json);
        Assert(release.Version==next && release.Delta==null && release.Version>AppUpdate.CurrentVersion &&
            release.Hash==hash && release.Size==candidate.Length && release.Download.AbsoluteUri==url,
            "update checks read the official release version, exact package and SHA-256");
        foreach(var invalid in new[]{json.Replace("\"prerelease\":false","\"prerelease\":true"),
            json.Replace(url,"https://example.invalid/Qige.exe"),json.Replace("sha256:"+hash,"missing")})
        {
            bool rejected=false;
            try { ParseUpdate(invalid); } catch(InvalidDataException) { rejected=true; }
            Assert(rejected,"the updater rejects an unofficial or unverified release");
        }
        var corrupt=new UpdateRelease { Version=release.Version, Size=release.Size, Download=release.Download, Hash=new string('0',64) };
        bool mismatch=false;
        try { using(await AppUpdate.Download(corrupt,target,null,CancellationToken.None,new HttpClient(new UpdateResponse(candidate)))) {} }
        catch(InvalidDataException) { mismatch=true; }
        Assert(mismatch && Directory.GetDirectories(folder,".qige-update-*").Length==0 &&
            AssemblyName.GetAssemblyName(target).Version==Assembly.GetExecutingAssembly().GetName().Version,
            "a mismatched package leaves the running version and update directory intact");
        using(var deferred=await AppUpdate.Download(release,target,null,CancellationToken.None,new HttpClient(new UpdateResponse(candidate))))
        {
            string stage=Directory.GetDirectories(folder,".qige-update-*").Single();
            File.AppendAllText(Path.Combine(stage,"apply.exe"),"changed");
            bool blocked=false;
            try { deferred.Start(); } catch(InvalidDataException) { blocked=true; }
            Assert(blocked && File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"UpdateBase.exe"))),
                "a deferred assistant changed after download cannot run or replace the launcher");
        }
        Assert(!Directory.EnumerateDirectories(folder,".qige-update-*").Any(),"a refused assistant leaves no update files");
        await CheckBackgroundUpdate(release,folder,target,candidate);
        string patch=Path.Combine(folder,UpdateDelta.AssetName(current));
        UpdateDelta.Create(target,candidateFile,patch);
        byte[] delta=File.ReadAllBytes(patch);
        string patchHash;
        using(var sha=SHA256.Create()) patchHash=BitConverter.ToString(sha.ComputeHash(delta)).Replace("-","").ToLowerInvariant();
        string deltaUrl=url.Replace("Qige.exe",Path.GetFileName(patch));
        json=json.Replace("]}",",{\"name\":\""+Path.GetFileName(patch)+"\",\"state\":\"uploaded\",\"size\":"+delta.Length+
            ",\"digest\":\"sha256:"+patchHash+"\",\"browser_download_url\":\""+deltaUrl+"\"}]}");
        release=ParseUpdate(json);
        Assert(release.Delta!=null && release.Delta.Download.AbsoluteUri==deltaUrl && release.Delta.Hash==patchHash &&
            release.Delta.Size<candidate.Length,"a verified direct patch is selected three releases behind");
        for(int distance=1;distance<=4;distance++)
        {
            var version=new Version(current.Major,current.Minor,current.Build+distance);
            var choice=ParseUpdate(json.Replace("v"+next,"v"+version));
            Assert((choice.Delta!=null)==(distance<=3),"delta policy at a distance of "+distance+" release(s)");
        }
        Assert(ParseUpdate(json.Replace(deltaUrl,"https://example.invalid/a.delta")).Delta==null &&
            ParseUpdate(json.Replace(patchHash,"bad")).Delta==null,"invalid patch metadata preserves the full release");
        using(var cached=new UpdateReminder(Path.Combine(folder,"cache"),token=>Task.FromResult(release),(item,time)=>{}))
        {
            cached.SetEnabled(true);
            await cached.CheckNow();
        }
        using(var cached=new UpdateReminder(Path.Combine(folder,"cache"),token=>Task.FromResult(release),(item,time)=>{}))
            Assert(cached.Latest.Delta.Hash==patchHash && cached.Latest.Delta.Download.AbsoluteUri==deltaUrl,
                "the daily cache preserves only the patch for the installed version");
        foreach(var broken in new[]{null,new byte[delta.Length]})
        {
            var fallback=new UpdateResponse(candidate,broken);
            using(await AppUpdate.Download(release,target,null,CancellationToken.None,new HttpClient(fallback)))
                Assert(fallback.Requests.SequenceEqual(new[]{release.Delta.Download,release.Download}),
                    "a missing or corrupt delta falls back to the verified full update");
        }
        var transport=new UpdateResponse(null,delta);
        int percent=0;
        using(var prepared=await AppUpdate.Download(release,target,new Progress<UpdateProgress>(value=>percent=value.Percent),CancellationToken.None,
            new HttpClient(transport)))
        {
            string stage=Directory.GetDirectories(folder,".qige-update-*").Single();
            Assert(transport.Requests.SequenceEqual(new[]{release.Delta.Download}) &&
                File.ReadAllBytes(Path.Combine(stage,"Qige.exe")).SequenceEqual(candidate) && !File.Exists(Path.Combine(stage,"update.delta")),
                "the direct patch reconstructs the exact executable without downloading the full package");
            Assert(File.ReadAllBytes(Path.Combine(stage,"apply.exe")).SequenceEqual(candidate) &&
                !File.Exists(Path.Combine(stage,"Qige-Upgrade.exe")),
                "the staged assistant comes from the new version without any separate helper download");
            Assert(File.Exists(Path.Combine(stage,"Qige.exe")) && File.Exists(Path.Combine(stage,"apply.exe")) && percent==100 &&
                AssemblyName.GetAssemblyName(target).Version==Assembly.GetExecutingAssembly().GetName().Version,
                "download progress reaches completion and stages a verified replacement without touching the installed file");
            using(var parent=Process.Start(new ProcessStartInfo(target,"--update-fixture-parent \""+stage+"\" "+release.Version+" "+release.Hash)
                { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=root }))
            {
                bool stopped=await Task.Run(()=>parent.WaitForExit(10000));
                if(!stopped) parent.Kill();
                Assert(stopped && parent.ExitCode==0,"the isolated running launcher starts its updater and exits normally");
            }
            for(int attempt=0;attempt<200 && (Directory.Exists(stage) || !File.Exists(Path.Combine(folder,"updated.ok")));attempt++)
                await Task.Delay(50);
            Assert(File.Exists(Path.Combine(folder,"updated.ok")) && !Directory.Exists(stage) &&
                File.ReadAllBytes(target).SequenceEqual(candidate) && !File.Exists(Path.Combine(folder,"Qige.exe")),
                "updater replaces the renamed executable at its real path, restarts it and cleans up despite a different working directory");
        }
        await CheckUpdateReplacement(folder,release,candidate);
    }

    static async Task CheckUpdateReplacement(string folder,UpdateRelease release,byte[] candidate)
    {
        string original=Path.Combine(root,"UpdateBase.exe");
        foreach(string scenario in new[]{"只读安装","启动回退","持续占用"})
        {
            bool failStartup=scenario=="启动回退", locked=scenario=="持续占用";
            string dir=Path.Combine(folder,scenario);
            Directory.CreateDirectory(dir);
            string target=Path.Combine(dir,"启格 test.exe");
            string marker=Path.Combine(dir,"updated.ok"), error=Path.Combine(dir,"install-error.txt");
            File.Copy(original,target);
            if(!locked) File.SetAttributes(target,FileAttributes.ReadOnly);
            if(failStartup) File.WriteAllText(Path.Combine(dir,"reject-"+release.Version),"");
            using(locked ? File.OpenRead(target) : null)
            using(await AppUpdate.Download(release,target,null,CancellationToken.None,
                new HttpClient(new UpdateResponse(candidate))))
            {
                string stage=Directory.GetDirectories(dir,".qige-update-*").Single();
                if(failStartup) File.SetAttributes(Path.Combine(stage,"Qige.exe"),FileAttributes.ReadOnly);
                using(var parent=Process.Start(new ProcessStartInfo(target,"--update-fixture-parent \""+stage+"\" "+release.Version+" "+release.Hash)
                    { UseShellExecute=false, CreateNoWindow=true, WorkingDirectory=root }))
                {
                    if(!await Task.Run(()=>parent.WaitForExit(10000)) || parent.ExitCode!=0)
                        throw new Exception("Read-only update fixture did not exit normally.");
                }
                for(int i=0;i<240 && (Directory.Exists(stage) || !File.Exists(marker));i++) await Task.Delay(50);
                Assert(!Directory.Exists(stage) && File.Exists(marker),"the updater cleans up the stage after "+
                    (locked ? "a persistent lock" : failStartup ? "rollback" : "read-only installation"));
                if(locked)
                {
                    Assert(File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(original)) &&
                        File.ReadAllText(marker)==AppUpdate.CurrentVersion+".0" && File.ReadAllText(error).Contains(target) &&
                        File.ReadAllText(error).Contains("占用"),"a persistent lock leaves the original usable and reports the affected path");
                }
                else if(failStartup)
                {
                    Assert(File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(original)) &&
                        File.ReadAllText(marker)==AppUpdate.CurrentVersion+".0" && File.ReadAllText(error).Contains(target) &&
                        File.ReadAllText(error).Contains("已恢复原版本"),"failed startup restores and restarts the read-only original and reports its actual path");
                    File.SetAttributes(target,FileAttributes.Normal);
                }
                else Assert(File.ReadAllBytes(target).SequenceEqual(candidate) && !File.Exists(error) &&
                    File.ReadAllText(marker)==release.Version+".0","a verified full package replaces the read-only executable at its original path");
            }
        }

        string heldDir=Path.Combine(folder,"暂时占用");
        Directory.CreateDirectory(heldDir);
        string oldFile=Path.Combine(heldDir,"original.exe"), package=Path.Combine(heldDir,"package.exe"), backup=Path.Combine(heldDir,"previous.exe");
        File.Copy(original,oldFile);
        File.WriteAllBytes(package,candidate);
        Task swap;
        using(File.OpenRead(oldFile))
        {
            swap=Task.Run(()=>AppUpdate.ReplaceWhenUnlocked(package,oldFile,backup));
            await Task.Delay(150);
            Assert(!swap.IsCompleted && File.Exists(oldFile) && File.Exists(package) && !File.Exists(backup),
                "a temporary executable lock leaves both files in place while waiting");
        }
        await swap;
        Assert(File.ReadAllBytes(oldFile).SequenceEqual(candidate) && File.ReadAllBytes(backup).SequenceEqual(File.ReadAllBytes(original)),
            "replacement retries after the lock clears and retains the exact backup");
    }

    static async Task CheckBackgroundUpdate(UpdateRelease release,string folder,string target,byte[] candidate)
    {
        var mirrored=AppUpdate.Route(AppUpdate.FromMetadata(release.Version,release.Size,release.Hash),UpdateSource.GitHubMirror);
        var transport=new SourceResponse { Reply=url=>new HttpResponseMessage(HttpStatusCode.OK) {
            Content=new ByteArrayContent(url.Host=="gh-proxy.com" ? new byte[candidate.Length] : candidate) } };
        var manualProgress=new DownloadReports();
        using(await AppUpdate.Download(mirrored,target,manualProgress,CancellationToken.None,new HttpClient(transport)))
            Assert(transport.Requests.SequenceEqual(new[]{mirrored.Download,mirrored.Fallbacks.Single()}),
                "a corrupt mirror download is discarded and retried against the official GitHub release");
        Assert(manualProgress.First().Channel=="国内镜像" && manualProgress.Last().Channel=="GitHub",
            "manual mirror fallback reports the active server instead of the saved preference");
        await CheckAutomaticTransfer(release,target,candidate);
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var pending=new TaskCompletionSource<AppUpdate.PreparedUpdate>();
        IProgress<UpdateProgress> report=null;
        int attempts=0;
        using(var launcher=new Launcher(Path.Combine(folder,"silent")))
        {
            launcher.StartIsland();
            launcher.StartUpdateChecks(token=>Task.FromResult(release),download:(item,progress,token)=>{
                if(++attempts==1) { report=progress; return pending.Task; }
                return AppUpdate.Download(item,target,progress,token,new HttpClient(new UpdateResponse(candidate)));
            });
            var reminder=(UpdateReminder)typeof(Launcher).GetField("updateReminder",members).GetValue(launcher);
            var background=(BackgroundUpdate)typeof(Launcher).GetField("backgroundUpdate",members).GetValue(launcher);
            var island=(DesktopIsland)typeof(Launcher).GetField("island",members).GetValue(launcher);
            var window=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var notices=Find<ItemsControl>(window,"IslandNotices");
            Action expand=()=>{
                typeof(DesktopIsland).GetMethod("SetExpanded",members).Invoke(island,new object[]{true});
                window.UpdateLayout();
            };
            await reminder.CheckNow();
            expand();
            Click(FindVisual<Button>(notices,"BackgroundUpdate"));
            Assert(background.State==UpdateState.Downloading && attempts==1 && !await background.Prepare() && attempts==1 &&
                Find<StackPanel>(window,"IslandDetails").IsVisible && typeof(Launcher).GetField("main",members).GetValue(launcher)==null,
                "silent download keeps the island open, opens no launcher window and rejects duplicate downloads");
            var itemBefore=notices.Items.Cast<IslandNotice>().Single(n=>n.IsUpdate);
            report.Report(new UpdateProgress(new UpdateAsset {Size=65536},32768,release.Download,16384));
            await Task.Yield();
            expand();
            Assert(itemBefore.Summary.Contains("32 KB / 64 KB") && itemBefore.Summary.Contains("50%") &&
                itemBefore.Summary.Contains("GitHub") && itemBefore.Summary.Contains("16 KB/s"),
                "the silent update shows size, percentage, source and current speed on the island");
            report.Report(new UpdateProgress(new UpdateRelease {Size=33554432},12582912,mirrored.Download,2621440));
            await Task.Yield();
            window.UpdateLayout();
            Assert(notices.Items.Cast<IslandNotice>().Single(n=>n.IsUpdate)==itemBefore &&
                FindVisual<TextBlock>(notices,"NoticeSummary").Text.Contains("12 MB / 32 MB") &&
                itemBefore.Summary.Contains("国内镜像") && itemBefore.Summary.Contains("2.5 MB/s") && !itemBefore.Summary.Contains("GitHub"),
                "a fallback switches the size, source and speed in place without replaying the notification");
            Render(window,"island-update-progress");
            Action showAbout=()=>typeof(Launcher).GetMethod("OpenSettingsPage",members).Invoke(launcher,new object[]{"AboutTab"});
            WithDialog(launcher.Main,"启格设置",showAbout,dialog=>{
                Assert(!Find<Button>(dialog,"AboutUpdate").IsEnabled && Find<FrameworkElement>(dialog,"AboutUpdateDot").IsVisible,
                    "About keeps the update dot while preventing a second download");
                var bar=Find<ProgressBar>(dialog,"AboutUpdateProgress");
                var status=Find<TextBlock>(dialog,"AboutUpdateStatus").Text;
                Assert(bar.IsVisible && bar.Value==37 && !bar.IsIndeterminate && status.Contains("完整包  12 MB / 32 MB") &&
                    status.Contains("国内镜像") && status.Contains("2.5 MB/s"),
                    "About reopens mid-download with the current size, progress, source and speed");
                Render(dialog,"about-update-progress");
            });
            pending.SetException(new InvalidDataException("下载不完整"));
            await Task.Yield();
            expand();
            var retry=FindVisual<Button>(notices,"BackgroundUpdate");
            Assert(background.State==UpdateState.Failed && retry.IsVisible && launcher.Main.OwnedWindows.Count==0,
                "a background failure leaves a retry action without an install prompt");
            Click(retry);
            Window prompt=null;
            for(int i=0;i<200 && prompt==null;i++)
            {
                await Task.Delay(20);
                prompt=launcher.Main.OwnedWindows.Cast<Window>().FirstOrDefault(w=>w.Title=="启格更新已就绪");
            }
            try
            {
                Assert(prompt!=null && prompt.IsVisible && background.State==UpdateState.Ready && attempts==2 &&
                    AssemblyName.GetAssemblyName(target).Version==Assembly.GetExecutingAssembly().GetName().Version,
                    "only a verified download opens the install prompt and the running version remains untouched");
                var buttons=((DockPanel)prompt.Content).Children.OfType<StackPanel>().SelectMany(p=>p.Children.OfType<Button>());
                Assert(buttons.Select(b=>(string)b.Content).SequenceEqual(new[]{"稍后","立即安装"}),
                    "installation requires an explicit choice and can be deferred");
                Render(prompt,"update-ready");
            }
            finally { if(prompt!=null) prompt.DialogResult=false; }
            await Task.Yield();
            expand();
            Assert(notices.Items.Cast<IslandNotice>().Single(n=>n.IsUpdate).UpdateAction=="立即安装" &&
                !FindVisual<Button>(notices,"BackgroundUpdate").IsVisible,"a deferred package stays ready without a second download action");
            WithDialog(launcher.Main,"启格设置",showAbout,dialog=>{
                var action=Find<Button>(dialog,"AboutUpdate");
                Assert(action.IsEnabled && (string)action.Content=="立即安装" && attempts==2 && Find<FrameworkElement>(dialog,"AboutUpdateDot").IsVisible,
                    "reopening About after choosing Later reuses the verified package");
                Assert(!Find<ProgressBar>(dialog,"AboutUpdateProgress").IsVisible,"verified updates hide the transfer bar");
            });
        }
        Assert(!Directory.EnumerateDirectories(folder,".qige-update-*").Any(),"exiting cleans up a deferred update");
    }

    static async void Run()
    {
        try{
            await CheckAppUpdate();
            CheckInactiveSettings();
            CheckLauncherEngine();
            CheckNativeSurfaces();
            CheckNativeProfile();
            CheckNativePolicies();
            CheckEverythingEngine();
            CheckRustDesktop();
            CheckIconService();
            CheckLibraryFirst();
            CheckNativeBackdrop();
            CheckSettingsFirst();
            CheckDockFirst();
            await CheckTrayWake();
            await CheckWindowSnapshot();
            CheckNativeCore();
            CheckNativeCatalog();
            CheckNativeGuard();
            await CheckTopBarRunningApps();
            CheckWindowAnimationSettings();
            await CheckPanelLifetime();
            var copies = Path.Combine(root,"copies");
            string latest = Path.Combine(copies,@"current\TwinApp\TwinApp.exe");
            string older = Path.Combine(copies,@"old\TwinApp\TwinApp.exe");
            string independent = Path.Combine(copies,@"other-publisher\TwinApp\TwinApp.exe");
            var scanCopies = Discovery.Scan(copies,true,CancellationToken.None).Entries;
            Assert(scanCopies.Count == 2 && scanCopies.Any(e=>e.Target==latest) && scanCopies.Any(e=>e.Target==independent),
                "scan keeps the newest copy and the same-name app from an independent publisher");
            var oldEntry = AppEntry.FromFile(older,"我的工具");
            oldEntry.Name = "我的快捷入口"; oldEntry.KeepOnPanel = true;
            var newEntry = AppEntry.FromFile(latest,"");
            Assert(ApplicationCopy.Unique(new[]{newEntry,oldEntry}).Single().Target == latest &&
                ApplicationCopy.Unique(new[]{oldEntry,newEntry}).Single().Target == latest,
                "numeric version winner is independent of enumeration order");
            string runtime = Path.Combine(root,@"OtherTool\git-runtime\TwinApp.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(runtime));
            File.Copy(latest,runtime,true);
            Assert(ApplicationCopy.Unique(new[]{oldEntry,AppEntry.FromFile(runtime,"")}).Count == 2,
                "a newer bundled runtime cannot displace a standalone installation");
            var migrationDir = Path.Combine(root,"migration-"+Guid.NewGuid().ToString("N"));
            var migration = new LibraryStore(migrationDir);
            var copiesToMerge = migration.Load();
            newEntry.LastOpenedUtcTicks=12345;
            copiesToMerge.Entries.AddRange(new[]{oldEntry,newEntry});
            migration.Save(copiesToMerge);
            var kept = migration.Load().Entries.Single();
            Assert(kept.Target==latest && kept.Name==oldEntry.Name && kept.Category==oldEntry.Category && kept.KeepOnPanel,
                "existing library keeps its customized entry and launches the latest copy");
            Assert(kept.LastOpenedUtcTicks==12345,"duplicate consolidation preserves latest usage across versions");
            Assert(File.Exists(Path.Combine(migrationDir,"library.json.bak")) &&
                !File.ReadAllText(Path.Combine(migrationDir,"library.json")).Contains("old\\\\TwinApp") &&
                File.Exists(older) && File.Exists(latest), "deduplication saves once with a backup and leaves both executables on disk");
            var shallow=Discovery.Scan(dir,false,CancellationToken.None);
            var full=Discovery.Scan(dir,true,CancellationToken.None);
            Assert(shallow.Entries.Count==1 && full.Entries.Count==3 &&
                full.Entries.All(entry=>entry.Target.EndsWith(".lnk")) && full.Entries.Any(entry=>entry.Name=="独立工作区"),
                "default scan keeps explicit shortcuts including a separate launch profile and excludes unregistered executables");
            var expanded=Discovery.Scan(dir,true,CancellationToken.None,null,true);
            Assert(expanded.Entries.Count==4 && expanded.Entries.Single(entry=>entry.Unverified).Name=="PortableStudio",
                "optional scan adds an unverified portable app once and excludes extensions, helpers and duplicate shortcut targets");
            foreach(var name in new[]{"BaiduNetdiskHost","BaiduNetdiskRender","BaiduNetdiskUnite","BaiduNetdiskUpdate","BugReport","Autodesk Hardcopy component"})
                Assert(LauncherFiles.Read(Path.Combine(dir,name+".exe"))==null,
                    "scanner excludes bundled helpers "+name);
            Assert(AlphabetBar.Initial("微信")=='W'-'A'+1 && AlphabetBar.Initial("Éditeur")=='E'-'A'+1, "Latin and common Chinese initials");
            var lib=new LibraryStore(Path.Combine(root,"data-"+Guid.NewGuid().ToString("N")));
            var data=lib.Load();data.Settings.EverythingInstance=instance;
            data.Settings.Key=0x74;data.Settings.Modifiers=0;
            lib.Save(data);
            data=lib.Load();
            Assert(!data.Settings.HideSettingsButton && data.Settings.Key==32 && data.Settings.Modifiers==3 &&
                data.Settings.EverythingInstance==instance && Preferences.IsValidShortcut(2,0x74),
                "plain F5 is reserved for settings while modified F5 stays available");
            foreach (var combo in new[] { new uint[]{3,81}, new uint[]{6,32}, new uint[]{1,119}, new uint[]{3,32} })
            {
                if(!RegisterHotKey(IntPtr.Zero,7240,combo[0]|0x4000,combo[1]))continue;
                UnregisterHotKey(IntPtr.Zero,7240);
                data.Settings.Modifiers=combo[0];data.Settings.Key=combo[1];break;
            }
            lib.Save(data);Assert(lib.Load().Entries.Count==0,"empty library persistence");
            CheckGroupDrops(data.Settings);
            CheckCollectedOnly(data.Settings);
            CheckMissingShortcut();
            await CheckDockShortcuts();
            CheckAutoStart(data.Settings);
            await CheckLaunchResponsiveness();
            CheckNameSearch(data.Settings);
            await CheckIslandWindowModes();
            await CheckIslandPetDrag();
            await CheckIslandPlacement();
            CheckIsland();
            CheckIslandNoticeDay();
            await CheckIslandNoticePrompt();
            await CheckUpdateIndicators();
            await CheckUpdateReminder();
            await CheckIslandReadNotices();
            CheckIslandBrowserNotices();
            CheckIslandTaskbarNotices();
            CheckDesktopMessages();
            await CheckTrayActivation();
            await CheckIslandNoticeOpen();
            await CheckIslandWidgets();
            await CheckIslandUsb();
            await CheckPetSettings(data.Settings);
            await CheckIslandColdPlay();
            await CheckIslandMusic(data.Settings);
            CheckGroupDeletion(data.Settings);
            CheckTileOrder(data.Settings);
            await CheckDenseGrid(data.Settings);
            await CheckEdgeTabs(data.Settings);
            CheckLowMemoryLibrary();
            CheckWallpaperGallery();
            await CheckLabelContrast();
            CheckSettingsTheme();
            using(var launcher=new Launcher(Path.GetDirectoryName((string)typeof(LibraryStore).GetField("file",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(lib))))
            {
                Window w=launcher.Main;
                var tray=LauncherTray(launcher);
                Action openFromTray = () => TrayCommand(launcher,1);
                Action openTraySettings = () => TrayCommand(launcher,2);
                WithDialog(w,"启格设置",openTraySettings,dialog=>{
                    openTraySettings();
                    Assert(dialog.IsVisible && !w.IsVisible && w.OwnedWindows.Count==1,
                        "tray settings opens a single dialog before the launcher is first shown");
                    Find<RadioButton>(dialog,"AboutTab").IsChecked=true;
                    dialog.UpdateLayout();
                    Assert(Find<ScrollViewer>(dialog,"AboutPane").IsVisible &&
                        Find<TextBlock>(dialog,"PageTitle").Text=="关于" &&
                        Find<TextBlock>(dialog,"AboutVersion").Text=="v"+AppUpdate.CurrentVersion &&
                        Find<Button>(dialog,"AboutGitHub").IsVisible && Find<Button>(dialog,"AboutUpdate").IsEnabled &&
                        Find<Button>(dialog,"Apply").Visibility==Visibility.Collapsed,
                        "the About settings show the current version, GitHub link and update action in their own tab");
                    var logo=Find<Image>(dialog,"SettingsLogo").Source;
                    Assert(logo is DrawingImage && logo==Find<Image>(dialog,"AboutLogo").Source &&
                        w.TryFindResource("QigeMark") is Geometry,
                        "the settings rail and About use the same logo with a tintable launcher mark");
                    Render(dialog,"settings-about");
                    CheckSettingsLayout(dialog);
                });
                w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-4800;w.Top=0;w.ShowInTaskbar=false;
                launcher.Show();await Task.Delay(300);Render(w,"empty");
                Assert(Find<Button>(w,"EmptyAction").IsVisible && (string)Find<Button>(w,"EmptyAction").Content=="打开软件管理",
                    "the empty launcher offers a direct action to start collecting apps");
                OpenContextMenuAt(w,new Point(w.ActualWidth-100,w.ActualHeight-32));
                Assert(!(Mouse.Captured is ContextMenu),"right-clicking empty space beside the group bar leaves the panel clear");
                var firstWallpaper=(ImageBrush)Find<Border>(w,"WallpaperLayer").Background;
                var glass=(SolidColorBrush)Find<Border>(w,"Frame").Background;
                Assert(firstWallpaper.Opacity==0.32 && w.Opacity==1 && (glass.Color.A<255 || SystemParameters.HighContrast),
                    "default wallpaper is subdued over the glass surface, foreground stays opaque");
                CheckOpaqueWallpaper(w,Find<Border>(w,"WallpaperLayer"),"fully opaque launcher wallpaper renders its original color");
                var upgrade = new ImportDialog(w,copies,new[]{oldEntry,AppEntry.FromFile(independent,"")},"");
                var upgradeWait = new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                upgradeWait.Tick += (s,e)=>{
                    if (upgrade.Status.Text.Contains("正在")) return;
                    upgradeWait.Stop();
                    if (upgrade.Accept.IsEnabled) upgrade.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    else upgrade.Window.Close();
                };
                upgradeWait.Start();upgrade.Window.ShowDialog();upgradeWait.Stop();
                Assert(upgrade.Chosen.Count==1 && upgrade.Chosen[0].Target==latest,
                    "import preview offers only the upgrade when the older version is already collected");
                var preview=new ImportDialog(w,dir,data.Entries,"下载软件");
                var timer = new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                timer.Tick+=(s,e)=>{
                    if (!preview.Accept.IsEnabled) return;
                    timer.Stop();
                    Render(preview.Window,"import");
                    preview.Window.Width = preview.Window.MinWidth;
                    preview.Window.Height = preview.Window.MinHeight;
                    FindVisual<TextBox>(preview.Window,"ImportFilter").Text="no-such-program-999";
                    Render(preview.Window,"import-empty");
                    Assert(FindVisual<ListBox>(preview.Window,"").Items.Count==0 && preview.Accept.IsEnabled,
                        "filtering to zero results keeps the selected imports");
                    preview.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                timer.Start();bool? confirmed=preview.Window.ShowDialog();timer.Stop();
                Assert(confirmed==true && preview.Chosen.Count==3,"preview and confirm all scan results");
                var add=typeof(Launcher).GetMethod("Add",BindingFlags.NonPublic|BindingFlags.Instance);
                add.Invoke(launcher,new object[]{preview.Chosen});
                Assert(lib.Load().Entries.Count==3 && lib.Load().Entries.All(e=>e.IsNew && e.Category=="下载软件" && !e.AllOnly),
                    "a confirmed scan keeps its explicit group and saves new badges");
                var dup=new ImportDialog(w,dir,lib.Load().Entries,"");
                var later=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(350)};
                later.Tick+=(s,e)=>{if(!dup.Status.Text.Contains("重复项"))return;later.Stop();dup.Window.Close();};
                later.Start();dup.Window.ShowDialog();later.Stop();
                Assert(dup.Status.Text.Contains("重复项 3") && !dup.Accept.IsEnabled,"rescan skips existing entries");
                var search=Find<TextBox>(w,"Search");var list=Find<ListBox>(w,"Results");
                Assert(Find<Grid>(w,"SearchBar").Opacity==0 && !Find<DockPanel>(w,"SearchStatus").IsVisible,
                    "default launcher opens the icon grid with search ready for typing");
                search.Focus();var hwnd=new WindowInteropHelper(w).Handle;
                PostMessage(hwnd,0x0102,new IntPtr('M'),IntPtr.Zero);await Task.Delay(120);
                Assert(search.Text=="M" && Find<Grid>(w,"SearchBar").Opacity==1,"first native keyboard character reveals search exactly once");
                OpenContextMenuAt(w,search.TranslatePoint(new Point(search.ActualWidth/2,search.ActualHeight/2),w));
                await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var editMenu=search.ContextMenu ?? Mouse.Captured as ContextMenu;
                Assert(SystemParameters.HighContrast || editMenu!=null && editMenu.IsOpen,
                    "right-click opens the editor menu on the focused search field");
                Assert(editMenu==null || !editMenu.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"设置")),
                    "right-clicking the search editor does not add a settings command");
                if(editMenu!=null)
                {
                    if (!SystemParameters.HighContrast)
                    {
                        Assert(editMenu.Items.OfType<MenuItem>().Any(item=>item.Command==ApplicationCommands.Copy && item.CommandTarget==search),
                            "the editor menu routes copy directly to the search field");
                        Render(editMenu,"editor-menu");
                    }
                    editMenu.IsOpen=false;
                    // WPF returns keyboard focus after dismissing the popup on its dispatcher.
                    for (int i=0; i<40 && !search.IsKeyboardFocusWithin; i++) await Task.Delay(10);
                    Assert(search.IsKeyboardFocusWithin,"closing the editor menu returns typing focus to search");
                }
                search.Clear();PostMessage(hwnd,0x0102,new IntPtr('中'),IntPtr.Zero);await Task.Delay(100);
                Assert(search.Text=="中","first Unicode input is preserved");
                search.Text="Marker";
                Assert(list.Items.Count==1 && Find<DockPanel>(w,"SearchStatus").IsVisible && Find<TextBlock>(w,"ResultSummary").Text=="1 项",
                    "collection search shows the result count");
                search.Text="absent";Assert(list.Items.Count==0,"zero matches");search.Clear();
                await Task.Delay(300);Render(w,"library");
                w.Width=720;w.Height=510;await Task.Delay(160);Render(w,"compact");
                search.Text="Marker";list.UpdateLayout();
                var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                var newBadge=FindVisual<Border>(row,"NewBadge");
                var iconGrid=(Grid)newBadge.Parent;
                var badgeOrigin=newBadge.TranslatePoint(new Point(),iconGrid);
                Assert(newBadge.IsVisible && !newBadge.IsHitTestVisible && ((TextBlock)newBadge.Child).Text=="NEW" &&
                    badgeOrigin.X>iconGrid.ActualWidth/2 && badgeOrigin.Y<=0,
                    "NEW sits on the upper right of the icon without intercepting a click");
                var button=FindLaunch(row);
                var peer=new ButtonAutomationPeer(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                await CheckExternalLaunch(dir,"launcher result");
                await AwaitLaunch(launcher);
                Assert(!w.IsVisible,"clicking a launch result hides the panel");
                var opened=lib.Load().Entries.Single(entry=>entry.LastOpenedUtcTicks>0);
                Assert(opened.Target==((Row)list.SelectedItem).Entry.Target,"record the launched library entry only after successful activation");
                Assert(!opened.IsNew && lib.Load().Entries.Count(e=>e.IsNew)==2,
                    "a successful launch clears only that application's NEW badge");
                launcher.Show();
                Assert(list.Items.Cast<Row>().Take(2).All(item=>item.Entry.IsNew) &&
                    list.Items.Cast<Row>().Last().Entry.Target==opened.Target,
                    "after a real launch only unopened apps stay at the front of all apps");
                search.Text="Marker";
                list.UpdateLayout();
                Assert(!FindVisual<Border>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0),"NewBadge").IsVisible,
                    "the launched app no longer shows NEW when the grid reopens");
                PressKey(w,Key.Down);
                PressKey(w,Key.Enter);
                await AwaitLaunch(launcher);
                Assert(!w.IsVisible && lib.Load().Entries.Single(entry=>entry.Target==opened.Target).LastOpenedUtcTicks>opened.LastOpenedUtcTicks,
                    "Enter launches the selected filtered result after leaving the query editor");
                openFromTray();
                Assert(w.IsVisible && search.Text=="" && list.Items.Count==3,"tray opens the collection after a filtered launch");
                list.UpdateLayout();
                var appTile=FindVisual<Grid>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0),"AppTile");
                Assert(w.FindName("Favorites")==null && FindVisual<Button>(appTile,"FavoriteStar")==null,
                    "the launcher and its app tiles have no favorites controls");
                var menu=appTile.ContextMenu;
                OpenContextMenuAt(w,appTile.TranslatePoint(new Point(appTile.ActualWidth/2,20),w));
                await Task.Delay(80);
                Assert(menu.IsOpen,"right-clicking an app selects its own menu");
                Render(menu,"tile-menu");
                var menuRow=(Row)list.Items[0];
                Assert(menu.Items.OfType<MenuItem>().Any(item=>item.Command==menuRow.RevealFile && item.IsEnabled),
                    "right-click actions use the tile's file entry");
                await CheckMenuSettings(w,menu,"the software icon menu opens settings alongside the app actions");
                w.Hide();
                var bound=(bool)typeof(Launcher).GetField("hotkey",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(launcher);
                Assert(bound,"Windows global hotkey registration");
                PostMessage(new WindowInteropHelper(w).Handle,0x0312,new IntPtr(7270),IntPtr.Zero);
                await Task.Delay(160);Assert(w.IsVisible,"hotkey message restores hidden launcher");
                Assert(Find<Grid>(w,"SearchBar").Opacity==0,
                    "hotkey opens the collection without a search prompt");
                var settingsButton=Find<Button>(w,"SettingsButton");
                var closeButton=Find<Button>(w,"CloseButton");
                Assert(!Find<DockPanel>(w,"SearchStatus").IsVisible && Find<ListBox>(w,"Groups").IsVisible &&
                    !Find<Border>(w,"AlphabetFrame").IsVisible && !Find<ScrollBar>(w,"TileScroll").IsVisible &&
                    settingsButton.IsVisible && w.FindName("MinimizeButton")==null && closeButton.IsVisible,
                    "the compact grid has a single close badge without a separate minimize button");
                var settingsPosition=settingsButton.TranslatePoint(new Point(),w);
                var closePosition=closeButton.TranslatePoint(new Point(),w);
                Assert(w.ActualWidth-settingsPosition.X-settingsButton.ActualWidth < 24 && w.ActualHeight-settingsPosition.Y-settingsButton.ActualHeight < 24,
                    "visible settings gear stays at the bottom right");
                var badge=FindVisual<Border>(closeButton,"Badge");
                Assert(closePosition.Y >= 0 && closePosition.Y < 16 && w.ActualWidth-closePosition.X-closeButton.ActualWidth < 16 &&
                    badge.ActualWidth==badge.ActualHeight && badge.ActualWidth<closeButton.ActualWidth &&
                    System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(closeButton),
                    "close badge has a larger clickable target in the top right caption");
                Assert(AutomationProperties.GetName(closeButton)=="最小化到系统托盘" && (string)closeButton.ToolTip=="最小化到系统托盘",
                    "the close badge tooltip and accessible name describe minimizing to the tray");
                Click(closeButton);
                Assert(!w.IsVisible && !w.Dispatcher.HasShutdownStarted,"the close badge hides the quick launcher without ending the session");
                PostMessage(hwnd,0x0312,new IntPtr(7270),IntPtr.Zero);
                await Task.Delay(160);
                Assert(w.IsVisible && Find<Grid>(w,"SearchBar").Opacity==0,"hotkey reopens the quick launcher after minimize");
                search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.Down){RoutedEvent=Keyboard.PreviewKeyDownEvent});
                Assert(Find<Grid>(w,"SearchBar").Opacity==0,"arrow navigation keeps the grid in quick mode");
                var markerTile = list.Items.Cast<Row>().Single(item => item.Entry.Matches("Marker"));
                var markerContainer = list.ItemContainerGenerator.ContainerFromItem(markerTile);
                search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.M){RoutedEvent=Keyboard.PreviewKeyDownEvent});
                Assert(Find<Grid>(w,"SearchBar").Opacity==1 && search.Text.Length==0,"first printable keydown reveals search before character delivery");
                PostMessage(hwnd,0x0102,new IntPtr('m'),IntPtr.Zero);
                await w.Dispatcher.InvokeAsync(() => {}, DispatcherPriority.ApplicationIdle);
                Assert(search.Text=="m" && Find<Grid>(w,"SearchBar").Opacity==1 && list.Items.Contains(markerTile) &&
                    list.Items.Cast<Row>().All(item => item.Entry.Matches("m")), "the first native character immediately filters the hotkey panel");
                foreach (char letter in "arker") PostMessage(hwnd,0x0102,new IntPtr(letter),IntPtr.Zero);
                await w.Dispatcher.InvokeAsync(() => {}, DispatcherPriority.ApplicationIdle);
                Assert(search.Text=="marker" && list.Items.Count==1 && list.SelectedItem==markerTile && markerContainer!=null &&
                    markerContainer==list.ItemContainerGenerator.ContainerFromItem(markerTile), "rapid input preserves every character and reuses the matching tile");
                var status=Find<DockPanel>(w,"SearchStatus");
                w.UpdateLayout();
                var searchBar=Find<Grid>(w,"SearchBar");
                Assert(Math.Abs(searchBar.TranslatePoint(new Point(searchBar.ActualWidth/2,0),w).X-w.ActualWidth/2)<2 &&
                    Find<Button>(w,"ClearButton").ActualWidth>=32,"active search is centered with an accessible clear target");
                Render(w,"search-active");
                Assert(status.TranslatePoint(new Point(status.ActualWidth,0),w).X <= settingsButton.TranslatePoint(new Point(),w).X,
                    "the search footer reserves space for the visible gear");
                WithDialog(w,"启格设置",()=>PressF5(w,search),dialog=>{
                    PressF5(dialog,Find<TextBox>(dialog,"Filter"));
                    Assert(!dialog.IsVisible,"F5 closes the open settings dialog from a child control");
                });
                Assert(search.Text=="marker" && list.SelectedItem==markerTile,"F5 opens settings during search and closing preserves the query");
                search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent});
                Assert(w.IsVisible && Find<Grid>(w,"SearchBar").Opacity==0 && !Find<Border>(w,"AlphabetFrame").IsVisible && search.Text=="",
                    "escape restores the quick grid after a search");
                CheckPanelShortcuts(w);
                w.Hide();
                PostMessage(hwnd,0x0312,new IntPtr(7270),IntPtr.Zero);
                foreach (char letter in "marker") PostMessage(hwnd,0x0102,new IntPtr(letter),IntPtr.Zero);
                await w.Dispatcher.InvokeAsync(() => {}, DispatcherPriority.ApplicationIdle);
                Assert(w.IsVisible && search.IsKeyboardFocusWithin && search.Text=="marker" && list.SelectedItem==markerTile,
                    "native input queued immediately behind the hotkey reaches the search box in order");
                var index=Find<RadioButton>(w,"EverythingScope");index.IsChecked=true;search.Text="QigeUncollected";
                for(int i=0;i<65 && list.Items.Count==0;i++)await Task.Delay(100);
                Assert(list.Items.Count==1 && list.Items.Cast<Row>().Any(r=>r.Entry.Target.EndsWith("QigeUncollected.exe",StringComparison.OrdinalIgnoreCase)),
                    "real Everything IPC returns the launcher and filters the updater");
                Find<RadioButton>(w,"LibraryScope").IsChecked=true;
                Assert(list.Items.Count==0,"only-collected scope excludes indexed-only result");
                index.IsChecked=true;await Task.Delay(850);
                var match=list.Items.Cast<Row>().First(r=>!r.Saved);match.Action.Execute(null);
                Find<RadioButton>(w,"LibraryScope").IsChecked=true;
                var groups=Find<ListBox>(w,"Groups");
                Assert(list.Items.Count==1 && lib.Load().Entries.Count==4 && ((Row)list.Items[0]).Entry.IsNew &&
                    ((Row)list.Items[0]).Entry.AllOnly,"collect directly from Everything into all apps with a NEW badge");
                var catalog=await Discovery.StartMenu(CancellationToken.None);
                Assert(catalog.Entries.Count>0,"read actual Windows Start Menu");
                var groupsForPreview=new [] {
                    new []{"开发工具","Visual Studio Code","Cursor","Trae","Git Bash","Git GUI","Python 3.14 (64-bit)","微信开发者工具"},
                    new []{"办公协作","Excel","OneNote","PowerPoint","Word","WPS Office","Xmind","微信","腾讯会议"},
                    new []{"常用工具","Everything","7-Zip File Manager","Google Chrome","Microsoft Edge","Snipaste","PotPlayer","网易云音乐","QQ音乐"}
                };
                var showcase=new System.Collections.Generic.List<AppEntry>();
                foreach(var names in groupsForPreview) foreach(var label in names.Skip(1))
                {
                    var entry=catalog.Entries.FirstOrDefault(c=>c.Name.Equals(label,StringComparison.OrdinalIgnoreCase));
                    if(entry!=null){
                        entry.Category=names[0];
                        if(label=="Git Bash") entry.IconPng=BuiltInIcon.All.Single(i=>i.Name=="终端").Png;
                        if(label=="7-Zip File Manager") entry.IconPng=BuiltInIcon.All.Single(i=>i.Name=="文件夹").Png;
                        if(label=="QQ音乐") entry.IconPng=BuiltInIcon.All.Single(i=>i.Name=="音乐").Png;
                        showcase.Add(entry);
                    }
                }
                var save=typeof(Launcher).GetMethod("Save",BindingFlags.NonPublic|BindingFlags.Instance);
                save.Invoke(launcher,new object[]{showcase,data.Settings});
                typeof(Launcher).GetMethod("RebuildGroups",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(launcher,null);
                search.Clear();
                Assert(groups.Items.Count>1 && groups.Items.Cast<CategoryItem>().All(item=>item.Key!=null) && groups.SelectedItem==null,
                    "only real groups appear as tabs while the startup view shows all collected apps");
                w.Width=1180;w.Height=686;await Task.Delay(1700);w.UpdateLayout();
                var firstTile=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                var secondTile=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                Assert(secondTile.TranslatePoint(new Point(),list).X > firstTile.TranslatePoint(new Point(),list).X+60,"application icons laid out in columns");
                Assert(w.FindName("LibraryHeading")==null && w.FindName("Recent")==null,"the launcher has no secondary desktop view");
                Render(w,"quick-launch");
                var hotkeyDock = groups.TranslatePoint(new Point(),w);
                var hotkeyGrid = list.RenderSize;
                w.Hide();
                Action trayClick=()=>TrayCommand(launcher,4);
                trayClick();
                trayClick();
                Assert(!w.IsVisible,"a second click on the tray shortcut hides the panel");
                trayClick();
                w.UpdateLayout();
                Assert(w.IsVisible && Find<Grid>(w,"SearchBar").Opacity==0 &&
                    groups.TranslatePoint(new Point(),w)==hotkeyDock && list.RenderSize==hotkeyGrid,
                    "left-clicking the tray opens the same compact layout as the hotkey");
                Assert(groups.IsVisible && DockPanel.GetDock(groups)==Dock.Bottom && groups.ActualHeight < list.ActualHeight &&
                    groups.TranslatePoint(new Point(),w).Y > list.TranslatePoint(new Point(),w).Y + list.ActualHeight - 2,
                    "default group dock is compact and below the application grid");
                Assert(groups.TranslatePoint(new Point(groups.ActualWidth,0),w).X <= settingsButton.TranslatePoint(new Point(),w).X &&
                    Math.Abs(groups.TranslatePoint(new Point(groups.ActualWidth/2,0),w).X-w.ActualWidth/2)<2,
                    "the bottom groups stay centered and clear of settings and close");
                var category = (CategoryItem)groups.Items[0];
                groups.SelectedItem = category;
                Assert(list.Items.Count==category.Count && list.Items.Cast<Row>().All(item=>item.Entry.Category==category.Key),
                    "the compact dock filters the grid by the selected group");
                var selectedTab = (ListBoxItem)groups.ItemContainerGenerator.ContainerFromItem(category);
                selectedTab.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) {RoutedEvent=Mouse.PreviewMouseDownEvent});
                Assert(groups.SelectedItem==null && list.Items.Count==showcase.Count && search.IsKeyboardFocusWithin,
                    "clicking the active group restores all apps and type-to-search focus");
                w.UpdateLayout();
                Assert(!Find<Border>(w,"AlphabetFrame").IsVisible && list.Items.Count==showcase.Count,
                    "the icon grid fits this collection and hides the alphabet when every app is visible");
                for(int i=0;i<30 && list.Items.Cast<Row>().Any(r=>r.Icon==null);i++)await Task.Delay(100);
                w.UpdateLayout();
                Render(w,"showcase");
                w.Width=720;w.Height=510;await Task.Delay(350);
                var pager=Find<StackPanel>(w,"Pager");
                Assert(pager.Visibility==Visibility.Collapsed,"idle launcher hides paging controls");
                search.Focus();var reveal=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.PageDown){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                var initial=((Row)list.Items[0]).Name;
                search.RaiseEvent(reveal);
                Assert(((Row)list.Items[0]).Name!=initial,"next page updates icon grid");
                search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.PageUp){RoutedEvent=Keyboard.PreviewKeyDownEvent});
                Assert(((Row)list.Items[0]).Name==initial,"previous page restores icons");
                search.Text=" ";
                w.UpdateLayout();
                Assert(Find<TextBlock>(w,"ResultSummary").Text==showcase.Count+" 项","search reports the full collection count");
                var scrollbar=Find<ScrollBar>(w,"TileScroll");
                scrollbar.Value=scrollbar.Maximum;
                Assert(scrollbar.IsEnabled && Find<Border>(w,"AlphabetFrame").IsVisible && ((Row)list.Items[0]).Name!=initial,
                    "scrollbar and alphabet navigation appear when more rows are available");
                scrollbar.Value=0;
                var alphabet=(AlphabetBar)Find<ContentControl>(w,"TileAlphabet").Content;
                var filter=alphabet.Children.Cast<Button>().Last(item=>item.IsEnabled);
                int chosen=((string)filter.Content)[0]-'A'+1;
                Click(filter);
                w.UpdateLayout();
                Assert(list.Items.Count>0 && list.Items.Cast<Row>().All(item=>item.SortInitial==chosen) &&
                    Find<TextBlock>(w,"ResultSummary").Text==showcase.Count(item=>AlphabetBar.Initial(item.Name)==chosen)+" 项" &&
                    alphabet.IsVisible && search.Text==" ",
                    "filtering the search results updates the count without changing the query");
                Assert(PressKey(w,Key.Escape) && w.IsVisible && search.Text==" " &&
                    Find<TextBlock>(w,"ResultSummary").Text==showcase.Count+" 项",
                    "Escape clears the initial before clearing the search");
                Click(filter);
                search.Clear();
                Assert(alphabet.FilterInitial==0 && ((Row)list.Items[0]).Name==initial,"changing the query clears the initial");
                Render(w,"compact-grid");
                var appEntry=lib.Load().Entries.First();
                string png=CustomIcons.Import(Path.Combine(root,"library.png"));
                appEntry.IconPng=png;
                var custom=CustomIcons.Read(png);
                Assert(custom!=null && custom.PixelWidth<=96 && custom.PixelHeight<=96,"custom icon import and normalization");
                var updated=lib.Load();updated.Entries[0]=appEntry;updated.Entries[0].Name="自定义软件名";updated.Entries[0].Category="新建分组";
                save.Invoke(launcher,new object[]{updated.Entries,updated.Settings});
                var restored=lib.Load().Entries[0];
                Assert(restored.IconPng==png && restored.Name=="自定义软件名" && restored.Category=="新建分组","rename, custom icon and group persist");
                Task<uint> settingsCheck=null;
                var settingsDriver=w.Dispatcher.BeginInvoke(new Action(()=>settingsCheck=CheckSettings(w,launcher,root)));
                Find<Button>(w,"SettingsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await settingsDriver.Task;
                uint customKey=await settingsCheck;
                var savedShortcut=lib.Load().Settings;
                Assert(savedShortcut.Key==customKey && savedShortcut.Modifiers==0,"custom shortcut persists after reloading the library");
                Assert(!RegisterHotKey(IntPtr.Zero,7241,0x4000,customKey),"launcher owns the new global shortcut after saving");
                Assert(lib.Load().Settings.TabMode==2 && DockPanel.GetDock(groups)==Dock.Left,"save left-side grouping tabs");
                Assert(lib.Load().Settings.HideSettingsButton && settingsButton.Visibility==Visibility.Collapsed && closeButton.IsVisible,
                    "hiding the settings gear persists while the close badge stays visible");
                OpenContextMenuAt(w,new Point(12,150));
                Assert(!(Mouse.Captured is ContextMenu),"right-clicking the panel background stays quiet with the gear hidden");
                PostMessage(hwnd,0x00A5,new IntPtr(2),IntPtr.Zero);
                await Task.Delay(100);
                Assert(!(Mouse.Captured is ContextMenu),"right-clicking the draggable top edge leaves the panel clear");
                WithDialog(w,"启格设置",()=>PressF5(w,search),dialog=>{
                    Find<RadioButton>(dialog,"LibraryTab").IsChecked=true;
                    var toggle=Find<CheckBox>(dialog,"ShowSettingsButton");
                    Assert(toggle.IsVisible && toggle.IsChecked==false,"F5 reaches the hidden gear preference in software management");
                    toggle.IsChecked=true;
                    Find<RadioButton>(dialog,"IslandTab").IsChecked=true;
                    var widgetChoice=Find<ListBox>(dialog,"IslandWidgetChoice");
                    Assert(widgetChoice.SelectedIndex==(int)IslandWidget.Weather && widgetChoice.Items.Count==4,"settings offer all four island widgets with weather as default");
                    widgetChoice.SelectedIndex=(int)IslandWidget.Off;
                    Assert(Find<StackPanel>(dialog,"IslandWeatherOptions").IsVisible &&
                        lib.Load().Settings.IslandWidgetMode==IslandWidget.Weather,"the city remains configurable and the widget is only a draft until saved");
                    Click(Find<Button>(dialog,"Apply"));
                });
                Assert(settingsButton.IsVisible && !lib.Load().Settings.HideSettingsButton,"F5 can restore the gear and persist the change");
                Assert(lib.Load().Settings.IslandWidgetMode==IslandWidget.Off,"saving settings persists the selected widget mode");
                groups.SelectedItem=groups.Items.Cast<CategoryItem>().First(g=>g.Key=="新建分组");
                Assert(list.Items.Count==1 && ((Row)list.Items[0]).Name=="自定义软件名","group tab filters software");
                var extraPrefs=lib.Load();
                extraPrefs.Settings.Appearance=new AppearanceSettings { BackgroundColor="#254260", AccentColor="#D7CAFF",
                    BackgroundPng=CustomIcons.Import(Path.Combine(root,"library.png"),1920), Fit=1, Opacity=45 };
                save.Invoke(launcher,new object[]{extraPrefs.Entries,extraPrefs.Settings});
                typeof(Launcher).GetMethod("ApplyAppearance",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(launcher,null);
                var image=(ImageBrush)Find<Border>(w,"WallpaperLayer").Background;
                Assert(image.Stretch==Stretch.Uniform && image.Opacity==0.45 && lib.Load().Settings.Appearance.BackgroundPng!=null,
                    "custom background is embedded, persisted and applied with fit and opacity");
                var previewCopy=extraPrefs.Settings.Appearance.Copy();
                Assert(ReferenceEquals(image.ImageSource,previewCopy.Wallpaper()) &&
                    previewCopy.BackgroundPng==lib.Load().Settings.Appearance.BackgroundPng,
                    "panel and preview share the decoded wallpaper and round-trip the original PNG");
                previewCopy.BackgroundPng="invalid-image!";
                Assert(previewCopy.Wallpaper()==null && previewCopy.BackgroundPng=="invalid-image!" &&
                    ReferenceEquals(image.ImageSource,extraPrefs.Settings.Appearance.Wallpaper()),
                    "editing an invalid wallpaper preserves its data without invalidating the saved background");
                Task manageCheck=null;
                var manageDriver=w.Dispatcher.BeginInvoke(new Action(()=>manageCheck=CheckLibraryActions(w,lib)));
                Click(Find<Button>(w,"SettingsButton"));
                await manageDriver.Task; await manageCheck;
                WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),reopened=>{
                    Find<RadioButton>(reopened,"AppearanceTab").IsChecked=true;
                    var transparency=Find<Slider>(reopened,"DesktopTransparency");
                    Assert(transparency.Value==65,"desktop transparency reloads after saving");
                    transparency.Value=100;
                    Click(Find<Button>(reopened,"Done"));
                });
                Assert(Math.Abs(Find<Grid>(w,"PanelBackdrop").Opacity-0.35)<0.001,"closing settings rolls back the unsaved desktop preview");
                WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),reopened=>{
                    Find<RadioButton>(reopened,"AppearanceTab").IsChecked=true;
                    Assert(Find<Slider>(reopened,"BackgroundOpacity").Value==37,"built-in wallpaper opacity reloads");
                    Click(Find<Button>(reopened,"ResetAppearance"));Click(Find<Button>(reopened,"Apply"));
                });
                Assert(lib.Load().Settings.Appearance.Opacity==32 && lib.Load().Settings.Appearance.DesktopTransparency==0,
                    "restore the wallpaper and desktop visibility defaults through settings");
                var newData=lib.Load();
                Assert(newData.CategoryOrder.First()=="创意工具" && newData.Settings.DisplayCategory=="创意工具" &&
                    ((CategoryItem)groups.SelectedItem).Key=="创意工具" && newData.Entries.Any(e=>e.Category=="创意工具"),
                    "group name, order, startup group and active tab persist together");
                var left=lib.Load();left.Settings.TabMode=3;save.Invoke(launcher,new object[]{left.Entries,left.Settings});
                Assert(groups.Visibility==Visibility.Collapsed,"hide grouping tabs");
                ClickSettingsAction(w,"HideButton");
                Assert(!w.IsVisible,"hide from settings closes the dialog and hides the launcher");
                launcher.Show();
                w.Closed+=(sender,args)=>exitClosedWindow=true;
                Click(closeButton);
                Assert(!w.IsVisible && !exitClosedWindow && tray.Visible,"the close badge hides the panel and keeps its tray icon");
                WithDialog(w,"启格设置",openTraySettings,dialog=>
                    Assert(dialog.IsVisible && !w.IsVisible,"tray settings keeps the hidden launcher out of the way"));
                openFromTray();
                Assert(w.IsVisible && Find<Grid>(w,"SearchBar").Opacity==0 && groups.Visibility==Visibility.Collapsed,
                    "open from the tray menu restores the compact panel and respects the hidden dock preference");
                await CheckDesktopDock();
                await CheckDockTray();
                CheckLiveSettingsPreview();
                CheckTopBarClock();
                CheckTopBarMenus();
                await CheckDockPlacement();
                await CheckTopBarSpace();
                CheckDesktopTopBar();
                ClickSettingsAction(w,"ExitButton");
            }
        }catch(Exception e){Console.WriteLine(e.ToString());app.Shutdown(1);}
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window,int command);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window,uint command);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);

    static bool IsAbove(IntPtr upper,IntPtr lower)
    {
        for (var handle=GetWindow(upper,2);handle!=IntPtr.Zero;handle=GetWindow(handle,2))
            if (handle==lower) return true;
        return false;
    }

    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr window,out System.Drawing.Rectangle bounds);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr window,IntPtr region,bool redraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);

    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr window,int index);
    [DllImport("user32.dll")] static extern int SetWindowLongW(IntPtr window,int index,int value);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr window,out uint key,out byte opacity,out uint flags);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr window,uint key,byte opacity,uint flags);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);

    static bool IsTransparent(IntPtr window)
    {
        uint key,flags;
        byte opacity;
        return GetLayeredWindowAttributes(window,out key,out opacity,out flags) && (flags & 2)!=0 && opacity==0;
    }

    static void CheckTaskbarRecovery()
    {
        var primary=new IntPtr(1);
        uint shellFlags=3;
        var writes=new List<uint>();
        Func<IntPtr,uint?,uint> shell=(window,value)=>{
            if(value.HasValue) { shellFlags=value.Value; writes.Add(shellFlags); }
            return shellFlags;
        };
        var state=new TaskbarState();
        var policy=new TaskbarAutoHide(state,shell);
        policy.DisableOnce(IntPtr.Zero);
        Assert(writes.Count==0,"wait for Explorer at sign-in");
        for(int i=0;i<100;i++) policy.DisableOnce(primary);
        Assert(writes.SequenceEqual(new uint[]{2}) && state.RestoreAutoHide && !state.UndoAutoHide,
            "disable native auto-hide once and retain unrelated flags");
        shellFlags=3;
        for(int i=0;i<100;i++) policy.DisableOnce(primary);
        Assert(writes.Count==1,"do not fight later changes by Explorer or the user");
        policy.Restore(primary);
        Assert(writes.Count==1 && !state.RestoreAutoHide,"no redundant restore if already auto-hidden");
        writes.Clear();
        shellFlags=2;
        policy=new TaskbarAutoHide(state,shell);
        policy.DisableOnce(primary);
        policy.Restore(primary);
        Assert(writes.Count==0 && shellFlags==2 && !state.RestoreAutoHide,"leave disabled auto-hide untouched");

        string file=Path.Combine(Path.GetTempPath(),"Qige-taskbar-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            shellFlags=1;
            new TaskbarAutoHide(TaskbarState.Load(file),shell).DisableOnce(primary);
            var recovered=TaskbarState.Load(file);
            Assert(recovered.RestoreAutoHide && !recovered.UndoAutoHide && shellFlags==0,
                "persist the original auto-hide preference across a restart");
            var next=new TaskbarAutoHide(recovered,shell);
            next.Restore(IntPtr.Zero);
            Assert(recovered.RestoreAutoHide,"keep recovery pending when Explorer is temporarily absent");
            shellFlags=2;
            next.Restore(primary);
            next.Restore(primary);
            recovered.Save();
            Assert(writes.SequenceEqual(new uint[]{0,3}) && !File.Exists(file),
                "a fresh process restores auto-hide once and preserves unrelated shell flags");

            File.WriteAllText(file,"{\"UndoAutoHide\":true,\"Windows\":[]}");
            recovered=TaskbarState.Load(file);
            Assert(recovered.UndoAutoHide && !recovered.RestoreAutoHide && recovered.WorkAreas.Count==0,
                "legacy recovery records have no work area or new auto-hide changes");
            writes.Clear();
            new TaskbarAutoHide(recovered,shell).Restore(primary);
            recovered.Save();
            Assert(writes.SequenceEqual(new uint[]{2}) && !File.Exists(file),
                "undo auto-hide enabled by an older version and keep unrelated flags");
        }
        finally { File.Delete(file); File.Delete(file+".tmp"); }
    }

    static void CheckTaskbarAppearanceRecovery()
    {
        string file=Path.Combine(Path.GetTempPath(),"Qige-appearance-"+Guid.NewGuid().ToString("N")+".json");
        try
        {
            using(var first=new System.Windows.Forms.Form { ShowInTaskbar=false })
            using(var second=new System.Windows.Forms.Form { ShowInTaskbar=false })
            {
                const int extended=-20,layered=0x80000;
                int before=GetWindowLongW(first.Handle,extended);
                SetWindowLongW(second.Handle,extended,GetWindowLongW(second.Handle,extended)|layered);
                Assert(SetLayeredWindowAttributes(second.Handle,0,190,2),"fixture has custom transparency");
                var bars=new HashSet<IntPtr>{first.Handle,second.Handle};
                // Simulate a lost helper by dropping the mask without running Dispose.
                new TaskbarMask(TaskbarState.Load(file)).Cover(bars);
                Assert(bars.All(IsTransparent) && File.Exists(file),"record both bars before masking");
                var pending=TaskbarState.Load(file);
                Assert(pending.Windows.Count==2 && !pending.UndoAutoHide && !pending.RestoreAutoHide,
                    "reload the previous helper's two original appearances");
                using(var recovery=new TaskbarMask(pending)) recovery.Cover(bars);
                uint key,flags;
                byte opacity;
                Assert(!File.Exists(file) && GetWindowLongW(first.Handle,extended)==before &&
                    GetLayeredWindowAttributes(second.Handle,out key,out opacity,out flags) && opacity==190 && flags==2,
                    "exit restores both opaque and custom-opacity taskbars after an interrupted session");
            }
        }
        finally { File.Delete(file); File.Delete(file+".tmp"); }
    }

    static void CheckTaskbarWorkAreas()
    {
        var primary=new IntPtr(1);
        var screen=new System.Drawing.Rectangle(0,0,2560,1440);
        var work=System.Drawing.Rectangle.FromLTRB(0,43,2560,1380);
        var bar=System.Drawing.Rectangle.FromLTRB(0,1380,2560,1440);
        var full=System.Drawing.Rectangle.FromLTRB(0,43,2560,1440);
        var state=new TaskbarState();
        var writes=new List<System.Drawing.Rectangle>();
        Func<System.Drawing.Rectangle,bool> write=area=>{writes.Add(area);return true;};
        var areas=new TaskbarWorkAreas(state,write);
        areas.Update(primary,screen,full,bar);
        areas.Update(primary,screen,work,new System.Drawing.Rectangle(0,1438,2560,60));
        areas.Update(primary,screen,work,new System.Drawing.Rectangle(-2560,1380,2560,60));
        areas.Update(primary,screen,System.Drawing.Rectangle.FromLTRB(0,43,2560,1360),bar);
        Assert(writes.Count==0 && state.WorkAreas.Count==0,
            "skip a full work area, sliding taskbar, other monitor and unrelated reservation");

        for(int i=0;i<100;i++) areas.Update(primary,screen,work,bar);
        areas.Update(primary,screen,full,bar);
        Assert(writes.SequenceEqual(new[]{full}) && state.WorkAreas.Count==1,
            "release only the taskbar reservation once for a maximized 2560x1397 client");
        var original=state.WorkAreas.Single();
        Assert(original.Handle==primary.ToInt64() && original.Left==0 && original.Top==0 &&
            original.Right==2560 && original.Bottom==1440 && original.Edge==3 && original.Before==1380,
            "remember the monitor and its original bottom edge");

        var changed=System.Drawing.Rectangle.FromLTRB(0,51,2560,1380);
        var expanded=System.Drawing.Rectangle.FromLTRB(0,51,2560,1440);
        areas.Update(primary,screen,changed,bar);
        areas.Update(primary,screen,changed,bar);
        Assert(writes.SequenceEqual(new[]{full,expanded}) && state.WorkAreas.Count==1,
            "release a fresh reservation after a top bar change without duplicate writes");
        var current=System.Drawing.Rectangle.FromLTRB(0,54,2560,1440);
        areas.Restore(primary,screen,current);
        areas.Restore(primary,screen,current);
        Assert(writes.Count==3 && writes.Last()==System.Drawing.Rectangle.FromLTRB(0,54,2560,1380) &&
            state.WorkAreas.Count==0,"restore only the original bottom while keeping the current top bar");

        var secondary=new IntPtr(2);
        screen.Offset(-2560,-300);
        work.Offset(-2560,-300);
        full.Offset(-2560,-300);
        bar.Offset(-2560,-300);
        writes.Clear();
        areas.Update(secondary,screen,work,bar);
        areas.Restore(primary,screen,full);
        Assert(writes.SequenceEqual(new[]{full}) && state.WorkAreas.Single().Handle==secondary.ToInt64(),
            "track physical coordinates on a negative-origin monitor independently");
        new TaskbarWorkAreas(state,write).Restore(secondary,screen,full);
        Assert(writes.SequenceEqual(new[]{full,work}) && state.WorkAreas.Count==0,
            "a fresh helper can restore the saved secondary monitor edge");
    }

    static void CheckTaskbarMask()
    {
        CheckTaskbarWorkAreas();
        CheckTaskbarRecovery();
        CheckTaskbarAppearanceRecovery();
        const int extended=-20,layered=0x80000,toolWindow=0x80;
        // A top-level WPF HwndSource vetoes changes to WS_EX_LAYERED.
        using(var primary=new System.Windows.Forms.Form { ShowInTaskbar=false,Width=300,Height=40 })
        using(var secondary=new System.Windows.Forms.Form { ShowInTaskbar=false,Width=200,Height=40 })
        {
            var bars=new HashSet<IntPtr>{primary.Handle,secondary.Handle};
            System.Drawing.Rectangle box;
            int initial=GetWindowLongW(primary.Handle,extended);
            SetWindowLongW(secondary.Handle,extended,GetWindowLongW(secondary.Handle,extended)|layered);
            Assert(SetLayeredWindowAttributes(secondary.Handle,0x120034,164,3),"secondary has a custom color key and opacity");
            Assert(SetWindowRgn(secondary.Handle,CreateRectRgn(0,0,190,35),false)!=0,"secondary fixture has a custom region");
            using(var mask=new TaskbarMask())
            {
                mask.Cover(bars);
                Assert(bars.All(IsTransparent) && bars.All(IsWindowEnabled),"both taskbars are transparent and enabled");
                Assert(GetWindowRgnBox(primary.Handle,out box)==0 && GetWindowRgnBox(secondary.Handle,out box)==2 &&
                    box.Width==190 && box.Height==35,"neither taskbar's native region is replaced while transparent");
                SetWindowLongW(primary.Handle,extended,initial|toolWindow);
                mask.Cover(bars);
                Assert(IsTransparent(primary.Handle),"reapply transparency after the shell resets the layer");
                mask.Cover(new HashSet<IntPtr>{secondary.Handle});
                Assert(GetWindowLongW(primary.Handle,extended)==(initial|toolWindow) && IsTransparent(secondary.Handle),
                    "restore only the removed monitor without undoing unrelated style changes");
                mask.Cover(bars);
            }
            uint key,flags;
            byte opacity;
            Assert(GetWindowLongW(primary.Handle,extended)==(initial|toolWindow) &&
                GetLayeredWindowAttributes(secondary.Handle,out key,out opacity,out flags) &&
                key==0x120034 && opacity==164 && flags==3,"disposing restores the original layering on each monitor");
        }
    }

    static async Task CheckTrayAutomation()
    {
        var row=new StackPanel();
        int invoked=0;
        foreach(string name in new[]{"显示隐藏的图标","Fixture"})
        {
            var button=new Button { Content=name };
            AutomationProperties.SetAutomationId(button,"SystemTrayIcon");
            button.Click+=(s,e)=>invoked+=name=="Fixture" ? 2 : 1;
            row.Children.Add(button);
        }
        using(var fixture=new System.Windows.Forms.Form { Width=330,Height=130,ShowInTaskbar=false })
        using(var running=new System.Windows.Forms.Form { ShowInTaskbar=false,WindowState=System.Windows.Forms.FormWindowState.Minimized })
        using(var process=Process.GetCurrentProcess())
        using(var buttons=new HwndSource(new HwndSourceParameters("Tray buttons") {
            ParentWindow=fixture.Handle,WindowStyle=0x50000000,Width=300,Height=90 }))
        using(var mask=new TaskbarMask())
        {
            running.Show();
            var target=new IslandNotice { TargetWindow=running.Handle,TargetProcess=(uint)process.Id,
                TargetProcessName=process.ProcessName,TargetProcessStarted=process.StartTime };
            Assert(IsIconic(target.TargetWindow),"the running app starts minimized");
            ((Button)row.Children[1]).Click+=(s,e)=>IslandNoticeActions.Open(target);
            buttons.RootVisual=row;
            fixture.Show();
            row.UpdateLayout();
            var handle=fixture.Handle;
            mask.Cover(new HashSet<IntPtr>{handle});
            Assert(IsTransparent(handle) && DockWindows.IsWindowVisible(handle) && IsWindowEnabled(handle),
                "a transparent taskbar keeps its live tray window visible to Windows");
            var items=await Task.Run(()=>SystemTray.ReadFrom(handle));
            Assert(items.Pinned.Count==1 && items.Pinned[0].Name=="Fixture","the system overflow chevron is excluded from custom tray actions");
            var runtimeId=await Task.Run(()=>AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty,"Fixture")).GetRuntimeId());
            Assert(items.Pinned[0].ShowMenu!=null && await Task.Run(()=>TrayContextMenu.TryShow(handle,runtimeId,true)),
                "the native menu bridge resolves the same tray item by its runtime ID");
            runtimeId[runtimeId.Length-1]^=0x443322;
            Assert(!await Task.Run(()=>TrayContextMenu.TryShow(handle,runtimeId,true)),"stale IDs cannot open a different menu");
            Assert(await Task.Run(items.Pinned[0].Activate),"the tray app supports invocation without pointer events");
            for(int i=0;i<100 && IsIconic(target.TargetWindow);i++) await Task.Delay(10);
            Assert(invoked==2,"only the chosen app is invoked, never the native overflow button");
            Assert(running.Handle==target.TargetWindow && DockWindows.IsWindowVisible(running.Handle) && !IsIconic(running.Handle),
                "invoking a transparent taskbar's tray item restores the same running window");
        }
    }

    static async Task CheckQuickPanel()
    {
        const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
        var destinations=new List<string>();
        bool connected=true;
        var devices=new[] {
            new QuickRadio { Kind="WiFi",State=()=>connected ? "On" : "Off",
                Switch=value=>{ connected=value;return Task.FromResult(true); } },
            new QuickRadio { Kind="Bluetooth",State=()=>"On",Switch=value=>Task.FromResult(false) }
        };
        var radios=Task.FromResult(devices);
        int level=62,writes=0,light=90,displayWrites=0;
        var input=DockInputMethod.Read();
        // Never change the desktop's real input method during UI tests.
        var initial=new DockInputMethod { Name=input.Name,Language=input.Language,Icon=input.Icon,Settings=input.Settings };
        input=initial;
        var alternate=new DockInputMethod { Name="美式键盘",Language="英语(美国)" };
        int switches=0;
        alternate.Switch=()=>{ switches++;input=alternate;return Task.FromResult(true); };
        initial.Switch=()=>{ switches++;return Task.FromResult(false); };
        bool supported=true;
        bool muted=false;
        DockQuickSettings panel=null;
        using(var animations=new DockWindowAnimations())
        using(var dock=new DesktopDock((a,b)=>{},(a,b)=>{},order=>{},animations,root,destinations.Add,readTray:()=>new SystemTray(),
            createQuickSettings:button=>panel=new DockQuickSettings(button,()=>radios,(value,silent)=>{
                if(value.HasValue || silent.HasValue) writes++;
                level=value ?? level;
                muted=silent ?? muted;
                return new IslandAudioOutput.Volume { Percent=level,Muted=muted };
            },(screen,value)=>{
                if(!supported) return null;
                if(value.HasValue) { light=value.Value;Interlocked.Increment(ref displayWrites); }
                return light;
            },destinations.Add,()=>input,availableInputs:()=>new[]{initial,alternate})))
        {
            var style=new DockSettings { DisableGenie=true,HideSystemTray=true };
            var window=(Window)typeof(DesktopDock).GetField("window",fields).GetValue(dock);
            dock.Apply(new AppEntry[0],Colors.SkyBlue,style);
            window.UpdateLayout();
            var quick=FindVisual<Button>(window,"DockQuickSettings");
            Assert(quick!=null && AutomationProperties.GetName(quick)=="快捷设置" && quick.ContextMenu==null &&
                ((Grid)quick.Content).Children.OfType<Image>().Single().Source is DrawingImage,"quick settings has its own scalable control icon");
            Render((Grid)quick.Content,"quick-icon");
            Click(quick);
            await Task.Delay(80);
            var popup=(Popup)typeof(DockQuickSettings).GetField("popup",fields).GetValue(panel);
            var card=(Border)popup.Child;
            var volume=(Slider)card.FindName("Volume");
            var brightness=(Slider)card.FindName("Brightness");
            for(int i=0;i<100 && !brightness.IsEnabled;i++) await Task.Delay(10);
            Assert(panel.IsOpen && popup.PlacementTarget==quick && popup.StaysOpen && card.IsVisible && destinations.Count==0 &&
                writes==0 && volume.Value==62,"the custom panel opens over the tile without invoking Windows or changing sound");
            Render(card,"quick-panel");
            Assert(brightness.IsEnabled && brightness.Value==90 && displayWrites==0 && card.Background==null &&
                Math.Abs(card.ActualHeight-196)<3 && Math.Abs(card.ActualWidth-284)<2,
                "the compact glass panel opens without changing brightness");
            var inputButton=(Button)card.FindName("InputSettings");
            Assert(inputButton.IsVisible && ((Image)card.FindName("InputIcon")).Source==input.Icon &&
                AutomationProperties.GetName(inputButton).Contains(input.Name),"input settings display the native input method icon and name");
            foreach(int scale in new[]{135,65,100})
            {
                style.Scale=scale;
                dock.Apply(new AppEntry[0],Colors.SkyBlue,style);
                window.UpdateLayout();
                await Task.Delay(80);
                double expected=1+(scale-100)/200.0;
                Assert(panel.IsOpen && Math.Abs(card.ActualWidth-284*expected)<2 && Math.Abs(card.ActualHeight-196*expected)<3,
                    "the open popup follows Dock scale "+scale);
                var bottom=card.PointToScreen(new Point(card.ActualWidth/2,card.ActualHeight));
                var top=quick.PointToScreen(new Point(quick.ActualWidth/2,0));
                Assert(Math.Abs(bottom.X-top.X)<3 && Math.Abs(top.Y-bottom.Y-10*expected)<3,
                    "the resized panel stays just above the shortcut after the Dock moves");
                panel.ObserveOutside(IntPtr.Zero,inputButton.PointToScreen(new Point(20,20)));
                panel.ObserveOutside(IntPtr.Zero,volume.PointToScreen(new Point(10,10)));
                Assert(panel.IsOpen && displayWrites==0 && writes==0,"scaled input and audio controls retain their hit areas");
                Render(card,"quick-panel-"+scale);
            }
            panel.ObserveOutside(IntPtr.Zero,null);
            panel.ObserveOutside(IntPtr.Zero,brightness.PointToScreen(new Point(8,15)));
            panel.ObserveOutside(IntPtr.Zero,quick.PointToScreen(new Point(20,24)));
            Assert(panel.IsOpen,"hovering, touching the slider and pressing the anchor leave dismissal to the controls");
            brightness.Value=72;
            for(int i=0;i<100 && displayWrites==0;i++) await Task.Delay(10);
            Assert(displayWrites==1 && light==72,"a brightness drag changes the display without closing the panel");
            Click((Button)card.FindName("DisplayHeader"));
            var levels=(UniformGrid)card.FindName("DisplayLevels");
            Assert(levels.IsVisible && !brightness.IsVisible,"the display chevron shows quick brightness levels");
            Click((Button)levels.Children[1]);
            for(int i=0;i<100 && displayWrites<2;i++) await Task.Delay(10);
            Assert(light==50 && brightness.IsVisible && panel.IsOpen,"choosing a level restores the slider");
            Click((Button)card.FindName("Wifi"));
            Assert(!connected && ((TextBlock)card.FindName("WifiState")).Text=="已关闭","Wi-Fi button changes the device state");
            Click((Button)card.FindName("Bluetooth"));
            Assert(((TextBlock)card.FindName("Notice")).IsVisible && ((TextBlock)card.FindName("BluetoothState")).Text=="已开启",
                "denied radio changes retain the device state and give inline feedback");
            Click((Button)card.FindName("Mute"));
            Assert(muted && writes==1,"the speaker toggles mute once");
            volume.Value=33;
            Assert(!muted && level==33 && writes==2,"volume changes unmute without recursive writes");
            Click((Button)card.FindName("SoundHeader"));
            var soundLevels=(UniformGrid)card.FindName("SoundLevels");
            Click((Button)soundLevels.Children[2]);
            Assert(!muted && level==75 && volume.IsVisible && !soundLevels.IsVisible,
                "the sound level buttons update volume and restore the slider");
            Click(quick);
            Assert(!panel.IsOpen && destinations.Count==0,"a second click on the same tile dismisses the panel");
            Click(quick);
            await Task.Delay(60);
            // Capture can dismiss on down before WPF delivers the anchor's Click.
            panel.ObserveOutside(IntPtr.Zero,quick.PointToScreen(new Point(20,24)));
            popup.IsOpen=false;
            Click(quick);
            Assert(!panel.IsOpen,"releasing the quick settings tile after capture dismissal does not reopen it");
            Click(quick);
            await Task.Delay(60);
            Assert(panel.IsOpen,"the next independent click reopens quick settings");
            panel.ObserveOutside(IntPtr.Zero,card.PointToScreen(new Point(-12,20)));
            Assert(!panel.IsOpen,"a click on another window or empty desktop closes quick settings");
            Click(quick);
            await Task.Delay(60);
            panel.ObserveOutside(IntPtr.Zero,card.PointToScreen(new Point(108,30)));
            Assert(!panel.IsOpen,"the transparent gap between buttons is outside the controls");
            Click(quick);
            await Task.Delay(60);
            panel.ObserveOutside(new IntPtr(-1),null);
            Assert(!panel.IsOpen,"switching foreground windows closes quick settings without a captured click");
            Click(quick);
            await Task.Delay(60);
            Click(inputButton);
            await Task.Delay(45);
            var inputCard=(Border)((Border)card.FindName("InputListHost")).Child;
            var choices=(StackPanel)inputCard.FindName("Choices");
            Assert(panel.IsOpen && inputCard.IsVisible && choices.Children.Count==2 && !volume.IsVisible &&
                Math.Abs(card.ActualHeight-196)<3 && destinations.Count==0 && switches==0,
                "left click opens the inline list without navigating or enlarging the panel");
            Assert((string)((Button)choices.Children[0]).Tag=="Current","the current input method is marked");
            Assert(inputButton.ToolTip==null && inputCard.FindName("Hint")==null &&
                choices.Children.Cast<Button>().All(row=>row.ToolTip==null && !String.IsNullOrEmpty(AutomationProperties.GetName(row))),
                "input controls keep accessible names without instruction labels or hover tips");
            Click(inputButton);
            Assert(!inputCard.IsVisible && panel.IsOpen && volume.IsVisible,"clicking the icon again restores the sliders");
            Click(inputButton);
            Click((Button)choices.Children[1]);
            Assert(switches==1 && input==alternate && !inputCard.IsVisible && panel.IsOpen &&
                AutomationProperties.GetName(inputButton).Contains(alternate.Name) && destinations.Count==0,
                "selection switches once and refreshes the icon without opening Settings");
            Click(inputButton);
            Assert(((Button)choices.Children[0]).DataContext==alternate,"the new current method appears first");
            inputCard.UpdateLayout();
            var failed=(Button)choices.Children[1];
            Click(failed);
            Assert(inputCard.IsVisible && input==alternate && switches==2 && (string)((Button)choices.Children[0]).Tag=="Current" &&
                ((TextBlock)failed.Template.FindName("Detail",failed)).Text=="切换失败",
                "a rejected switch retains the selection and shows failure only in the attempted row");
            ApplicationCommands.Properties.Execute(null,(Button)choices.Children[1]);
            Assert(!panel.IsOpen && destinations.SequenceEqual(new[]{initial.Settings}),"the context action opens the selected row's settings");
            destinations.Clear();
            Click(quick);
            await Task.Delay(60);
            Assert(!inputCard.IsVisible && volume.IsVisible,"the picker is reset on reopen");
            ApplicationCommands.Properties.Execute(null,inputButton);
            Assert(!panel.IsOpen && destinations.SequenceEqual(new[]{input.Settings}) && input.Settings.StartsWith("ms-settings:"),
                "the icon's context action opens the current method's settings");
            destinations.Clear();
            supported=false;
            var slow=new TaskCompletionSource<QuickRadio[]>();
            radios=slow.Task;
            Click(quick);
            Click(quick);
            radios=Task.FromResult(new QuickRadio[0]);
            Click(quick);
            slow.SetResult(devices);
            await Task.Delay(80);
            Assert(panel.IsOpen && !((Button)card.FindName("Wifi")).IsEnabled &&
                ((TextBlock)card.FindName("WifiState")).Text=="未检测到","a stale response cannot repopulate a reopened panel");
            Assert(!brightness.IsEnabled && !((Button)card.FindName("DisplayHeader")).IsEnabled &&
                ((TextBlock)card.FindName("BrightnessLabel")).Text.Contains("不支持"),"an unsupported display shows an explicit disabled state");
            style.HideQuickSettings=true;
            style.HideSystemTray=false;
            dock.Apply(new AppEntry[0],Colors.SkyBlue,style);
            Assert(!panel.IsOpen && destinations.Count==0,"removing the Dock shortcut also closes its panel");
            window.UpdateLayout();
            var trayButton=FindVisual<Button>(window,"DockSystemTray");
            Click(trayButton);
            await Task.Delay(180);
            var tray=dock.TrayPanel;
            Assert(tray.IsOpen,"the tray tile opens its panel");
            Click(trayButton);
            Assert(!tray.IsOpen,"clicking the tray tile again collapses the panel");
            Click(trayButton);
            await Task.Delay(180);
            Assert(tray.IsOpen,"the tray can reopen immediately after a toggle");
            tray.ObserveOutside(IntPtr.Zero,trayButton.PointToScreen(new Point(18,18)));
            tray.Close();
            Click(trayButton);
            await Task.Delay(180);
            Assert(!tray.IsOpen && destinations.Count==0,"a tray click that dismissed on down stays closed after release and fade");
            Click(trayButton);
            await Task.Delay(180);
            Assert(tray.IsOpen,"another independent click opens the tray again");
            tray.ObserveOutside(IntPtr.Zero,trayButton.PointToScreen(new Point(18,18)));
            tray.Close();
            await Task.Delay(180);
            Click(trayButton);
            await Task.Delay(180);
            Assert(tray.IsOpen,"a cancelled tray press does not consume the next click");
            tray.ObserveOutside(IntPtr.Zero,tray.Card.PointToScreen(new Point(-5,8)));
            Assert(!tray.IsOpen,"outside dismissal still works after toggling the tray");

            style.HideQuickSettings=false;
            dock.Apply(new AppEntry[0],Colors.SkyBlue,style);
            window.UpdateLayout();
            trayButton=FindVisual<Button>(window,"DockSystemTray");
            quick=FindVisual<Button>(window,"DockQuickSettings");
            tray=dock.TrayPanel;
            Click(trayButton);
            await Task.Delay(60);
            for(int round=0;round<2;round++)
            {
                Assert(tray.IsOpen && Mouse.Captured==null,"tray leaves the adjacent shortcut available on the first press");
                tray.ObserveOutside(IntPtr.Zero,quick.PointToScreen(new Point(18,18)));
                Click(quick);
                await Task.Delay(60);
                Assert(!tray.IsOpen && panel.IsOpen && Mouse.Captured==null,"one click switches from tray to quick settings without capture");
                panel.ObserveOutside(IntPtr.Zero,trayButton.PointToScreen(new Point(18,18)));
                Click(trayButton);
                await Task.Delay(60);
                Assert(tray.IsOpen && !panel.IsOpen && destinations.Count==0,"one click switches back to the tray");
            }
            Click(trayButton);
            Assert(!tray.IsOpen && !panel.IsOpen,"the same tile still closes after switching");
        }
        CheckTopBarActions();
    }

    static void CheckTopBarActions()
    {
        CheckTopBarWifi();
        int launcherToggles=0;
        var destinations=new List<string>();
        using(var top=new DesktopTopBar(()=>launcherToggles++,destinations.Add))
        {
            var view=(TopBarView)typeof(DesktopTopBar).GetField("bar",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(top);
            view.Configure(new Preferences{TopBarItems=TopBarItem.Default|TopBarItem.Cpu|TopBarItem.Memory|TopBarItem.Weather|TopBarItem.News});
            view.SetLanguage(0x804);
            view.SetStatus(new TopBarStatus{Connected=true,Volume=40,Battery=76});
            view.SetFeeds("杭州  20°","测试标题");
            var buttons=new[]{view.Date,view.Time,view.Input,view.Network,view.Volume,view.Battery,
                view.Cpu,view.Memory,view.Weather,view.News};
            var names=new[]{"日期","时间","输入法","网络","音量","电池电量","CPU 占用","内存占用","天气","新闻"};
            Assert(AutomationProperties.GetName(view.Apps)=="应用 · 打开或收起启格启动台" &&
                (string)view.Apps.ToolTip==AutomationProperties.GetName(view.Apps),"Apps identifies the Qige launcher");
            for(int n=0;n<buttons.Length;n++)
                Assert(((string)buttons[n].ToolTip??"").StartsWith(names[n]) &&
                    AutomationProperties.GetName(buttons[n]).StartsWith(names[n]),"top bar hover and accessible name for "+names[n]);
            var fields=BindingFlags.Instance|BindingFlags.NonPublic;
            var panels=(TopBarFlyouts)typeof(DesktopTopBar).GetField("flyouts",fields).GetValue(top);
            var window=(Window)typeof(DesktopTopBar).GetField("window",fields).GetValue(top);
            window.Content=null;
            var host=new Window { Content=view.Root,Width=1110,Height=34,Left=0,Top=0,ShowActivated=false,
                WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false };
            Action settle=()=>host.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
            try
            {
                host.Show();
                settle();
                Click(view.Network);
                settle();
                Assert(panels.Anchor==view.Network && !top.CanTrimWorkingSet(window),"network opens at its own button and keeps the popup active");
                var surface=(Border)typeof(TopBarFlyouts).GetField("card",fields).GetValue(panels);
                var quick=(Border)DockPopup.LoadQuickSurface("DockQuickSettings.xaml").FindName("WifiGlass");
                Func<Brush,Brush,bool> sameGlass=(a,b)=>{
                    var x=a as LinearGradientBrush;
                    var y=b as LinearGradientBrush;
                    return x!=null && y!=null && x.StartPoint==y.StartPoint && x.EndPoint==y.EndPoint &&
                        x.GradientStops.Select(stop=>new {stop.Offset,stop.Color}).SequenceEqual(
                        y.GradientStops.Select(stop=>new {stop.Offset,stop.Color}));
                };
                Assert(sameGlass(surface.Background,quick.Background) && sameGlass(surface.BorderBrush,quick.BorderBrush),
                    "top bar panels use the same translucent fill and rim as Dock quick settings");
                Click(view.Volume);
                settle();
                Assert(panels.Anchor==view.Volume && view.Network.Tag==null,"one click switches the popup and clears the previous highlight");
                Click(view.Volume);
                settle();
                Assert(!panels.IsOpen && launcherToggles==0 && destinations.Count==0,"repeat click closes without opening Windows settings");
                Click(view.Network);
                settle();
                Click(view.Apps);
                settle();
                Assert(launcherToggles==1 && destinations.Count==0 && !panels.IsOpen && view.Network.Tag==null && view.Apps.Tag==null,
                    "one click on Apps closes the current flyout and toggles Qige directly");
                for(int i=0;i<buttons.Length;i++)
                {
                    Click(buttons[i]);
                    settle();
                    var popup=(Popup)typeof(TopBarFlyouts).GetField("current",fields).GetValue(panels);
                    var card=(Border)((Border)popup.Child).Child;
                    Assert(popup.IsOpen && popup.PlacementTarget==buttons[i] && AutomationProperties.GetName(card)==names[i] &&
                        !ToolTipService.GetIsEnabled(buttons[i]) && destinations.Count==i,
                        names[i]+" opens its anchored panel before any system component");
                    var actions=(StackPanel)card.FindName("Actions");
                    Click((Button)actions.Children[buttons[i]==view.Network ? 2 : 0]);
                    settle();
                    Assert(!panels.IsOpen && ToolTipService.GetIsEnabled(buttons[i]),"system action closes "+names[i]+" and restores hover");
                }
                Click(view.Network);
                settle();
                view.Cover(new Rect(0,0,host.Width,host.Height));
                settle();
                Assert(!panels.IsOpen,"island overlap dismisses the hidden anchor's panel");
                view.Cover(Rect.Empty);
            }
            finally { host.Close(); }
            var screen=new Rect(-1440,42,1440,820);
            var size=new Size(395,230);
            Assert(TopBarFlyouts.Position(new Rect(-720,0,40,42),size,screen,9)==new Point(-897.5,51) &&
                TopBarFlyouts.Position(new Rect(-1440,0,40,42),size,screen,9)==new Point(-1431,51) &&
                TopBarFlyouts.Position(new Rect(-40,820,40,42),size,screen,9)==new Point(-404,581),
                "flyouts center below, clamp at both edges and flip above on a scaled monitor");
            Assert(launcherToggles==1 && destinations.Count==10 && destinations[0]=="ms-settings:dateandtime" &&
                new[]{"ms-clock:","ms-settings:dateandtime"}.Contains(destinations[1]) && destinations[2]=="ms-settings:typing" &&
                destinations[3]=="ms-settings:network-status" &&
                destinations[4]=="ms-settings:sound" && destinations[5]=="ms-settings:powersleep" &&
                Path.GetFileName(destinations[6])=="Taskmgr.exe" && destinations[6]==destinations[7] &&
                new[]{"bingweather:","ms-widgetboard:","ms-widgets:",null}.Contains(destinations[8]) &&
                new[]{"bingnews:","ms-widgetboard:","ms-widgets:",null}.Contains(destinations[9]),
                "each top bar panel launches its own Windows component");
            var legacy=new Preferences { TopBarItems=(TopBarItem)128 };
            view.Configure(legacy);
            Assert(legacy.BarItems==TopBarItem.None && view.Root.FindName("QuickButton")==null &&
                view.Status.Visibility==Visibility.Collapsed,"the retired shortcut leaves no blank status slot in old configurations");
            legacy.TopBarItems|=TopBarItem.Volume|TopBarItem.Cpu;
            view.Configure(legacy);
            Assert(legacy.BarItems==(TopBarItem.Volume|TopBarItem.Cpu) && view.Volume.IsEnabled &&
                view.Volume.Visibility==Visibility.Visible && view.Cpu.Visibility==Visibility.Visible,
                "old volume and CPU settings survive removal of the top bar shortcut");
            destinations.Clear();
            ApplicationCommands.Properties.Execute(null,view.Input);
            Assert(destinations.Count==1 && destinations[0].StartsWith("ms-settings:"),
                "the top bar's context action opens input settings");
        }
        var folder=Path.Combine(root,"topbar-apps-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Settings.ShowTopBar=true;
        data.Settings.OverlayTopBar=true;
        data.Settings.HideDock=true;
        data.Settings.Dock=new DockSettings { DisableGenie=true };
        data.Settings.TopBarItems=TopBarItem.Apps;
        store.Save(data);
        using(var launcher=new Launcher(folder))
        {
            launcher.StartDock();
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var live=(DesktopTopBar)typeof(Launcher).GetField("topBar",flags).GetValue(launcher);
            var apps=((TopBarView)typeof(DesktopTopBar).GetField("bar",flags).GetValue(live)).Apps;
            Assert(!launcher.Main.IsVisible,"the launcher starts hidden with only the Apps button enabled");
            Click(apps);
            apps.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
            Assert(launcher.Main.IsVisible,"Apps opens the Qige launcher and leaves it visible");
            Click(apps);
            Assert(!launcher.Main.IsVisible,"clicking Apps again hides the launcher");
            Click(apps);
            Assert(launcher.Main.IsVisible,"a third click on Apps reopens the launcher");
        }
    }

    static void CheckTopBarWifi()
    {
        var info=NetworkConnection.Describe(System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211,
            "春日工作室 5G","WLAN",173300000,"192.0.2.5");
        Assert(info.Title=="Wi-Fi  ·  春日工作室 5G" && info.Address=="192.0.2.5" && info.Rate.Contains("Mbps"),
            "Wi-Fi shows the SSID, IPv4 and speed together");
        Assert(NetworkConnection.Describe(System.Net.NetworkInformation.NetworkInterfaceType.Ethernet,
            "unused","以太网",1000000000,null).Title=="有线宽带  ·  以太网","wired broadband does not inherit a Wi-Fi name");
        Func<string,int,WifiNetwork> make=(name,q)=>new WifiNetwork {Name=name,Ssid=Encoding.UTF8.GetBytes(name),
            Auth=7,Cipher=4,Quality=q,Secure=true};
        var current=make("春日工作室 5G",67);
        current.Connected=true;
        current.Profile=current.Name;
        var live=make(current.Name,88);
        live.Connected=true;
        live.Profile=current.Profile;
        Assert(WifiNetworks.MatchesConnection(current,live),"Wi-Fi disconnect tolerates signal changes");
        live.Adapter=Guid.NewGuid();
        Assert(!WifiNetworks.MatchesConnection(current,live),"Wi-Fi disconnect ignores a different adapter");
        live.Adapter=current.Adapter;
        live.Ssid=Encoding.UTF8.GetBytes("replacement");
        Assert(!WifiNetworks.MatchesConnection(current,live),"Wi-Fi disconnect ignores a changed SSID");
        var saved=make("书房",72);
        saved.Profile="书房-2";
        var liveSaved=make(saved.Name,61);
        liveSaved.Profile=saved.Profile;
        Assert(WifiNetworks.CanForget(saved,new[]{current,liveSaved}),"Wi-Fi forget matches the actual saved profile");
        liveSaved.Connected=true;
        Assert(!WifiNetworks.CanForget(saved,new[]{liveSaved}) && !WifiNetworks.CanForget(current,new[]{current}),
            "Wi-Fi forget protects connected profiles even after a stale selection");
        liveSaved.Connected=false;
        liveSaved.Profile=saved.Name;
        Assert(!WifiNetworks.CanForget(saved,new[]{liveSaved}),"Wi-Fi forget ignores a replaced profile with the same SSID");
        liveSaved.Profile=saved.Profile;
        liveSaved.Adapter=Guid.NewGuid();
        Assert(!WifiNetworks.CanForget(saved,new[]{liveSaved}),"Wi-Fi forget ignores the same name on another adapter");
        var guest=make("Guest",43);
        guest.Auth=1;guest.Secure=false;
        var chosen=make("Qige & Friends",96);
        var rows=WifiNetworks.Sort(new[]{guest,chosen,saved,current,make(chosen.Name,36),make(current.Name,100)});
        Assert(rows.SequenceEqual(new[]{current,chosen,saved,guest}) && WifiNetwork.Decode(current.Ssid)==current.Name,
            "Wi-Fi keeps the active connection first and deduplicates repeated signals");
        string profileXml=null;
        var nameUsed=WifiNetworks.EnsureProfile(chosen,"abc&1234",(xml,overwrite)=>{profileXml=xml;return overwrite ? 5u : 0u;});
        Assert(profileXml.Contains("abc&amp;1234") && profileXml.Contains("Qige &amp; Friends") && nameUsed==chosen.Name &&
            WifiNetworks.EnsureProfile(saved,"",null)==saved.Profile && !guest.NeedsKey,
            "Wi-Fi uses persistent Windows profiles and reuses saved credentials without rewriting them");
        Assert(WifiNetworks.EnsureProfile(chosen,"another-key",(xml,overwrite)=>overwrite ? 0u : 183u)==nameUsed,
            "retrying Wi-Fi uses the same newly created Windows profile");
        var view=new TopBarView();
        view.Configure(new Preferences{TopBarItems=TopBarItem.Network|TopBarItem.Volume});
        view.SetStatus(new TopBarStatus{Connected=true,Volume=40});
        var host=new Window {Content=view.Root,Width=800,Height=34,Left=0,Top=0,ShowActivated=false,
            WindowStyle=WindowStyle.None,ShowInTaskbar=false,ResizeMode=ResizeMode.NoResize};
        var initialScan=new TaskCompletionSource<WifiNetwork[]>();
        var pending=new TaskCompletionSource<WifiNetwork[]>();
        var scans=0;
        var joins=0;
        var disconnects=0;
        var disconnecting=new TaskCompletionSource<bool>();
        int forgets=0;
        var forgetting=new TaskCompletionSource<bool>();
        var opens=0;
        var cancelled=CancellationToken.None;
        var flyouts=new TopBarFlyouts(view,uri=>opens++,()=>info,scan:token=>{
            cancelled=token;
            if(++scans==1) return initialScan.Task;
            if(scans==2) return Task.FromResult(new WifiNetwork[0]);
            if(scans==3) throw new System.ComponentModel.Win32Exception(5);
            return scans==4 ? pending.Task : Task.FromResult(rows);
        },join:(target,key,token)=>{
            joins++;
            if(target==current) return Task.FromResult(target.Saved && key=="");
            target.Profile=target.CreatedProfile;
            return Task.FromResult(target==chosen && key=="fixture-only");
        },disconnect:(target,token)=>{
            disconnects++;
            return target==chosen && disconnects==2 ? disconnecting.Task : Task.FromResult(false);
        },forget:(target,token)=>{
            forgets++;
            return target==saved && target.Profile=="书房-2" && forgets==2 ? forgetting.Task : Task.FromResult(false);
        });
        Action idle=()=>host.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
        try
        {
            host.Show();idle();
            DockWindows.SetDesktopStyle(new WindowInteropHelper(host).Handle);
            Click(view.Network);idle();
            var card=(Border)typeof(TopBarFlyouts).GetField("card",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(flyouts);
            var overview=card.Child;
            var ip=(TextBox)card.FindName("NetworkAddress");
            var clock=Stopwatch.StartNew();
            while(ip.Text!=info.Address && clock.ElapsedMilliseconds<2000) idle();
            Assert(ip.IsVisible && ip.IsReadOnly && ip.Text==info.Address && ip.Cursor==Cursors.IBeam,
                "the IPv4 address is selectable separately from the label and speed");
            Assert(ip.ToolTip==null && AutomationProperties.GetName(ip)=="IPv4 地址",
                "IPv4 keeps its accessible label without a copy tooltip");
            Render(card,"topbar-network");
            TopBarWifi.FocusField(ip);
            ip.Select(4,3);
            var copy=(MenuItem)ip.ContextMenu.Items[0];
            Assert(ip.IsKeyboardFocused && ip.SelectedText=="0.2" && copy.Command==ApplicationCommands.Copy && copy.CommandTarget==ip &&
                ApplicationCommands.Copy.CanExecute(null,ip),"IP selection supports the keyboard and context copy command");
            info.Rate="300 Mbps";
            flyouts.RefreshDevices();
            clock.Restart();
            while(((TextBlock)card.FindName("LinkRate")).Text!=info.Rate && clock.ElapsedMilliseconds<2000) idle();
            Assert(((TextBlock)card.FindName("LinkRate")).Text==info.Rate && ip.SelectedText=="0.2",
                "a network refresh does not discard a partial IP selection");
            ip.SelectAll();
            Render(card,"topbar-network-selection");
            var available=(Button)((StackPanel)card.FindName("Actions")).Children[0];
            Assert((string)available.Content=="可用网络","available networks is the primary network action");
            Click(available);idle();
            var page=(FrameworkElement)card.Child;
            var list=(ItemsControl)page.FindName("Networks");
            var networkPopup=(DockPopup)typeof(TopBarFlyouts).GetField("networkPopup",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(flyouts);
            networkPopup.ObserveOutside(new IntPtr(-2),null);
            flyouts.CloseForReposition();idle();
            Assert(flyouts.IsOpen && !list.IsVisible && !cancelled.IsCancellationRequested,
                "opening available Wi-Fi keeps the initial asynchronous scan alive");
            initialScan.SetResult(rows);idle();
            networkPopup.ObserveOutside(new IntPtr(-5),card.PointToScreen(new Point(22,24)));idle();
            Assert(flyouts.IsOpen && card.Child==page && list.IsVisible,
                "available Wi-Fi survives a foreground change and top bar reposition");
            var refresh=(Button)page.FindName("Refresh");
            var keyField=(PasswordBox)page.FindName("Password");
            Assert(opens==0 && flyouts.Anchor==view.Network && list.Items.Count==4 && list.IsVisible,
                "available Wi-Fi stays in the anchored Qige popup without a shell action");
            Render(card,"topbar-wifi");
            var feedback=(TextBlock)page.FindName("Feedback");
            var disconnect=(Button)page.FindName("Disconnect");
            var forget=(Button)page.FindName("Forget");
            var connect=(Button)page.FindName("Connect");
            var activeRow=FindLaunch(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert(activeRow.IsEnabled && !disconnect.IsVisible,"Wi-Fi starts with the disconnect button hidden");
            Click(activeRow);idle();
            Assert(disconnects==0 && current.Connected && disconnect.IsVisible && !forget.IsVisible && !disconnect.IsKeyboardFocused &&
                !keyField.IsVisible && !feedback.IsVisible && !((Button)page.FindName("Connect")).IsVisible,
                "selecting connected Wi-Fi only reveals the disconnect action");
            Render(card,"topbar-wifi-disconnect");
            Click((Button)page.FindName("Cancel"));idle();
            Assert(disconnects==0 && !disconnect.IsVisible && current.Connected,"cancelling Wi-Fi selection keeps the connection");
            Click(activeRow);idle();
            foreach(int row in new[]{2,3,1})
            {
                Click(FindLaunch(list.ItemContainerGenerator.ContainerFromIndex(row)));idle();
                Assert(!disconnect.IsVisible && disconnects==0 && feedback.Visibility==Visibility.Collapsed && String.IsNullOrEmpty(feedback.Text),
                    "Wi-Fi selection shows no extra instructions");
                Assert(forget.IsVisible==(row==2) && forgets==0,"Wi-Fi forget only appears for saved, inactive networks");
                if(row==2)
                {
                    Assert(connect.IsVisible && !keyField.IsVisible && !((Button)page.FindName("Cancel")).IsVisible &&
                        (string)forget.Content=="忘记网络" && (string)connect.Content=="连接" && !forget.IsKeyboardFocused,
                        "saved Wi-Fi offers exactly connect and forget without a password");
                    Render(card,"topbar-wifi-saved");
                }
            }
            Assert(keyField.IsVisible && keyField.IsKeyboardFocused && joins==0,"selecting secured Wi-Fi focuses the password field and waits for confirmation");
            Render(card,"topbar-wifi-join");
            keyField.Password="fixture-only";
            Click((Button)page.FindName("Connect"));idle();
            Assert(joins==1 && keyField.Password=="" && list.Items[0]==chosen && chosen.Connected && !current.Connected,
                "confirmed Wi-Fi connection clears the password and updates the connected row");
            Click(FindLaunch(list.ItemContainerGenerator.ContainerFromIndex(0)));idle();
            Click(refresh);idle();
            Assert(disconnects==0 && chosen.Connected && !disconnect.IsVisible,"refresh never disconnects Wi-Fi");
            Assert(((TextBlock)page.FindName("Message")).Text=="未找到 Wi-Fi","empty Wi-Fi results allow refresh");
            Click(refresh);idle();
            Assert(((TextBlock)page.FindName("Message")).Text.Contains("定位权限") && refresh.IsEnabled,
                "Wi-Fi permission denial stays in the popup and permits retry");
            Click(refresh);idle();
            flyouts.RefreshDevices();
            networkPopup.ObserveOutside(new IntPtr(-3),null);
            flyouts.CloseForReposition();idle();
            Assert(flyouts.IsOpen && card.Child==page && !refresh.IsEnabled && !cancelled.IsCancellationRequested,
                "status, focus and layout changes leave a pending Wi-Fi scan open");
            Click((Button)page.FindName("Back"));idle();
            Assert(cancelled.IsCancellationRequested && card.Child==overview && flyouts.IsOpen && !networkPopup.KeepOpenOnFocusChange,
                "back cancels scanning and restores normal network dismissal");
            Click(available);idle();
            Click(view.Volume);idle();
            pending.SetResult(rows);idle();
            Assert(cancelled.IsCancellationRequested && flyouts.Anchor==view.Volume && card.Child==overview && opens==0 && chosen.Connected,
                "switching panels discards late Wi-Fi results and restores the shared surface");
            Click(view.Network);idle();
            Click((Button)((StackPanel)card.FindName("Actions")).Children[0]);idle();
            page=(FrameworkElement)card.Child;
            list=(ItemsControl)page.FindName("Networks");
            disconnect=(Button)page.FindName("Disconnect");
            Click(FindLaunch(list.ItemContainerGenerator.ContainerFromIndex(list.Items.IndexOf(chosen))));idle();
            Assert(disconnect.IsVisible && disconnects==0,"Wi-Fi waits for an explicit disconnect click");
            Click(disconnect);idle();
            Assert(disconnects==1 && chosen.Connected && disconnect.IsEnabled && ((TextBlock)page.FindName("Feedback")).IsVisible,
                "failed Wi-Fi disconnect permits manual retry");
            Click(disconnect);idle();
            Assert(disconnects==2 && !disconnect.IsEnabled && !list.IsEnabled,"Wi-Fi prevents duplicate disconnect requests");
            chosen.Connected=false;
            disconnecting.SetResult(true);idle();
            Assert(disconnects==2 && scans==7 && !disconnect.IsVisible && list.IsEnabled && chosen.Saved && !chosen.Connected,
                "manual Wi-Fi disconnect refreshes the list and keeps the saved profile");
            forget=(Button)page.FindName("Forget");
            connect=(Button)page.FindName("Connect");
            Action<WifiNetwork> selectNetwork=n=>{Click(FindLaunch(list.ItemContainerGenerator.ContainerFromIndex(list.Items.IndexOf(n))));idle();};
            selectNetwork(current);
            Click(connect);idle();
            Assert(joins==2 && current.Connected && forgets==0 && current.Saved,"saved Wi-Fi connects without forgetting credentials");
            selectNetwork(saved);
            selectNetwork(saved);
            Assert(!forget.IsVisible && forgets==0,"selecting saved Wi-Fi twice closes the actions without forgetting");
            selectNetwork(saved);
            var dialog=(Border)page.FindName("ForgetDialog");
            var cancelForget=(Button)page.FindName("CancelForget");
            var confirmForget=(Button)page.FindName("ConfirmForget");
            Click(forget);idle();
            Assert(forgets==0 && dialog.IsVisible && cancelForget.IsKeyboardFocused && !confirmForget.IsDefault &&
                !list.IsEnabled && !connect.IsEnabled && ((TextBlock)page.FindName("ForgetName")).Text==saved.Name,
                "forget shows the Wi-Fi name and focuses cancel without deleting the profile");
            networkPopup.ObserveOutside(new IntPtr(-4),null);
            flyouts.RefreshDevices();idle();
            Assert(dialog.IsVisible && flyouts.IsOpen && forgets==0,"Wi-Fi confirmation stays open across focus changes");
            Render(card,"topbar-wifi-confirm");
            Click(cancelForget);idle();
            Assert(forgets==0 && saved.Saved && !dialog.IsVisible && list.IsEnabled && forget.IsEnabled && connect.IsEnabled,
                "cancelling forget restores the selected Wi-Fi and keeps the profile");
            Click(forget);idle();
            Click(confirmForget);idle();
            Assert(forgets==1 && saved.Saved && forget.IsEnabled && ((TextBlock)page.FindName("Feedback")).IsVisible,
                "failed Wi-Fi forget leaves the profile available for retry");
            Click(forget);idle();
            Assert(dialog.IsVisible && forgets==1,"retrying forget requires a fresh confirmation");
            Click(confirmForget);idle();
            Assert(forgets==2 && !forget.IsEnabled && !connect.IsEnabled && !list.IsEnabled,"Wi-Fi forget prevents simultaneous actions");
            saved.Profile=null;
            forgetting.SetResult(true);idle();
            Assert(scans==8 && !forget.IsVisible && current.Connected && disconnects==2 && joins==2,
                "forgetting a saved Wi-Fi refreshes results and keeps the active network");
            selectNetwork(saved);
            Assert(!forget.IsVisible && connect.IsVisible && ((PasswordBox)page.FindName("Password")).IsVisible,
                "forgotten Wi-Fi requests a password on next selection");
            selectNetwork(current);
            Click((Button)page.FindName("Close"));idle();
            Assert(disconnects==2 && forgets==2 && current.Connected && !flyouts.IsOpen,"closing a selected Wi-Fi never disconnects or forgets it");
            Click(view.Network);idle();
            Click((Button)((StackPanel)card.FindName("Actions")).Children[0]);idle();
            page=(FrameworkElement)card.Child;
            list=(ItemsControl)page.FindName("Networks");
            selectNetwork(chosen);
            Click((Button)page.FindName("Forget"));idle();
            Assert(((Border)page.FindName("ForgetDialog")).IsVisible,"another saved Wi-Fi opens a fresh confirmation");
            networkPopup.ObserveOutside(IntPtr.Zero,card.PointToScreen(new Point(-15,10)));idle();
            Assert(!flyouts.IsOpen && forgets==2 && chosen.Saved && current.Connected,
                "an outside press dismisses Wi-Fi confirmation without forgetting anything");
            Click(view.Network);idle();
            Click((Button)((StackPanel)card.FindName("Actions")).Children[0]);idle();
            Click(view.Network);idle();
            Assert(!flyouts.IsOpen && !networkPopup.KeepOpenOnFocusChange,
                "clicking the network icon again still closes available Wi-Fi");
        }
        finally { flyouts.Close();host.Close(); }
    }

    static async Task CheckTrayActions(DockTrayPanel panel)
    {
        var model=new SystemTray();
        var item=new SystemTray.Item {Name="文档编辑器",Path=@"C:\Editor.exe",Owner=11,ShowMenu=()=>false};
        model.Pinned.Add(item);
        var running=new SystemTray.Item {Name="Editor",Path=@"c:\editor.exe",Owner=15};
        var calls=new List<string>();
        foreach(string title in new[]{"文档 1","文档 2"})
            running.Windows.Add(new TrayWindow {Title=title,Process=15,Minimized=title=="文档 2",
                Run=command=>{calls.Add(title+command);return true;} });
        var separate=new SystemTray.Item {Name="Editor",Path=@"D:\Editor.exe",Owner=16};
        separate.Windows.Add(new TrayWindow {Title="其他程序",Process=16,Run=command=>true});
        model.MergeWindows(new[]{running,separate});
        Assert(model.Pinned.Count==2 && item.Windows.Count==2 && item.Activate() && calls.Single()=="文档 1Activate",
            "tray merges windows by executable, preserving separate apps with similar names and default activation");
        Assert(panel.Card.Background is LinearGradientBrush && panel.Card.Background==panel.Card.FindResource("QuickGlassFill") &&
            panel.Card.BorderBrush is LinearGradientBrush && panel.Card.BorderBrush==panel.Card.FindResource("QuickGlassEdge") &&
            panel.Card.BorderThickness==new Thickness(1),"tray uses the quick settings glass fill and outline");
        panel.ShowActions(item);
        panel.Card.UpdateLayout();
        Render(panel.Card,"tray-actions");
        var group=(StackPanel)panel.Card.FindName("Actions");
        var buttons=group.Children.OfType<Button>().ToList();
        buttons.Single(b=>AutomationProperties.GetName(b)=="应用托盘菜单").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var status=(TextBlock)panel.Card.FindName("Status");
        for(int i=0;i<100 && status.Visibility!=Visibility.Visible;i++) await Task.Delay(10);
        Assert(panel.IsOpen && status.Text.Contains("托盘菜单") && calls.Count==1,"unsupported tray menu never invokes the default action");
        item.ShowMenu=()=>true;
        buttons.Single(b=>AutomationProperties.GetName(b)=="应用托盘菜单").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<120 && !status.Text.Contains("未弹出");i++) await Task.Delay(10);
        Assert(panel.IsOpen && status.Text.Contains("未弹出") && calls.Count==1,
            "a provider returning success without taking focus leaves the window controls available");
        group.Children.OfType<StackPanel>().SelectMany(row=>row.Children.OfType<Button>())
            .Single(b=>AutomationProperties.GetName(b)=="关闭窗口 · 文档 2").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(int i=0;i<100 && panel.IsOpen;i++) await Task.Delay(10);
        Assert(!panel.IsOpen && calls.Count==2 && calls.Last()=="文档 2Close","only the chosen window receives the close command");
    }

    static async Task CheckDockHover(DesktopDock dock,Button first,Button second,Grid artwork,Border plate)
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var effect=(DockHover)typeof(DesktopDock).GetField("hoverEffect",flags).GetValue(dock);
        var hover=typeof(DesktopDock).GetMethod("SetHover",flags);
        double bottom=artwork.TranslatePoint(new Point(0,artwork.ActualHeight),plate).Y;
        hover.Invoke(dock,new object[]{ first });
        await Task.Delay(320);
        double rise=bottom-artwork.TranslatePoint(new Point(0,artwork.ActualHeight),plate).Y;
        double scale=((ScaleTransform)first.Tag).ScaleX,neighbor=((ScaleTransform)second.Tag).ScaleX;
        Assert(scale>1.45 && scale<=1.53 && neighbor>1.18 && neighbor<scale && Math.Abs(rise)<.1,
            "the default wave enlarges from a shared baseline");
        Assert(effect.Opacity==0 && !effect.IsHitTestVisible,"the wave leaves the material and hit targets clear");
        hover.Invoke(dock,new object[]{null});
        await Task.Delay(360);
        Assert(effect.Opacity==0 && ((ScaleTransform)first.Tag).ScaleX==1 &&
            Math.Abs(bottom-artwork.TranslatePoint(new Point(0,artwork.ActualHeight),plate).Y)<.1,
            "hover transforms clear on exit");
        hover.Invoke(dock,new object[]{ first });
        await Task.Delay(250);
    }

    static async Task CheckDockLift(Window window,StackPanel tiles,DockRunningGrid panel)
    {
        var plate=FindVisual<DockPlate>(window,"DockPlate");
        var rest=panel.Artwork.TranslatePoint(new Point(),tiles);
        var pin=tiles.Children[0].TranslatePoint(new Point(),tiles);
        Click(panel.Anchor);
        for(int i=0;i<80 && plate.Lift<DockPlate.Rise;i++) await Task.Delay(10);
        var raised=panel.Artwork.TranslatePoint(new Point(),tiles);
        Assert(panel.IsOpen && plate.Lift==DockPlate.Rise && Math.Abs(rest.Y-raised.Y-DockPlate.Rise)<.1 &&
            pin==tiles.Children[0].TranslatePoint(new Point(),tiles),"only the last icon rises with the plate");
        panel.ObserveOutside(IntPtr.Zero,panel.Artwork.PointToScreen(new Point(20,2)));
        Assert(panel.IsOpen,"the raised part of the icon still belongs to the toggle button");
        Click(panel.Anchor);
        for(int i=0;i<80 && plate.Lift!=0;i++) await Task.Delay(10);
        Assert(!panel.IsOpen && plate.Lift==0 && rest==panel.Artwork.TranslatePoint(new Point(),tiles),
            "closing the running group restores the plate and icon");
        Click(panel.Anchor);
        // Check the same settled state as on first open, even under rendering load.
        for(int i=0;i<80 && plate.Lift<DockPlate.Rise;i++) await Task.Delay(10);
        await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var bottom=panel.Card.PointToScreen(new Point(0,panel.Card.ActualHeight));
        var crest=plate.PointToScreen(new Point(plate.ActualWidth-36,-plate.Lift));
        Assert(panel.IsOpen && plate.Lift==DockPlate.Rise && bottom.Y<crest.Y && crest.Y-bottom.Y<10,
            "reopening keeps the strip just above the raised plate, lift "+plate.Lift+", gap "+(crest.Y-bottom.Y));
    }

    static async Task CheckDockRunningGrid(Button anchor)
    {
        var apps=Enumerable.Range(1,51).Select(i=>new AppEntry { Name="应用 "+i,Target="tool"+i+".exe",
            IconPng=BuiltInIcon.All[0].Png }).ToList();
        var settings=new DockSettings { Material=DockMaterial.Clear }.Normalized();
        AppEntry selected=null;
        var image=new Image { Source=DockRunningGrid.Icon() };
        var button=new Button { Template=anchor.Template,Width=55,Height=63,Content=image };
        var grid=new DockRunningGrid(button,image,app=>selected=app,(b,entry)=>{},()=>true);
        button.Click+=(s,e)=>grid.Toggle();
        var host=new Window { Content=button,ShowActivated=false,ShowInTaskbar=false,
            Width=400,Height=130,WindowStyle=WindowStyle.None,Top=SystemParameters.WorkArea.Bottom-140 };
        try
        {
            grid.Update(apps.Take(1).ToList(),settings);
            host.Show();
            host.UpdateLayout();
            Action<UIElement,RoutedEvent> point=(surface,evt)=>surface.RaiseEvent(
                new MouseEventArgs(Mouse.PrimaryDevice,Environment.TickCount){RoutedEvent=evt});
            Action<RoutedEvent> mouse=evt=>point(button,evt);
            mouse(Mouse.MouseEnterEvent);
            mouse(Mouse.MouseLeaveEvent);
            await Task.Delay(260);
            Assert(!grid.IsOpen,"passing across the anchor does not open the running strip");
            mouse(Mouse.MouseEnterEvent);
            for(int i=0;i<60 && !grid.IsOpen;i++) await Task.Delay(10);
            Assert(grid.IsOpen && !grid.Card.Focusable,"hover opens the strip without taking keyboard focus");
            mouse(Mouse.MouseLeaveEvent);
            await Task.Delay(330);
            Assert(!grid.IsOpen && selected==null,"leaving the running icon alone dismisses the hover strip without a click");
            mouse(Mouse.MouseEnterEvent);
            for(int i=0;i<60 && !grid.IsOpen;i++) await Task.Delay(10);
            mouse(Mouse.MouseLeaveEvent);
            await Task.Delay(60);
            point(grid.Card,Mouse.MouseEnterEvent);
            grid.Card.UpdateLayout();
            var icons=FindVisual<UniformGrid>(grid.Card,"RunningIcons");
            Assert(grid.IsOpen && icons.Children.Count==1 && grid.Card.PointToScreen(new Point(0,grid.Card.ActualHeight)).Y<
                button.PointToScreen(new Point()).Y,"even a single running app is shown above the button");
            grid.Update(apps.Take(6).ToList(),settings);
            grid.Card.UpdateLayout();
            await Task.Delay(330);
            Assert(grid.IsOpen && icons.Columns==6 && icons.Children.Count==6 && grid.Card.ActualHeight<=64,
                "crossing the gap from the anchor to the app row keeps it interactive");
            point(grid.Card,Mouse.MouseLeaveEvent);
            await Task.Delay(60);
            mouse(Mouse.MouseEnterEvent);
            await Task.Delay(330);
            Assert(grid.IsOpen,"returning to the anchor cancels pending dismissal");
            mouse(Mouse.MouseLeaveEvent);
            point(grid.Card,Mouse.MouseEnterEvent);
            point(grid.Card,Mouse.MouseLeaveEvent);
            await Task.Delay(330);
            Assert(!grid.IsOpen && icons.Children.Count==0 && selected==null,
                "leaving the app row dismisses it and releases the tiles");
            Click(button);
            await Task.Delay(60);
            Func<bool> aboveLift=()=>{
                var start=grid.Card.PointToScreen(new Point());
                var end=grid.Card.PointToScreen(new Point(grid.Card.ActualWidth,grid.Card.ActualHeight));
                var center=button.PointToScreen(new Point(button.ActualWidth/2,0));
                double gap=(center.Y-end.Y)/VisualTreeHelper.GetDpi(button).DpiScaleY;
                return start.X<center.X && center.X<end.X && Math.Abs(gap-DockPlate.Rise-2)<2 &&
                    grid.Card.Margin.Bottom==0;
            };
            Assert(aboveLift(),"the strip leaves room for the raised entrance without a pointer");
            grid.ObserveOutside(IntPtr.Zero,icons.PointToScreen(new Point(20,20)));
            Assert(grid.IsOpen,"inside clicks are left to the running apps");
            grid.ObserveOutside(IntPtr.Zero,button.PointToScreen(new Point(15,25)));
            Click(button);
            Assert(!grid.IsOpen,"a second click closes without reopening");
            await Task.Delay(40);
            mouse(Mouse.MouseEnterEvent);
            Click(button);
            Assert(grid.IsOpen,"a click opens immediately before the hover delay expires");
            await Task.Delay(280);
            Assert(grid.IsOpen,"delayed hover cannot toggle a clicked popup closed");
            mouse(Mouse.MouseLeaveEvent);
            await Task.Delay(330);
            Assert(!grid.IsOpen,"leaving also dismisses a strip opened by clicking");
            Click(button);
            point(grid.Card,Mouse.MouseEnterEvent);
            point(grid.Card,Mouse.MouseLeaveEvent);
            Click(button);
            Click(button);
            await Task.Delay(280);
            Assert(grid.IsOpen,"a stale leave timer cannot dismiss a reopened strip");
            grid.ObserveOutside(IntPtr.Zero,host.PointToScreen(new Point(10,100)));
            Assert(!grid.IsOpen && selected==null,"outside clicks dismiss without activation");
            await Task.Delay(40);
            Click(button);
            await Task.Delay(40);
            var stale=(Button)icons.Children[2];
            grid.Update(apps,settings);
            await Task.Delay(70);
            Assert(icons.Children.Count==51 && ((DockAppButton)icons.Children[50]).LoadIcon!=null,
                "large groups wrap and defer decoding off-screen icons");
            Assert(aboveLift(),"the strip clears the raised Dock after wrapping into rows");
            Click(stale);
            Assert(selected==null && grid.IsOpen,"an obsolete button cannot switch windows");
            var last=(DockAppButton)icons.Children[50];
            last.BringIntoView();
            for(int i=0;i<50 && last.LoadIcon!=null;i++) await Task.Delay(10);
            Assert(last.LoadIcon==null,"scrolling to the last row loads its icons");
            Click(last);
            await Task.Delay(40);
            Assert(selected==apps.Last() && !grid.IsOpen && icons.Children.Count==0,"selection closes and releases the tiles");
            grid.Update(new List<AppEntry>(),settings);
            Click(button);
            await Task.Delay(40);
            Assert(grid.IsOpen && icons.Children.Count==0 && grid.Card.ActualWidth>100,"an empty strip shows a message");
            button.Visibility=Visibility.Collapsed;
            Assert(!grid.IsOpen,"hiding the anchor dismisses the strip");
        }
        finally { host.Close(); }
    }

    static async Task CheckTrayExit(Button anchor)
    {
        var tray=new SystemTray();
        var item=new SystemTray.Item { Name="示例软件",Path=@"C:\Apps\Example.exe",Owner=7349 };
        tray.Pinned.Add(item);
        var panel=new DockTrayPanel(anchor,()=>tray,null,()=>{});
        var actions=(StackPanel)panel.Card.FindName("Actions");
        Func<string,Button> find=name=>actions.Children.OfType<Button>().SingleOrDefault(b=>AutomationProperties.GetName(b)==name);
        Action<string> press=name=>find(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        int graceful=0,forced=0;
        item.Exit=force=>{
            if(force) { Interlocked.Increment(ref forced);return TrayExitResult.Exited; }
            Interlocked.Increment(ref graceful);
            return TrayExitResult.StillRunning;
        };
        try
        {
            panel.Toggle();
            panel.ShowActions(item);
            Assert(find("退出程序")!=null && find("强制结束")==null && find("确认结束")==null,
                "tray actions offer graceful exit first");
            press("退出程序");
            for(int i=0;i<150 && find("强制结束")==null;i++) await Task.Delay(10);
            Assert(graceful==1 && forced==0 && find("强制结束")!=null,"a failed close only offers a force option");
            press("强制结束");
            var stale=find("确认结束");
            Assert(stale!=null && forced==0 && actions.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("7349") && t.Text.Contains("Example.exe")),
                "force confirmation identifies the exact target before ending it");
            Render(panel.Card,"tray-exit-confirm");
            press("取消");
            stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(forced==0 && find("退出程序")!=null && find("确认结束")==null,"cancel invalidates the old confirmation");
            press("退出程序");
            for(int i=0;i<150 && find("强制结束")==null;i++) await Task.Delay(10);
            press("强制结束");
            press("确认结束");
            for(int i=0;i<150 && panel.IsOpen;i++) await Task.Delay(10);
            Assert(!panel.IsOpen && graceful==2 && forced==1,"only explicit confirmation ends the selected program once");
            await Task.Delay(100);
            item.Exit=force=>{ if(force) Interlocked.Increment(ref forced);return TrayExitResult.Exited; };
            panel.Toggle();
            panel.ShowActions(item);
            press("退出程序");
            for(int i=0;i<150 && panel.IsOpen;i++) await Task.Delay(10);
            Assert(!panel.IsOpen && forced==1,"normal exit never escalates");
            Assert(DockWindows.TrayExit(0,DateTime.Now,item.Path)==null &&
                DockWindows.TrayExit(10,DateTime.Now,@"C:\Windows\explorer.exe")==null,
                "invalid owners and Explorer cannot be ended from the tray");
        }
        finally { panel.Close(); }
    }

    static async Task CheckInstantTray(Button anchor,BitmapSource image)
    {
        var cached=new SystemTray();
        cached.Pinned.Add(new SystemTray.Item { Name="缓存应用",Icon=image });
        var blocked=new TaskCompletionSource<SystemTray>();
        int reads=0;
        var panel=new DockTrayPanel(anchor,()=>Interlocked.Increment(ref reads)==1 ? cached : blocked.Task.Result,null,()=>{});
        var grid=(WrapPanel)panel.Card.FindName("Icons");
        var status=(TextBlock)panel.Card.FindName("Status");
        var refresh=(Button)panel.Card.FindName("Refresh");
        try
        {
            for(int i=0;i<200 && grid.Children.Count==0;i++) await Task.Delay(10);
            Assert(!panel.IsOpen && grid.Children.Count==1,"tray prebuilds its tiles before the first click");
            var first=grid.Children[0];
            var clock=Stopwatch.StartNew();
            panel.Toggle();
            clock.Stop();
            Console.WriteLine("Prepared tray open: "+clock.Elapsed.TotalMilliseconds.ToString("F1")+" ms");
            Assert(panel.IsOpen && grid.Children[0]==first && status.Visibility==Visibility.Collapsed &&
                ((Popup)typeof(DockTrayPanel).GetField("popup",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(panel)).PopupAnimation==PopupAnimation.None,
                "first click shows prepared software synchronously without loading text or fade");
            panel.Close();
            await Task.Delay(80);
            panel.Toggle();
            Assert(panel.IsOpen && grid.Children[0]==first && !blocked.Task.IsCompleted && status.Visibility==Visibility.Collapsed,
                "reopening during a slow refresh keeps the cached grid");
            var latest=new SystemTray();
            latest.Pinned.Add(new SystemTray.Item { Name="缓存应用",Icon=image,Activate=()=>true });
            latest.Pinned.Add(new SystemTray.Item { Name="缓存应用 2",Icon=image });
            blocked.SetResult(latest);
            for(int i=0;i<200 && !refresh.IsEnabled;i++) await Task.Delay(10);
            Assert(reads==2 && grid.Children.Count==2 && grid.Children[0]==first && ((Button)first).Tag==latest.Pinned[0],
                "one shared refresh updates actions without replacing unchanged buttons");
        }
        finally { blocked.TrySetResult(cached);panel.Close(); }
    }

    static void CheckDockReflections()
    {
        var serializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(DockSettings));
        var initial=new DockSettings().Normalized();
        Assert(!initial.ShowReflection && initial.ReflectionOpacity==50 && initial.ReflectionLength==24,
            "default Dock layouts start without reflections");
        var limits=new DockSettings { ReflectionOpacity=200,ReflectionLength=-10 }.Normalized();
        Assert(limits.ReflectionOpacity==80 && limits.ReflectionLength==10,"reflection preferences stay within the tile");
        Window editor;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
            editor=(Window)System.Windows.Markup.XamlReader.Load(stream);
        var prefs=Preferences.Default();
        prefs.Dock=new DockSettings { Scale=120 };
        var draft=new DockSettingsEditor(editor,prefs,new string[0]);
        var sample=Find<StackPanel>(editor,"DockReflectionSample").Children.OfType<Grid>().First();
        int changes=0;
        draft.Changed+=()=>changes++;
        var toggle=Find<CheckBox>(editor,"DockReflection");
        toggle.IsChecked=true;
        var enabled=draft.Settings;
        Find<Slider>(editor,"DockReflectionOpacity").Value=65;
        var stronger=draft.Settings;
        Find<Slider>(editor,"DockReflectionLength").Value=30;
        var updated=draft.Settings;
        Assert(changes==3 && !enabled.Matches(prefs.Dock.Normalized()) && !stronger.Matches(enabled) &&
            !updated.Matches(stronger) && !prefs.Dock.ShowReflection,"reflection preview does not mutate saved settings");
        Assert(sample.Children.OfType<DockReflection>().Single().Opacity==0.65 &&
            updated.ShowReflection && updated.ReflectionLength==30 && updated.Scale==120,"reflection sample tracks both sliders");
        using(var buffer=new MemoryStream())
        {
            serializer.WriteObject(buffer,updated);
            buffer.Position=0;
            Assert(updated.Matches(((DockSettings)serializer.ReadObject(buffer)).Normalized()),"reflection settings round trip");
        }
        var slot=new Grid { Width=43,Height=59 };
        var art=new Image { Width=41,Height=41,Source=BuiltInIcon.All[0].Image,Margin=new Thickness(0,1,0,0) };
        slot.Children.Add(art);
        var motion=new DockIconMotion(new Button { Content=slot },slot,art,null);
        motion.SetReflection(updated);
        motion.SetReflection(stronger);
        var mirror=slot.Children.OfType<DockReflection>().Single();
        Assert(!mirror.IsHitTestVisible && ((VisualBrush)mirror.Background).Visual==art && mirror.OpacityMask!=null &&
            mirror.Height==10 && mirror.Margin.Top+mirror.Height<=slot.Height,"one fading reflection fits under the artwork");
        motion.Target(1.5,3,-2);
        motion.Step(0,true);
        Assert(mirror.RenderTransform.Value.M11==1.5 && mirror.RenderTransform.Value.OffsetY==-2,
            "hover zoom and lift are shared by the reflection");
        Find<Button>(editor,"DockResetStyle").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        motion.SetReflection(draft.Settings);
        Assert(!draft.Settings.ShowReflection && !sample.Children.OfType<DockReflection>().Any() &&
            !slot.Children.Contains(mirror) && art.Margin==new Thickness(0,1,0,0),"reset restores original Dock and preview");
        editor.Close();
    }

    static async Task CheckWindowsControls()
    {
        CheckDockReflections();
        await CheckQuickPanel();
        CheckTaskbarMask();
        await CheckTrayAutomation();
        Window editor;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
            editor=(Window)System.Windows.Markup.XamlReader.Load(stream);
        var toggle=Find<CheckBox>(editor,"HideWindowsTaskbar");
        var prefs=Preferences.Default();
        Assert(!prefs.HideWindowsTaskbar,"existing libraries do not opt into complete hiding");
        var writes=new List<bool>();
        toggle.IsChecked=true;
        Assert(WindowsTaskbar.Save(false,false,writes.Add,()=>true) && writes.Count==0,"editing or saving unrelated settings leaves taskbars untouched");
        Assert(!WindowsTaskbar.Save(false,true,writes.Add,()=>false) && writes.SequenceEqual(new[]{true,false}),
            "failed library save restores the taskbar");
        bool saved=false,refused=false;
        try { WindowsTaskbar.Save(false,true,hide=>{throw new InvalidOperationException();},()=>saved=true); }
        catch(InvalidOperationException) { refused=true; }
        Assert(refused && !saved,"taskbar helper failure stops the settings commit");
        var store=new LibraryStore(Path.Combine(root,"taskbar-"+Guid.NewGuid().ToString("N")));
        var library=store.Load();
        library.Settings.HideWindowsTaskbar=toggle.IsChecked==true;
        store.Save(library);
        Assert(store.Load().Settings.HideWindowsTaskbar,"complete taskbar hiding persists between launches");
        Assert(SystemTray.IsChevron("SystemTray.ChevronIconView","") && SystemTray.IsChevron("","显示隐藏的图标") &&
            !SystemTray.IsChevron("SystemTray.NotifyIconView","Show hidden icons"),"tray overflow is distinguished from an app");
        Assert(SystemTray.IsShellControl("SystemTray.AccentButton","电源 电池状态") &&
            SystemTray.IsShellControl("SystemTray.NormalButton","任务栏输入指示 中文模式") &&
            SystemTray.IsShellControl("SystemTray.NormalButton","任务栏输入指示 简体中文(中国大陆)") &&
            SystemTray.IsShellControl("SystemTray.AccentButton","网络 已连接") &&
            SystemTray.IsShellControl("SystemTray.OmniButtonCenter","音量 扬声器"),
            "tray excludes power, both input indicators, network and volume");
        Assert(!SystemTray.IsShellControl("SystemTray.NotifyIconView","任务栏输入指示 中文模式") &&
            !SystemTray.IsShellControl("SystemTray.NormalButton","网易云音乐") &&
            !SystemTray.IsShellControl("SystemTray.NotifyIconView","音量调节") &&
            !SystemTray.IsShellControl("Button","电脑管家"),
            "similar names and missing artwork do not hide applications");
        var draft=new DockSettingsEditor(editor,prefs,new string[0]);
        CheckDockControlVisibility(editor,draft);
        var show=Find<CheckBox>(editor,"ShowQuickSettings");
        int previews=0;
        draft.Changed+=()=>previews++;
        Assert(show.IsChecked==true && !draft.Settings.HideQuickSettings,"quick settings are available by default");
        show.IsChecked=false;
        Assert(previews==1 && draft.Settings.HideQuickSettings && draft.Pins.Count==0,"quick settings preview is independent of saved pins");
        var showTray=Find<CheckBox>(editor,"ShowSystemTray");
        Assert(showTray.IsChecked==true && !draft.Settings.HideSystemTray,"tray is enabled independently of quick settings");
        showTray.IsChecked=false;
        Assert(previews==2 && draft.Settings.HideSystemTray,"tray visibility has a live preview");
        var openApps=Find<CheckBox>(editor,"DockOpenApps");
        Assert(openApps.IsChecked==true,"the running apps control is enabled by default");
        openApps.IsChecked=false;
        Assert(previews==3 && draft.Settings.HideOpenApps,"running-app visibility updates immediately");
        var serializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(DockSettings));
        using(var buffer=new MemoryStream())
        {
            serializer.WriteObject(buffer,draft.Settings);
            buffer.Position=0;
            var restored=((DockSettings)serializer.ReadObject(buffer)).Normalized();
            Assert(restored.HideQuickSettings && restored.HideSystemTray && restored.HideOpenApps,
                "system button visibility survives reopening");
        }
        editor.Close();
        var destinations=new List<string>();
        List<string> reordered=null;
        int opened=0;
        var merged=new SystemTray();
        var live=new SystemTray();
        merged.Pinned.Add(new SystemTray.Item {Name="示例\n离线",Icon=CustomIcons.Read(BuiltInIcon.All[0].Png)});
        live.Pinned.Add(new SystemTray.Item {Name="示例\n在线",Activate=()=>true});
        merged.Merge(live);
        Assert(merged.Pinned.Count==1 && merged.Pinned[0].Name.EndsWith("在线") && merged.Pinned[0].Icon!=null && merged.Pinned[0].Activate(),
            "live tooltip and action update the cached icon without a duplicate");
        var tray=new SystemTray();
        var tiny=BitmapSource.Create(16,16,96,96,PixelFormats.Bgra32,null,new byte[16*16*4],64);
        tiny.Freeze();
        BitmapSource sharp;
        using(var current=Process.GetCurrentProcess())
            sharp=await Task.Run(()=>DockWindows.TrayIcon((uint)current.Id,tiny));
        Assert(sharp.PixelWidth==64 && sharp.PixelHeight==64 && sharp.IsFrozen,
            "a small cached icon is replaced with the running executable's 64px resource");
        Assert(DockWindows.TrayIcon(0,tiny)==tiny && DockWindows.TrayIcon(0,sharp)==sharp,
            "an unavailable process retains the snapshot and a high-resolution snapshot is preserved");
        tray.Pinned.Add(new SystemTray.Item { Name="常驻测试",Icon=sharp,Activate=()=>{Interlocked.Increment(ref opened);return true;} });
        using(var animations=new DockWindowAnimations())
        using(var dock=new DesktopDock((entry,notice)=>{},(entry,index)=>{},order=>reordered=order,animations,root,destinations.Add,()=>destinations.Add("dock"),()=>tray))
        {
            var style=new DockSettings {DisableGenie=true};
            var window=(Window)typeof(DesktopDock).GetField("window",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dock);
            dock.Apply(new AppEntry[0],Colors.SkyBlue,style);
            window.UpdateLayout();
            var tiles=FindVisual<StackPanel>(window,"DockItems");
            var trayButton=(Button)tiles.Children[0];
            Assert(trayButton.Name=="DockSystemTray" && trayButton.IsVisible,"tray is immediately before quick settings");
            Assert(dock.TrayPanel!=null && !dock.TrayPanel.IsOpen,"Dock prepares the tray while it is closed");
            trayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var panel=dock.TrayPanel;
            var grid=(WrapPanel)panel.Card.FindName("Icons");
            for(int i=0;i<100 && grid.Children.Count==0;i++) await Task.Delay(10);
            Assert(panel.IsOpen && grid.Children.Count==1 && trayButton.ContextMenu==null,"click displays a custom Qige popup without native overflow");
            Assert(FindVisual<Border>(window,"DockTraySide")==null && FindVisual<Border>(window,"DockOpenSide")==null &&
                tiles.Children.Count==3 && tiles.Children[2]==dock.OpenApps.Anchor,
                "running apps share one final tile inside the Dock");
            var quick=(Button)tiles.Children[1];
            Assert(quick.Name=="DockQuickSettings" && quick.IsVisible,"the system shortcut works without any app pins");
            var refresh=(Button)panel.Card.FindName("Refresh");
            var artwork=(Image)((Button)grid.Children[0]).Content;
            Assert(artwork.Source==sharp && artwork.Width==28 && artwork.SnapsToDevicePixels,
                "the sharp tray icon retains its original layout size and snaps to pixels");
            panel.ObserveOutside(IntPtr.Zero,null);
            panel.ObserveOutside(IntPtr.Zero,refresh.PointToScreen(new Point(12,12)));
            panel.ObserveOutside(IntPtr.Zero,trayButton.PointToScreen(new Point(25,30)));
            Assert(panel.IsOpen,"hover, inside presses and the toggle's own press do not prematurely dismiss the tray");
            panel.ObserveOutside(IntPtr.Zero,quick.PointToScreen(new Point(25,30)));
            Assert(!panel.IsOpen && opened==0,"an outside press dismisses the tray without running an app");
            await Task.Delay(180);
            trayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && grid.Children.Count==0;i++) await Task.Delay(10);
            panel.ObserveOutside(new IntPtr(-1),null);
            Assert(!panel.IsOpen,"switching the foreground window dismisses the tray even without capture");
            await Task.Delay(180);
            trayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && grid.Children.Count==0;i++) await Task.Delay(10);
            for(int i=0;i<9;i++) tray.Pinned.Add(new SystemTray.Item { Name="示例 "+i,Icon=CustomIcons.Read(BuiltInIcon.All[i%BuiltInIcon.All.Count()].Png) });
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && !refresh.IsEnabled;i++) await Task.Delay(10);
            panel.Card.UpdateLayout();
            Assert(grid.Children.Count==10 && grid.ActualHeight<=105 && opened==0,"refresh lays out five icons per row and never launches apps");
            Render(panel.Card,"tray-grid");
            for(int i=0;i<15;i++) tray.Pinned.Add(new SystemTray.Item {Name="托盘 "+i});
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && !refresh.IsEnabled;i++) await Task.Delay(10);
            panel.Card.UpdateLayout();
            Assert(grid.Children.Count==25 && Math.Abs(grid.ActualHeight-260)<1 && panel.Card.ActualHeight<300,
                "large trays retain five columns and scroll beyond the fourth row");
            Render(panel.Card,"tray-scroll");
            var action=grid.Children.OfType<Button>().Single(x=>AutomationProperties.GetName(x)=="常驻测试");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && panel.IsOpen;i++) await Task.Delay(10);
            Assert(opened==1 && !panel.IsOpen,"clicking an app closes only the custom tray and runs its action once");
            await Task.Delay(180);
            trayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && grid.Children.Count==0;i++) await Task.Delay(10);
            await CheckTrayActions(panel);
            await Task.Delay(180);
            tray.Pinned.Clear();
            tray.Pinned.Add(new SystemTray.Item {Name="低分辨率",Icon=tiny});
            trayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && !refresh.IsEnabled;i++) await Task.Delay(10);
            var smallImage=(Image)((Button)grid.Children[0]).Content;
            Assert(smallImage.Width*PresentationSource.FromVisual(panel.Card).CompositionTarget.TransformToDevice.M11<=16.01,
                "a fallback bitmap is not enlarged beyond its native physical pixel size");
            panel.ObserveOutside(IntPtr.Zero,panel.Card.PointToScreen(new Point(-6,20)));
            await Task.Delay(180);
            tray.Pinned.Clear();
            trayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for(int i=0;i<100 && !refresh.IsEnabled;i++) await Task.Delay(10);
            Assert(panel.IsOpen && grid.Children.Count==0 && ((TextBlock)panel.Card.FindName("Status")).Text=="暂无托盘应用","empty tray has a readable state");
            ((Button)panel.Card.FindName("Settings")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!panel.IsOpen && destinations.Last()=="dock","custom gear opens Dock settings");
            await Task.Delay(180);
            var paused=new TaskCompletionSource<SystemTray>();
            var delayedPanel=new DockTrayPanel(trayButton,()=>paused.Task.Result,null,()=>{});
            delayedPanel.Toggle();
            await Task.Delay(50);
            delayedPanel.ObserveOutside(IntPtr.Zero,delayedPanel.Card.PointToScreen(new Point(-4,-4)));
            paused.SetResult(tray);
            await Task.Delay(180);
            Assert(!delayedPanel.IsOpen,"a late tray response cannot reopen the popup after clicking elsewhere");
            await CheckInstantTray(trayButton,sharp);
            await CheckTrayExit(trayButton);
            await CheckDockRunningGrid(trayButton);
            var pins=new[]{new AppEntry { Name="测试",Target="example.exe",IconPng=BuiltInIcon.All[0].Png }};
            dock.Apply(pins,Colors.SkyBlue,style);
            window.UpdateLayout();
            var runningPanel=dock.OpenApps;
            Assert(tiles.Children.Count==4 && ((Button)tiles.Children[2]).Name=="DockQuickSettings" &&
                tiles.Children[3]==runningPanel.Anchor && animations.Icons.ContainsKey(pins[0].Target),
                "the running button stays after quick settings when apps are pinned");
            await CheckDockLift(window,tiles,runningPanel);
            style.HideOpenApps=true;
            dock.Apply(pins,Colors.SkyBlue,style);
            Assert(!runningPanel.IsOpen && dock.OpenApps==null && tiles.Children.Count==3 && animations.Icons.Count==1,
                "hiding running apps releases the open popup and preserves the other controls");
            Render((Grid)window.Content,"dock-system-controls");
            style.HideQuickSettings=true;
            dock.Apply(pins,Colors.SkyBlue,style);
            Assert(tiles.Children.Count==2 && ((Button)tiles.Children[1]).Name=="DockSystemTray","tray works with quick settings switched off");
            style.HideSystemTray=true;
            dock.Apply(pins,Colors.SkyBlue,style);
            Assert(tiles.Children.Count==1 && dock.TrayPanel==null && AutomationProperties.GetName(tiles.Children[0])=="测试",
                "hiding system controls releases the tray and keeps the pin");
            style.HideQuickSettings=false;
            dock.Apply(pins,Colors.SkyBlue,style);
            Assert(tiles.Children.Count==2,"showing the shortcut again does not duplicate a tile");
            style.HideSystemTray=false;
            var second=new AppEntry { Name="第二个",Target="two.exe",IconPng=BuiltInIcon.All[0].Png };
            dock.Apply(new[]{pins[0],second},Colors.SkyBlue,style);
            window.UpdateLayout();
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            typeof(DesktopDock).GetField("dragSource",flags).SetValue(dock,0);
            typeof(DesktopDock).GetField("dragging",flags).SetValue(dock,true);
            var last=((Button)tiles.Children[2]).TranslatePoint(new Point(25,30),(Grid)window.Content);
            typeof(DesktopDock).GetMethod("FinishPinDrag",flags).Invoke(dock,new object[]{last});
            Assert(reordered!=null && reordered.SequenceEqual(new[]{second.Target,pins[0].Target}),
                "dropping a pin on system tray moves it to the last app slot only");
        }
    }
    static async Task CheckDesktopDock()
    {
        await CheckWindowsControls();
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var materialSerializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(DockSettings));
        Assert(new DockSettings().Normalized().Material==DockMaterial.Clear,
            "the default Dock uses a transparent background");
        using(var explicitGlass=new MemoryStream())
        {
            materialSerializer.WriteObject(explicitGlass,new DockSettings { Material=DockMaterial.Glass });
            explicitGlass.Position=0;
            Assert(((DockSettings)materialSerializer.ReadObject(explicitGlass)).Material==DockMaterial.Glass,
                "explicitly selected glass remains available after saving and reopening");
        }
        string folder=Path.Combine(root,"dock-"+Guid.NewGuid().ToString("N"));
        var spring60=new DockSpring(1);
        var spring120=new DockSpring(1);
        for(int frame=0;frame<12;frame++)spring60.Advance(1.52,1.0/60,38,0.97,0.001);
        for(int frame=0;frame<24;frame++)spring120.Advance(1.52,1.0/120,38,0.97,0.001);
        var wave=DockHoverStyle.Wave;
        Assert(Math.Abs(spring60.Value-spring120.Value)<0.001 && DockHover.Influence(wave,0)==1 &&
            DockHover.Influence(wave,.5)>DockHover.Influence(wave,1) && DockHover.Influence(wave,3)==0,
            "Dock magnification follows pointer distance and its spring is independent of display frame rate");
        var store=new LibraryStore(folder);
        var data=store.Load();
        var first=new AppEntry { Name="工作台", Target=Path.Combine(dir,"QigeMarker.exe"), Category="测试",
            KeepOnPanel=true, IconPng=BuiltInIcon.All[0].Png, LastOpenedUtcTicks=2 };
        var second=new AppEntry { Name="图像工具", Target=Path.Combine(dir,"PortableStudio.exe"), Category="测试",
            KeepOnPanel=true, IconPng=BuiltInIcon.All[1].Png, LastOpenedUtcTicks=1 };
        data.Settings.Dock=new DockSettings {HideQuickSettings=true,HideSystemTray=true,HideOpenApps=true};
        Assert(DockItemOrder.ReorderPins(new List<string>{first.Target,"missing",second.Target},
            new List<string>{second.Target,first.Target}).SequenceEqual(new[]{second.Target,"missing",first.Target}),
            "reordering visible pins preserves unavailable apps");
        data.Entries.AddRange(new[]{first,second});
        store.Save(data);
        using (var launcher=new Launcher(folder))
        {
            launcher.StartDock();
            var tray=LauncherTray(launcher);
            Func<bool> hasExpectedTrayMenu=()=>tray.Visible && tray.Handle!=IntPtr.Zero && CheckTrayMenu();
            Assert(hasExpectedTrayMenu(),"the tray menu offers only open, settings and exit");
            Assert(store.Load().Settings.DockPins.SequenceEqual(new[]{first.Target,second.Target}),
                "the first Dock launch offers existing collected apps in usage order");
            var pin=typeof(Launcher).GetMethod("PinDock",members);
            pin.Invoke(launcher,new object[]{first});
            pin.Invoke(launcher,new object[]{second});
            var window=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="启格 Dock");
            window.UpdateLayout();
            var tiles=FindVisual<StackPanel>(window,"DockItems");
            Assert(window.IsVisible && !window.ShowInTaskbar && tiles.Children.OfType<Button>().Count()==2 &&
                tiles.Children.Count==2 &&
                store.Load().Settings.DockPins.SequenceEqual(new[]{first.Target,second.Target}),
                "the desktop Dock displays and persists its pins independently from the launcher panel");
            var dock=(DesktopDock)typeof(Launcher).GetField("dock",members).GetValue(launcher);
            Assert(dock.CanTrimWorkingSet(window)==(!window.IsMouseOver && !window.IsKeyboardFocusWithin && !window.IsMouseCaptureWithin),
                "a passive desktop Dock permits idle cleanup");
            var dragField=typeof(DesktopDock).GetField("dragSource",members);
            dragField.SetValue(dock,0);
            Assert(!dock.CanTrimWorkingSet(window),"an in-progress Dock interaction prevents a working set trim");
            dragField.SetValue(dock,-1);
            using (var process=Process.GetCurrentProcess())
            {
                var lookup=typeof(DockWindows).GetMethod("ReadEntry",BindingFlags.NonPublic|BindingFlags.Static);
                object[] lookupArgs={(uint)process.Id,null,null,null,null};
                var entry=(AppEntry)lookup.Invoke(null,lookupArgs);
                var previous=new DockApplication { Entry=entry, Window=new IslandNotice {
                    TargetProcess=(uint)process.Id, TargetProcessStarted=(DateTime)lookupArgs[2] } };
                lookupArgs[1]=new List<DockApplication>{previous};
                Assert(entry!=null && String.Equals(entry.Target,process.MainModule.FileName,StringComparison.OrdinalIgnoreCase) &&
                    previous.Window.TargetProcessStarted==process.StartTime && ReferenceEquals(entry,lookup.Invoke(null,lookupArgs)),
                    "Dock refresh reuses metadata for the same running executable");
                previous.Window.TargetProcessStarted=process.StartTime.AddSeconds(-1);
                Assert(!ReferenceEquals(entry,lookup.Invoke(null,lookupArgs)),"Dock refresh rejects stale data when a process ID is reused");
            }
            var layout=(Grid)window.Content;
            var firstButton=(Button)tiles.Children[0];
            var secondButton=(Button)tiles.Children[1];
            var tileSurface=FindVisual<Border>(firstButton,"Surface");
            Assert(((SolidColorBrush)tileSurface.Background).Color.A==0 &&
                !firstButton.Template.Triggers.OfType<Trigger>().Any(trigger=>
                    (trigger.Property==UIElement.IsMouseOverProperty || trigger.Property==ButtonBase.IsPressedProperty) &&
                    trigger.Setters.OfType<Setter>().Any(setter=>setter.Property==Border.BackgroundProperty)),
                "Dock icons keep a transparent hit area without a hover or pressed background");
            var plate=(Border)typeof(DesktopDock).GetField("surface",members).GetValue(dock);
            var backdrop=(DockBackdrop)typeof(DesktopDock).GetField("backdrop",members).GetValue(dock);
            var edge=(DockGlassEdge)typeof(DesktopDock).GetField("glassEdge",members).GetValue(dock);
            Assert(window.AllowsTransparency && ((SolidColorBrush)window.Background).Color.A==0 &&
                plate.Visibility==Visibility.Visible && ((SolidColorBrush)plate.Background).Color.A==1 &&
                plate.BorderBrush==DesktopDock.ClearOutline && plate.Effect==null && backdrop.Handle==IntPtr.Zero && edge.Source==null,
                "the clear Dock has a continuous hit surface with a glass outline and no blur or shadow");
            var outlineRender=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),(int)Math.Ceiling(window.ActualHeight),96,96,PixelFormats.Pbgra32);
            outlineRender.Render(window);
            var outlineOrigin=plate.TranslatePoint(new Point(0,0),window);
            int outlineLeft=(int)Math.Floor(outlineOrigin.X), outlineTop=(int)Math.Floor(outlineOrigin.Y);
            int outlineMiddleX=(int)Math.Floor(firstButton.TranslatePoint(new Point(firstButton.ActualWidth+1,0),window).X);
            int outlineMiddleY=(int)Math.Floor(outlineOrigin.Y+plate.ActualHeight/2);
            var centerPixel=new byte[4];
            var endPixels=new byte[12];
            var straightPixels=new byte[12];
            outlineRender.CopyPixels(new Int32Rect(outlineMiddleX,outlineMiddleY,1,1),centerPixel,4,0);
            outlineRender.CopyPixels(new Int32Rect(outlineLeft,outlineMiddleY,3,1),endPixels,12,0);
            outlineRender.CopyPixels(new Int32Rect(outlineMiddleX,outlineTop,1,3),straightPixels,4,0);
            byte endAlpha=Math.Max(endPixels[3],Math.Max(endPixels[7],endPixels[11]));
            byte straightAlpha=Math.Max(straightPixels[3],Math.Max(straightPixels[7],straightPixels[11]));
            Assert(centerPixel[3]==1 && endAlpha>80 && straightAlpha>0 && endAlpha>straightAlpha,
                "the rendered glass outline has bright rounded ends, subtle straight sides and a clear interior");
            var scanline=new byte[(int)plate.ActualWidth*4];
            outlineRender.CopyPixels(new Int32Rect(outlineLeft,outlineMiddleY,scanline.Length/4,1),scanline,scanline.Length,0);
            Assert(Enumerable.Range(3,scanline.Length/4-6).All(x=>scanline[4*x+3]!=0),
                "continuous horizontal motion cannot fall through the layered Dock between icons");
            outlineRender.CopyPixels(new Int32Rect(outlineMiddleX,outlineTop-5,1,1),centerPixel,4,0);
            Assert(centerPixel[3]==0,"unused headroom above the Dock still passes clicks to the desktop");
            var pinnedArtwork=FindVisual<Grid>(firstButton,"DockArtwork");
            double restPlateWidth=plate.ActualWidth, restingWindowWidth=window.ActualWidth;
            Assert(Math.Abs(pinnedArtwork.TranslatePoint(new Point(0,pinnedArtwork.ActualHeight/2),plate).Y-plate.ActualHeight/2)<1,
                "Dock icon artwork is vertically centered on the plate");
            Assert(layout.ContextMenu==null && firstButton.ContextMenu==null && secondButton.ContextMenu==null &&
                layout.Children.OfType<StackPanel>().Single().Children.Count==1,
                "the Dock contains only application icons with no launcher or settings menus");
            var cover=new Window { Title="Dock transition fixture",Width=300,Height=130,Left=window.Left,Top=window.Top,
                WindowStartupLocation=WindowStartupLocation.Manual,ShowActivated=false };
            try
            {
                cover.Show();
                var coverHandle=new WindowInteropHelper(cover).Handle;
                var dockHandle=new WindowInteropHelper(window).Handle;
                SetWindowPos(coverHandle,IntPtr.Zero,0,0,0,0,0x13);
                SetWindowPos(dockHandle,IntPtr.Zero,0,0,0,0,0x13);
                Assert(window.IsVisible && !window.Topmost && IsAbove(coverHandle,dockHandle),
                    "an ordinary overlapping window stays above the Dock even when the Dock receives a request to move forward");
                CheckDockDestinations(window,coverHandle,pinnedArtwork.Children.OfType<Image>().Single());
            }
            finally { cover.Close(); }
            await CheckDockHover(dock,firstButton,secondButton,pinnedArtwork,plate);
            Assert(plate.ActualWidth>restPlateWidth+10 && Math.Abs(window.ActualWidth-restingWindowWidth)<1 &&
                plate.Visibility==Visibility.Visible && ((SolidColorBrush)plate.Background).Color.A==1 &&
                plate.BorderBrush==DesktopDock.ClearOutline && edge.Source==null && backdrop.Handle==IntPtr.Zero,
                "the outline follows magnification without filling the transparent Dock or blurring the desktop");
            var hitPoint=firstButton.TranslatePoint(new Point(firstButton.ActualWidth+3,firstButton.ActualHeight/2),window);
            var hit=window.InputHitTest(hitPoint) as DependencyObject;
            Assert(hit!=null && firstButton.IsAncestorOf(hit),
                "the spacing next to an enlarged icon belongs to its moving button");
            var nameTip=(ToolTip)firstButton.ToolTip;
            try
            {
                nameTip.IsOpen=true;
                await Task.Delay(100);
                nameTip.UpdateLayout();
                var label=(TextBlock)nameTip.Content;
                var tipSurface=FindVisual<Border>(nameTip,"DockNameTipSurface");
                var tipCenter=nameTip.PointToScreen(new Point(nameTip.ActualWidth/2,nameTip.ActualHeight));
                var artworkCenter=pinnedArtwork.PointToScreen(new Point(pinnedArtwork.ActualWidth/2,0));
                Assert(label.Text==first.Name && ((TextBlock)((ToolTip)secondButton.ToolTip).Content).Text==second.Name &&
                    ((SolidColorBrush)tipSurface.Background).Color.R>235 && label.FontWeight==FontWeights.Normal,
                    "Dock hover labels display the respective app names on a light background");
                Assert(Math.Abs(tipCenter.X-artworkCenter.X)<3 && tipCenter.Y<artworkCenter.Y-3,
                    "the Dock hover label is horizontally centered above the enlarged artwork");
                var oldNeighbor=((ScaleTransform)secondButton.Tag).ScaleX;
                var pointer=firstButton.TranslatePoint(new Point(firstButton.ActualWidth*0.95,0),tiles).X;
                typeof(DesktopDock).GetMethod("MoveHover",members).Invoke(dock,new object[]{pointer});
                await Task.Delay(170);
                Assert(((ScaleTransform)secondButton.Tag).ScaleX>oldNeighbor+0.035,
                    "moving within one Dock tile continuously changes neighboring icon scale");
                tipCenter=nameTip.PointToScreen(new Point(nameTip.ActualWidth/2,nameTip.ActualHeight));
                artworkCenter=pinnedArtwork.PointToScreen(new Point(pinnedArtwork.ActualWidth/2,0));
                Assert(Math.Abs(tipCenter.X-artworkCenter.X)<3 && tipCenter.Y<artworkCenter.Y-3,
                    "the name label follows its sliding and enlarging Dock icon");
                Assert(Math.Abs(firstButton.PointToScreen(new Point(firstButton.ActualWidth/2,0)).X-artworkCenter.X)<2,
                    "the Dock hit target moves horizontally with its visible icon");
            }
            finally { nameTip.IsOpen=false; }
            Render(window,"desktop-dock-hover");
            typeof(DesktopDock).GetMethod("SetHover",members).Invoke(dock,new object[]{null});

            var start=firstButton.TranslatePoint(new Point(14,25),layout);
            var destination=secondButton.TranslatePoint(new Point(49,25),layout);
            Action<Button,Point> press=(button,point)=>{
                button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
                    { RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent });
                typeof(DesktopDock).GetField("dragStart",members).SetValue(dock,point);
                typeof(DesktopDock).GetField("grabOffset",members).SetValue(dock,
                    point.X-button.TranslatePoint(new Point(button.ActualWidth/2,0),layout).X);
            };
            Func<Point,bool> drag=point=>(bool)typeof(DesktopDock).GetMethod("TrackPinDrag",members).Invoke(dock,new object[]{point});
            Func<Point,bool> drop=point=>(bool)typeof(DesktopDock).GetMethod("FinishPinDrag",members).Invoke(dock,new object[]{point});
            press(firstButton,start);
            Assert(!drag(start) && !drop(start),"a click without dragging is left to the original Dock button");
            window.Activate();
            press(firstButton,start);
            Assert(drag(destination) && drop(destination) &&
                store.Load().Settings.DockPins.SequenceEqual(new[]{second.Target,first.Target}),
                "dragging across the Dock persists the drop order");
            var editPin=typeof(Launcher).GetMethod("EditDockPin",members);
            editPin.Invoke(launcher,new object[]{second.Target,1});
            Assert(store.Load().Settings.DockPins.SequenceEqual(new[]{first.Target,second.Target}),
                "the Dock can reorder its pinned apps");
            await Task.Delay(150);
            Render(window,"desktop-dock");
            editPin.Invoke(launcher,new object[]{second.Target,0});
            var unpinned=store.Load();
            Assert(unpinned.Settings.DockPins.SequenceEqual(new[]{first.Target}) && unpinned.Entries.Count==2,
                "unpinning an app from the Dock keeps it in the collection");
            var runningField=typeof(DesktopDock).GetField("running",members);
            var originalRunning=(List<DockApplication>)runningField.GetValue(dock);
            Action<List<DockApplication>> showRunning=apps=>{
                runningField.SetValue(dock,apps);
                typeof(DesktopDock).GetMethod("UpdateRunningMarks",members).Invoke(dock,null);
                window.UpdateLayout();
            };
            Func<FrameworkElement,Point> center=element=>element.TranslatePoint(new Point(element.ActualWidth/2,28),layout);
            Func<Button,System.Windows.Shapes.Ellipse> markFor=button=>((Grid)button.Content).Children
                .OfType<System.Windows.Shapes.Ellipse>().SingleOrDefault();
            var savedTile=(Button)tiles.Children[0];
            var secondRunning=new DockApplication{Entry=second,Window=new IslandNotice()};
            showRunning(new List<DockApplication>{secondRunning});
            Assert(tiles.Children.Count==1 && tiles.Children[0]==savedTile && markFor(savedTile)==null &&
                dock.OpenApps==null,"opening an unpinned app respects the hidden running button and keeps the pin in place");
            pin.Invoke(launcher,new object[]{second});
            window.UpdateLayout();
            Assert(tiles.Children.Count==2 && markFor((Button)tiles.Children[1])!=null,
                "pinning an already open app immediately lights its own icon");
            var livePin=(Button)tiles.Children[1];
            showRunning(new List<DockApplication>());
            Assert(tiles.Children[1]==livePin && markFor(livePin)==null && AutomationProperties.GetItemStatus(livePin)=="已固定",
                "closing an app clears its green dot without rebuilding its icon");
            var trailingPin=(Button)tiles.Children[1];
            destination=center((Button)tiles.Children[0]);
            destination.X-=60;
            press(trailingPin,center(trailingPin));
            Assert(drag(destination) && drop(destination) &&
                store.Load().Settings.DockPins.SequenceEqual(new[]{first.Target,second.Target}),
                "releasing a pin in the transparent margin outside the Dock cancels instead of reordering or removing it");
            editPin.Invoke(launcher,new object[]{second.Target,0});
            editPin.Invoke(launcher,new object[]{first.Target,0});
            showRunning(new List<DockApplication>{secondRunning});
            Assert(tiles.Children.Count==0 && !plate.IsVisible,"an empty pin list stays empty when other apps open");
            var packaged=new AppEntry {Name="Store app", Target=AppEntry.ShellPrefix+"Vendor.Product_123!App"};
            var processApp=new DockApplication { Entry=second,Window=new IslandNotice(),ShellTarget=packaged.Target };
            dock.Apply(new[]{packaged},Colors.Crimson,data.Settings.Dock);
            showRunning(new List<DockApplication>{processApp});
            var packageMark=markFor((Button)tiles.Children[0]);
            Assert(tiles.Children.Count==1 && packageMark!=null && ((SolidColorBrush)packageMark.Fill).Color.G>180 &&
                !processApp.Matches(packaged.Target+"2"),"a Windows app ID maps its process onto the existing pin regardless of accent");
            pin.Invoke(launcher,new object[]{first});
            showRunning(originalRunning);
            using (var fixture=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--dock-window "+Process.GetCurrentProcess().Id)
                { UseShellExecute=false, CreateNoWindow=true }))
            {
                try
                {
                    string label=AppEntry.FromFile(Assembly.GetExecutingAssembly().Location,"").Name;
                    Func<Button,bool> isFixture=button=>{
                        var image=FindVisual<Grid>((Grid)button.Content,"DockArtwork").Children.OfType<Image>().Single();
                        return ((AppEntry)image.Tag).Target==Assembly.GetExecutingAssembly().Location;
                    };
                    for (int attempt=0;attempt<70 && !((List<DockApplication>)runningField.GetValue(dock))
                        .Any(item=>item.Window.TargetProcess==fixture.Id);attempt++) await Task.Delay(60);
                    fixture.Refresh();
                    var handle=fixture.MainWindowHandle;
                    Assert(handle!=IntPtr.Zero && IsIconic(handle) && tiles.Children.Count==1 &&
                        !tiles.Children.OfType<Button>().Any(isFixture),"a minimized unpinned app is not appended to the Dock");
                    pin.Invoke(launcher,new object[]{AppEntry.FromFile(Assembly.GetExecutingAssembly().Location,"")});
                    window.UpdateLayout();
                    var tile=tiles.Children.OfType<Button>().Single(isFixture);
                    var executable=Assembly.GetExecutingAssembly().Location;
                    var targetWindow=DockWindows.PreviewTarget(handle,executable);
                    Assert(targetWindow!=null && targetWindow.TargetProcess==fixture.Id &&
                        targetWindow.TargetWindow==handle && targetWindow.Title=="Dock window fixture" &&
                        DockWindows.PreviewTarget(handle,executable+".other")==null,
                        "Dock window previews resolve a minimized window by owner and path");
                    Assert(DockWindowPreview.Show(tile,executable,new[]{IntPtr.Zero},null,
                        notice=>{throw new Exception("Unexpected preview selection");},()=>{})==null,
                        "no valid window leaves the normal tooltip available");
                    IslandNotice previewSelection=null;
                    int dismissals=0;
                    var singlePreview=DockWindowPreview.Show(tile,executable,new[]{handle,handle,IntPtr.Zero},null,
                        notice=>previewSelection=notice,()=>dismissals++);
                    Assert(singlePreview!=null,"one valid minimized window gets a preview");
                    try
                    {
                        var strip=(StackPanel)((Border)singlePreview.Surface).Child;
                        var cards=(StackPanel)strip.Children.Cast<UIElement>().Single();
                        var card=cards.Children.OfType<Button>().Single();
                        Assert(((IslandNotice)card.Tag).TargetWindow==handle && AutomationProperties.GetName(card)==targetWindow.Title,
                            "duplicate and invalid handles leave one titled preview without paging arrows");
                        singlePreview.Surface.UpdateLayout();
                        var closeWindow=FindVisual<Button>(card,"CloseWindow");
                        Assert(closeWindow!=null && AutomationProperties.GetName(closeWindow)=="关闭当前窗口 · "+targetWindow.Title &&
                            closeWindow.IsVisible==(card.IsMouseOver || card.IsKeyboardFocusWithin),
                            "each thumbnail reveals its own close control on hover or keyboard focus");
                        Func<IslandNotice[],string[]> labels=group=>DockWindowPreview.WindowMenu(group,targetWindow)
                            .Items.Cast<MenuItem>().Select(item=>(string)item.Header).ToArray();
                        Assert(labels(new[]{targetWindow}).SequenceEqual(new[]{"关闭当前窗口"}) &&
                            labels(new[]{targetWindow,new IslandNotice()}).SequenceEqual(new[]{"关闭当前窗口","关闭其他窗口","关闭全部窗口"}),
                            "Dock menus only offer window actions, with group actions for multiple windows");
                        card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert(previewSelection!=null && previewSelection.TargetWindow==handle && dismissals==1,
                            "clicking a single preview selects its window and dismisses the popup");
                    }
                    finally { singlePreview.Close(); }
                    var runningArtwork=FindVisual<Grid>(tile,"DockArtwork");
                    var iconSlots=tiles.Children.OfType<Button>().ToArray();
                    double pitch=iconSlots[0].ActualWidth+2;
                    Assert(Math.Abs(runningArtwork.TranslatePoint(new Point(0,runningArtwork.ActualHeight/2),plate).Y-plate.ActualHeight/2)<1 &&
                        tiles.Children.Count==2 && Math.Abs(center(iconSlots[1]).X-center(iconSlots[0]).X-pitch)<1,
                        "running pins keep the same spacing and alignment as other pins");
                    Render(window,"dock-pins");
                    var mark=markFor(tile);
                    Assert(mark!=null && mark.Stroke!=null && mark.ActualHeight>=6 && !mark.IsHitTestVisible &&
                        AutomationProperties.GetItemStatus(tile)=="已固定，运行中" && markFor(iconSlots[0])==null,
                        "only the open app has a running indicator while minimized");
                    var dotFill=((SolidColorBrush)mark.Fill).Color;
                    var dotEdge=((SolidColorBrush)mark.Stroke).Color;
                    Assert(dotFill.G>dotFill.R+100 && dotFill.G>dotFill.B+80 && Math.Abs(dotFill.G-dotEdge.G)>90,
                        "the running dot has a green fill and a contrasting rim");
                    var background=window.Background;
                    try
                    {
                        window.Background=new SolidColorBrush(Color.FromRgb(237,242,251));
                        Render(window,"dock-light");
                        window.Background=new SolidColorBrush(Color.FromRgb(19,33,53));
                        Render(window,"dock-dark");
                    }
                    finally
                    {
                        window.Background=background;
                    }
                    start=tile.TranslatePoint(new Point(tile.ActualWidth/2,28),layout);
                    destination=iconSlots[0].TranslatePoint(new Point(iconSlots[0].ActualWidth/2,28),layout);
                    var beforeDrag=store.Load().Settings.DockPins;
                    press(tile,start);
                    Assert(drag(destination) && Math.Abs(center(tile).X-destination.X)<1 &&
                        drop(new Point(destination.X,-20)) && store.Load().Settings.DockPins.SequenceEqual(beforeDrag) && IsIconic(handle),
                        "dragging an active pin outside cancels without activating the app");
                    Func<Button> runningButton=()=>tiles.Children.OfType<Button>().Single(isFixture);
                    await CheckRunningToggle(runningButton,handle,"active pin");
                    tile=runningButton();
                    window.UpdateLayout();
                    start=center(tile);
                    destination=center((Button)tiles.Children[0]);
                    press(tile,start);
                    Assert(drag(destination) && drop(destination),"a running pin can be dragged to the first slot");
                    window.UpdateLayout();
                    var moved=store.Load();
                    tile=tiles.Children.OfType<Button>().First();
                    Assert(AutomationProperties.GetName(tile)==label && markFor(tile)!=null &&
                        moved.Settings.DockPins.SequenceEqual(new[]{Assembly.GetExecutingAssembly().Location,first.Target}) &&
                        moved.Entries.Count(entry=>entry.Target==Assembly.GetExecutingAssembly().Location)==1 &&
                        tiles.Children.OfType<Button>().Count(isFixture)==1 && IsIconic(handle),
                        "the green dot follows the pin without launching or duplicating the app");
                    var newPin=moved.Entries.Single(entry=>entry.Target==Assembly.GetExecutingAssembly().Location);
                    Assert(newPin.AllOnly && newPin.IsNew,"pinning an uncollected Dock app adds it to all apps with a NEW badge");
                    await CheckRunningToggle(runningButton,handle,"reordered pin");
                    editPin.Invoke(launcher,new object[]{Assembly.GetExecutingAssembly().Location,0});
                    await EditDockSettings(launcher,settings=>{
                        Find<Slider>(settings,"DockScale").Value=120;
                        Find<Slider>(settings,"DockOffset").Value=16;
                        Find<ListBox>(settings,"DockMaterial").SelectedIndex=(int)DockMaterial.Solid;
                        Find<ListBox>(settings,"DockAlignment").SelectedIndex=(int)DockAlignment.Left;
                        Find<CheckBox>(settings,"DockMagnify").IsChecked=false;
                        CheckDockBoard(settings,launcher,store,first,second);
                        Render(settings,"settings-dock");
                    });
                    window.UpdateLayout();
                    var configured=store.Load().Settings;
                    Assert(configured.Dock.Scale==120 && configured.Dock.BottomOffset==16 &&
                        configured.Dock.Material==DockMaterial.Solid && configured.Dock.Alignment==DockAlignment.Left &&
                        configured.Dock.DisableMagnification &&
                        configured.DockPins.SequenceEqual(new[]{second.Target,first.Target}),
                        "Dock settings save appearance and pin order together");
                    Assert(tiles.Children.Count==2 && !tiles.Children.OfType<Button>().Any(isFixture) &&
                        ((ScaleTransform)layout.LayoutTransform).ScaleX==1.2 &&
                        Math.Abs(window.Left-SystemParameters.WorkArea.Left)<1 && plate.Visibility==Visibility.Visible,
                        "saving Dock settings updates the live Dock without adding settings controls or unpinned running software");
                    pin.Invoke(launcher,new object[]{AppEntry.FromFile(Assembly.GetExecutingAssembly().Location,"")});
                    // Simulate a window appearing just after the last running-app poll.
                    showRunning(new List<DockApplication>());
                    Assert(IsIconic(handle),"the fixed application fixture has a minimized window");
                    await CheckRunningToggle(runningButton,handle,"pinned with a stale window list");
                    // Constrain the viewport instead of depending on the test machine's display width.
                    var viewport=(ScrollViewer)typeof(DesktopDock).GetField("scroll",members).GetValue(dock);
                    double normalWidth=viewport.MaxWidth;
                    viewport.MaxWidth=105;
                    window.UpdateLayout();
                    var thumb=FindVisual<Border>(viewport,"DockScrollThumb");
                    Assert(viewport.ScrollableWidth>0 && thumb!=null && thumb.IsVisible &&
                        thumb.TranslatePoint(new Point(),plate).Y>=plate.ActualHeight &&
                        Math.Abs(plate.ActualHeight-60)<1,"overflow scrolls on its own rail below the Dock");
                    Render(window,"dock-overflow");
                    var leading=tiles.Children.OfType<Button>().First();
                    start=leading.TranslatePoint(new Point(leading.ActualWidth/2,28),layout);
                    destination=viewport.TranslatePoint(new Point(viewport.ViewportWidth-8,50),layout);
                    press(leading,start);
                    Assert(leading.CaptureMouse() && drag(destination) && layout.IsMouseCaptured,
                        "a Dock drag takes over mouse capture from the pressed button");
                    for (int attempt=0;attempt<30 && viewport.HorizontalOffset<viewport.ScrollableWidth-1;attempt++)
                        await Task.Delay(25);
                    Assert(viewport.HorizontalOffset>0 && drop(destination) && !layout.IsMouseCaptured &&
                        store.Load().Settings.DockPins.SequenceEqual(new[]{first.Target,Assembly.GetExecutingAssembly().Location,second.Target}),
                        "dragging at the edge scrolls to the last slot on a scaled Dock without magnification");
                    viewport.MaxWidth=normalWidth;
                }
                finally
                {
                    if (!fixture.HasExited && (!fixture.CloseMainWindow() || !fixture.WaitForExit(1000))) fixture.Kill();
                }
            }
            await EditDockSettings(launcher,settings=>{
                Click(Find<Button>(settings,"DockResetStyle"));
                Assert(Find<ListBox>(settings,"DockMaterial").SelectedIndex==(int)DockMaterial.Clear &&
                    plate.Visibility==Visibility.Visible && ((SolidColorBrush)plate.Background).Color.A==1 &&
                    plate.BorderBrush==DesktopDock.ClearOutline && backdrop.Handle==IntPtr.Zero && edge.Source==null,
                    "reset immediately previews the outline-only transparent Dock");
                Find<CheckBox>(settings,"ShowDock").IsChecked=false;
            });
            Assert(!window.IsVisible && store.Load().Settings.HideDock,"the desktop Dock can be turned off independently");
            Assert(hasExpectedTrayMenu(),"the tray menu has no Dock shortcut while the Dock is hidden");
            await EditDockSettings(launcher,settings=>Find<CheckBox>(settings,"ShowDock").IsChecked=true);
            Assert(!store.Load().Settings.HideDock && Application.Current.Windows.Cast<Window>().Any(w=>w.Title=="启格 Dock" && w.IsVisible)
                && hasExpectedTrayMenu(),"Dock settings restore the Dock without changing the tray menu");
            var reopened=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="启格 Dock");
            var restoredTiles=FindVisual<StackPanel>(reopened,"DockItems");
            File.WriteAllText(Path.Combine(dir,"opened.ok"),"");
            Click(restoredTiles.Children.OfType<Button>().Single(item=>AutomationProperties.GetName(item)==first.Name));
            await CheckExternalLaunch(dir,"non-running pinned executable");
            var profile=AppEntry.FromFile(Path.Combine(dir,"工具","独立工作区.lnk"),"");
            pin.Invoke(launcher,new object[]{profile});
            File.WriteAllText(Path.Combine(dir,"工具","opened.ok"),"");
            Click(restoredTiles.Children.OfType<Button>().Single(item=>AutomationProperties.GetName(item)==profile.Name));
            await CheckExternalLaunch(Path.Combine(dir,"工具"),"Dock shortcut","--workspace","test");
        }
    }

    static void CheckDockControlVisibility(Window editor,DockSettingsEditor draft)
    {
        var header=Find<StackPanel>(editor,"DockVisibility");
        var tray=Find<CheckBox>(editor,"ShowSystemTray");
        var quick=Find<CheckBox>(editor,"ShowQuickSettings");
        var trayIcon=Find<Viewbox>(editor,"DockTrayPreview");
        var quickIcon=Find<Image>(editor,"DockQuickPreview");
        var running=Find<CheckBox>(editor,"DockOpenApps");
        var runningIcon=Find<Image>(editor,"DockOpenAppsPreview");
        Assert(header.IsAncestorOf(tray) && header.IsAncestorOf(quick) && header.IsAncestorOf(running) &&
            header.IsAncestorOf(Find<CheckBox>(editor,"ShowDock")),
            "Dock visibility switches share the fixed Dock header");
        Assert(trayIcon.Child!=null && quickIcon.Source!=null && runningIcon.Source!=null,"Dock preview uses all three system icons");
        var pins=draft.Pins;
        var serializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(DockSettings));
        var hover=Find<ComboBox>(editor,"DockHoverStyle");
        int previous=hover.SelectedIndex;
        Assert(hover.Items.Count==Enum.GetValues(typeof(DockHoverStyle)).Length &&
            new DockSettings { HoverStyle=(DockHoverStyle)999 }.Normalized().HoverStyle==DockHoverStyle.Wave,
            "all Dock effects are selectable and unknown styles fall back to the wave");
        foreach(DockHoverStyle kind in Enum.GetValues(typeof(DockHoverStyle)))
        {
            hover.SelectedIndex=(int)kind;
            using(var stream=new MemoryStream())
            {
                serializer.WriteObject(stream,draft.Settings);
                stream.Position=0;
                var saved=((DockSettings)serializer.ReadObject(stream)).Normalized();
                Assert(saved.HoverStyle==kind && saved.Matches(draft.Settings) && draft.Pins.SequenceEqual(pins),
                    "Dock hover style persists independently of pins "+kind);
            }
        }
        hover.SelectedIndex=previous;
        for(int mask=0;mask<8;mask++)
        {
            bool showTray=(mask & 1)!=0,showQuick=(mask & 2)!=0,showRunning=(mask & 4)!=0;
            running.IsChecked=showRunning;
            tray.IsChecked=showTray;
            quick.IsChecked=showQuick;
            Assert(trayIcon.Visibility==(showTray ? Visibility.Visible : Visibility.Collapsed) &&
                quickIcon.Visibility==(showQuick ? Visibility.Visible : Visibility.Collapsed) &&
                runningIcon.Visibility==(showRunning ? Visibility.Visible : Visibility.Collapsed) && draft.Pins.SequenceEqual(pins),
                "Dock preview follows all three switches without changing pins "+mask);
            using(var buffer=new MemoryStream())
            {
                serializer.WriteObject(buffer,draft.Settings);
                buffer.Position=0;
                var restored=((DockSettings)serializer.ReadObject(buffer)).Normalized();
                Assert(restored.HideSystemTray==!showTray && restored.HideQuickSettings==!showQuick && restored.HideOpenApps==!showRunning,
                    "Dock preserves all visibility choices "+mask);
            }
        }
    }

    static async Task CheckDockTray()
    {
        var path=Assembly.GetExecutingAssembly().Location;
        using(var fixture=Process.Start(new ProcessStartInfo(path,"--dock-tray "+Process.GetCurrentProcess().Id)
            { UseShellExecute=false,CreateNoWindow=true }))
        {
            IntPtr handle=IntPtr.Zero;
            try
            {
                for(int i=0;i<80 && handle==IntPtr.Zero;i++)
                {
                    await Task.Delay(40);
                    fixture.Refresh();
                    handle=fixture.MainWindowHandle;
                }
                Assert(handle!=IntPtr.Zero && IsIconic(handle) && DockWindows.TrayOrigin.Find(path)==null,
                    "a minimized taskbar window is not a tray return even if the program has a notification icon");
                ShowWindowAsync(handle,0);
                for(int i=0;i<40 && DockWindows.IsWindowVisible(handle);i++) await Task.Delay(25);
                var origin=await Task.Run(()=>DockWindows.TrayOrigin.Find(path));
                Assert(origin!=null && origin.ProcessWindow.TargetProcess==(uint)fixture.Id,
                    "the Dock detects the exact tray process before asking the app to restore itself");
                int wakes=0;
                using(var animations=new DockWindowAnimations())
                using(var dock=new DesktopDock((entry,notice)=>{
                    if (notice==null) { wakes++; if (!fixture.HasExited) ShowWindowAsync(handle,9); }
                    else IslandNoticeActions.Open(notice);
                },(entry,index)=>{},order=>{},animations,root))
                {
                    dock.Apply(new[]{AppEntry.FromFile(path,"")},Colors.AliceBlue,
                        new DockSettings { DisableGenie=true, HideQuickSettings=true,HideSystemTray=true,HideOpenApps=true });
                    var window=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="启格 Dock");
                    window.UpdateLayout();
                    var items=FindVisual<StackPanel>(window,"DockItems");
                    for(int cycle=1;cycle<=3;cycle++)
                    {
                        Click(items.Children.OfType<Button>().Single());
                        for(int i=0;i<80 && (GetForegroundWindow()!=handle || IsIconic(handle));i++) await Task.Delay(25);
                        Assert(wakes==cycle && DockWindows.IsWindowVisible(handle) && GetForegroundWindow()==handle && !IsIconic(handle),
                            "clicking a tray pin wakes the existing client once, cycle "+cycle);
                        if(cycle==1) await Task.Delay(1450);
                        if(cycle==3)
                        {
                            PostMessage(handle,RemoveFixtureTrayIcon,IntPtr.Zero,IntPtr.Zero);
                            await Task.Delay(250);
                            Click(items.Children.OfType<Button>().Single());
                            for(int i=0;i<80 && !IsIconic(handle);i++) await Task.Delay(25);
                            Assert(!fixture.HasExited && DockWindows.IsWindowVisible(handle) && IsIconic(handle),
                                "when the tray icon disappears the Dock keeps the window accessible on the taskbar");
                            break;
                        }
                        Click(items.Children.OfType<Button>().Single());
                        for(int i=0;i<80 && DockWindows.IsWindowVisible(handle);i++) await Task.Delay(25);
                        Assert(!fixture.HasExited && !DockWindows.IsWindowVisible(handle) && !IsIconic(handle) &&
                            !DockWindows.Read().Any(item=>item.Handles.Contains(handle)) && DockWindows.TrayOrigin.Find(path)!=null,
                            "the second click returns the live client to the tray without a taskbar window, cycle "+cycle);
                        await (Task)typeof(DesktopDock).GetMethod("Refresh",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(dock,null);
                        Assert(AutomationProperties.GetItemStatus(items.Children.OfType<Button>().Single())=="已固定，运行中",
                            "a live tray client keeps its green dot while the main window is hidden");
                    }
                    Func<Button> pin=()=>items.Children.OfType<Button>().Single();
                    Func<bool> running=()=>((Grid)pin().Content).Children.OfType<System.Windows.Shapes.Ellipse>().Any();
                    Click(pin());
                    for(int i=0;i<80 && (IsIconic(handle) || !running());i++) await Task.Delay(25);
                    Assert(!IsIconic(handle) && running() && wakes==3,"a minimized window restores without relaunching");
                    PostMessage(handle,0x112,new IntPtr(0xF020),IntPtr.Zero); // SC_MINIMIZE
                    for(int i=0;i<80 && !IsIconic(handle);i++) await Task.Delay(25);
                    Assert(IsIconic(handle) && running(),"the application's own minimize keeps the running indicator");
                    Click(pin());
                    for(int i=0;i<80 && IsIconic(handle);i++) await Task.Delay(25);
                    Assert(!IsIconic(handle) && wakes==3,"Dock restores the same application after title-bar minimize");
                    // A close should reach the Dock independently of its periodic refresh.
                    ((DispatcherTimer)typeof(DesktopDock).GetField("timer",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(dock)).Stop();
                    PostMessage(handle,0x112,new IntPtr(0xF060),IntPtr.Zero); // SC_CLOSE
                    for(int i=0;i<100 && (!fixture.HasExited || running());i++) await Task.Delay(25);
                    Assert(fixture.HasExited && !running() && wakes==3,
                        "title-bar close exits the app and clears its Dock indicator without a minimize or relaunch");
                    Click(pin());
                    for(int i=0;i<80 && wakes==3;i++) await Task.Delay(25);
                    Assert(wakes==4,"the next pin click requests a fresh launch after exit");
                }
            }
            finally
            {
                if(!fixture.HasExited && handle!=IntPtr.Zero) PostMessage(handle,0x10,IntPtr.Zero,IntPtr.Zero);
                if(!fixture.WaitForExit(1500)) fixture.Kill();
            }
        }
    }

    static async Task CheckRunningToggle(Func<Button> tile,IntPtr handle,string section="running")
    {
        var previous=new Window { Title="Dock previous window", Width=260, Height=160 };
        previous.Show();
        try
        {
            var owner=new WindowInteropHelper(previous).Handle;
            previous.Activate();
            Click(tile());
            for(int i=0;i<40 && (IsIconic(handle) || GetForegroundWindow()!=handle);i++) await Task.Delay(25);
            Assert(!IsIconic(handle) && GetForegroundWindow()==handle,section+" icon restores and activates the minimized window");
            Click(tile());
            for(int i=0;i<40 && !IsIconic(handle);i++) await Task.Delay(25);
            Assert(IsIconic(handle),section+" icon minimizes the very same window on a second click without closing it");

            ShowWindowAsync(handle,9); // SW_RESTORE
            for(int i=0;i<40 && (IsIconic(handle) || GetForegroundWindow()!=handle);i++) await Task.Delay(25);
            for(int i=0;i<40 && GetForegroundWindow()!=owner;i++) { previous.Activate(); await Task.Delay(25); }
            Assert(!IsIconic(handle) && GetForegroundWindow()==owner,"the running fixture is open behind another window");
            Click(tile());
            for(int i=0;i<40 && GetForegroundWindow()!=handle;i++) await Task.Delay(25);
            Assert(GetForegroundWindow()==handle,"clicking a background app brings it forward");
            await Task.Delay(80);
            Click(tile());
            for(int i=0;i<40 && !IsIconic(handle);i++) await Task.Delay(25);
            Assert(IsIconic(handle) && DockWindows.IsWindowVisible(handle) &&
                AutomationProperties.GetItemStatus(tile())=="已固定，运行中",
                section+" second click minimizes the raised app and keeps its green dot");
            Click(tile());
            for(int i=0;i<40 && (IsIconic(handle) || GetForegroundWindow()!=handle);i++) await Task.Delay(25);
            Assert(!IsIconic(handle) && GetForegroundWindow()==handle,
                section+" third click brings back the same window without restarting the app");
            Click(tile());
            for(int i=0;i<40 && !IsIconic(handle);i++) await Task.Delay(25);
            Assert(IsIconic(handle),section+" repeated clicks alternate between restore and minimize");
        }
        finally { previous.Close(); }
    }

    static void CheckDockDestinations(Window dock,IntPtr handle,Image icon)
    {
        const string path=@"C:\Apps\Demo.exe";
        Assert(DockWindowAnimations.ProgramKey(path)==16176437797229909259UL &&
            DockWindowAnimations.ProgramKey("c:/APPS/DEMO.EXE")==DockWindowAnimations.ProgramKey(path),
            "program destinations match the upstream UTF-16 path key");
        using (var animations=new DockWindowAnimations())
        {
            animations.Attach(dock);
            animations.Icons[path]=icon;
            var app=new DockApplication { Entry=new AppEntry { Target=path } };
            app.Handles.Add(handle);
            animations.Sync(new[]{app});
            var values=animations.Layout().Split(' ');
            var artwork=(Grid)icon.Parent;
            var start=artwork.PointToScreen(new Point());
            var end=artwork.PointToScreen(new Point(artwork.ActualWidth,artwork.ActualHeight));
            Assert(values.Length==14 && values[0]=="D" && values[2]=="2" && values[8]=="1" &&
                values[3]==DockWindowAnimations.ProgramKey(path).ToString() && values[9]==handle.ToInt64().ToString() &&
                values.Skip(4).Take(4).SequenceEqual(values.Skip(10)) &&
                Int32.Parse(values[4])==Math.Round(start.X) && Int32.Parse(values[5])==Math.Round(start.Y) &&
                Int32.Parse(values[6])==Math.Round(end.X) && Int32.Parse(values[7])==Math.Round(end.Y),
                "the running window and its program share the actual physical Dock icon, even behind another window");
            animations.Attach(null);
            Assert(animations.Layout()=="D 0" && animations.Icons.Count==0,"hiding the Dock clears old destinations");
        }
    }


    static void CheckWindowAnimationSettings()
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var folder=Path.Combine(root,"animations-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Settings.HideDock=true;
        data.Settings.Dock=new DockSettings { Scale=120, Material=DockMaterial.Solid };
        store.Save(data);
        using(var launcher=new Launcher(folder))
        {
            launcher.StartDock();
            var animations=typeof(Launcher).GetField("dockAnimations",members).GetValue(launcher);
            Func<DockSettings> live=()=>(DockSettings)typeof(DockWindowAnimations).GetField("settings",members).GetValue(animations);
            Action open=()=>typeof(Launcher).GetMethod("OpenSettingsPage",members).Invoke(launcher,new object[]{"AppearanceTab"});
            WithDialog(launcher.Main,"启格设置",open,settings=>{
                CheckWindowAnimationOptions(settings);
                Assert(DockWindowAnimations.Options(live())=="C 420 0 0 0" && !store.Load().Settings.Dock.DisableOpenAnimation,
                    "Appearance previews window effects with Dock hidden without writing the draft");
                Click(Find<Button>(settings,"Apply"));
            });
            var saved=store.Load().Settings;
            Assert(DockWindowAnimations.Options(saved.Dock)=="C 420 0 0 0" && saved.HideDock && saved.Dock.Scale==120 &&
                saved.Dock.Material==DockMaterial.Solid,"saving only window animations preserves Dock settings");
            WithDialog(launcher.Main,"启格设置",open,settings=>{
                Assert(Find<TextBox>(settings,"DockDurationText").Text=="420" &&
                    Find<CheckBox>(settings,"DockOpenAnimation").IsChecked==false,"Appearance restores custom window animations");
                Click(Find<Button>(settings,"ResetAppearance"));
                Assert(DockWindowAnimations.Options(live())=="C 400 1 1 0" && live().Scale==120 &&
                    live().Material==DockMaterial.Solid,"resetting Appearance restores animations without changing Dock style");
                Click(Find<Button>(settings,"Done"));
            });
            Assert(DockWindowAnimations.Options(live())=="C 420 0 0 0","closing Appearance rolls back unsaved animation changes");
            WithDialog(launcher.Main,"启格设置",open,settings=>{
                Find<RadioButton>(settings,"DockTab").IsChecked=true;
                Click(Find<Button>(settings,"DockResetStyle"));
                Assert(!Find<CheckBox>(settings,"DockGenie").IsVisible && live().Scale==100 &&
                    DockWindowAnimations.Options(live())=="C 420 0 0 0","Dock reset leaves window animations untouched");
                Find<RadioButton>(settings,"AppearanceTab").IsChecked=true;
                Click(Find<Button>(settings,"ResetAppearance"));
                Click(Find<Button>(settings,"Apply"));
            });
            Assert(DockWindowAnimations.Options(store.Load().Settings.Dock)=="C 400 1 1 0",
                "the default animation duration and switches persist after saving Appearance");
        }
    }

    static void CheckWindowAnimationOptions(Window settings)
    {
        var defaults=new DockSettings().Normalized();
        var master=Find<CheckBox>(settings,"DockGenie");
        var slider=Find<Slider>(settings,"DockAnimationDuration");
        var input=Find<TextBox>(settings,"DockDurationText");
        var open=Find<CheckBox>(settings,"DockOpenAnimation");
        Assert(master.IsChecked==true && slider.Value==400 && input.Text=="400" &&
            open.IsChecked==true,"unset durations default to 400 ms with opening animations enabled");
        Assert(DockWindowAnimations.Options(new DockSettings { AnimationDuration=260 }.Normalized())=="C 260 1 1 0" &&
            DockWindowAnimations.Options(new DockSettings { DisableOpenAnimation=true }.Normalized())=="C 400 0 0 0",
            "opening and restoring use the same animation setting");
        Assert(new DockSettings { AnimationDuration=-5 }.Normalized().AnimationDuration==50 &&
            new DockSettings { AnimationDuration=9999 }.Normalized().AnimationDuration==2000,
            "invalid animation durations are bounded");
        var pane=Find<ScrollViewer>(settings,"AppearancePane");
        pane.ScrollToEnd();
        settings.UpdateLayout();
        Assert(pane.IsVisible && master.IsVisible && input.IsVisible && open.IsVisible &&
            !Find<ScrollViewer>(settings,"DockPane").IsVisible,"Appearance contains the complete window animation section");
        Render(settings,"appearance-animation");
        master.IsChecked=false;
        Assert(!slider.IsEnabled && !input.IsEnabled && !open.IsEnabled,
            "turning off the genie effect disables its dependent controls");
        master.IsChecked=true;
        slider.Value=360;
        Assert(input.Text=="360" && open.IsEnabled && open.IsChecked==true,"duration slider updates the value and toggles retain their state");
        input.Text="420";
        open.IsChecked=false;
        var disabled=new DockSettings { DisableGenie=true }.Normalized();
        var minimizeOnly=new DockSettings { DisableOpenAnimation=true }.Normalized();
        Assert(!defaults.Matches(disabled) && !defaults.Matches(minimizeOnly),"animation changes invalidate the previous Dock settings");
        Assert(DockWindowAnimations.Options(defaults)=="C 400 1 1 0" && DockWindowAnimations.Options(disabled)==null &&
            DockWindowAnimations.Options(minimizeOnly)=="C 400 0 0 0" &&
            DockWindowAnimations.Options(new DockSettings { AnimationDuration=520, DisableOpenAnimation=true }.Normalized())=="C 520 0 0 0",
            "the native player receives duration, restore and open options with close disabled");
    }

    static void CheckTopBarMenus()
    {
        var pages=new List<string>();
        var commands=new List<TopBarMenus.Command>();
        var bar=new TopBarView();
        new TopBarMenus(bar,pages.Add,commands.Add);
        Action<ContextMenu,string> select=(menu,label)=>{
            var item=menu.Items.OfType<MenuItem>().Single(m=>(string)m.Header==label);
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        };
        select(bar.Root.ContextMenu,"任务栏设置");
        select(bar.Time.ContextMenu,"调整日期和时间");
        select(bar.Network.ContextMenu,"网络和 Internet 设置");
        select(bar.Volume.ContextMenu,"打开音量合成器");
        select(bar.Battery.ContextMenu,"电源和电池设置");
        select(bar.Input.ContextMenu,"语言和区域");
        Assert(pages.SequenceEqual(new[]{"ms-settings:taskbar","ms-settings:dateandtime","ms-settings:network-status",
            "ms-settings:apps-volume","ms-settings:powersleep","ms-settings:regionlanguage"}),
            "top bar menus route each status icon to its own Windows settings");
        select(bar.Apps.ContextMenu,"设备管理器");
        select(bar.Cpu.ContextMenu,"任务管理器");
        Assert(Path.GetFileName(pages[6])=="devmgmt.msc" && Path.GetFileName(pages[7])=="Taskmgr.exe",
            "quick links and performance menu use Windows management tools");
        select(bar.Apps.ContextMenu,"运行");
        select(bar.Apps.ContextMenu,"桌面");
        Assert(commands.SequenceEqual(new[]{TopBarMenus.Command.Run,TopBarMenus.Command.Desktop}) &&
            bar.Apps.ContextMenu.Items.OfType<MenuItem>().Single(m=>m.HasItems).Items.Count>=4,
            "Win+X desktop actions and power submenu are independent of primary clicks");
        Assert(bar.Date.ContextMenu==bar.Time.ContextMenu && bar.Memory.ContextMenu==bar.Cpu.ContextMenu &&
            bar.News.ContextMenu!=null && bar.Weather.ContextMenu!=null &&
            new TopBarView().Apps.ContextMenu==null,"menus are limited to live controls and stay out of the preview");
        select(bar.Network.ContextMenu,"诊断网络问题");
        select(bar.Volume.ContextMenu,"解决声音问题");
        Assert(pages.Skip(8).SequenceEqual(new[]{"ms-settings:troubleshoot","ms-settings:troubleshoot"}) ||
            pages.Skip(8).SequenceEqual(new[]{"ms-contact-support://smc-to-emerald/NetworkAndInternetTroubleshooter",
            "ms-contact-support://smc-to-emerald/AudioTroubleshooter"}),"diagnostic entries use Get Help or the Windows troubleshooter page");
        int clicks=0;
        foreach(var button in new[]{bar.News,bar.Weather})
        {
            button.Click+=(s,e)=>clicks++;
            ((MenuItem)button.ContextMenu.Items[0]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }
        Assert(clicks==2,"news and weather context commands reuse the corresponding primary action");
    }

    static void CheckTopBarEdges()
    {
        var prefs=new Preferences { TopBarItems=TopBarItem.Default|TopBarItem.Cpu|TopBarItem.Memory|TopBarItem.Weather|TopBarItem.News };
        Assert(prefs.BarEdge==AppBarEdge.Top,"the information bar defaults to the top");
        var view=new TopBarView();
        view.SetTime(new DateTime(2026,12,28,18,36,0));
        view.SetStatus(new TopBarStatus { Battery=100,Volume=42,Connected=true });
        view.SetLanguage(0x804);
        view.SetFeeds("杭州  20°","新闻标题");
        view.SetPerformance(100,72);
        int added=0,removed=0,placed=0;
        var space=new AppBarSpace(AppBarEdge.Top,delegate(uint msg,ref AppBarSpace.AppBarData d){
            if(msg==0) added++;
            if(msg==1) removed++;
            if(msg==2) { d.Left+=12; d.Top+=15; d.Right-=8; d.Bottom-=36; }
            if(msg==3) placed++;
            return new UIntPtr(1);
        });
        var screen=new System.Drawing.Rectangle(-1280,-100,1280,720);
        var area=new Rect(-1268,-85,1260,669);
        var originPoint=new Point(-650,220);
        Assert(!TopBarPlacement.Drop(area,originPoint,originPoint).HasValue &&
            !TopBarPlacement.Drop(area,originPoint,new Point(200,40)).HasValue,
            "a click or a drop on a different display never changes the active edge");
        foreach(var edge in new[]{AppBarEdge.Top,AppBarEdge.Right,AppBarEdge.Bottom,AppBarEdge.Left,AppBarEdge.Top})
        {
            prefs.TopBarEdge=edge;
            var rect=TopBarPlacement.Bounds(area,edge);
            var middle=new Point(rect.Left+rect.Width/2,rect.Top+rect.Height/2);
            Assert(TopBarPlacement.Drop(area,originPoint,middle)==edge && area.Contains(rect),"drop and overlay agree at "+edge);
            space.SetEdge(edge);
            int thickness=(int)(TopBarPlacement.IsSide(edge) ? rect.Width : rect.Height);
            var reserved=space.Reserve(new IntPtr(34),screen,thickness);
            Assert(new Rect(reserved.X,reserved.Y,reserved.Width,reserved.Height)==rect &&
                space.Reserve(new IntPtr(34),screen,thickness)==reserved,"one reservation tracks shell offsets at "+edge);
            using(var stream=new MemoryStream())
            {
                var serializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(Preferences));
                serializer.WriteObject(stream,prefs);
                stream.Position=0;
                Assert(((Preferences)serializer.ReadObject(stream)).BarEdge==edge,"remember "+edge+" after reload");
            }
            foreach(TopBarClockPosition slot in Enum.GetValues(typeof(TopBarClockPosition)))
            {
                prefs.TopBarClock=slot;
                view.Configure(prefs);
                var size=TopBarPlacement.IsSide(edge) && slot!=TopBarClockPosition.Center ?
                    new Size(rect.Width,320) : rect.Size;
                view.Root.Measure(size);
                view.Root.Arrange(new Rect(size));
                view.Root.UpdateLayout();
                var slots=new List<Rect>();
                foreach(FrameworkElement item in view.Root.Children)
                {
                    var box=new Rect(item.TranslatePoint(new Point(),view.Root),item.RenderSize);
                    box.Inflate(-0.75,-0.75);
                    Assert(item.Visibility==Visibility.Visible && !box.IsEmpty && new Rect(size).Contains(box) &&
                        !slots.Any(r=>r.IntersectsWith(box)),edge+" "+slot+" keeps "+item.Name+" visible and separate");
                    slots.Add(box);
                }
                var clock=new Rect(view.Clock.TranslatePoint(new Point(),view.Root),view.Clock.RenderSize);
                var button=new Rect(view.Apps.TranslatePoint(new Point(),view.Root),view.Apps.RenderSize);
                button.Offset(rect.Left,rect.Top);
                var popup=new Size(290,260);
                var origin=TopBarFlyouts.Position(button,popup,area,6,ToolTipService.GetPlacement(view.Apps));
                Assert(area.Contains(new Rect(origin,popup)) && !rect.IntersectsWith(new Rect(origin,popup)),
                    "panel opens toward the desktop from "+edge);
                view.Cover(clock);
                Assert(view.Clock.Opacity==0 && !view.Clock.IsHitTestVisible,"island suppresses the covered clock on "+edge);
                view.Cover(Rect.Empty);
                Assert(view.Clock.Opacity==1 && view.Clock.IsHitTestVisible,"uncovering restores clock on "+edge);
            }
        }
        space.Release();
        Assert(added==5 && removed==5 && placed==5,"switches release each old edge exactly once");
    }

    static void CheckCalendarSchedules()
    {
        var festival=new DateTime(2026,2,17);
        var lunar=new ChineseAlmanac(festival);
        Assert(lunar.Lunar=="正月初一" && lunar.Caption=="春节" &&
            new ChineseAlmanac(new DateTime(2025,1,28)).Caption=="除夕" &&
            new ChineseAlmanac(new DateTime(2023,1,21)).Caption=="除夕","lunar new year and both lengths of New Year's Eve");
        Assert(new ChineseAlmanac(new DateTime(2020,10,1)).Events=="中秋节 · 国庆节" &&
            new ChineseAlmanac(new DateTime(2026,4,5)).Term=="清明" &&
            new ChineseAlmanac(new DateTime(2039,6,26)).Festivals.Length==0,"coincident holidays, solar terms and leap month exclusions");
        var folder=Path.Combine(root,"calendar-"+Guid.NewGuid().ToString("N"));
        var before=new DateTimeOffset(new DateTime(2026,2,16,8,59,59,DateTimeKind.Local));
        var birthday=new CalendarEntry { Title="生日",Kind=1,Lunar=true,Annual=true,Minute=540,
            DayTicks=new DateTime(2025,1,29).Ticks,Advance=1 };
        var appointment=new CalendarEntry { Title="聚餐",Minute=540,DayTicks=festival.Ticks,Advance=1 };
        var anniversary=new CalendarEntry { Title="纪念日",Kind=2,Minute=730,Annual=true,DayTicks=new DateTime(2024,1,1).Ticks,Advance=1 };
        Assert(birthday.NextAlert(before.LocalDateTime.Date)==before.LocalDateTime.AddSeconds(1) &&
            anniversary.NextAlert(festival)==new DateTime(2026,12,31,12,10,0),"preview gives the next local reminder for either calendar");
        Assert(birthday.Matches(lunar) && !birthday.Matches(new ChineseAlmanac(new DateTime(2026,1,29))) &&
            !appointment.Matches(new ChineseAlmanac(festival.AddYears(1))),"annual lunar dates move while one-time events do not recur");
        var leap=new CalendarEntry { DayTicks=new DateTime(2025,7,25).Ticks,Lunar=true,Annual=true };
        Assert(!leap.Matches(new ChineseAlmanac(new DateTime(2026,7,14))) &&
            !new CalendarEntry { DayTicks=new DateTime(2025,6,25).Ticks,Lunar=true,Annual=true }.Matches(new ChineseAlmanac(leap.Start)),
            "regular and leap sixth months remain separate");
        using(var book=new CalendarSchedules(folder))
        using(var monitor=new NoticeMonitor(folder))
        {
            book.Replace(null,birthday);
            book.Replace(null,appointment);
            book.Replace(null,anniversary);
            var card=DockPopup.LoadQuickSurface("TopBarFlyout.xaml");
            var calendar=new TopBarCalendar(card,book);
            calendar.Show(festival,true);
            var days=(UniformGrid)card.FindName("Days");
            var choices=(UniformGrid)card.FindName("Choices");
            var agenda=(StackPanel)card.FindName("Agenda");
            var summary=(TextBlock)card.FindName("SelectedDate");
            Assert(agenda.Children.Count==2 && ((TextBlock)card.FindName("DateEvents")).Text=="春节" &&
                AutomationProperties.GetName((Button)days.Children[22]).Contains("有日程"),"selected day shows holidays and multiple schedules");
            Click((Button)days.Children[23]);
            Assert(summary.Text.Contains("2月18日") && agenda.Children.Count==0,"day selection updates the agenda");
            Click((Button)card.FindName("ChooseYear"));
            Click((Button)choices.Children[4]);
            Click((Button)choices.Children[6]);
            Assert(summary.Text.Contains("2025年7月18日"),"switch year and month without losing the selected day");
            Click((Button)card.FindName("Today"));
            Assert(summary.Text==lunar.Description,"today returns from browsing");
            calendar.Hide();
            var editor=new ScheduleDialog(book,leap.Start,null);
            var options=editor.Fields.Children.OfType<StackPanel>().SelectMany(p=>p.Children.OfType<ComboBox>()).ToList();
            options[0].SelectedIndex=1;
            options[2].SelectedIndex=1;
            Assert(options[1].SelectedIndex==1 && (string)options[4].SelectedItem=="闰六月" &&
                (string)options[5].SelectedItem=="初一","birthday defaults to annual and switching calendars retains the leap day");
            options[2].SelectedIndex=0;
            Assert((string)options[4].SelectedItem=="7月" && (string)options[5].SelectedItem=="25日","solar round trip");
            editor.Window.Close();
            book.Start(monitor,before);
            Assert(monitor.Snapshot().Count==0,"no early reminders");
            book.Check(before.AddSeconds(1));
            var arrivals=monitor.Snapshot();
            Assert(arrivals.Count==2 && arrivals.All(a=>a.CanOpen && a.Schedule!=null && a.Message.Contains("明天")) &&
                arrivals.Select(a=>a.NoticeKey).Distinct().Count()==2,"simultaneous reminders have independent identities without Windows access");
            monitor.History.MarkRead(arrivals[0],arrivals);
            book.Check(before.AddMinutes(4));
            Assert(monitor.Snapshot().Count==2 && monitor.Snapshot().Count(n=>!monitor.History.IsRead(n))==1,
                "opening one appointment leaves the other unread");
        }
        using(var book=new CalendarSchedules(folder))
        using(var monitor=new NoticeMonitor(folder))
        {
            book.Start(monitor,before.AddHours(1));
            Assert(monitor.Snapshot().Count==2 && monitor.Snapshot().All(n=>n.Created==before.AddSeconds(1)) &&
                monitor.Snapshot().Count(n=>!monitor.History.IsRead(n))==1,"restart restores notices without firing again");
            book.Check(before.AddDays(1));
            Assert(monitor.Snapshot().Count==0,"yesterday's reminders expire");
            book.Check(new DateTimeOffset(new DateTime(2026,12,31,16,0,0,DateTimeKind.Local)));
            Assert(monitor.Snapshot().Single().Title=="纪念日","missed reminder catches up across a year boundary");
            book.Replace(book.On(lunar).Single(e=>e.Kind==0),null);
            Assert(book.On(lunar).Single().Kind==1,"delete only the chosen event");
        }
    }

    static void CheckTopBarClock()
    {
        CheckCalendarSchedules();
        CheckTopBarEdges();
        var view=new TopBarView();
        var solar=(TextBlock)view.Root.FindName("Day");
        var lunar=(TextBlock)view.Root.FindName("LunarDate");
        var time=(TextBlock)view.Root.FindName("Time");
        view.SetTime(new DateTime(2025,7,25));
        Assert(lunar.Text=="（农历闰六月初一）","the inserted leap month repeats the preceding month name");
        view.SetTime(new DateTime(2025,8,23));
        Assert(lunar.Text=="（农历七月初一）","ordinary months after a leap month are not shifted");
        view.SetTime(new DateTime(2026,1,18,23,59,0));
        Assert(lunar.Text=="（农历十一月三十）" && time.Text=="23:59","January uses the correct lunar year");
        view.SetTime(new DateTime(2026,1,19,0,0,0));
        Assert(lunar.Text=="（农历腊月初一）" && time.Text=="00:00","midnight refreshes the lunar month");
        view.SetTime(new DateTime(2026,2,17,8,5,0));
        Assert(solar.Text=="2026年2月17日" && lunar.Text=="（农历正月初一）" && time.Text=="08:05",
            "the top bar shows the full date, lunar new year and zero-padded hours and minutes");
        view.SetTime(new DateTime(2200,1,1));
        Assert(solar.Text=="2200年1月1日" && lunar.Visibility==Visibility.Collapsed,
            "a system date outside the lunar calendar range still shows the Gregorian date");
        var prefs=new Preferences { TopBarItems=TopBarItem.Default|TopBarItem.Cpu|TopBarItem.Weather|TopBarItem.News };
        view.SetTime(new DateTime(2026,12,28,18,36,0));
        view.SetLanguage(0x804);
        view.SetFeeds("杭州  20°","测试新闻");
        Action layout=()=>{
            view.Configure(prefs);
            view.Root.Measure(new Size(1280,34));
            view.Root.Arrange(new Rect(0,0,1280,34));
            view.Root.UpdateLayout();
        };
        Func<FrameworkElement,double> end=b=>Canvas.GetLeft(b)+b.ActualWidth;
        Func<FrameworkElement,FrameworkElement,bool> adjacent=(a,b)=>Math.Abs(end(a)-Canvas.GetLeft(b))<0.01;
        layout();
        Assert(solar.Text=="2026年12月28日" && lunar.Text=="（农历十一月二十）" && time.Text=="18:36" &&
            lunar.Visibility==Visibility.Visible && AutomationProperties.GetName(view.Date).Contains(solar.Text+lunar.Text),
            "the visible date and its hover name agree");
        Assert(Math.Abs(Canvas.GetLeft(view.Clock)+view.Clock.ActualWidth/2-640)<1,"clock stays centered by default");
        prefs.TopBarClock=TopBarClockPosition.Left;
        layout();
        Assert(adjacent(view.Apps,view.Clock) && adjacent(view.Clock,view.Weather),
            "left clock follows Apps before weather and headlines");
        prefs.TopBarItems=prefs.BarItems & ~TopBarItem.Apps;
        layout();
        Assert(view.Apps.Visibility==Visibility.Collapsed && Canvas.GetLeft(view.Clock)==8,
            "hiding Apps leaves no gap before the clock");
        prefs.TopBarClock=TopBarClockPosition.Right;
        layout();
        Assert(adjacent(view.Clock,view.Input) && adjacent(view.Performance,view.Clock),
            "right clock stays between system load and input method");
        var dateLines=(StackPanel)view.Root.FindName("CalendarDate");
        view.Root.Measure(new Size(480,34));
        view.Root.Arrange(new Rect(0,0,480,34));
        view.Root.UpdateLayout();
        Assert(dateLines.Orientation==Orientation.Vertical && view.Clock.Visibility==Visibility.Visible &&
            view.Date.Visibility==Visibility.Visible && view.Time.Visibility==Visibility.Visible &&
            end(view.Clock)<=Canvas.GetLeft(view.Input)+1,"narrow previews stack the two dates and keep the time visible");
        layout();
        Assert(dateLines.Orientation==Orientation.Horizontal && adjacent(view.Clock,view.Input),
            "resizing back restores a single clock line");
        prefs.TopBarItems=prefs.BarItems & ~(TopBarItem.Input|TopBarItem.Date);
        layout();
        Assert(adjacent(view.Clock,view.Status) && Canvas.GetLeft(view.Weather)==8,
            "right clock moves next to status when input is hidden");
    }

    static UIntPtr IgnoreAppBar(uint message,ref AppBarSpace.AppBarData data) { return UIntPtr.Zero; }

    static async Task CheckDockPlacement()
    {
        var area=SystemParameters.WorkArea;
        using(var animations=new DockWindowAnimations())
        using(var dock=new DesktopDock((a,b)=>{},(a,b)=>{},order=>{},animations,root,readTray:()=>new SystemTray()))
        {
            var window=(Window)typeof(DesktopDock).GetField("window",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dock);
            var style=new DockSettings {Scale=110,BottomOffset=20,HideOpenApps=true,HideSystemTray=true,DisableGenie=true};
            dock.Apply(new AppEntry[0],Colors.SkyBlue,style);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(SystemParameters.WorkArea==area && window.Top+window.ActualHeight<=area.Bottom-19,
                "Dock honors the offset without changing the desktop work area");
        }
    }

    static async Task CheckTopBarSpace()
    {
        Assert(AppBarSpace.Native,"top bar uses the Rust shell reservation service");
        int registrations=0,placements=0,removals=0,offset=35,callback=0;
        var space=new AppBarSpace(AppBarEdge.Top,delegate(uint message,ref AppBarSpace.AppBarData data){
            if(message==0) { registrations++;callback=(int)data.Callback; }
            if(message==1) removals++;
            if(message==2)
            {
                if(data.Top!=0 || data.Edge!=1) throw new Exception("Expected the top edge of the primary screen");
                data.Top=offset;
            }
            if(message==3) { placements++;data.Left+=16; }
            return new UIntPtr(1);
        });
        var screen=new System.Drawing.Rectangle(0,0,2560,1440);
        var owner=new IntPtr(123);
        var first=space.Reserve(owner,screen,43);
        Assert(first.Left==16 && first.Top==35 && first.Height==43 && first.Right==2560,
            "top bar honors the shell rectangle and existing top toolbar at 125% scale");
        Assert(space.OnMessage(callback,new IntPtr(1)) && space.Reserve(owner,screen,43)==first &&
            registrations==1 && placements==1,"work area notifications do not stack reservations");
        offset=0;
        Assert(space.Reserve(owner,screen,51).Bottom==51 && placements==2,"DPI and taskbar changes resize the existing reservation");
        space.Release();
        space.Release();
        Assert(removals==1,"releasing an appbar twice is harmless");
        var denied=new AppBarSpace(AppBarEdge.Top,IgnoreAppBar);
        Assert(denied.Reserve(owner,screen,34).IsEmpty,"unavailable shell falls back to the desktop layout");

        var prefs=new Preferences { ShowTopBar=true,ClearTopBar=true,TopBarItems=TopBarItem.Time };
        using(var live=new DesktopTopBar(()=>{},space:space))
        {
            live.Apply(prefs,null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(registrations==2 && placements==3,"visible top bar reserves space by default");
            prefs.OverlayTopBar=true;
            live.Apply(prefs,null);
            Assert(removals==2,"overlay mode releases the reservation immediately");
            prefs.OverlayTopBar=false;
            live.Apply(prefs,null);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Assert(registrations==3 && placements==4,"restoring the switch registers once");
        }
        Assert(removals==3,"closing the top bar restores the work area");

        var calls=new List<string>();
        var fakeSpace=new AppBarSpace(AppBarEdge.Top,delegate(uint message,ref AppBarSpace.AppBarData d){
            if(message==0 || message==1) calls.Add((message==0 ? "+" : "-")+(AppBarEdge)d.Edge);
            return new UIntPtr(1);
        });
        using(var live=new DesktopTopBar(()=>{},space:fakeSpace))
        {
            var host=(Window)typeof(DesktopTopBar).GetField("window",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(live);
            foreach(var edge in new[]{AppBarEdge.Top,AppBarEdge.Left,AppBarEdge.Right,AppBarEdge.Bottom})
            {
                prefs=prefs.Copy();
                prefs.TopBarEdge=edge;
                live.Apply(prefs,null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert(TopBarPlacement.IsSide(edge) ? host.ActualHeight>host.ActualWidth :
                    host.ActualWidth>host.ActualHeight,"live information bar changes orientation at "+edge);
            }
        }
        Assert(String.Join(",",calls)=="+Top,-Top,+Left,-Left,+Right,-Right,+Bottom,-Bottom",
            "live moves and exit leave no old reservation behind");
    }

    static void CheckTopBarPairs(Window window)
    {
        var grid=Find<UniformGrid>(window,"TopBarItems");
        Assert(grid.Children.Count==11 && grid.Columns>=2 && grid.Columns<=4 && window.FindName("TopBarQuick")==null &&
            window.FindName("ShowQuickSettings") is CheckBox,"quick settings remain available only in the Dock options");
        foreach(CheckBox check in grid.Children)
        {
            var track=(Border)check.Template.FindName("Track",check);
            var caption=(ContentPresenter)check.Template.FindName("Caption",check);
            double left=caption.TranslatePoint(new Point(),check).X;
            double gap=left-track.TranslatePoint(new Point(track.ActualWidth,0),check).X;
            Assert(Math.Abs(gap-10)<=1.1 && left+caption.ActualWidth<=check.ActualWidth+1 &&
                check.ActualHeight>=43 && ((string)check.ToolTip).StartsWith((string)check.Content),
                "compact top bar switch with its own label and hover name: "+check.Tag);
        }
    }

    static DockApplication RunningSample(int i)
    {
        string name=i==0 ? "Weixin" : "Sample"+i;
        var entry=new AppEntry { Name=name,Target=Path.Combine(dir,name+".exe"),IconPng=BuiltInIcon.All[i%6].Png };
        var app=new DockApplication { Entry=entry,Window=new IslandNotice {TargetProcessName=name} };
        app.Handles.Add(new IntPtr(100+i));
        return app;
    }

    [DllImport("psapi.dll")] static extern bool QueryWorkingSet(IntPtr process,IntPtr pages,int length);

    static long PrivateWorkingSet(Process process)
    {
        var pages=Marshal.AllocHGlobal(1024*1024);
        try
        {
            if(!QueryWorkingSet(process.Handle,pages,1024*1024)) return -1;
            long total=Marshal.ReadIntPtr(pages).ToInt64(),bytes=0;
            for(int i=1;i<=total;i++)
                if((Marshal.ReadIntPtr(pages,i*IntPtr.Size).ToInt64()&256)==0) bytes+=Environment.SystemPageSize;
            return bytes;
        }
        finally { Marshal.FreeHGlobal(pages); }
    }

    static void CheckNativeGuard()
    {
        string helper=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"GuardFixture.exe");
        string saved=Path.ChangeExtension(helper,"test.json");
        foreach(bool disconnect in new[]{false,true})
        {
            using(var guard=Process.Start(new ProcessStartInfo(helper,WindowsTaskbar.Argument) {
                RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true,UseShellExecute=false }))
            {
                try
                {
                    guard.StandardInput.WriteLine("hide");
                    guard.StandardInput.Flush();
                    var ready=guard.StandardOutput.ReadLineAsync();
                    Assert(ready.Wait(5000) && ready.Result=="ready","Rust helper ready on redirected pipes");
                    var armed=guard.StandardOutput.ReadLineAsync();
                    Assert(armed.Wait(5000) && armed.Result=="armed","native guard finished persisting auto-hide");
                    var state=TaskbarState.Load(saved);
                    Assert(!state.UndoAutoHide && state.RestoreAutoHide && state.WorkAreas.Count==2 &&
                        state.Windows.Count==2 &&
                        state.Windows.Values.Any(v=>v.Opacity==190 && v.WasLayered) &&
                        state.Windows.Values.Any(v=>!v.WasLayered) &&
                        state.Windows.Keys.All(w=>IsTransparent(new IntPtr(w))),
                        "managed recovery can read two native work areas, both hidden mock windows and original opacity");
                    guard.Refresh();
                    Console.WriteLine("GUARD privateWS {0} commit {1}",PrivateWorkingSet(guard),guard.PrivateMemorySize64);
                    if(!disconnect) guard.StandardInput.WriteLine("restore");
                    guard.StandardInput.Close();
                    Assert(guard.WaitForExit(5000) && guard.ExitCode==0 && !File.Exists(saved),
                        "native recovery restores both test windows and shell flags on "+(disconnect?"pipe loss":"normal exit"));
                }
                finally
                {
                    guard.StandardInput.Close();
                    if(!guard.WaitForExit(2000)) guard.Kill();
                }
            }
        }
    }

    static void CheckEverythingEngine()
    {
        var paths=typeof(Everything).GetField("Paths",BindingFlags.Static|BindingFlags.NonPublic);
        Assert(paths.GetValue(null)!=null,"Rust Everything parser loaded");
        using(var client=new Everything())
        {
            var source=(WindowEvents)typeof(Everything).GetField("source",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(client);
            Assert(source.Handle!=IntPtr.Zero,"Everything uses the message endpoint");
            using(var endpoint=new WindowEvents("Qige.Test.Everything"))
            {
                bool received=false;
                const string query="启格 *.exe";
                endpoint.AddHook(delegate(IntPtr hwnd,int msg,IntPtr sender,IntPtr argument,ref bool handled){
                    if(msg!=0x4a) return IntPtr.Zero;
                    handled=true;
                    var payload=Marshal.ReadIntPtr(argument,16);
                    received=sender==source.Handle && Marshal.ReadIntPtr(argument).ToInt64()==18 &&
                        Marshal.ReadInt32(argument,8)==30+query.Length*2 &&
                        Marshal.ReadInt32(payload)==unchecked((int)sender.ToInt64()) &&
                        Marshal.ReadInt32(payload,4)==123 && Marshal.ReadInt32(payload,16)==800 &&
                        Marshal.ReadInt32(payload,20)==4 && Marshal.ReadInt32(payload,24)==1 &&
                        Marshal.PtrToStringUni(IntPtr.Add(payload,28),query.Length)==query &&
                        Marshal.ReadInt16(payload,28+query.Length*2)==0;
                    return new IntPtr(1);
                });
                var send=typeof(Everything).GetMethod("Send",BindingFlags.Static|BindingFlags.NonPublic);
                Assert((bool)send.Invoke(null,new object[]{endpoint.Handle,source.Handle,123,query}) && received,
                    "Rust sends the Unicode Everything request and receives its acknowledgement");
            }
            string path=@"X:\启格\测试工具.exe";
            var buffer=Marshal.AllocHGlobal(256);
            try
            {
                Marshal.Copy(new byte[256],0,buffer,256);
                Marshal.WriteInt32(buffer,4,1);
                Marshal.WriteInt32(buffer,12,4);
                Marshal.WriteInt32(buffer,24,30);
                Marshal.WriteInt32(buffer,30,path.Length);
                Marshal.Copy(path.ToCharArray(),0,IntPtr.Add(buffer,34),path.Length);
                int size=34+2*path.Length;
                Assert(Everything.Decode(buffer,size).Paths.SequenceEqual(new[]{path}),"Everything accepts packed UTF-16 paths");
                Assert(Everything.Decode(buffer,size-1).Paths.Count==0,"Everything skips truncated paths");
                Marshal.WriteInt32(buffer,20,1);
                Assert(Everything.Decode(buffer,size).Paths.Count==0,"Everything ignores directory entries");
                Marshal.WriteInt32(buffer,20,0);
                Marshal.WriteInt32(buffer,24,-1);
                Assert(Everything.Decode(buffer,size).Paths.Count==0,"Everything rejects invalid item offsets");
                Marshal.WriteInt32(buffer,4,801);
                Assert(Everything.Decode(buffer,size).Error!=null && Everything.Decode(buffer,19).Error!=null,
                    "Everything bounds its result count and header");
            }
            finally {Marshal.FreeHGlobal(buffer);}
        }
    }

    static void CheckRustDesktop()
    {
        if(IntPtr.Size!=8) return;
        Assert(ControlBindings.Native && DesktopDisplay.Native && DesktopServices.Native &&
            DesktopShell.Native && Discovery.Installed!=null,"desktop controls and services use Rust exports");
        foreach(ControlBindings.Command command in Enum.GetValues(typeof(ControlBindings.Command)))
        {
            if(command==ControlBindings.Command.None) continue;
            var surface=command<=ControlBindings.Command.ClearButton ? ControlBindings.Surface.Panel :
                command<=ControlBindings.Command.ImportMenu ? ControlBindings.Surface.Library : ControlBindings.Surface.Island;
            Assert(ControlBindings.Button(surface,command.ToString(),1)==command &&
                ControlBindings.Button((ControlBindings.Surface)(((int)surface+1)%3),command.ToString(),1)==ControlBindings.Command.None,
                "scoped native command "+command);
        }
        Assert(ControlBindings.Button(ControlBindings.Surface.Library,"RemoveEntry",0)==ControlBindings.Command.None &&
            ControlBindings.Button(ControlBindings.Surface.Library,"EditEntry",2)==ControlBindings.Command.None &&
            ControlBindings.Button(ControlBindings.Surface.Library,"MoveEntries",0)==ControlBindings.Command.None,
            "invalid selection does not trigger a library change");
        Assert(ControlBindings.PanelControls(0,0,false,false)==0 && ControlBindings.PanelControls(0,0,true,true)==5 &&
            ControlBindings.PanelControls(0,4,true,false)==19 && ControlBindings.PanelControls(4,4,false,false)==9,
            "single page, filtered search, first page and last page navigation");
        var monitors=DesktopDisplay.AllScreens;
        var keyboardName=new System.Text.StringBuilder(512);
        Assert(DockInputMethod.ReadLabel!=null &&
            DockInputMethod.ReadLabel(new IntPtr(0x04090409),keyboardName,keyboardName.Capacity)!=0 && keyboardName.Length>0,
            "registered US keyboard has a localized display name");
        Assert(DockInputMethod.ReadLabel(IntPtr.Zero,keyboardName,keyboardName.Capacity)==0,
            "an absent keyboard does not return a stale label");
        var primary=DesktopDisplay.PrimaryScreen;
        Assert(primary.Primary && monitors.Any(m=>m.Primary && m.Bounds==primary.Bounds &&
            m.DeviceName==primary.DeviceName && m.WorkingArea==primary.WorkingArea),"monitor snapshot and primary match");
        foreach(var screen in System.Windows.Forms.Screen.AllScreens)
            Assert(monitors.Any(m=>m.Bounds==screen.Bounds && m.DeviceName==screen.DeviceName &&
                m.WorkingArea==screen.WorkingArea),"native bounds and working area match Windows");

        var task=new LoginTask(typeof(Launcher).Assembly.Location);
        Assert(task.ValidateDefinition(new Preferences {Key=115,Modifiers=2}),"in-memory login definition with no task registered");
        int calls=0;
        int apps=System.Threading.Tasks.Task.Run(()=>Discovery.Installed((n,l,p,c)=>{
            calls++;
            return 0;
        })).GetAwaiter().GetResult();
        Assert(apps>=0 && calls<=1 && (apps==0 || calls==1),"worker COM apartment and early end of AppsFolder enumeration");

        for(int flags=0;flags<8;flags++)
        {
            int[] nodes;
            var options=new DockSettings {HideSystemTray=(flags&1)!=0, HideQuickSettings=(flags&2)!=0, HideOpenApps=(flags&4)!=0};
            int count=ControlBindings.DockNodes(2,options,out nodes);
            var expected=new List<int>{0,1};
            for(int i=0;i<3;i++) if((flags&(1<<i))==0) expected.Add(-1-i);
            Assert(expected.SequenceEqual(nodes.Take(count)),"pinned and optional dock buttons preserve order");
            Assert(ControlBindings.DockClick(true,7,flags)==0 && ControlBindings.DockClick(false,7,flags)==(15^flags),
                "drag blocks action and popup toggles keep only their own anchor");
        }
        Assert(ControlBindings.Change(false,false,false)==1 && ControlBindings.Change(true,true,true)==0 &&
            ControlBindings.Change(false,true,false)==518 && ControlBindings.Change(true,false,true)==1563,
            "island expansion, idle polling and USB cancellation");
        for(int side=0;side<4;side++)
        {
            var parked=ControlBindings.Layout(true,false,side);
            var open=ControlBindings.Layout(true,true,side);
            Assert(parked.Parked==1 && parked.Attached==-1 && parked.Radius==24 && open.Attached==side &&
                open.Radius==28 && open.Shoulders==side%2 && open.Rotation==new[]{-90,0,90,180}[side],"attached island geometry");
        }
        var letters=new ControlBindings.Letters();
        ControlBindings.Letter(ref letters,1,ControlBindings.LetterEvent.Availability,5,0);
        ControlBindings.Letter(ref letters,1,ControlBindings.LetterEvent.Availability,1,0);
        Assert(letters.Dirty==4 && letters.Enabled==1,"letters update only affected controls");
        ControlBindings.Letter(ref letters,1,ControlBindings.LetterEvent.Selection,1,0);
        Assert(ControlBindings.Letter(ref letters,1,ControlBindings.LetterEvent.Click,1,0)==0 &&
            ControlBindings.Letter(ref letters,0,ControlBindings.LetterEvent.Click,1,0)==1 &&
            ControlBindings.Letter(ref letters,0,ControlBindings.LetterEvent.Click,3,0)==-1,
            "filter toggles, management jumps and unavailable letters reject clicks");
    }

    static void CheckIconService()
    {
        Assert(Discovery.NativeIcons,"Rust reads icon file metadata and shell handles");
        string path=Path.Combine(root,"测试文档-"+Guid.NewGuid().ToString("N")+".txt");
        var item=new AppEntry {Target=path};
        var absent=Discovery.LoadRowIcon(item).GetAwaiter().GetResult();
        Assert(absent.Missing && absent.Image==null,"missing icon and path status arrive in one result");
        File.WriteAllText(path,"Qige");
        var document=Discovery.LoadRowIcon(item).GetAwaiter().GetResult();
        Assert(!document.Missing && document.Image!=null && document.Image.IsFrozen,
            "shell icon pixels survive release of their native handle");
        item.Target=Assembly.GetExecutingAssembly().Location;
        var exe=Discovery.LoadRowIcon(item).GetAwaiter().GetResult();
        Assert(!exe.Missing && exe.Image!=null && exe.Image.IsFrozen && Object.ReferenceEquals(exe.Image,
            Discovery.ExecutableIcon(item.Target)),"launcher and desktop reuse the same unchanged executable icon");
    }

    static void CheckLibraryFirst()
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        string path=Path.Combine(root,"only-library-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(path);
        var data=store.Load();
        data.Settings.HideIsland=true;
        data.Settings.HideDock=true;
        data.Settings.ShowTopBar=false;
        data.Settings.EverythingInstance="保存测试";
        data.Settings.TabMode=1;
        store.Save(data);
        var opening=new Launcher.OpenLibrary(path);
        var wallpaper=opening.PrepareWallpaper();
        Assert(opening.Read().Settings.Appearance==null && wallpaper.GetAwaiter().GetResult() is BitmapSource &&
            wallpaper.Result.IsFrozen,"foreground loading restores the frozen default wallpaper when appearance is absent");
        using(var launcher=new Launcher(path))
        {
            foreach(bool apply in new[]{false,true})
            {
                var inspect=app.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    var w=app.Windows.Cast<Window>().Single(window=>window.Title=="启格设置");
                    try
                    {
                        Find<ListBox>(w,"TabStyle").SelectedIndex=3;
                        var filter=Find<TextBox>(w,"Filter");
                        filter.Text="test";
                        Click(Find<Button>(w,"ClearFilter"));
                        Assert(filter.Text=="","library command clears the current filter");
                        Assert(w.FindName("DockAvailableApps")==null && w.FindName("Hotkey")==null &&
                            w.FindName("CursorList")==null && w.FindName("IslandMusicChoice")==null,
                            "editing the library does not create other page controls");
                        Click(Find<Button>(w,apply ? "Apply" : "HideButton"));
                        Assert(!w.IsVisible,"library-only edit closes without navigation");
                    }
                    finally { if(w.IsVisible) w.Close(); }
                }));
                typeof(Launcher).GetMethod("OpenSettingsPage",flags).Invoke(launcher,new object[]{null});
                inspect.Task.GetAwaiter().GetResult();
                var settings=store.Load().Settings;
                Assert(settings.TabMode==(apply ? 3 : 1) && settings.EverythingInstance=="保存测试" &&
                    settings.HideIsland && settings.HideDock,"library-only save and cancel preserve unvisited preferences");
            }
            var panel=launcher.Main;
            Assert(Find<ContentControl>(panel,"TileAlphabet").Content==null,
                "no letter controls built for a library that fits on one page");
            launcher.Show();
            panel.UpdateLayout();
            Assert(Find<ContentControl>(panel,"TileAlphabet").Content==null,"no hidden letter buttons on first paint");
            if(!SystemParameters.HighContrast)
            {
                var editor=Find<TextBox>(panel,"Search");
                editor.Focus();
                var menu=editor.ContextMenu;
                Assert(menu!=null && menu.Items.Count==0,"focus alone does not create editing commands");
                menu.PlacementTarget=editor;
                for(int i=0;i<2;i++)
                {
                    menu.IsOpen=true;
                    try
                    {
                        Assert(menu.Style!=null && menu.Items.Count==7 &&
                            menu.Items.OfType<MenuItem>().All(m=>m.CommandTarget==editor),
                            "first and repeated menu opening bind exactly one set of editor commands");
                    }
                    finally {menu.IsOpen=false;}
                }
            }
            var result=new Row {Owner=launcher,Entry=new AppEntry{Name="Alpha",Target=Path.Combine(dir,"QigeMarker.exe")},SortInitial=1};
            var rows=new List<Row>{result};
            var show=typeof(Launcher).GetMethod("ShowRows",flags);
            show.Invoke(launcher,new object[]{rows,"1 项"});
            panel.UpdateLayout();
            var list=Find<ListBox>(panel,"Results");
            var grid=FindVisual<Grid>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0),"AppTile");
            var add=grid.Children.OfType<Button>().Single(b=>AutomationProperties.GetName(b)=="收纳此软件");
            Assert(add.IsVisible && add.Command==result.Action && FindVisual<TextBlock>(add,"").Text=="\uE710",
                "a global result materializes its add button with the original icon");
            result.Saved=true;
            panel.UpdateLayout();
            Assert(!add.IsVisible && add.Command==null,"saved tiles release the hidden command binding");
            for(int i=0;i<200;i++)
                rows.Add(new Row {Owner=launcher,Entry=new AppEntry{Name="Zoom "+i,Target=Path.Combine(path,i+".exe")},Saved=true,SortInitial=26});
            show.Invoke(launcher,new object[]{rows,"201 项"});
            panel.UpdateLayout();
            var rail=(AlphabetBar)Find<ContentControl>(panel,"TileAlphabet").Content;
            Assert(rail.IsVisible && rail.Children[0].IsEnabled && rail.Children[25].IsEnabled,
                "first overflow installs the letter rail and indexes the current list");
            Click((Button)rail.Children[0]);
            Assert(rail.FilterInitial==1 && list.Items.Count==1 && rail.IsVisible,"first click filters down to one item");
            Click((Button)rail.Children[0]);
            Assert(rail.FilterInitial==0 && list.Items.Count>1,"clicking the selected letter again clears the filter");
            Click(Find<Button>(panel,"CloseButton"));
            Assert(!panel.IsVisible,"native panel command hides the correct window");
        }
    }

    static void CheckNativeBackdrop()
    {
        if(!GlassSurface.SupportsAcrylic){Console.WriteLine("SKIP Acrylic unavailable on "+Environment.OSVersion);return;}
        var w=new Window {Width=200,Height=100,ShowActivated=false,ShowInTaskbar=false,WindowStyle=WindowStyle.None};
        var glass=new DockBackdrop();
        try
        {
            w.Show();
            var front=new WindowInteropHelper(w).Handle;
            foreach(var edge in new System.Windows.Controls.Dock?[]{null,Dock.Left,Dock.Top,Dock.Right,Dock.Bottom})
            {
                var rect=new Int32Rect(30,20,120+(int)edge.GetValueOrDefault(),60);
                Assert(glass.Show(front,rect,12,edge) && glass.Handle!=IntPtr.Zero &&
                    glass.Show(front,rect,12,edge) && SendMessage(glass.Handle,0x84,IntPtr.Zero,IntPtr.Zero).ToInt64()==-1,
                    "Rust composition surface positions and passes through mouse input "+edge);
                glass.Hide();
                Assert(glass.Handle==IntPtr.Zero,"hidden backdrop "+edge);
            }
        }
        finally {glass.Dispose();glass.Dispose();w.Close();}
    }

    static void CheckSettingsFirst()
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var main=typeof(Launcher).GetField("main",flags);
        var rows=typeof(Launcher).GetField("libraryRows",flags);
        string path=Path.Combine(root,"direct-settings-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(path);
        var data=store.Load();
        data.Settings.HideIsland=true;
        data.Settings.HideDock=true;
        data.Settings.ShowTopBar=false;
        data.Entries.Add(AppEntry.FromFile(Path.Combine(dir,"QigeMarker.exe"),""));
        store.Save(data);
        using(var launcher=new Launcher(path))
        {
            Action<bool> open=apply=>{
                var inspect=app.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    var w=app.Windows.Cast<Window>().Single(window=>window.Title=="启格设置");
                    try
                    {
                        w.UpdateLayout();
                        Assert(main.GetValue(launcher)==null && Find<ListBox>(w,"Entries").Items.Count>0,
                            "opening settings from the tray loads the library with no launcher window");
                        Assert(w.FindName("SampleIcons")==null &&
                            !w.Resources.Contains("ScenicBackdrop") && w.FindName("ImagePreview")==null,
                            "unvisited appearance page decodes no sample art");
                        Assert(w.FindName("IslandMusicChoice")==null && w.FindName("IslandPetPreview")==null &&
                            w.FindName("Hotkey")==null && w.FindName("CursorList")==null,
                            "unvisited pages create no gallery, player, key editor or pet");
                        Assert(w.FindName("DockHoverSample")==null && w.FindName("DockTrayPreview")==null &&
                            w.FindName("DockReflectionSample")==null,"library opens without any Dock preview controls");
                        Assert(w.FindName("AboutUpdateSource")==null && w.FindName("AboutChangeLog")==null &&
                            w.FindName("AboutUpdateDot")!=null,"update indicator works without constructing About");
                        Find<RadioButton>(w,"DockTab").IsChecked=true;
                        Assert(Find<TextBlock>(w,"AboutVersion").Text=="v"+AppUpdate.CurrentVersion,
                            "deferred update controls have their original name scope and version");
                        var hover=Find<Canvas>(w,"DockHoverSample");
                        var tray=Find<Viewbox>(w,"DockTrayPreview");
                        var scene=Find<Border>(w,"DockShelf").Background as ImageBrush;
                        Assert(scene!=null && scene.ImageSource!=null,"Dock has its scenery even before visiting Appearance");
                        var sample=hover.Children.OfType<DockHover>().Single();
                        Assert(tray.Child!=null && Find<StackPanel>(w,"DockReflectionSample").Children.Count==3,
                            "first Dock visit prepares the hover, reflections and tray previews");
                        Find<RadioButton>(w,"IslandTab").IsChecked=true;
                        Assert(Find<Border>(w,"IslandDrop").Background==scene,"Island shares the Dock scenery");
                        Assert(Find<ComboBox>(w,"IslandMusicChoice").Items.Count>=2 && Find<ContentControl>(w,"IslandPetPreview").Content!=null,
                            "Island preview and music choices are available on first tab switch");
                        Find<RadioButton>(w,"DockTab").IsChecked=true;
                        Assert(hover.Children.OfType<DockHover>().Single()==sample,"returning to Dock reuses its animation");
                        Find<RadioButton>(w,"OptionsTab").IsChecked=true;
                        Find<ListBox>(w,"TabStyle").SelectedIndex=4;
                        Find<RadioButton>(w,"AppearanceTab").IsChecked=true;
                        w.UpdateLayout();
                        Assert(Find<ItemsControl>(w,"SampleIcons").Items.Count==5 &&
                            Find<Border>(w,"ImagePreview").Background is ImageBrush && main.GetValue(launcher)==null,
                            "first appearance visit renders the complete preview without creating the launcher");
                        Find<RadioButton>(w,"LibraryTab").IsChecked=true;
                        Find<TextBox>(w,"Filter").Text="QigeMarker";
                        Assert(Find<ListBox>(w,"Entries").Items.Count==1,"library filter works without an owner panel");
                        if(apply) Click(Find<Button>(w,"Apply"));
                        else Click(Find<Button>(w,"HideButton"));
                        Assert(!w.IsVisible,"settings-only session closes normally");
                    }
                    finally { if(w.IsVisible) w.Close(); }
                }));
                typeof(Launcher).GetMethod("OpenSettingsPage",flags).Invoke(launcher,new object[]{"LibraryTab"});
                inspect.Task.GetAwaiter().GetResult();
                Assert(main.GetValue(launcher)==null && ((List<Row>)rows.GetValue(launcher)).Count==0,
                    "closing the last editor releases its rows and preview");
            };
            open(false);
            Assert(store.Load().Settings.TabMode==data.Settings.TabMode,"cancel leaves the launch preference unchanged");
            open(true);
            Assert(store.Load().Settings.TabMode==4,"settings-only changes persist");
            launcher.Show();
            launcher.Main.UpdateLayout();
            Assert(launcher.Main.IsVisible && ((List<Row>)rows.GetValue(launcher)).Count==data.Entries.Count,
                "first panel open rebuilds the library after settings close");
        }
    }

    static void CheckDockFirst()
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        string path=Path.Combine(root,"direct-dock-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(path);
        var data=store.Load();
        data.Settings.HideDock=data.Settings.HideIsland=true;
        data.Settings.ShowTopBar=false;
        data.Settings.DockPins=new List<string>();
        data.Settings.Dock=new DockSettings {Scale=100};
        data.Entries.Add(AppEntry.FromFile(Path.Combine(dir,"QigeMarker.exe"),"工具"));
        store.Save(data);
        using(var launcher=new Launcher(path))
        {
            var resolve=typeof(Launcher).GetMethod("DockEntries",flags);
            Func<List<string>,List<AppEntry>> lookup=p=>(List<AppEntry>)resolve.Invoke(launcher,new object[]{p});
            var target=data.Entries.Single().Target;
            var pins=new List<string>{"missing.exe",target,target.ToUpperInvariant()};
            var first=lookup(pins);
            Assert(first.Count==1 && first[0].Target==target && lookup(new List<string>(pins))==first,
                "preview reuses ordered pins and omits missing or duplicate paths");
            pins.Clear();
            Assert(lookup(pins).Count==0 && lookup(new List<string>{target}).Count==1,
                "changing pins refreshes the Dock preview");
            Action<int> open=mode=>{
                var inspect=app.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                    var w=app.Windows.Cast<Window>().Single(window=>window.Title=="启格设置");
                    try
                    {
                        w.UpdateLayout();
                        var grid=Find<ListBox>(w,"DockAvailableApps");
                        var source=grid.ItemsSource;
                        Assert(Find<RadioButton>(w,"DockTab").IsChecked==true && grid.Items.Count==1 &&
                            w.FindName("Hotkey")==null && w.FindName("Entries")==null && Find<Button>(w,"Apply").IsVisible,
                            "Dock opens with its pin list and save button before binding the other pages");
                        var scale=Find<Slider>(w,"DockScale");
                        scale.Value=mode==2 ? 115 : 105;
                        if(mode==2)
                        {
                            var query=Find<TextBox>(w,"FindSetting");
                            query.Text="倒影";
                            w.UpdateLayout();
                            Assert(Find<ListBox>(w,"SettingMatches").Items.Count>=3,"search from Dock loads matching settings");
                            query.Clear();
                            var original=Views.Load<Window>("Settings.xaml");
                            try
                            {
                                using(var input=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml")))
                                foreach(System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                                    input.ReadToEnd(),"x:Name=\"(\\w+)\""))
                                {
                                    var name=match.Groups[1].Value;
                                    var expected=original.FindName(name);
                                    if(expected!=null && (w.FindName(name)==null || w.FindName(name).GetType()!=expected.GetType()))
                                        throw new Exception("deferred settings control missing: "+name);
                                }
                            }
                            finally {original.Close();}
                            Find<RadioButton>(w,"IslandTab").IsChecked=true;
                            Assert(Find<Border>(w,"IslandDrop").Background==Find<Border>(w,"DockShelf").Background,
                                "deferred Island shares Dock backdrop");
                            Find<RadioButton>(w,"LibraryTab").IsChecked=true;
                            Find<TextBox>(w,"Filter").Text="QigeMarker";
                            Assert(Find<ListBox>(w,"Entries").Items.Count==1,"deferred library can be searched");
                            Find<RadioButton>(w,"OptionsTab").IsChecked=true;
                            Find<ListBox>(w,"TabStyle").SelectedIndex=4;
                            Find<RadioButton>(w,"AppearanceTab").IsChecked=true;
                            Find<RadioButton>(w,"AboutTab").IsChecked=true;
                            Find<RadioButton>(w,"DockTab").IsChecked=true;
                            Assert(scale.Value==115 && grid.ItemsSource==source,"returning to Dock keeps edits and pin source");
                        }
                        Click(Find<Button>(w,mode==0 ? "HideButton" : "Apply"));
                        Assert(!w.IsVisible,"direct Dock settings close normally");
                    }
                    finally { if(w.IsVisible) w.Close(); }
                }));
                typeof(Launcher).GetMethod("OpenSettingsPage",flags).Invoke(launcher,new object[]{"DockTab"});
                inspect.Task.GetAwaiter().GetResult();
            };
            open(0);
            Assert(store.Load().Settings.Dock.Scale==100,"cancel restores Dock preview without loading other pages");
            open(1);
            Assert(store.Load().Settings.Dock.Scale==105,"save from Dock without switching pages");
            open(2);
            var saved=store.Load().Settings;
            Assert(saved.Dock.Scale==115 && saved.TabMode==4,"Dock and deferred controls persist together");
        }
        for(int i=1;i<3000;i++)
            data.Entries.Add(new AppEntry {Target=Path.Combine(path,"App"+i+".exe"),Name="软件 "+i,Category="工具"});
        store.Save(data);
        using(var launcher=new Launcher(path))
        {
            var inspect=app.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                var w=app.Windows.Cast<Window>().Single(window=>window.Title=="启格设置");
                try
                {
                    Find<RadioButton>(w,"LibraryTab").IsChecked=true;
                    w.UpdateLayout();
                    var list=Find<ListBox>(w,"Entries");
                    int realized=Enumerable.Range(0,list.Items.Count).Count(i=>list.ItemContainerGenerator.ContainerFromIndex(i)!=null);
                    Assert(list.Items.Count==3000 && realized>0 && realized<40,"first switch from Dock realizes only the software rows in view");
                    list.ScrollIntoView(list.Items[2999]);
                    list.UpdateLayout();
                    Assert(list.ItemContainerGenerator.ContainerFromIndex(2999)!=null,"last software row is reachable in the virtual list");
                }
                finally {w.Close();}
            }));
            typeof(Launcher).GetMethod("OpenSettingsPage",flags).Invoke(launcher,new object[]{"DockTab"});
            inspect.Task.GetAwaiter().GetResult();
            launcher.Show();
            var rows=(List<Row>)typeof(Launcher).GetField("libraryRows",flags).GetValue(launcher);
            Assert(rows.Count==3000 && rows.SequenceEqual(Launcher.SortRows(rows)) && rows.All(r=>r.Saved),
                "first launch after closing Dock preserves large-library ordering and collection state");
        }
    }

    static void CheckNativeProfile()
    {
        Assert(ProfileStore.Available,"Rust profile codec and atomic file replacement are loaded");
        var path=Path.Combine(root,"native-profile-"+Guid.NewGuid().ToString("N")+".json");
        var original=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(LibraryData));
        var png=new byte[270001];
        new Random(188).NextBytes(png);
        var apps=new List<AppEntry>();
        for(int i=0;i<3000;i++)apps.Add(new AppEntry {Target=@"X:\工具\第"+i+".exe",
            Name="😀\t\"应用\" / "+i,IconPng=i==2999?new string('z',4096):null,
            Category="分组\n甲",KeepOnPanel=i%3==0,IsNew=i%5==0,AllOnly=i%7==0,LastOpenedUtcTicks=long.MaxValue-i});
        apps[1].IconPng=BuiltInIcon.All[0].Png;
        apps[2].IconPng="Wg==";
        apps[3].IconPng="YWI=";
        var cfg=new LibraryData{Entries=apps,CategoryOrder=new List<string>{"一","二","三"},
            Settings=new Preferences{Key=79,Modifiers=2,EverythingInstance="私有",TopBarEdge=AppBarEdge.Left,
                TopBarItems=TopBarItem.None,TopBarOrder=new TopBarAppOrder{Left=new List<string>{"App A"},Right=new List<string>()},
                IslandPosition=IslandAnchor.Drop("副屏",new Rect(0,0,1100,790),new Point(0,430),new Rect(0,320,220,70)),
                IslandSourceClearedThroughUtcTicks=new Dictionary<string,long>{{"群聊",long.MaxValue},{"系统",long.MinValue}},
                IslandTodos=new List<IslandTodo>{new IslandTodo{Text="会议\u2028\n\u0000下午",Done=true}},
                DockPins=new List<string>{apps[100].Target},Dock=new DockSettings{Material=DockMaterial.Glass,Scale=97},
                Appearance=new AppearanceSettings {WallpaperBytes=png,DarkSettings=false,Opacity=78}}};
        Func<LibraryData,string> canonical=data=>{
            using(var stream=new MemoryStream()){original.WriteObject(stream,data);return Convert.ToBase64String(stream.ToArray());}
        };
        var expected=canonical(cfg);
        File.WriteAllBytes(path,Convert.FromBase64String(expected));
        LibraryData decoded;
        using(var stream=File.OpenRead(path))
            Assert(ProfileStore.TryRead(stream,out decoded) && canonical(decoded)==expected,
                "native reader preserves all 3000 entries, escaped paths, emoji, private properties, flags, dictionary and wallpaper");
        var tile=decoded.Entries[1];
        var renamed=tile.Clone();
        renamed.IconPng=null;
        Assert(tile.IconBytes!=null && tile.IconPng==apps[1].IconPng && renamed.IconBytes==null &&
            CustomIcons.ReadBytes(tile.IconBytes)!=null && decoded.Entries[2999].IconBytes.Length==3072,
            "custom icons stay binary in memory and editable clones preserve the original");
        using(var stream=File.Create(path)) Assert(ProfileStore.TryWrite(stream,decoded),"native profile writer succeeds without legacy fallback");
        using(var stream=File.OpenRead(path))
            Assert(canonical((LibraryData)original.ReadObject(stream))==expected,"older builds can read new settings exactly");
        using(var stream=File.OpenRead(path))
            Assert(ProfileStore.TryRead(stream,out decoded) && canonical(decoded)==expected,"native write and read agree");
        File.WriteAllText(path,"{\"Entries\":[],\"Settings\":{\"Dock\":{}}}",Encoding.UTF8);
        using(var stream=File.OpenRead(path))
            Assert(ProfileStore.TryRead(stream,out decoded) && decoded.Settings.Dock.Material==DockMaterial.Glass,
                "legacy missing material and UTF-8 BOM keep the old glass appearance");
        foreach(var json in new[]{"{\"Entries\":[],\"Entries\":[]}","{\"Entries\":[{\"Target\":\"\\uD800\"}]}","{\"Entries\":[}",
            "{\"Entries\":[],\"Settings\":{\"Key\":4294967296}}","{\"Entries\":[],\"Settings\":{\"Key\":12.}}",
            "{\"Entries\":[],\"Settings\":{\"Key\":1e}}","{\"Entries\":[],\"Settings\":{\"Appearance\":{\"BackgroundPng\":\"=xyz\"}}}",
            "{\"Entries\":[{\"IconPng\":\"YWL=\"}]}","{\"Entries\":[{\"IconPng\":\"Wx==\"}]}",
            "{\"Entries\":[],\"Settings\":{\"Unknown\":1}}","{\"Entries\":[]}garbage"})
        {
            File.WriteAllText(path,json);
            using(var stream=File.OpenRead(path))
                Assert(!ProfileStore.TryRead(stream,out decoded) && decoded==null && stream.Position==0,
                    "unexpected or incompatible document hands the unmodified stream to the compatibility reader");
        }
        var state=new TaskbarState{UndoAutoHide=true};
        state.Windows[887]=new TaskbarState.Appearance{Process=365,Opacity=219,Flags=2,WasLayered=true};
        using(var stream=File.Create(path)) Assert(ProfileStore.TryWrite(stream,state),"taskbar recovery data written natively");
        using(var stream=File.OpenRead(path))
        {
            TaskbarState check;
            Assert(ProfileStore.TryRead(stream,out check) && check.UndoAutoHide && check.Windows[887].Opacity==219,
                "taskbar state keeps its typed window dictionary");
        }
    }

    static void CheckNativeSurfaces()
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        Assert(DockGlassEdge.Create!=null && DockGlassEdge.ReadPixels!=null && DockGlassEdge.Release!=null &&
            DockGlassEdge.Lens!=null && GlassSurface.Native!=null,"native DWM, capture, geometry and rasterizer available");
        foreach(double scale in new[]{1.0,1.25,1.5,2.0})
        foreach(int width in new[]{39,400,973})
        {
            int w=(int)(width*scale),h=(int)(62*scale),r=h/2;
            using(var edge=new DockGlassEdge())
            {
                edge.SetPlate(new Int32Rect(-123,0,w,h),r,scale);
                var expected=(List<DockGlassEdge.EdgeSample>)typeof(DockGlassEdge).GetMethod("BuildSamples",flags).Invoke(edge,new object[]{scale});
                var actual=(DockGlassEdge.EdgeSample[])typeof(DockGlassEdge).GetField("samples",flags).GetValue(edge);
                Assert(actual.SequenceEqual(expected),"lens sample positions and alpha match at "+width+" x "+scale);
                Assert(typeof(DockGlassEdge).GetField("pixels",flags).GetValue(edge)==null,
                    "direct drawing does not retain a second frame");
                var bitmap=(BitmapSource)edge.Source;
                var pixels=new byte[w*h*4];
                bitmap.CopyPixels(pixels,w*4,0);
                var gold=new byte[pixels.Length];
                DockGlassEdge.Native(actual,actual.Length,new byte[4],4,gold,gold.Length,0);
                Assert(gold.SequenceEqual(pixels) && pixels.Any(b=>b!=0),"direct WPF drawing matches reference pixels");
            }
        }
        using(var edge=new DockGlassEdge())
        {
            var bounds=new Int32Rect(0,0,200,60);
            edge.SetPlate(bounds,30,1);
            var first=edge.Source;
            edge.SetPlate(bounds,30,1.5);
            Assert(first!=edge.Source && ((BitmapSource)edge.Source).DpiX==144,
                "a DPI change rebuilds the lens even when pixel bounds are unchanged");
        }
        var dib=new DockGlassEdge.Dib();
        var clip=new DockGlassEdge.CaptureClip();
        Assert(DockGlassEdge.Create(ref dib,80,40)==1,"allocate GDI surface");
        try
        {
            // An empty monitor clips every strip, without sampling a desktop.
            Marshal.WriteInt32(dib.Bits,-1);
            Assert(DockGlassEdge.ReadPixels(ref dib,ref clip,100,100,5)==1 && Marshal.ReadInt32(dib.Bits)==0,
                "stale pixels outside the current monitor are cleared");
        }
        finally { DockGlassEdge.Release(ref dib); }
        DockGlassEdge.Release(ref dib);
        Assert(dib.Bits==IntPtr.Zero && dib.Dc==IntPtr.Zero,"native surface releases once");
    }

    static void CheckNativePolicies()
    {
        Assert(SettingsEngine.BindAppearance!=null && SettingsEngine.DarkApps!=null,"native theme and appearance bindings available");
        for(int choice=-1;choice<=1;choice++)
        {
            var values=new SettingsEngine.Appearance {Fit=4,Opacity=-10,Transparency=125,Theme=choice};
            SettingsEngine.BindAppearance(ref values);
            Assert(values.Fit==2 && values.Opacity==0 && values.Transparency==100 && values.Theme==choice+1,
                "appearance controls normalize saved ranges and theme "+choice);
        }
        Assert(SettingsEngine.Native!=null && SettingsEngine.NormalizeDock!=null && SettingsEngine.Select!=null &&
            SettingsEngine.GridColumns!=null && SettingsEngine.Bind!=null && SettingsEngine.Resize!=null &&
            NoticeEngine.Route!=null && NoticeEngine.Sender!=null && NoticeEngine.Native!=null &&
            NoticeEngine.Merge!=null && NoticeEngine.Quiet!=null,"native preferences and notification handlers available");
        var random=new Random(187);
        bool equivalent=true;
        for(int i=0;i<7;i++)
        {
            int pane=1<<i;
            equivalent&=SettingsEngine.PageMask(i,false,false)==(pane|(i==3 ? 128 : 256)) &&
                SettingsEngine.PageMask(i,true,false)==(pane|256) && SettingsEngine.PageMask(i,false,true)==pane;
        }
        Assert(equivalent && SettingsEngine.Resize(729,529)==287 && SettingsEngine.Resize(730,530)==40 &&
            SettingsEngine.DockColumns(988,0)==7 && SettingsEngine.DockColumns(988,688)==7 &&
            SettingsEngine.DockColumns(780,80)==1,"Rust binds page content, button layout and Dock columns at size boundaries");
        for(int i=0;i<4096;i++)
        {
            var d=new SettingsEngine.Draft {Events=random.Next(128),Original=random.Next(16),Current=random.Next(16),
                OldKey=32,Key=(uint)random.Next(31,33),OldModifiers=3,Modifiers=(uint)random.Next(2,4)};
            var page=(SettingsEngine.Page)(i%7);
            equivalent&=d.Managed(page)==d.Plan(page);
        }
        Assert(equivalent,"settings navigation, dirty state, validation and save effects match in 4096 combinations");
        for(int f=0;f<64;f++)
        {
            bool bar=(f&1)!=0, merged=bar && (f&6)==2, folded=(f&16)!=0, visible=(f&8)!=0;
            int result=merged ? 1 : ((folded ? 2 : 0)|(bar && folded ? 4 : visible ? 0 : 8)|(visible && (f&32)!=0 ? 16 : 0));
            equivalent&=NoticeEngine.Route(f)==result;
        }
        Assert(equivalent && NoticeEngine.Merge(40000000,0,1,0)==1 && NoticeEngine.Merge(39999999,0,1,0)==0 &&
            NoticeEngine.Merge(60000000,0,0,1)==1 && NoticeEngine.Merge(60000001,0,0,1)==0,
            "notification placement matches all 64 combinations and burst boundaries");
        var first=new IslandNotice { Id=2,Created=DateTimeOffset.UtcNow,Source="微信",AppId="id",Title="group",Message="one" };
        var copy=new IslandNotice { Id=first.Id,Created=first.Created,Source=first.Source,AppId=first.AppId,Title=first.Title,Message=first.Message };
        var list=new List<IslandNotice>{first};
        var next=new List<IslandNotice>{copy};
        Assert(NoticeMonitor.SameToasts(list,next),"unchanged notification snapshot can reuse visible cards");
        copy.Message="two";
        Assert(!NoticeMonitor.SameToasts(list,next),"in-place toast edits still refresh visible cards");
        copy.Message=first.Message; copy.Created=first.Created.AddSeconds(1);
        Assert(!NoticeMonitor.SameToasts(list,next),"a reused notification ID does not hide a fresh arrival");
        Assert(UpdateEngine.Resume!=null && UpdateEngine.Replace!=null && UpdateEngine.Digest!=null &&
            UpdateEngine.Slow!=null && UpdateEngine.Parse!=null,"shared native update engine loaded");
        Assert(UpdateEngine.Resume(4,8,10,7)==-2 && UpdateEngine.Resume(0,8,10,6)==-1 &&
            UpdateEngine.Resume(0,8,10,4)==8 && UpdateEngine.Resume(0,10,10,4)==0,
            "clean retry, last origin, valid partial and complete prefix");
        foreach(int n in new[]{0,1,32767,32768,32769,1048577})
        {
            var path=Path.Combine(root,"hash-"+n+".bin");
            var bytes=new byte[n]; random.NextBytes(bytes);
            File.WriteAllBytes(path,bytes);
            var hash=new byte[32];
            using(var sha=SHA256.Create())
            using(var input=File.OpenRead(path))
                Assert(UpdateEngine.Digest(input.SafeFileHandle,hash,32)!=0 && sha.ComputeHash(bytes).SequenceEqual(hash),
                    "Windows SHA-256 matches managed provider for "+n+" bytes");
            File.Delete(path);
        }
    }

    static void CheckLauncherEngine()
    {
        if(IntPtr.Size!=8) return;
        CheckNativeViews();
        Assert(LauncherEngine.Start!=null && LauncherEngine.Shortcut!=null && LauncherEngine.Move!=null &&
            LauncherEngine.HitTest!=null && LauncherEngine.Scroll!=null,"native launcher exports are present");
        string name=@"Local\Qige.Tests."+Guid.NewGuid().ToString("N");
        using(var first=LauncherEngine.Acquire(name,false))
        {
            Assert(first!=null && LauncherEngine.Acquire(name,true)==null && !first.WaitOne(0),
                "a duplicate login stays hidden");
            Assert(LauncherEngine.Acquire(name,false)==null && first.WaitOne(100) && !first.WaitOne(0),
                "a second shortcut signals exactly one toggle");
        }
        using(var next=LauncherEngine.Acquire(name,true))
            Assert(next!=null,"a clean exit releases the launcher instance");
        bool hotkeys=true;
        for(uint mods=0;mods<=16;mods++)
        for(uint key=0;key<257;key++)
        {
            bool valid=mods<=15 && key>0 && key<255 && key!=0x7B &&
                (mods!=0 || (key>=0x70 && key<=0x87 && key!=0x74));
            hotkeys&=Preferences.IsValidShortcut(mods,key)==valid;
        }
        Assert(hotkeys,"native shortcut policy retains all modifiers and reserved keys");
        var tiles=new LauncherEngine.Tile[6];
        for(int i=0;i<tiles.Length;i++)
            tiles[i]=new LauncherEngine.Tile {X=134*(i%3),Y=110*(i/3),Width=132,Height=108};
        int side;
        Assert(LauncherEngine.HitTest(tiles,6,140,22,out side)==1 && side==0 &&
            LauncherEngine.HitTest(tiles,6,228,22,out side)==1 && side==1 &&
            LauncherEngine.HitTest(tiles,6,340,221,out side)==5 && side==1,
            "tile drop boundaries preserve both halves and the spare area below the last row");
        Assert(LauncherEngine.Scroll(100,4,400,221)==-1 && LauncherEngine.Scroll(100,210,400,221)==1 &&
            LauncherEngine.Scroll(100,120,400,221)==0 && LauncherEngine.Scroll(-1,218,400,221)==0,
            "dragging scrolls only at the upper and lower inner edges");
        var grid=new LauncherEngine.GridState {Count=103,Columns=8,Rows=5,Selection=39};
        LauncherEngine.Move(ref grid,1,1);
        Assert(grid.Top==1 && grid.Selection==40,"arrow navigation scrolls by one row at the page boundary");
        LauncherEngine.Move(ref grid,2,1);
        LauncherEngine.Move(ref grid,2,1);
        Assert(grid.Top==8 && grid.Selection==64,"last page stays full without a blank row");
        LauncherEngine.Move(ref grid,2,-1);
        Assert(grid.Top==5 && grid.Selection==40,"paging back from a partial page returns to the preceding boundary");
        grid.Columns=6;
        LauncherEngine.Move(ref grid,0,0);
        Assert(grid.Top==6 && grid.Selection==40,"resizing retains the selected app");
    }

    static void CheckNativeViews()
    {
        Assert(PanelEngine.Pinyin!=null && Enumerable.Range(0x4e00,0x9fff-0x4e00+1)
            .All(c=>PanelEngine.Pinyin((ushort)c)==AlphabetBar.ChineseInitial((char)c)),
            "native pinyin initials match managed CP936 for all U+4E00 to U+9FFF");
        var mixed=new[]{" QQ","Ａ","QQ","qq","启格","启格","影音","  ü","1","🤔","Z","ｚ","a","  ","\t工具"};
        var rows=mixed.Select(name=>new Row {Entry=new AppEntry {Name=name},SortInitial=AlphabetBar.Initial(name)}).ToList();
        Assert(Launcher.SortRows(rows).SequenceEqual(rows.OrderBy(row=>row.SortInitial)
            .ThenBy(row=>row.Name,StringComparer.CurrentCultureIgnoreCase)) &&
            AlphabetBar.Initial("\t工具")==7 && AlphabetBar.Initial("  ü")==21 && AlphabetBar.Initial("Ａ")==1,
            "stable catalog order with duplicate names, case, diacritics and full-width letters");
        Assert(PanelEngine.Startup!=null && PanelEngine.Layout!=null && PanelEngine.Grid!=null &&
            PanelEngine.Key!=null && PanelEngine.Strip!=null && PanelEngine.Initials!=null &&
            VectorOutline.Native!=null && LauncherFiles.NativeLink!=null,"native panel, top bar, drawing and shell readers are bound");
        Func<bool,bool,string> sequence=(show,reserve)=>String.Join(",",Enumerable.Range(0,6)
            .Select(i=>PanelEngine.Next(show,reserve,i)).TakeWhile(p=>p!=PanelEngine.Phase.Done));
        Assert(sequence(true,false)=="Show,Island,Dock,Update" && sequence(true,true)=="Reserve,Show,Island,Dock,Update" &&
            sequence(false,true)=="Island,Dock,Update" && sequence(false,false)=="Island,Dock,Update",
            "first frame precedes background services, reserved screen bounds are prepared first, login stays silent");
        var query=PanelEngine.Focus.Search|PanelEngine.Focus.Editor|PanelEngine.Focus.Query;
        Assert(PanelEngine.Key(27,0,query|PanelEngine.Focus.Filter)==PanelEngine.Command.ClearLetter &&
            PanelEngine.Key(27,0,query)==PanelEngine.Command.ClearSearch &&
            PanelEngine.Key(27,0,0)==PanelEngine.Command.Hide && PanelEngine.Key(27,0,PanelEngine.Focus.Drag)==PanelEngine.Command.CancelDrag,
            "Escape leaves drag, letter filter, search and panel in the correct order");
        Assert(PanelEngine.Key(13,0,query|PanelEngine.Focus.Composing)==PanelEngine.Command.None &&
            PanelEngine.Key(37,0,query)==PanelEngine.Command.None && PanelEngine.Key(40,0,query)==PanelEngine.Command.LeaveEditor &&
            PanelEngine.Key(86,2,PanelEngine.Focus.Grid)==PanelEngine.Command.Paste &&
            PanelEngine.Key(13,0,PanelEngine.Focus.Button|PanelEngine.Focus.Results)==PanelEngine.Command.None &&
            PanelEngine.Key(116,0,PanelEngine.Focus.Repeat)==PanelEngine.Command.Consume &&
            PanelEngine.Key(13,0,PanelEngine.Focus.Grid)==PanelEngine.Command.Launch,"IME, caret, button, paste and repeat handling");
        bool layout=true;
        for(int mode=0;mode<5;mode++)
        for(int flags=0;flags<32;flags++)
        {
            var panel=new PanelEngine.Panel { Mode=mode,Flags=flags };
            PanelEngine.Layout(ref panel);
            bool active=(flags&1)!=0 && (flags&4)==0 && mode!=3 && (mode!=0 || (flags&2)!=0);
            bool bottom=mode==1 && (flags&1)!=0;
            int inset=(flags&16)==0 ? 150 : 194;
            layout&=(panel.Visible!=0)==active && panel.GroupRow==(mode==1 ? 0 : mode==2 ? 1 : 2) &&
                panel.GroupInset==(mode==2 ? 0 : mode!=1 && (flags&8)!=0 ? inset : 48) &&
                panel.SearchStart==(bottom ? 96 : 52) && panel.SearchEnd==(bottom ? inset : 52) &&
                panel.StatusEnd==((flags&16)!=0 ? 54 : 14) && panel.SearchRow==(bottom ? 2 : 0);
        }
        Assert(layout,"all group rail modes and search/settings combinations keep their original insets");
        bool grid=true;
        foreach(int n in new[]{0,1,24,39,40,41,103,3000})
        foreach(double width in new[]{99.0,719.5,1056,1180,2400})
        foreach(int top in new[]{-1,0,4,30,300})
        {
            var v=new PanelEngine.Viewport{Width=width,Height=560,RowHeight=108,Count=n,Top=top};
            PanelEngine.Grid(ref v);
            int columns=Math.Max(1,(int)(width/132)),last=Math.Max(0,(n+columns-1)/columns-5);
            int row=Math.Max(0,Math.Min(last,top)),capacity=5*columns,pages=Math.Max(1,(n+capacity-1)/capacity);
            grid&=v.Columns==columns && v.Rows==5 && v.Last==last && v.Top==row && v.First==row*columns &&
                v.Visible==Math.Min(n-row*columns,capacity) && v.Pages==pages && v.Page==(row==last ? pages : row/5+1);
        }
        Assert(grid,"fractional layouts, empty collections and partial last pages keep the selected row visible");
        byte[] letters={1,26,0,1,2,26};
        var output=new int[letters.Length];
        uint available;
        Assert(PanelEngine.Initials(letters,letters.Length,1,output,out available)==2 && output[0]==0 &&
            output[1]==3 && available==((1u<<25)|3u) && PanelEngine.Initials(null,0,0,null,out available)==0 &&
            available==0,"initial filter preserves stable order and can clear all letters");
        string profile=Path.Combine(dir,"工具","独立工作区.lnk");
        var buffer=Marshal.AllocCoTaskMem(69632*2);
        try
        {
            Assert(LauncherFiles.NativeLink(profile,buffer,10)==-1 && LauncherFiles.NativeLink(profile,buffer,69632)==1 &&
                Marshal.PtrToStringUni(IntPtr.Add(buffer,131072))=="--workspace test","Rust reads link arguments without starting the target");
        }
        finally { Marshal.FreeCoTaskMem(buffer); }
        var link=LauncherFiles.ReadShortcut(profile,true);
        Assert(link!=null && link.Target==Path.Combine(dir,"工具","QigeStudio.exe") && link.Arguments=="--workspace test" &&
            link.WorkingDirectory=="" && LauncherFiles.ReadShortcut(Path.Combine(dir,"QigeMarker.lnk"),true).Target==Path.Combine(dir,"QigeMarker.exe"),
            "native shortcut reads retain non-ASCII paths, arguments and default directories");
        var example=new VectorOutline.Segment[9];
        Assert(VectorOutline.Native(0,300,64,31,1,16,90,example,example.Length)==9 &&
            example[2].X==210 && example[3].Y==-15 && example[8].X==1 && example[8].Y==32 &&
            VectorOutline.Native(0,72,64,31,1,16,90,example,example.Length)==7 &&
            example[1].Y==-15 && VectorOutline.Native(1,370,220,28,3,0,12,example,9)==9 &&
            example[2].X==355 && example[4].Y==217 && example[8].Verb==-1,"Dock lift and island shoulders use the original arcs");
    }

    static void CheckTopBarWindowPreview(DockApplication running)
    {
        var view=new TopBarView();
        view.Configure(new Preferences {ShowTopBar=true,TopBarRunningApps=true,TopBarItems=TopBarItem.None});
        var apps=view.Running;
        var bar=new Window { WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
            ShowActivated=false,ShowInTaskbar=false,Left=160,Top=0,Width=480,Height=34,Content=view.Root };
        try
        {
            bar.Show();
            apps.SetWindows(new List<DockApplication>{running});
            bar.UpdateLayout();
            var anchor=apps.Strip.Children.OfType<Button>().Single();
            IslandNotice selected=null;
            apps.SelectWindow=(path,target)=>selected=target;
            Assert(apps.ShowPreview(anchor),"top bar opens the live preview for a minimized window");
            var surface=apps.Preview.Surface;
            surface.UpdateLayout();
            var row=((StackPanel)((Border)surface).Child).Children.OfType<StackPanel>().Single();
            var card=row.Children.OfType<Button>().Single();
            var body=(StackPanel)card.Content;
            var slot=(Border)body.Children[1];
            var bounds=slot.TransformToAncestor(surface).TransformBounds(new Rect(slot.RenderSize));
            Assert(bounds.Height>=100 && bounds.Width>=175 && bounds.Top>=28 &&
                new Rect(surface.RenderSize).Contains(bounds) && card.ActualHeight>=bounds.Height+30,
                "the complete thumbnail fits below the title inside the top bar popup "+surface.RenderSize+" / "+bounds);
            var title=((DockPanel)body.Children[0]).Children.OfType<TextBlock>().Single();
            Assert(title.FontWeight==FontWeights.Normal && title.TextTrimming==TextTrimming.CharacterEllipsis &&
                card.ToolTip==null && FindVisual<Button>(card,"CloseWindow")!=null,
                "preview uses its own title and close button without inheriting the top bar tooltip");
            Click(card);
            Assert(selected!=null && selected.TargetWindow==running.Handles.Single() && apps.Preview==null,
                "selecting a top bar thumbnail targets exactly its window and dismisses the preview");
            view.Configure(new Preferences {ShowTopBar=true,TopBarRunningApps=true,TopBarSplitApps=true,TopBarItems=TopBarItem.None});
            apps.SetPins(new[]{running.Entry});
            bar.UpdateLayout();
            var dockButton=apps.Strip.Children.OfType<Button>().Single();
            Assert(Canvas.GetLeft(dockButton)>240 && apps.ShowPreview(dockButton) && apps.Preview.IsAnchoredTo(dockButton),
                "a running split pin has exactly one live preview anchor on the right");
            AppEntry revealed=null;
            apps.RevealFile=file=>revealed=file;
            AppEntry opened=null,elevated=null;
            apps.LaunchNew=file=>opened=file;
            apps.RunAsAdmin=file=>elevated=file;
            apps.Properties=file=>{};
            apps.SetForeground(running.Handles.Single());
            Assert(AutomationProperties.GetItemStatus(dockButton)=="当前窗口","top bar marks the active task on its pin");
            apps.SetForeground(IntPtr.Zero);
            Assert(AutomationProperties.GetItemStatus(dockButton)=="运行中","a background pin keeps its running marker");
            var signal=DateTimeOffset.UtcNow;
            var mark=((Grid)dockButton.Content).Children.OfType<System.Windows.Shapes.Ellipse>().Single();
            apps.SetAlerts(new Dictionary<string,DateTimeOffset>{{running.Entry.Target,signal}});
            Assert(mark.IsVisible,"a non-chat program can flash its exact taskbar icon");
            apps.SetForeground(running.Handles.Single());
            apps.SetForeground(IntPtr.Zero);
            apps.SetAlerts(new Dictionary<string,DateTimeOffset>{{running.Entry.Target,signal}});
            Assert(!mark.IsVisible,"returning to the program acknowledges its taskbar alert");
            apps.SetAlerts(new Dictionary<string,DateTimeOffset>{{running.Entry.Target,signal.AddSeconds(1)}});
            Assert(mark.IsVisible,"a later notification lights the same icon again");
            apps.SetAlerts(null);
            apps.InvokeIcon(dockButton,ModifierKeys.Shift);
            apps.InvokeIcon(dockButton,ModifierKeys.Shift|ModifierKeys.Control);
            var info=Launcher.AdminStartInfo(running.Entry);
            Assert(opened==running.Entry && elevated==running.Entry && info.Verb=="runas" && info.UseShellExecute &&
                !Launcher.CanRunAsAdmin(new AppEntry{Target=AppEntry.ShellPrefix+"Test!App"}),
                "new-window and elevation gestures select the program without invoking Explorer or UAC in tests");
            selected=null;
            apps.InvokeIcon(dockButton,ModifierKeys.Control);
            Assert(selected!=null && selected.TargetWindow==running.Handles.Single(),"Ctrl+click selects a verified window");
            Assert(apps.ShowPreview(dockButton),"split preview reopens after a keyboard modifier");
            OpenContextMenuAt(bar,dockButton.TranslatePoint(new Point(12,12),bar));
            var fileItem=dockButton.ContextMenu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"打开文件所在位置"));
            Assert(dockButton.ContextMenu.IsOpen && apps.Preview==null,"right-click on a pin replaces the preview with file actions");
            var labels=dockButton.ContextMenu.Items.OfType<MenuItem>().Select(i=>i.Header as string).ToList();
            Assert(new[]{"最近和常用","打开新窗口","属性","还原","最大化","关闭窗口"}.All(labels.Contains) &&
                !labels.Any(label=>label.Contains("固定")),
                "the right-side menu keeps window and file commands without changing Dock pins");
            fileItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            dockButton.ContextMenu.IsOpen=false;
            Assert(revealed==running.Entry,"file location targets the selected application");
            apps.SetPins(new AppEntry[0]);
            bar.UpdateLayout();
            var leftButton=apps.Strip.Children.OfType<Button>().Single();
            OpenContextMenuAt(bar,leftButton.TranslatePoint(new Point(12,12),bar));
            labels=leftButton.ContextMenu.Items.OfType<MenuItem>().Select(i=>i.Header as string).ToList();
            Assert(leftButton.ContextMenu.IsOpen && labels.Contains("打开文件所在位置") &&
                labels.Contains("关闭窗口") && !labels.Any(label=>label.Contains("固定")),
                "the left-side menu also omits Dock pin commands");
            leftButton.ContextMenu.IsOpen=false;
            apps.LaunchNew=null;
            var chat=RunningSample(0);
            var unread=new MessageHint("微信",new IslandNotice { Source="微信",Created=DateTimeOffset.Now },m=>{});
            apps.SetWindows(new List<DockApplication>{chat});
            apps.SetPins(new[]{chat.Entry});
            apps.SetMessage(unread,true);
            bar.UpdateLayout();
            var alert=apps.Strip.Children.OfType<Button>().Single();
            var art=(Grid)alert.Content;
            var image=art.Children.OfType<Image>().Single();
            var dot=art.Children.OfType<System.Windows.Shapes.Ellipse>().Single();
            Assert(Canvas.GetLeft(alert)>240 && dot.IsVisible && !dot.HasAnimatedProperties &&
                image.HasAnimatedProperties==SystemParameters.ClientAreaAnimation,
                "split unread alert blinks only the pinned artwork and respects reduced motion");
            apps.SetWindows(new List<DockApplication>());
            bar.UpdateLayout();
            Assert(apps.Strip.Children.OfType<Button>().Single()==alert && dot.IsVisible,
                "a tray-only alert stays on the pin without a duplicate on the left");
            apps.SetMessage(unread,false);
            bar.UpdateLayout();
            Assert(!dot.IsVisible && !image.HasAnimatedProperties && image.Opacity==1,"reading a message stops the animation and clears the badge");
            apps.SetWindows(new List<DockApplication>{running});
            view.Configure(new Preferences {ShowTopBar=true,TopBarRunningApps=true,TopBarItems=TopBarItem.None});
            bar.UpdateLayout();
            anchor=apps.Strip.Children.OfType<Button>().Single();
            Assert(apps.ShowPreview(anchor),"top bar preview can reopen after selection");
            surface=apps.Preview.Surface;
            surface.UpdateLayout();
            row=((StackPanel)((Border)surface).Child).Children.OfType<StackPanel>().Single();
            card=row.Children.OfType<Button>().Single();
            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Right)
                { RoutedEvent=UIElement.PreviewMouseRightButtonDownEvent });
            var menu=anchor.ContextMenu;
            var only=menu.Items.OfType<MenuItem>().Single();
            Assert(menu.IsOpen && apps.Preview==null && !apps.ShowPreview(anchor) &&
                Equals(only.Header,"关闭其他全部窗口") && !only.IsEnabled,
                "right-click removes the thumbnail and never offers to close the last window");
            menu.IsOpen=false;
            OpenContextMenuAt(bar,anchor.TranslatePoint(new Point(12,12),bar));
            Assert(menu.IsOpen && apps.Preview==null && !apps.ShowPreview(anchor) &&
                menu.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"关闭其他全部窗口") && !item.IsEnabled) &&
                menu.Items.OfType<MenuItem>().Any(item=>Equals(item.Header,"移到左端")),
                "right-clicking the app icon restores its placement commands without a thumbnail");
            menu.IsOpen=false;
        }
        finally { apps.ClosePreview();bar.Close(); }
    }

    static async Task CheckTrayWake()
    {
        // Only a private copy of the fixture is used, never an installed client or its event.
        string folder=Path.Combine(root,"托盘测试 "+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string exe=Path.Combine(folder,"v2rayN.exe");
        File.Copy(typeof(Test).Assembly.Location,exe);
        try
        {
            using(var fixture=Process.Start(new ProcessStartInfo(exe,"--dock-window "+Process.GetCurrentProcess().Id)
                { UseShellExecute=false,CreateNoWindow=true }))
            {
                IntPtr handle=IntPtr.Zero;
                try
                {
                    for(int i=0;i<100 && fixture.MainWindowHandle==IntPtr.Zero;i++) { await Task.Delay(40);fixture.Refresh(); }
                    handle=fixture.MainWindowHandle;
                    uint pid=(uint)fixture.Id;
                    DateTime start=fixture.StartTime;
                    Assert(handle!=IntPtr.Zero && ShowWindowAsync(handle,0),"hide the isolated tray fixture");
                    for(int i=0;i<80 && DockWindows.IsWindowVisible(handle);i++) await Task.Delay(25);
                    Assert(!DockWindows.IsWindowVisible(handle) && !DockWindows.ActivateTrayOwner(pid,start,"v2rayN") &&
                        !DockWindows.IsWindowVisible(handle),"a missing wake event must not force-show a hidden window");
                    string name;
                    using(var hash=MD5.Create())
                        name=String.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(exe)).Select(b=>b.ToString("x2")));
                    using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,name))
                    {
                        Assert(!DockWindows.ActivateTrayOwner(pid,start.AddSeconds(-1),"v2rayN") && !wake.WaitOne(0),
                            "a stale tray process must not wake a replacement");
                        var tray=new SystemTray();
                        var live=new SystemTray();
                        var icon=new SystemTray.Item {Name="v2rayN",ProcessName="v2rayN",Owner=pid,
                            Activate=()=>DockWindows.ActivateTrayOwner(pid,start,"v2rayN")};
                        tray.Pinned.Add(icon);
                        int toggles=0;
                        live.Pinned.Add(new SystemTray.Item {Name=icon.Name,Activate=()=>{toggles++;return true;}});
                        tray.Merge(live);
                        Assert(icon.Activate() && wake.WaitOne(0) && toggles==0,"use the app wake event instead of toggling its tray icon");
                        var app=new SystemTray.Item {Owner=pid};
                        app.Windows.Add(new TrayWindow {Handle=handle,Process=pid,Run=c=>{toggles++;return true;}});
                        tray.MergeWindows(new[]{app});
                        Assert(icon.Activate() && wake.WaitOne(0) && toggles==0 && !DockWindows.IsWindowVisible(handle),
                            "merged tray tiles still let the application restore its own window");
                        var other=new SystemTray();
                        var cached=new SystemTray.Item {Owner=pid,ProcessName="Other",Activate=()=>{toggles++;return true;}};
                        other.Pinned.Add(cached);
                        app.Windows[0].Run=c=>false;
                        other.MergeWindows(new[]{app});
                        Assert(cached.Activate() && toggles==1,"a disappeared window retries its own live tray action");
                    }
                }
                finally
                {
                    if(!fixture.HasExited && handle!=IntPtr.Zero) PostMessage(handle,0x0010,IntPtr.Zero,IntPtr.Zero);
                    if(!fixture.WaitForExit(2000)) { fixture.Kill();fixture.WaitForExit(3000); }
                }
            }
        }
        finally { File.Delete(exe);Directory.Delete(folder); }
    }

    static async Task CheckWindowSnapshot()
    {
        using(var fixture=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            "--dock-window "+Process.GetCurrentProcess().Id){ UseShellExecute=false,CreateNoWindow=true }))
        {
            try
            {
                DockApplication tile=null;
                List<DockApplication> list=null;
                for(int i=0;i<80 && tile==null;i++)
                {
                    await Task.Delay(50);
                    list=DockWindows.Read();
                    tile=list.FirstOrDefault(a=>a.Window.TargetProcess==fixture.Id);
                }
                Assert(tile!=null && tile.Handles.Count==1 && tile.Window.TargetProcessStarted==fixture.StartTime,
                    "minimized applications retain their taskbar window and process lifetime");
                var again=DockWindows.Read(list).First(a=>a.Window.TargetProcess==fixture.Id);
                Assert(Object.ReferenceEquals(tile.Entry,again.Entry),"a live window reuses its verified catalog entry");
                CheckTopBarWindowPreview(tile);
                tile.Window.TargetProcessStarted=fixture.StartTime.AddSeconds(-1);
                var changed=DockWindows.Read(list).First(a=>a.Window.TargetProcess==fixture.Id);
                Assert(!Object.ReferenceEquals(tile.Entry,changed.Entry),"changed process lifetime rejects stale metadata");
                await CheckTopBarGroup(fixture,changed.Entry);
            }
            finally
            {
                if(!fixture.HasExited && (!fixture.CloseMainWindow() || !fixture.WaitForExit(1500))) fixture.Kill();
            }
        }
    }

    static async Task CheckTopBarGroup(Process first,AppEntry entry)
    {
        var view=new TopBarView();
        view.Configure(new Preferences { ShowTopBar=true,TopBarRunningApps=true,TopBarSplitApps=true,TopBarItems=TopBarItem.None });
        var apps=view.Running;
        var bar=new Window { Width=520,Height=34,Content=view.Root,WindowStyle=WindowStyle.None,ShowActivated=false,ShowInTaskbar=false };
        using(var second=Process.Start(new ProcessStartInfo(typeof(Test).Assembly.Location,
            "--dock-window "+Process.GetCurrentProcess().Id){UseShellExecute=false,CreateNoWindow=true}))
        try
        {
            DockApplication task=null;
            for(int i=0;i<80 && task==null;i++)
            {
                await Task.Delay(50);
                task=DockWindows.Read().FirstOrDefault(a=>a.Matches(entry.Target) && a.Handles.Count==2);
            }
            Assert(task!=null,"grouped task has two test windows");
            var group=DockWindowPreview.Resolve(entry.Target,task.Handles);
            Assert(group.Count==2 && group.Any(t=>t.TargetProcess==first.Id && t.TargetProcessStarted==first.StartTime) &&
                group.Any(t=>t.TargetProcess==second.Id && t.TargetProcessStarted==second.StartTime),"group contains only the two owned fixtures");
            bar.Show();
            apps.SetWindows(new List<DockApplication>{task});
            apps.SetPins(new[]{entry});
            bar.UpdateLayout();
            var button=apps.Strip.Children.OfType<Button>().Single();
            TopBarMousePress(button,1);
            TopBarMousePress(button,2);
            Assert(apps.Preview!=null && apps.Preview.Matches(new List<DockApplication>{task}),
                "double-clicking a grouped task opens the live thumbnail picker");
            IslandNotice chosen=null;
            apps.SelectWindow=(path,item)=>chosen=item;
            apps.SetForeground(group[0].TargetWindow);
            apps.InvokeIcon(button,ModifierKeys.Control);
            Assert(apps.Preview==null && chosen!=null && chosen.TargetWindow==group[1].TargetWindow,
                "Ctrl+click advances to another window instead of minimizing");
            OpenContextMenuAt(bar,button.TranslatePoint(new Point(12,12),bar));
            var commands=button.ContextMenu.Items.OfType<MenuItem>().ToList();
            Assert(commands.Any(c=>Equals(c.Header,"打开的窗口 (2)") && c.Items.Count==2) &&
                commands.Any(c=>Equals(c.Header,"关闭其他全部窗口") && c.IsEnabled),"grouped menu lists individual windows and close-others");
            var close=commands.Single(c=>Equals(c.Header,"关闭所有窗口"));
            button.ContextMenu.IsOpen=false;
            close.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(first.WaitForExit(3000) && second.WaitForExit(3000),"close-all requests normal shutdown of both test windows");
        }
        finally
        {
            apps.ClosePreview();
            bar.Close();
            if(!second.HasExited) second.CloseMainWindow();
        }
    }

    static void CheckNativeCore()
    {
        if(IntPtr.Size!=8) return;
        Assert(CatalogSearch.Native!=null && DockHover.Native!=null && DockSpring.Native!=null &&
            DockIconMotion.Native!=null && DockGlassEdge.Native!=null && TopBarRunningApps.Native!=null &&
            TopBarPerformance.Native!=null && IslandAnchor.Native!=null && TopBarPlacement.Native!=null &&
            LabelContrast.Native!=null && IconContrast.Native!=null &&
            DockWindows.NativeIdentity!=null && DockWindows.NativeWindows!=null,
            "all native modules are loaded from the embedded library");
        using(var me=Process.GetCurrentProcess())
        {
            long created;
            int pkg;
            var buffer=new char[32768+256];
            int len=DockWindows.NativeIdentity((uint)me.Id,0,0,out created,buffer,buffer.Length,out pkg);
            Assert(len>0 && new string(buffer,256,len).Equals(me.MainModule.FileName,StringComparison.OrdinalIgnoreCase) &&
                DateTime.FromFileTime(created)==me.StartTime,"native identity preserves path and creation time");
            Assert(DockWindows.NativeIdentity((uint)me.Id,created,0,out created,buffer,buffer.Length,out pkg)==0,
                "a matching process lifetime skips image and package name queries");
            var snapshot=new DockWindows.WindowItem[64];
            Assert(DockWindows.NativeWindows((uint)me.Id,IntPtr.Zero,1,snapshot,snapshot.Length)>=0,
                "window snapshot succeeds on an isolated desktop");
        }
        foreach(DockHoverStyle style in Enum.GetValues(typeof(DockHoverStyle)))
        {
            bool equal=true;
            for(int i=-40;i<=40;i++)
            foreach(bool fixedWidth in new[]{true,false})
            {
                double distance=i/13.0;
                var expected=DockHover.Managed(style,distance,fixedWidth,12,220,35,40);
                DockIconMotion.Pose pose;
                DockHover.Native((int)style,distance,fixedWidth?1:0,12,220,35,40,out pose);
                equal&=Math.Abs(expected.Zoom-pose.Zoom)+Math.Abs(expected.X-pose.X)+
                    Math.Abs(expected.Y-pose.Y)+Math.Abs(expected.Angle-pose.Angle)<1e-9;
            }
            Assert(equal,"Rust hover matches managed frames for "+style);
        }
        foreach(int hz in new[]{30,60,90,120,144,240})
        {
            var a=new DockSpring(1);
            var b=new DockSpring(1);
            bool equal=true;
            for(int i=0;i<hz;i++)
            {
                double target=i<hz/3?1.52:1;
                bool actual=a.Advance(target,1.0/hz,38,.97,.0005);
                bool expected=b.Managed(target,1.0/hz,38,.97,.0005);
                equal&=actual==expected && Math.Abs(a.Value-b.Value)<1e-9;
            }
            Assert(equal,"Rust spring matches managed values and settle frame at "+hz+"Hz");
        }
        var rgba=new byte[73*59*4];
        var random=new Random(13);
        for(int i=0;i<6;i++)
        {
            if(i>0) random.NextBytes(rgba);
            if(i==2) for(int n=0;n<rgba.Length;n+=4) rgba[n]=rgba[n+1]=rgba[n+2]=255;
            Int32Rect a,b;
            Assert(IconContrast.Native(rgba,rgba.Length,73,59,out a)==IconContrast.Managed(rgba,73,59,out b) && a==b,
                "opacity, crop and contrast agree for bitmap "+i);
        }
        var frame=new byte[4];
        var screen=new byte[]{45,51,92,255};
        var samples=new[]{new DockGlassEdge.EdgeSample{Light=12,Reflection=85,Alpha=97}};
        Assert(DockGlassEdge.Native(samples,1,screen,4,frame,4,1)==1 && frame.SequenceEqual(new byte[]{27,28,41,97}) &&
            DockGlassEdge.Native(samples,1,screen,4,frame,4,1)==0,"premultiplied glass skips identical frames");
        var perf=new TopBarPerformance();
        perf.Sample(TopBarItem.Memory|TopBarItem.Cpu);
        Assert(perf.Memory>=0 && perf.Memory<=100 && perf.Cpu==-1,"native performance counters start with no CPU delta");
        perf.Sample(0);
        Assert(perf.Cpu==-1 && perf.Memory==-1,"disabled counters reset");
        foreach(Dock edge in Enum.GetValues(typeof(Dock)))
        {
            var area=new Rect(-2000,-240,1800,900);
            var point=new Point(edge==Dock.Left?-2000:edge==Dock.Right?-200:-1400,edge==Dock.Top?-240:edge==Dock.Bottom?660:100);
            var anchor=IslandAnchor.Drop("monitor",area,point,new Rect(-1800,-140,300,90));
            var loc=anchor.Locate(area,new Size(400,290));
            Assert(anchor.Side==edge && area.Contains(new Rect(loc,new Size(400,290))),
                "snapping and expanding on negative coordinates at "+edge);
        }
    }

    static void CheckNativeCatalog()
    {
        if(IntPtr.Size!=8) return;
        var controls=new List<SettingsFinder.Result> {
            new SettingsFinder.Result{Title="切换网络",Keywords="网络 WiFi 设置"},
            new SettingsFinder.Result{Title="WiFi 连接",Keywords="WiFi 连接 网络"},
            new SettingsFinder.Result{Title="WiFi",Keywords="WiFi 设置"},
            new SettingsFinder.Result{Title="A B",Keywords="A B 组"},
            new SettingsFinder.Result{Title="A",Keywords="A group B"},
            new SettingsFinder.Result{Title="天气",Keywords="顶栏 天气城市"},
            new SettingsFinder.Result{Title="café",Keywords="Café e\u0301 中文💡"}
        };
        var settings=new CatalogSearch(controls);
        foreach(var term in new[]{"wifi","A B","A","顶栏 天气","设置 wifi","天气城市","CAFE","é","e\u0301","💡","不存在"})
        {
            var words=term.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            var expectedSettings=controls.Where(r=>words.All(t=>r.Keywords.IndexOf(t,StringComparison.OrdinalIgnoreCase)>=0))
                .OrderByDescending(r=>r.Title.Equals(term,StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(r=>r.Title.IndexOf(term,StringComparison.OrdinalIgnoreCase)>=0);
            Assert(settings.Match(controls,term,words).SequenceEqual(expectedSettings),"native setting title and keyword order for "+term);
        }
        var rows=new List<Row>();
        int n=0;
        foreach(string name in new[]{"Win","we","WeChat","微信","企业微信","WeWork","i","İstanbul","应用1","e\u0301","\u00e9","Größe","Résumé","café","a-b","A B","你好💡","中文软件"})
        {
            var entry=new AppEntry{Name=name,Target=@"C:\Tools\"+name+" "+(++n)+".exe",Category="常用分组"};
            rows.Add(new Row { Entry=entry,SearchFileNames=new[]{name+".lnk","微信"+n+".exe"} });
        }
        foreach(CatalogSearch.Mode mode in Enum.GetValues(typeof(CatalogSearch.Mode)))
        {
            CatalogSearch index=null;
            foreach(string query in new[]{"Win","we","WE","组","A B","应用1","微信","微信12","e\u0301","💡","微信 企","é","lnk","exe","i","ss","a-b","C:\\Tools","We 常用"," 1 ","Größe","中文"})
            {
                string[] terms=query.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
                var actual=CatalogSearch.Filter(ref index,rows,mode,query,terms);
                IEnumerable<Row> expected;
                if(mode==CatalogSearch.Mode.Panel)
                    expected=rows.Select(r=>new { Row=r, Rank=AppEntry.SearchRank(r.Name,r.SearchFileNames,query,terms) })
                        .Where(m=>m.Rank>=0).OrderBy(m=>m.Rank).Select(m=>m.Row);
                else
                {
                    expected=rows.Where(r=>AppEntry.MatchesTerms(r.SearchText,terms));
                    if(mode==CatalogSearch.Mode.Dock)
                        expected=expected.OrderBy(r=>r.Name.StartsWith(query,StringComparison.CurrentCultureIgnoreCase)?0:1);
                }
                Assert(actual!=null && actual.SequenceEqual(expected),"stable native "+mode+" ranking for "+query);
            }
        }
    }

    static void CheckProcessScan()
    {
        if(IntPtr.Size!=8) return;
        using(var me=Process.GetCurrentProcess())
        {
            var pid=(uint)me.Id;
            var session=(uint)me.SessionId;
            var exe=Path.GetFileName(me.MainModule.FileName).ToUpperInvariant();
            var scan=new ProcessScan(new[]{"a.exe","不存在的程序.exe",exe,"another app.exe"});
            uint[] pairs,second;
            var count=scan.Read(session,0,false,out pairs);
            Assert(count>0 && Enumerable.Range(0,count).Any(i=>pairs[i*2]==pid && pairs[i*2+1]==1),
                "Rust scanner matches the calling executable case-insensitively");
            count=scan.Read(session,pid,false,out second);
            Assert(count>=0 && Object.ReferenceEquals(second,pairs) && Enumerable.Range(0,count).All(i=>pairs[2*i]!=pid),
                "native scans reuse their buffer and skip the launcher");
            Assert(scan.Read(UInt32.MaxValue,0,false,out pairs)==0,"native scans exclude other sessions");
            var packages=new ProcessScan(new string[0]);
            count=packages.Read(session,0,true,out pairs);
            Assert(count>0 && Enumerable.Range(0,count).Any(i=>pairs[2*i]==pid && pairs[2*i+1]==0),
                "a package-only catalog keeps process candidates for identity checks");
            Assert(packages.Read(session,0,false,out pairs)==0,"an empty executable set does not admit unrelated processes");
        }
    }

    static void TopBarMousePress(Button button,int count)
    {
        // Exercise the button's WPF press filter without sending global input.
        var press=new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left)
            {RoutedEvent=UIElement.PreviewMouseLeftButtonDownEvent};
        typeof(MouseButtonEventArgs).GetProperty("ClickCount").SetValue(press,count,null);
        button.RaiseEvent(press);
        if(!press.Handled) Click(button);
    }

    static void CheckSplitSettings()
    {
        Window editor;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
            editor=(Window)System.Windows.Markup.XamlReader.Load(stream);
        var original=new Preferences {ShowTopBar=true,TopBarOrder=new TopBarAppOrder()};
        int changes=0;
        var page=new TopBarSettings(editor,original,()=>changes++);
        var split=Find<CheckBox>(editor,"TopBarSplitApps");
        var running=Find<CheckBox>(editor,"TopBarRunningApps");
        Assert(split.IsChecked==false,"split bar is opt-in");
        split.IsChecked=true;
        var draft=new Preferences();
        page.Read(draft);
        Assert(changes==1 && draft.TopBarRunningApps && draft.TopBarSplitApps && !original.TopBarRunningApps &&
            !original.TopBarSplitApps,"enabling split updates both preview switches once without editing saved settings");
        split.IsChecked=false;
        page.Read(draft);
        Assert(changes==2 && draft.TopBarRunningApps && !draft.TopBarSplitApps && draft.TopBarOrder==original.TopBarOrder,
            "turning off split retains manual placement and running apps");
        split.IsChecked=true;
        running.IsChecked=false;
        Assert(changes==4 && split.IsChecked==false,"disabling running apps also switches off split mode");
        page.SelectEdge(AppBarEdge.Left);
        Assert(Find<TextBlock>(editor,"SplitAppsHint").Text.Contains("下方"),"split setting follows the bar orientation");
        new SettingsFinder(editor);
        Find<TextBox>(editor,"FindSetting").Text="顶栏分区";
        var match=(SettingsFinder.Result)Find<ListBox>(editor,"SettingMatches").Items[0];
        Assert(match.Control==split,"settings search locates the split switch");
        editor.Close();
    }

    static void CheckSplitPreview()
    {
        var pins=new List<AppEntry>{RunningSample(18).Entry,RunningSample(19).Entry};
        var entries=new List<AppEntry>(pins);
        var prefs=new Preferences {ShowTopBar=true,OverlayTopBar=true,TopBarItems=TopBarItem.None,
            TopBarRunningApps=true,TopBarSplitApps=true,DockPins=pins.Select(p=>p.Target).ToList()};
        var host=new ContentControl();
        AppEntry launched=null;
        using(var bar=new DesktopTopBar(()=>{},launchPin:item=>launched=item))
        {
            bar.Apply(prefs,host);
            bar.SetLibrary(entries,prefs,pins);
            bar.ShowRunning(new List<DockApplication>{RunningSample(17)});
            bar.MessageHost.Root.UpdateLayout();
            host.Measure(new Size(960,34));
            host.Arrange(new Rect(0,0,960,34));
            host.UpdateLayout();
            var live=bar.MessageHost.Running.Strip;
            var preview=((Canvas)host.Content).Children.OfType<Canvas>().Single();
            Func<Canvas,string[]> names=strip=>strip.Children.OfType<Button>().Select(b=>AutomationProperties.GetName(b)).ToArray();
            Assert(names(live).SequenceEqual(new[]{"Sample17","Sample18","Sample19"}) && names(preview).SequenceEqual(names(live)),
                "split settings preview mirrors the live bar when Dock is hidden");
            pins.Reverse();
            prefs.DockPins.Reverse();
            bar.SetLibrary(entries,prefs,pins);
            Assert(names(live).SequenceEqual(new[]{"Sample17","Sample19","Sample18"}) && names(preview).SequenceEqual(names(live)),
                "reordering the same Dock pins refreshes both split strips");
            TopBarMousePress((Button)live.Children[1],1);
            Assert(launched==null,"a single mouse press never launches a split pin");
            TopBarMousePress((Button)live.Children[1],2);
            Assert(launched==pins[0],"a double-click launches a split pin with Dock disabled");
        }
    }

    static async Task CheckTopBarRunningApps()
    {
        CheckSplitSettings();
        CheckSplitPreview();
        CheckProcessScan();
        using(var current=Process.GetCurrentProcess())
            Assert(!DockWindows.TopBarProcesses.IsTrayApp((uint)current.Id,"Qige") &&
                !DockWindows.TopBarProcesses.IsTrayApp(1,"Explorer") && DockWindows.TopBarProcesses.IsTrayApp(1,"Sample"),
                "split tray filter excludes this launcher and the shell");
        var collected=RunningSample(61);
        collected.Entry.KeepOnPanel=true;
        var pinned=RunningSample(62);
        var stopped=RunningSample(63);
        var packaged=RunningSample(64);
        packaged.ShellTarget=AppEntry.ShellPrefix+"Sample.Package!App";
        var known=new DockWindows.TopBarProcesses(new[]{collected.Entry,pinned.Entry,stopped.Entry,
            new AppEntry { Target=packaged.ShellTarget }});
        var otherCopy=RunningSample(61);
        otherCopy.Entry=otherCopy.Entry.WithTarget(Path.Combine(dir,"other","Sample61.exe"));
        Assert(known.Matches(collected) && known.Matches(pinned) && known.Matches(packaged) && !known.Matches(otherCopy),
            "background matches use exact install paths or package IDs, never just the file name");
        var foreground=RunningSample(61);
        var merged=DockWindows.TopBarProcesses.Merge(new List<DockApplication>{foreground},
            new List<DockApplication>{collected,pinned,packaged,pinned});
        Assert(merged.SequenceEqual(new[]{foreground,pinned,packaged}) && !merged.Contains(stopped),
            "include only running apps once and keep their real window handles");
        var previewSize=new Size(460,170);
        var anchorSize=new Size(32,34);
        foreach(var side in new[]{PlacementMode.Left,PlacementMode.Right,PlacementMode.Top,PlacementMode.Bottom,PlacementMode.Custom})
        {
            var pos=DockWindowPreview.Position(side,previewSize,anchorSize).Point;
            Assert(side==PlacementMode.Bottom ? pos.Y==38 : side==PlacementMode.Top ? pos.Y==-174 :
                side==PlacementMode.Left ? pos.X==-464 : side==PlacementMode.Right ? pos.X==36 : pos.Y==-190,
                "window previews open on the interior side, with the original Dock offset preserved: "+side);
        }
        var pixels=new byte[64*64*4];
        for(int y=21;y<37;y++) for(int x=8;x<40;x++) pixels[4*(64*y+x)+3]=255;
        var padded=BitmapSource.Create(64,64,96,96,PixelFormats.Bgra32,null,pixels,256);
        var trimmed=TopBarRunningApps.TrimPadding(padded);
        Assert(trimmed.PixelWidth==32 && trimmed.PixelHeight==16 && trimmed.IsFrozen &&
            TopBarRunningApps.TrimPadding(trimmed)==trimmed,"trim only the transparent icon border and preserve proportions");
        var view=new TopBarView();
        var apps=view.Running;
        var prefs=new Preferences {ShowTopBar=true,TopBarItems=TopBarItem.None};
        var all=Enumerable.Range(0,6).Select(RunningSample).ToList();
        all[0].Handles.Add(new IntPtr(200));
        var keys=all.Select(TopBarAppOrder.Key).ToList();
        Action<double,double> size=(width,height)=>{
            for(int i=0;i<3;i++)
            {
                view.Root.Measure(new Size(width,height));
                view.Root.Arrange(new Rect(0,0,width,height));
                view.Root.UpdateLayout();
            }
        };
        Action layout=()=>size(1100,34);
        Func<Button[]> buttons=()=>apps.Strip.Children.OfType<Button>().ToArray();
        Func<int,Button> at=i=>buttons()[i];
        Func<Button,string> label=b=>AutomationProperties.GetName(b);
        view.Configure(prefs);
        apps.SetWindows(all);
        Assert(!apps.Enabled && apps.Strip.Parent==null,"running apps are opt-in");
        prefs.TopBarRunningApps=true;
        prefs.DockPins=new List<string>{all[1].Entry.Target};
        view.Configure(prefs);
        apps.SetWindows(all);
        view.Root.Background=Brushes.SlateGray;
        layout();
        Assert(buttons().Length==6 && !apps.Packed && label(at(1))=="Sample1",
            "one button per app including pinned and multi-window apps");
        apps.SetWindows(new List<DockApplication>{new DockApplication{Entry=all[1].Entry}});
        layout();
        Assert(!apps.ShowPreview(at(0)) && apps.Preview==null && at(0).ToolTip!=null,
            "a background-only app keeps its normal tooltip without an empty preview popup");
        var originalApp=RunningSample(1);
        originalApp.Entry.Target=typeof(Test).Assembly.Location;
        originalApp.Entry.IconPng=BuiltInIcon.All[3].Png;
        apps.SetWindows(new List<DockApplication>{originalApp});
        layout();
        var art=((Grid)at(0).Content).Children.OfType<Image>().Single();
        for(int retry=0;retry<100 && art.Source==null;retry++) await Task.Delay(30);
        var originalIcon=TopBarRunningApps.TrimPadding(await Discovery.LoadIcon(originalApp.Entry));
        Assert(art.Width==20 && art.Height==20 && art.Stretch==Stretch.Uniform && art.Source!=null &&
            CustomIcons.Encode((BitmapSource)art.Source)==CustomIcons.Encode(originalIcon),
            "top bar renders the executable's original icon at a consistent size despite a panel override");
        apps.SetWindows(all);
        layout();
        int actions=0;
        apps.Activate=app=>{if(app==all[1])actions++;};
        Click(at(1));
        Assert(actions==1,"a normal click activates its running app");
        apps.Reorder=order=>{prefs.TopBarOrder=order;view.Configure(prefs);};
        Action<Button,double> drag=(button,x)=>{
            Assert(apps.Press((Grid)button.Content),"an icon press belongs to the icon instead of the bar");
            var p=new Point(x,17);
            Assert(apps.Track(p),"the insertion guide accepts the drop");
            apps.Drop(p);
            layout();
        };
        drag(at(1),900);
        drag(at(1),800);
        Assert(prefs.TopBarOrder.Right.SequenceEqual(new[]{keys[2],keys[1]}) &&
            Math.Abs(Canvas.GetLeft(at(5))+at(5).ActualWidth-1092)<1 && actions==1,
            "drops on empty space pack the right group against the edge without opening an app");
        drag(at(4),1091);
        Assert(label(at(4))=="Sample1" && label(at(5))=="Sample2","right group can be reordered");
        drag(at(5),43);
        Assert(label(at(1))=="Sample2" && prefs.TopBarOrder.Right.Count==1,"right-to-left insertion uses icon midpoints");
        drag(at(0),167);
        Assert(label(at(4))=="微信","same-side insertion handles the original gap");
        var previous=prefs.TopBarOrder;
        var held=at(0);
        apps.Press(held);
        apps.Track(new Point(1000,10));
        apps.SetWindows(all.Where(a=>a!=all[2]).ToList());
        Assert(held.Parent==apps.Strip,"a window refresh cannot move a pressed target");
        apps.Drop(new Point(1000,500));
        Assert(previous==prefs.TopBarOrder && buttons().Length==5,"outside drop cancels then applies a deferred exit");
        apps.SetWindows(all.AsEnumerable().Reverse().ToList());
        layout();
        Assert(label(at(0))=="Sample2" && label(at(5))=="Sample1","reopening restores side and order independently of enumeration");
        var store=new LibraryStore(Path.Combine(root,"top-running-"+Guid.NewGuid().ToString("N")));
        store.Save(new LibraryData { Settings=prefs,Entries=new List<AppEntry>() });
        var saved=store.Load().Settings;
        Assert(saved.TopBarRunningApps && saved.TopBarOrder.Left.SequenceEqual(previous.Left) &&
            saved.TopBarOrder.Right.SequenceEqual(previous.Right),"running app order survives a restart");
        var normalized=TopBarAppOrder.Resolve(new TopBarAppOrder {Left=new List<string>{null,"x","X"},Right=new List<string>{"x","y"}},new[]{"Y","z"});
        Assert(normalized.Left.SequenceEqual(new[]{"x","z"}) && normalized.Right.SequenceEqual(new[]{"y"}),"invalid or duplicate saved keys cannot duplicate tiles");

        var stack=new StackPanel();
        var now=DateTimeOffset.Now;
        var notice=new IslandNotice { Source="微信",TargetProcessName="WeChat",Created=now };
        int opened=0;
        var hint=new MessageHint("微信",notice,item=>opened++);
        var legacy=new Grid();
        var pin=new Image {Width=40,Height=40};
        legacy.Children.Add(pin);
        hint.Display(pin,false,view,stack,now);
        hint.Display(pin,false,view,stack,now.AddSeconds(6));
        layout();
        var chat=at(4);
        Assert(buttons().Length==6 && label(chat).Contains("新消息") && view.Reminders.Children.Count==0 &&
            stack.Children.Count==0 && legacy.Children.Count==1,"chat merges immediately without a second alert or badge");
        Click(chat);
        Assert(opened==1,"clicking unread artwork opens the message");
        var schedule=new MessageHint("日程",new IslandNotice { Created=now,Schedule=new CalendarEntry() },item=>{});
        schedule.Display(null,false,view,stack,now);
        schedule.Display(null,false,view,stack,now.AddSeconds(6));
        Assert(view.Reminders.Children.Count==1 && buttons().Length==6,"calendar alerts remain separate from application badges");
        schedule.Hide();
        var hidden=all.Skip(1).ToList();
        apps.SetWindows(hidden);
        Assert(buttons().Length==6 && label(at(4)).Contains("新消息"),"a tray-only chat keeps one temporary unread icon");
        hint.Hide();
        Assert(buttons().Length==5,"acknowledging a tray-only chat removes its temporary icon");
        apps.SetWindows(all);
        hint.Display(null,false,view,stack,now);
        hint.Hide();
        Assert(label(at(4))=="微信","clearing a badge keeps the open application");
        hint.Display(null,false,view,stack,now);
        prefs.TopBarRunningApps=false;
        view.Configure(prefs);
        hint.Display(null,false,view,stack,now.AddSeconds(5));
        Assert(view.Reminders.Children.Count==1 && apps.Strip.Parent==null,"turning off running icons restores the standalone reminder");
        prefs.TopBarRunningApps=true;
        view.Configure(prefs);
        apps.SetWindows(all);
        hint.Display(null,false,view,stack,now.AddSeconds(6));
        Assert(view.Reminders.Children.Count==0 && buttons().Length==6,"re-enabling merges an existing standalone reminder");
        await Task.Delay(180);
        layout();
        view.Root.Background=Brushes.SlateGray;
        Render(view.Root,"running-badges");
        var many=Enumerable.Range(0,50).Select(RunningSample).ToList();
        var original=prefs.TopBarOrder;
        foreach(bool heavyRight in new[]{false,true})
        {
            var line=many.Take(10).Select(TopBarAppOrder.Key).ToList();
            int split=heavyRight ? 1 : 9;
            prefs.TopBarOrder=new TopBarAppOrder { Left=line.Take(split).ToList(),Right=line.Skip(split).ToList() };
            view.Configure(prefs);
            apps.SetWindows(many.Take(10).ToList());
            size(350,34);
            Assert(apps.Packed && buttons().Length==10 && buttons().Select((b,i)=>Canvas.GetLeft(b)==8+32*i &&
                !label(b).Contains("更多")).All(v=>v),"either side can use the entire strip before overflow: "+heavyRight);
            layout();
            Assert(!apps.Packed && Canvas.GetLeft(at(9))==1060 && Canvas.GetLeft(at(0))==8,"expanding restores the two saved groups");
            size(350,34);
            var last=at(9);
            apps.Press(last);
            apps.Drop(new Point(9,17));
            size(350,34);
            Assert(at(0)==last && buttons().Length==10,"packed icons can move across the former center boundary");
            layout();
            Assert(!apps.Packed && at(0)==last && Canvas.GetLeft(at(0))==8 &&
                prefs.TopBarOrder.Right.Count==9-split,"expanding preserves the new side chosen during packed sorting");
        }
        prefs.TopBarOrder=original;
        view.Configure(prefs);
        apps.SetWindows(many);
        size(350,34);
        Assert(buttons().Length==10 && label(at(9)).Contains("更多"),
            "narrow strips condense excess apps into an accessible menu");
        view.Cover(new Rect(130,0,70,100));
        size(350,34);
        Assert(buttons().Length==7 && buttons().All(b=>Canvas.GetLeft(b)+32<=130 || Canvas.GetLeft(b)>=200) && apps.Strip.IsHitTestVisible,
            "the central island cannot cover the entire leading group");
        view.Cover(Rect.Empty);
        prefs.TopBarItems=TopBarItem.Default|TopBarItem.Cpu|TopBarItem.Memory|TopBarItem.Weather|TopBarItem.News;
        view.SetTime(new DateTime(2026,12,30,10,30,0));
        view.SetLanguage(0x804);
        view.SetFeeds("晴 18°C","新闻");
        foreach(var edge in new[]{AppBarEdge.Left,AppBarEdge.Right,AppBarEdge.Bottom,AppBarEdge.Top})
        {
            prefs.TopBarEdge=edge;
            view.Configure(prefs);
            bool rail=TopBarPlacement.IsSide(edge);
            if(rail) size(84,768);else size(1280,34);
            var offsets=buttons().Select(b=>rail ? Canvas.GetTop(b) : Canvas.GetLeft(b)).ToArray();
            Assert(offsets.Length>=3 && offsets.Skip(1).Select((x,i)=>x-offsets[i]>=32).All(ok=>ok),"no overlapping app groups at "+edge);
            foreach(var control in view.Root.Children.OfType<FrameworkElement>().Where(v=>v!=apps.Strip && v.Visibility==Visibility.Visible))
            {
                double start=rail ? Canvas.GetTop(control) : Canvas.GetLeft(control);
                double length=rail ? control.ActualHeight : control.ActualWidth;
                Assert(offsets.All(x=>x>=start+length || x+32<=start),"app icons avoid "+control.Name+" on "+edge);
            }
            await Task.Delay(90);
            view.Root.Background=Brushes.SlateGray;
            if(edge==AppBarEdge.Top || edge==AppBarEdge.Left) Render(view.Root,"running-"+edge);
        }
        hint.Hide();
        prefs.TopBarItems=TopBarItem.None;
        prefs.TopBarSplitApps=true;
        view.Configure(prefs);
        var idle=RunningSample(70).Entry;
        var pins=new[]{idle,all[1].Entry};
        apps.SetWindows(all);
        apps.SetPins(pins);
        layout();
        Assert(buttons().Length==7 && buttons().Take(5).All(b=>Canvas.GetLeft(b)<550 && label(b)!="Sample1") &&
            label(at(5))==idle.Name && label(at(6))=="Sample1" && Canvas.GetLeft(at(6))==1060,
            "split excludes running pins from the left and keeps both idle and active pins in Dock order");
        AppEntry launched=null;
        DockApplication activated=null;
        apps.OpenPin=entry=>launched=entry;
        apps.Activate=app=>activated=app;
        TopBarMousePress(at(0),1);
        TopBarMousePress(at(6),1);
        Assert(activated==null && launched==null,"both split groups ignore single mouse clicks");
        TopBarMousePress(at(6),2);
        Assert(activated==all[1] && launched==null,"double-clicking the right pin activates the existing window");
        Click(at(5));
        Assert(launched==idle && !apps.ShowPreview(at(5)),"an idle split pin supports keyboard activation without an empty preview");
        apps.SetPins(new[]{idle});
        layout();
        Assert(buttons().Length==7 && Canvas.GetLeft(at(5))<550 && label(at(5))=="Sample1","unpinning restores the running app on the left");
        var shell=RunningSample(88);
        shell.ShellTarget=AppEntry.ShellPrefix+"Test.Package!App";
        var other=RunningSample(88);
        other.Entry=other.Entry.WithTarget(Path.Combine(dir,"other","Sample88.exe"));
        apps.SetWindows(new List<DockApplication>{shell,other});
        apps.SetPins(new[]{new AppEntry {Name="Packaged",Target=shell.ShellTarget.ToLowerInvariant()}});
        layout();
        Assert(buttons().Length==2 && label(at(0))=="Sample88" && label(at(1))=="Packaged",
            "split matches package IDs but preserves a separate executable with the same file name");
        TopBarMousePress(at(0),2);
        Assert(activated==other,"double-clicking the unpinned icon activates the correct running copy");
        apps.SetWindows(all.Where(a=>a!=all[1]).ToList());
        apps.SetPins(pins.Reverse().ToList());
        layout();
        Click(at(5));
        Assert(buttons().Length==7 && launched==all[1].Entry && label(at(6))==idle.Name,
            "split preserves stopped apps on the right and follows pin reordering");
        var drop=new Point(900,12);
        Assert(apps.Press(at(0)) && !apps.Track(drop),"split fixes the two groups in place");
        apps.Drop(drop);
        List<string> reordered=null;
        apps.ReorderPins=paths=>reordered=paths;
        var movePin=new Point(Canvas.GetLeft(at(5))+1,12);
        Assert(apps.Press(at(6)) && apps.Track(movePin),"split allows dragging a pin inside its group");
        apps.Drop(movePin);
        Assert(reordered.SequenceEqual(new[]{idle.Target,all[1].Entry.Target}),"split drag sends the new order to Dock");
        store.Save(new LibraryData { Settings=prefs,Entries=new List<AppEntry>() });
        Assert(store.Load().Settings.TopBarSplitApps && prefs.TopBarOrder==original,"split persists separately from manual order");
        apps.SetWindows(many);
        apps.SetPins(many.Skip(25).Select(app=>app.Entry).ToList());
        view.Cover(new Rect(130,0,70,100));
        size(350,34);
        Assert(buttons().Length==7 && label(at(2)).StartsWith("更多运行软件") && label(at(6)).StartsWith("更多 Dock") &&
            buttons().All(b=>Canvas.GetLeft(b)+32<=130 || Canvas.GetLeft(b)>=200),"split overflow retains both menus clear of the island");
        view.Cover(Rect.Empty);
        size(54,34);
        Assert(buttons().Length==1 && label(at(0)).StartsWith("更多软件"),"a single slot serves both split groups");
        prefs.TopBarEdge=AppBarEdge.Left;
        view.Configure(prefs);
        apps.SetWindows(all);
        apps.SetPins(pins);
        size(84,768);
        Assert(buttons().Length==7 && Canvas.GetTop(at(4))<384 && Canvas.GetTop(at(5))>=384,"vertical split puts pins below running apps");
        prefs.TopBarEdge=AppBarEdge.Top;
        prefs.TopBarSplitApps=false;
        view.Configure(prefs);
        layout();
        Assert(buttons().Length==6 && label(at(5))=="Sample1" && Canvas.GetLeft(at(5))==1060,
            "leaving split restores the saved right group without an idle pin");
    }

    static void CheckDesktopTopBar()
    {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        string folder=Path.Combine(root,"topbar-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        Assert(!data.Settings.ShowTopBar,"existing installs start with the desktop top bar disabled");
        // Keep the real Explorer work area untouched. CheckTopBarSpace uses an isolated shell delegate.
        data.Settings.OverlayTopBar=true;
        data.Settings.HideDock=true;
        data.Settings.DisableAutoUsbMirror=true;
        store.Save(data);
        using(var launcher=new Launcher(folder))
        {
            launcher.StartDock();
            Func<DesktopTopBar> live=()=>(DesktopTopBar)typeof(Launcher).GetField("topBar",flags).GetValue(launcher);
            Action open=()=>typeof(Launcher).GetMethod("OpenSettingsPage",flags).Invoke(launcher,new object[]{"OptionsTab"});
            WithDialog(launcher.Main,"启格设置",open,w=>{
                Assert(live()==null && Find<CheckBox>(w,"ShowTopBar").IsVisible,"top bar switch is in Panel and Startup");
                var taskbar=Find<CheckBox>(w,"HideWindowsTaskbar");
                Assert(taskbar.IsVisible && taskbar.IsEnabled && Find<ScrollViewer>(w,"OptionsPane").IsAncestorOf(taskbar),
                    "taskbar hiding is available in Panel and Startup even with the top bar off");
                Find<CheckBox>(w,"ShowTopBar").IsChecked=true;
                w.UpdateLayout();
                CheckTopBarPairs(w);
                var items=Find<UniformGrid>(w,"TopBarItems");
                Assert(taskbar.IsVisible && taskbar.TranslatePoint(new Point(),items).Y>=items.ActualHeight,
                    "taskbar hiding follows the expanded top bar options");
                Assert(Find<CheckBox>(w,"ReserveTopBarSpace").IsChecked==false &&
                    Find<CheckBox>(w,"ReserveTopBarSpace").IsVisible,"the saved reservation switch is visible with the top bar");
                var bar=(Window)typeof(DesktopTopBar).GetField("window",flags).GetValue(live());
                Assert(bar.IsVisible && !bar.Topmost && !bar.ShowActivated && !bar.ShowInTaskbar &&
                    Math.Abs(bar.Top-SystemParameters.WorkArea.Top)<1 && Math.Abs(bar.Width-SystemParameters.WorkArea.Width)<1,
                    "the live preview is a non-activating desktop layer even with the Dock disabled");
                var host=Find<ContentControl>(w,"TopBarPreview");
                var strip=(Canvas)host.Content;
                Assert(host.IsVisible && strip.ActualWidth>200,"the in-settings preview follows the desktop strip");
                var running=Find<CheckBox>(w,"TopBarRunningApps");
                Assert(running.IsVisible && running.IsChecked==false,"a separate switch opts in to top bar applications");
                running.IsChecked=true;
                live().ShowRunning(Enumerable.Range(0,3).Select(RunningSample).ToList());
                w.UpdateLayout();
                Assert(live().MessageHost.Running.Strip.Children.OfType<Button>().Count()==3 &&
                    strip.Children.OfType<Canvas>().Single().Children.OfType<Button>().Count()==3,
                    "desktop and preview share the running list even when Dock is disabled");
                Find<CheckBox>(w,"TopBarCpu").IsChecked=true;
                Find<CheckBox>(w,"TopBarMemory").IsChecked=true;
                Find<CheckBox>(w,"TopBarWeather").IsChecked=true;
                w.UpdateLayout();
                Assert(Find<TextBox>(w,"TopBarCity").IsVisible && ((Button)strip.FindName("Weather")).IsVisible &&
                    ((StackPanel)strip.FindName("Performance")).IsVisible,"optional widgets and city field appear in the live preview");
                Find<CheckBox>(w,"TopBarWeather").BringIntoView();
                w.UpdateLayout();
                Render(w,"settings-topbar");
                Find<ListBox>(w,"TopBarMaterial").SelectedIndex=1;
                Find<CheckBox>(w,"TopBarDate").IsChecked=false;
                Assert(!((TextBlock)strip.FindName("Day")).IsVisible && !((TextBlock)strip.FindName("LunarDate")).IsVisible &&
                    ((TextBlock)strip.FindName("Time")).IsVisible,
                    "the time can stay visible without a date");
                foreach(var item in new[]{"Time","Network","Battery","Volume"})
                    Find<CheckBox>(w,"TopBar"+item).IsChecked=false;
                Assert((SystemParameters.HighContrast || ((SolidColorBrush)strip.Background).Color.A==0) &&
                    !((StackPanel)strip.FindName("Clock")).IsVisible && !((StackPanel)strip.FindName("Status")).IsVisible &&
                    ((Button)strip.FindName("Input")).IsVisible,"clear background and independent items preview immediately");
                Assert(!store.Load().Settings.ShowTopBar,"preview does not write to the library");
            });
            Assert(live()==null && !store.Load().Settings.TopBarRunningApps,"cancel releases the preview bar and its running icons");
            WithDialog(launcher.Main,"启格设置",open,w=>{
                Find<CheckBox>(w,"ShowTopBar").IsChecked=true;
                Find<CheckBox>(w,"TopBarRunningApps").IsChecked=true;
                live().ShowRunning(Enumerable.Range(0,3).Select(RunningSample).ToList());
                live().HostWindow.UpdateLayout();
                var icons=live().MessageHost.Running;
                var first=icons.Strip.Children.OfType<Button>().First();
                icons.Press(first);
                icons.Drop(new Point(icons.Strip.ActualWidth-15,17));
                Assert(store.Load().Settings.TopBarOrder==null,"rearranging the live preview only edits the draft");
                Find<ListBox>(w,"TopBarMaterial").SelectedIndex=1;
                Find<CheckBox>(w,"TopBarInput").IsChecked=false;
                Find<CheckBox>(w,"TopBarApps").IsChecked=false;
                Find<ListBox>(w,"TopBarClockPosition").SelectedIndex=2;
                Find<CheckBox>(w,"TopBarTime").IsChecked=false;
                Find<CheckBox>(w,"TopBarCpu").IsChecked=true;
                Find<TextBox>(w,"TopBarCity").Text="  杭州  ";
                Click(Find<Button>(w,"Apply"));
            });
            var saved=store.Load().Settings;
            Assert(saved.TopBarRunningApps && saved.TopBarOrder.Right.SequenceEqual(new[]{"chat:微信"}),
                "saving commits both the running switch and the drag order");
            Assert(live()!=null && saved.ShowTopBar && saved.OverlayTopBar && saved.ClearTopBar && saved.TopBarCity=="杭州" &&
                saved.TopBarClock==TopBarClockPosition.Right &&
                saved.BarItems==((TopBarItem.Default|TopBarItem.Cpu) & ~(TopBarItem.Input|TopBarItem.Time|TopBarItem.Apps)),
                "saved items persist independently of Dock visibility");
            WithDialog(launcher.Main,"启格设置",open,w=>{
                Assert(Find<CheckBox>(w,"TopBarRunningApps").IsChecked==true,"saved running apps switch is restored on reopen");
                Find<CheckBox>(w,"TopBarRunningApps").IsChecked=false;
                Assert(!live().MessageHost.Running.Enabled,"disabling the switch removes the icon strip immediately");
                Find<CheckBox>(w,"ShowTopBar").IsChecked=false;
                Assert(live()==null,"disabling the top bar removes it immediately");
            });
            Assert(live()!=null && live().MessageHost.Running.Enabled,"cancel restores the previously saved bar and running icons");
        }
        var view=new TopBarView();
        view.Configure(Preferences.Default());
        view.SetTime(new DateTime(2026,12,28,9,7,0));
        view.SetLanguage(0x804);
        view.SetStatus(new TopBarStatus { Connected=true,Volume=40,Battery=78,Charging=true });
        Assert(((TextBlock)view.Root.FindName("Time")).Text=="09:07" &&
            ((TextBlock)view.Root.FindName("Language")).Text=="中" &&
            ((TextBlock)view.Root.FindName("BatteryPercent")).Text=="78%","time, input language and battery render");
        view.SetLanguage(0x409);
        view.SetStatus(new TopBarStatus { Volume=0,Muted=true });
        Assert(((TextBlock)view.Root.FindName("Language")).Text=="EN" &&
            view.Battery.Visibility==Visibility.Collapsed &&
            ((FrameworkElement)view.Root.FindName("Offline")).Visibility==Visibility.Visible,
            "language updates, offline is distinct and desktop PCs omit battery information");
        view.Root.Measure(new Size(1100,34));
        view.Root.Arrange(new Rect(0,0,1100,34));
        view.Root.UpdateLayout();
        var clockX=Canvas.GetLeft(view.Clock);
        view.Cover(new Rect(360,0,380,128));
        Assert(view.Clock.Opacity==0 && !view.Clock.IsHitTestVisible && view.Input.Opacity==1 &&
            clockX==Canvas.GetLeft(view.Clock),"an overlaid island suppresses only the covered content without moving it");
        view.Cover(new Rect(420,0,260,6));
        Assert(view.Clock.Opacity==1 && view.Clock.IsHitTestVisible && clockX==Canvas.GetLeft(view.Clock),
            "the tucked island leaves the clock visible at the same position");
        view.Configure(new Preferences { TopBarItems=TopBarItem.Date|TopBarItem.Memory|TopBarItem.Volume });
        Assert(view.Date.Visibility==Visibility.Visible && view.Time.Visibility==Visibility.Collapsed &&
            view.Cpu.Visibility==Visibility.Collapsed && view.Memory.Visibility==Visibility.Visible &&
            view.Network.Visibility==Visibility.Collapsed && view.Volume.Visibility==Visibility.Visible,
            "date, memory and volume work on their own");
        data.Settings.TopBarItems=TopBarItem.None;
        store.Save(data);
        Assert(store.Load().Settings.BarItems==TopBarItem.None,"explicitly clearing every item survives a restart");
        var sample=new TopBarPerformance();
        sample.Sample(TopBarItem.Cpu|TopBarItem.Memory);
        Assert(sample.Cpu==-1 && sample.Memory>=0 && sample.Memory<=100,"CPU waits for a baseline, physical memory is available immediately");
        sample.Sample(TopBarItem.None);
        Assert(sample.Memory==-1 && sample.Cpu==-1,"disabled performance items discard samples");

        int lookups=0,reads=0;
        CancellationToken pending=CancellationToken.None;
        var delayed=new TaskCompletionSource<string>();
        var moment=DateTime.UtcNow.AddSeconds(3);
        using(var feeds=new TopBarFeeds(()=>{},(city,token)=>{
            lookups++;
            if(city=="旧城市"){ pending=token;return delayed.Task; }
            return Task.FromResult(city+"  20°C  晴");
        },token=>{
            reads++;
            return Task.FromResult(new List<IslandHeadline>{
                new IslandHeadline{Title="一",Link=new Uri("https://example.org/1")},
                new IslandHeadline{Title="二",Link=new Uri("https://example.org/2")}});
        }))
        {
            var prefs=new Preferences { TopBarCity="旧城市" };
            feeds.Configure(prefs);
            feeds.Tick(moment,false);
            Assert(lookups==0 && reads==0,"no network requests for default items");
            prefs.TopBarItems=TopBarItem.Weather|TopBarItem.News;
            feeds.Configure(prefs);
            feeds.Tick(moment,false);
            feeds.Tick(moment,false);
            Assert(lookups==1 && reads==1 && feeds.Headline=="一","pending and recently refreshed items are not fetched twice");
            prefs.TopBarCity="杭州";
            feeds.Configure(prefs);
            feeds.Tick(moment.AddSeconds(40),true);
            delayed.SetResult("stale");
            Assert(pending.IsCancellationRequested && feeds.Forecast.StartsWith("杭州") && feeds.Headline=="一",
                "changing city cancels stale work and hovering holds the headline still");
            feeds.Tick(moment.AddSeconds(40),false);
            Assert(feeds.Headline=="二" && feeds.Link.AbsolutePath=="/2","rotation updates the visible headline and target together");
            feeds.Configure(new Preferences());
            feeds.Tick(moment.AddHours(1),false);
            Assert(lookups==2 && reads==1 && feeds.Link==null,"switching off both feeds stops future updates");
        }
        using(var offline=new TopBarFeeds(()=>{},(city,token)=>{throw new IOException();},token=>{throw new IOException();}))
        {
            offline.Configure(new Preferences { TopBarItems=TopBarItem.News|TopBarItem.Weather,TopBarCity="杭州" });
            offline.Tick(moment,false);
            Assert(offline.Forecast.Contains("暂不可用") && offline.Headline.Contains("暂不可用") && offline.Link==null,
                "offline feeds show retryable text without a broken link");
        }
    }

    static void CheckLiveSettingsPreview()
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var folder=Path.Combine(root,"live-settings-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        var entry=AppEntry.FromFile(Path.Combine(dir,"QigeMarker.exe"),"测试");
        entry.KeepOnPanel=true;
        data.Entries.Add(entry);
        data.Settings.DockPins=new List<string>{entry.Target};
        data.Settings.Dock=new DockSettings { Scale=100, Material=DockMaterial.Solid, HoverStyle=DockHoverStyle.Fan };
        data.Settings.Appearance=AppearanceSettings.Default();
        data.Settings.IslandWidgetMode=IslandWidget.Off;
        data.Settings.DisableAutoUsbMirror=true;
        store.Save(data);
        Window owner=null;
        using(var launcher=new Launcher(folder))
        {
            launcher.StartDock();
            launcher.StartIsland();
            owner=launcher.Main;
            owner.WindowStartupLocation=WindowStartupLocation.Manual;
            owner.Left=-4800;owner.Top=0;owner.ShowInTaskbar=false;
            owner.Show();
            Func<Window> dockWindow=()=> {
                var dock=typeof(Launcher).GetField("dock",members).GetValue(launcher);
                return dock==null ? null : (Window)typeof(DesktopDock).GetField("window",members).GetValue(dock);
            };
            var island=(DesktopIsland)typeof(Launcher).GetField("island",members).GetValue(launcher);
            var islandWindow=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var originalDock=dockWindow();
            Click(Find<Button>(owner,"CloseButton"));
            Assert(!owner.IsVisible && originalDock.IsVisible && originalDock==dockWindow() && islandWindow.IsVisible,
                "the close badge hides only the launcher, keeping the Dock and Island visible");
            launcher.Show();
            var mascot=Find<ContentControl>(islandWindow,"IslandMascot").Content;
            var widgets=(IslandWidgets)typeof(DesktopIsland).GetField("widgets",members).GetValue(island);
            Func<double> dockScale=()=> {
                var transform=((Grid)dockWindow().Content).LayoutTransform as ScaleTransform;
                return transform==null ? 1 : transform.ScaleX;
            };
            var islandHandle=new WindowInteropHelper(islandWindow).Handle;
            var ownerHandle=new WindowInteropHelper(owner).Handle;
            Func<IntPtr> dockHandle=()=>new WindowInteropHelper(dockWindow()).Handle;
            Func<DockSettings> liveStyle=()=>(DockSettings)typeof(DesktopDock).GetField("settings",members)
                .GetValue(typeof(Launcher).GetField("dock",members).GetValue(launcher));
            WithDialog(owner,"启格设置",()=>Click(Find<Button>(owner,"SettingsButton")),dialog=>{
                // Raising a WPF event alone bypasses the native input block imposed by ShowDialog.
                Assert(IsWindowEnabled(dockHandle()) && liveStyle().HoverStyle==DockHoverStyle.Fan,
                    "opening settings keeps the saved desktop Dock interactive");
                Assert(IsWindowEnabled(islandHandle) && !IsWindowEnabled(ownerHandle),
                    "settings accept Island input while keeping the launcher modal");
                WithDialog(dialog,"管理分组",()=>Click(Find<Button>(dialog,"ManageGroups")),groupDialog=>{
                    Assert(!IsWindowEnabled(islandHandle) && !IsWindowEnabled(dockHandle()),
                        "a nested dialog still blocks Island and Dock input");
                });
                Assert(IsWindowEnabled(islandHandle) && IsWindowEnabled(dockHandle()),
                    "closing a nested dialog restores Island and Dock input");
                islandWindow.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
                islandWindow.UpdateLayout();
                Assert(Find<StackPanel>(islandWindow,"IslandDetails").IsVisible && dialog.IsVisible,
                    "hovering the tucked Island expands it without closing settings");
                Click(Find<Button>(islandWindow,"IslandToggle"));
                Assert(Find<StackPanel>(islandWindow,"IslandDetails").IsVisible,"clicking the header keeps the island open over settings");
                EscapeIsland(islandWindow);
                Find<RadioButton>(dialog,"DockTab").IsChecked=true;
                var hoverChoice=Find<ComboBox>(dialog,"DockHoverStyle");
                dialog.UpdateLayout();
                var sampleHost=Find<Canvas>(dialog,"DockHoverSample");
                var sampleArt=sampleHost.Children.OfType<DockHover>().Single();
                var editor=typeof(Launcher).GetField("activeDockEditor",members).GetValue(launcher);
                var sample=typeof(DockSettingsEditor).GetField("hoverSample",members).GetValue(editor);
                var step=typeof(DockHoverSample).GetMethod("Step",members);
                var sampleIcons=(DockIconMotion[])typeof(DockHoverSample).GetField("icons",members).GetValue(sample);
                Assert(sampleHost.IsVisible && sampleHost.ActualWidth>0 && (DockHoverStyle)hoverChoice.SelectedIndex==DockHoverStyle.Fan,
                    "Dock settings show a local sample of the saved hover style");
                if(dialog.IsActive)
                    Assert(IsAbove(new WindowInteropHelper(dialog).Handle,dockHandle()) && IsAbove(dockHandle(),ownerHandle),
                        "Dock preview stays above the launcher and below the active settings window");
                var desktop=typeof(Launcher).GetField("dock",members).GetValue(launcher);
                var motions=(List<DockIconMotion>)typeof(DesktopDock).GetField("iconMotion",members).GetValue(desktop);
                foreach(DockHoverStyle style in Enum.GetValues(typeof(DockHoverStyle)))
                {
                    hoverChoice.SelectedIndex=(int)style;
                    step.Invoke(sample,new object[]{0.0});
                    dockWindow().UpdateLayout();
                    typeof(DesktopDock).GetMethod("SetHover",members).Invoke(desktop,new object[]{motions[0].Button});
                    typeof(DesktopDock).GetMethod("UpdateHoverTargets",members).Invoke(desktop,null);
                    typeof(DesktopDock).GetMethod("StepIcons",members).Invoke(desktop,new object[]{0.0});
                    Assert(IsWindowEnabled(dockHandle()) && liveStyle().HoverStyle==style &&
                        Math.Abs(sampleIcons[1].Scale.ScaleX-1-DockHover.Zoom(style))<.001 &&
                        Math.Abs(motions[0].Scale.ScaleX-sampleIcons[1].Scale.ScaleX)<.001 &&
                        (sampleArt.Opacity>0)==DockHover.NeedsArt(style),
                        "real Dock and settings sample preview "+style);
                }
                var magnify=Find<CheckBox>(dialog,"DockMagnify");
                magnify.IsChecked=false;
                Assert(liveStyle().DisableMagnification && sampleArt.Opacity==0 && sampleIcons.All(i=>i.Scale.ScaleX==1),
                    "disabling hover also resets the sample");
                magnify.IsChecked=true;
                Assert(store.Load().Settings.Dock.HoverStyle==DockHoverStyle.Fan,"hover previews do not overwrite saved preferences");
                Find<Slider>(dialog,"DockScale").Value=130;
                Find<ListBox>(dialog,"DockAlignment").SelectedIndex=(int)DockAlignment.Left;
                Find<ListBox>(dialog,"DockMaterial").SelectedIndex=(int)DockMaterial.Clear;
                dockWindow().UpdateLayout();
                var preview=Find<Border>(dialog,"DockPreviewPlate");
                var liveDock=typeof(Launcher).GetField("dock",members).GetValue(launcher);
                var livePlate=(Border)typeof(DesktopDock).GetField("surface",members).GetValue(liveDock);
                Assert(livePlate.Visibility==Visibility.Visible && ((SolidColorBrush)livePlate.Background).Color.A==1 &&
                    ((SolidColorBrush)preview.Background).Color.A==0 && livePlate.BorderBrush==DesktopDock.ClearOutline &&
                    preview.BorderBrush==DesktopDock.ClearOutline && preview.BorderThickness.Left>0 &&
                    store.Load().Settings.Dock.Material==DockMaterial.Solid,
                    "transparent mode immediately shows the glass outline and clear background in both live and settings previews");
                Assert(dockScale()==1.3 && Math.Abs(dockWindow().Left-SystemParameters.WorkArea.Left)<1 &&
                    store.Load().Settings.Dock.Scale==100,
                    "editing Dock geometry updates the desktop before Save without writing preferences");
                Find<CheckBox>(dialog,"ShowDock").IsChecked=false;
                Assert(dockWindow()==null && !store.Load().Settings.HideDock,"Dock visibility previews immediately without saving");
                Find<CheckBox>(dialog,"ShowDock").IsChecked=true;
                Assert(dockWindow().IsVisible && dockScale()==1.3 && IsWindowEnabled(dockHandle()) &&
                    liveStyle().HoverStyle==DockHoverStyle.Cards,"a recreated Dock accepts input with the preview scale and hover style");
                Find<RadioButton>(dialog,"LibraryTab").IsChecked=true;
                Assert(IsWindowEnabled(dockHandle()) && (IntPtr)typeof(DesktopDock).GetField("previewAfter",members)
                    .GetValue(typeof(Launcher).GetField("dock",members).GetValue(launcher))==IntPtr.Zero,
                    "leaving Dock settings returns the active Dock to its desktop layer");
                Find<ListBox>(dialog,"TabStyle").SelectedIndex=2;
                Find<CheckBox>(dialog,"ShowSettingsButton").IsChecked=false;
                var groups=Find<ComboBox>(dialog,"DefaultGroup");
                groups.SelectedItem=groups.Items.Cast<CategoryItem>().Single(item=>item.Key=="测试");
                Assert(DockPanel.GetDock(Find<ListBox>(owner,"Groups"))==Dock.Left &&
                    !Find<Button>(owner,"SettingsButton").IsVisible &&
                    ((CategoryItem)Find<ListBox>(owner,"Groups").SelectedItem).Key=="测试" &&
                    store.Load().Settings.DisplayCategory==null,
                    "panel display settings immediately change real grouping and gear while leaving preferences untouched");
                Find<RadioButton>(dialog,"IslandTab").IsChecked=true;
                var always=Find<CheckBox>(dialog,"IslandAlwaysVisible");
                Assert(always.IsChecked==false && Find<FrameworkElement>(islandWindow,"IslandEdge").IsVisible,
                    "a new library starts in edge-hiding mode");
                always.IsChecked=true;
                Assert(Find<FrameworkElement>(islandWindow,"IslandToggle").IsVisible && !store.Load().Settings.IslandAlwaysVisible,
                    "always visible previews immediately without saving");
                Find<CheckBox>(dialog,"ShowIsland").IsChecked=false;
                Assert(!islandWindow.IsVisible && !always.IsEnabled && !store.Load().Settings.HideIsland,"Island visibility previews immediately");
                Find<CheckBox>(dialog,"ShowIsland").IsChecked=true;
                Find<ComboBox>(dialog,"IslandMascotChoice").SelectedIndex=2;
                Find<ListBox>(dialog,"IslandWidgetChoice").SelectedIndex=(int)IslandWidget.Todos;
                Assert(islandWindow.IsVisible && !Object.ReferenceEquals(mascot,Find<ContentControl>(islandWindow,"IslandMascot").Content) &&
                    widgets.Mode==IslandWidget.Todos && Find<StackPanel>(islandWindow,"IslandDetails").IsVisible &&
                    store.Load().Settings.IslandWidgetMode==IslandWidget.Off,
                    "mascot and expanded widget settings preview on the real Island before saving");
                Find<RadioButton>(dialog,"OptionsTab").IsChecked=true;
                Assert(!Find<StackPanel>(islandWindow,"IslandDetails").IsVisible && widgets.Mode==IslandWidget.Todos,
                    "leaving Island settings closes the expanded preview without losing the widget draft");
                Find<RadioButton>(dialog,"AppearanceTab").IsChecked=true;
                Find<Slider>(dialog,"BackgroundOpacity").Value=70;
                Find<Slider>(dialog,"DesktopTransparency").Value=30;
                Assert(Math.Abs(((ImageBrush)Find<Border>(owner,"WallpaperLayer").Background).Opacity-0.7)<0.001 &&
                    Math.Abs(Find<Grid>(owner,"PanelBackdrop").Opacity-0.7)<0.001 && dockScale()==1.3 &&
                    store.Load().Settings.Appearance.Opacity==32,
                    "real panel wallpaper, transparency and Dock previews survive switching settings pages");
                Click(Find<Button>(dialog,"Done"));
            });
            Assert(IsWindowEnabled(ownerHandle) && IsWindowEnabled(islandHandle) && IsWindowEnabled(dockHandle()) &&
                liveStyle().HoverStyle==DockHoverStyle.Fan,"closing settings restores the saved hover style and normal input");
            Assert(dockScale()==1 && Find<Button>(owner,"SettingsButton").IsVisible &&
                DockPanel.GetDock(Find<ListBox>(owner,"Groups"))==Dock.Bottom && widgets.Mode==IslandWidget.Off &&
                Math.Abs(((ImageBrush)Find<Border>(owner,"WallpaperLayer").Background).Opacity-0.32)<0.001 &&
                !Find<StackPanel>(islandWindow,"IslandDetails").IsVisible && Find<FrameworkElement>(islandWindow,"IslandEdge").IsVisible,
                "closing settings restores every unsaved desktop preview");
            Assert(((Border)typeof(DesktopDock).GetField("surface",members).GetValue(
                typeof(Launcher).GetField("dock",members).GetValue(launcher))).Background is LinearGradientBrush,
                "canceling the transparent preview restores the previously selected solid background");
            WithDialog(owner,"启格设置",()=>Click(Find<Button>(owner,"SettingsButton")),dialog=>{
                Find<RadioButton>(dialog,"DockTab").IsChecked=true;
                Find<Slider>(dialog,"DockScale").Value=115;
                Find<ComboBox>(dialog,"DockHoverStyle").SelectedIndex=(int)DockHoverStyle.Orbit;
                Find<RadioButton>(dialog,"IslandTab").IsChecked=true;
                Find<ComboBox>(dialog,"IslandMascotChoice").SelectedIndex=3;
                Find<RadioButton>(dialog,"AppearanceTab").IsChecked=true;
                Find<Slider>(dialog,"BackgroundOpacity").Value=55;
                Click(Find<Button>(dialog,"Apply"));
            });
            var saved=store.Load().Settings;
            Assert(saved.Dock.Scale==115 && saved.IslandMascot==3 && saved.Appearance.Opacity==55 && dockScale()==1.15 &&
                liveStyle().HoverStyle==DockHoverStyle.Orbit && saved.Dock.HoverStyle==DockHoverStyle.Orbit,
                "one Save persists visual changes from multiple settings tabs");
            owner.Hide();
        }
        if(owner!=null) owner.Close();
    }

    static async Task EditDockSettings(Launcher launcher,Action<Window> edit)
    {
        var owner=launcher.Main;
        owner.WindowStartupLocation=WindowStartupLocation.Manual;
        owner.Left=-4800;
        owner.Top=0;
        owner.ShowInTaskbar=false;
        owner.Show();
        try
        {
            var driver=owner.Dispatcher.InvokeAsync(() =>
            {
                var settings=owner.OwnedWindows.Cast<Window>().Single(item=>item.Title=="启格设置");
                try
                {
                    Find<RadioButton>(settings,"DockTab").IsChecked=true;
                    Assert(Find<ScrollViewer>(settings,"DockPane").IsVisible && !Find<ScrollViewer>(settings,"OptionsPane").IsVisible &&
                        Find<TextBlock>(settings,"PageTitle").Text=="Dock","Dock opens its own settings page");
                    edit(settings);
                    Click(Find<Button>(settings,"Apply"));
                }
                finally { if(settings.IsVisible)settings.Close(); }
            },DispatcherPriority.Background);
            Click(Find<Button>(owner,"SettingsButton"));
            await driver.Task;
        }
        finally { owner.Hide(); }
    }

    static void CheckDockIconContrast()
    {
        var pixels=new byte[16*16*4];
        Func<BitmapSource> bitmap=()=>BitmapSource.Create(16,16,96,96,PixelFormats.Bgra32,null,pixels,64);
        Assert(IconContrast.Visible(bitmap())==null,"an empty icon cannot hide the fallback");
        for(int i=0;i<pixels.Length;i+=4)
        {
            pixels[i]=pixels[i+1]=pixels[i+2]=255;
            if(i%64<32) pixels[i+3]=255;
        }
        var white=bitmap();
        Assert(IconContrast.Visible(white)==white && IconContrast.NeedsBackdrop(white),
            "white artwork on transparent padding gets a contrasting plate");
        for(int i=0;i<pixels.Length;i+=4) pixels[i+1]=pixels[i+2]=0;
        Assert(!IconContrast.NeedsBackdrop(bitmap()),"colored icons retain their original background");
    }

    static void CheckDockBoard(Window settings,Launcher launcher,LibraryStore store,AppEntry first,AppEntry second)
    {
        CheckDockIconContrast();
        settings.UpdateLayout();
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var editor=(DockSettingsEditor)typeof(Launcher).GetField("activeDockEditor",members).GetValue(launcher);
        var gestures=(DockPinBoard)typeof(DockSettingsEditor).GetField("board",members).GetValue(editor);
        var board=Find<Grid>(settings,"DockBoard");
        var search=Find<TextBox>(settings,"DockSearch");
        double searchLeft=search.TranslatePoint(new Point(),settings).X;
        var results=Find<ListBox>(settings,"DockAvailableApps");
        Func<string[]> visiblePaths=()=>results.Items.Cast<Row[]>().SelectMany(line=>line).Select(row=>row.Entry.Target).ToArray();
        var allApps=visiblePaths();
        var pins=Find<ListBox>(settings,"DockPinnedApps");
        var shelf=Find<Border>(settings,"DockShelf");
        var pool=Find<Border>(settings,"DockLibrary");
        var segments=Find<ListBox>(settings,"DockAlignment");
        segments.SelectedIndex=2;
        Assert(editor.Settings.Alignment==DockAlignment.Right,"a single segment selection updates the Dock alignment");
        segments.SelectedIndex=1;
        search.Text="zz-no-match";
        settings.UpdateLayout();
        Assert(Find<Button>(settings,"ClearDockSearch").IsVisible && searchLeft==search.TranslatePoint(new Point(),settings).X,
            "changing the Dock result count keeps the search field in place");
        Assert(results.Items.Count==0 && Find<TextBlock>(settings,"DockNoResults").IsVisible,"Dock search shows a useful empty state");
        search.Text="测试 portableSTUDIO";
        settings.UpdateLayout();
        var app=FindVisual<Button>(results,"PinApp");
        Assert(app!=null && ((Row)app.DataContext).Entry.Target==second.Target,"Dock search combines group and path, ignoring case");
        Click(app);
        settings.UpdateLayout();
        Assert(editor.Pins.SequenceEqual(new[]{first.Target,second.Target}) && ((Row)app.DataContext).Saved &&
            store.Load().Settings.DockPins.SequenceEqual(new[]{first.Target}),"one click previews a unique Dock pin without saving");
        WithDialog(settings,"从 Dock 移除",()=>Click(app),dialog=>{
            var actions=((DockPanel)dialog.Content).Children.OfType<StackPanel>().First();
            Assert(FindVisual<TextBlock>(dialog,"UnpinPrompt").Text=="是否从 Dock 中移除「"+second.Name+"」？",
                "the unpin confirmation identifies the selected app");
            Assert(actions.Children.OfType<Button>().Any(b=>b.IsCancel && b.IsDefault),
                "the checkmark asks before unpinning and defaults to cancel");
            dialog.DialogResult=false;
        });
        Assert(((Row)app.DataContext).Saved && editor.Pins.SequenceEqual(new[]{first.Target,second.Target}),
            "cancel keeps the pin and the order");
        WithDialog(settings,"从 Dock 移除",()=>Click(app),dialog=>{
            var actions=((DockPanel)dialog.Content).Children.OfType<StackPanel>().First();
            Click(actions.Children.OfType<Button>().Single(b=>(string)b.Content=="移除"));
        });
        settings.UpdateLayout();
        Assert(!((Row)app.DataContext).Saved && editor.Pins.SequenceEqual(new[]{first.Target}) &&
            visiblePaths().Contains(second.Target) && store.Load().Entries.Any(entry=>entry.Target==second.Target),
            "confirming removes only the Dock pin and keeps the filtered library entry");
        Click(app);
        settings.UpdateLayout();
        Assert(((Row)app.DataContext).Saved && editor.Pins.SequenceEqual(new[]{first.Target,second.Target}),
            "the same tile can be pinned again");
        Func<int,Button> pinAt=i=>FindVisual<Button>(pins.ItemContainerGenerator.ContainerFromIndex(i),"DragPin");
        Action<Button,Point> dragTo=(button,point)=>{
            gestures.Press(button,button.TranslatePoint(new Point(10,10),board));
            Assert(gestures.Move(point) && gestures.Release(point),"Dock editor drag completes");
            settings.UpdateLayout();
        };
        var left=new Point(6,shelf.ActualHeight/2);
        dragTo(pinAt(1),left);
        Assert(editor.Pins.SequenceEqual(new[]{second.Target,first.Target}),"dragging a pin reorders the draft");
        dragTo(pinAt(0),pool.TranslatePoint(new Point(18,32),board));
        Assert(editor.Pins.SequenceEqual(new[]{first.Target}) && !((Row)app.DataContext).Saved,"dragging back to the library unpins without deleting");
        dragTo(app,left);
        Assert(editor.Pins.SequenceEqual(new[]{second.Target,first.Target}),"a library icon drops into the requested slot");
        Click(FindVisual<Button>(pins.ItemContainerGenerator.ContainerFromIndex(0),"UnpinApp"));
        settings.UpdateLayout();
        Assert(editor.Pins.SequenceEqual(new[]{first.Target}),"the remove badge only unpins");
        dragTo(app,left);
        Click(Find<Button>(settings,"ClearDockSearch"));
        settings.UpdateLayout();
        Assert(search.Text.Length==0 && visiblePaths().SequenceEqual(allApps),"clearing Dock search restores the entire collected list without changing its order");
        Find<RadioButton>(settings,"LibraryTab").IsChecked=true;
        Assert(Find<Button>(settings,"Apply").IsVisible,"a pending Dock draft can be saved from the library page");
        Find<RadioButton>(settings,"DockTab").IsChecked=true;
        settings.UpdateLayout();
        Assert(editor.Pins.SequenceEqual(new[]{second.Target,first.Target}),"switching pages keeps the draft pin order");
    }

    static void CheckInactiveSettings()
    {
        var folder=Path.Combine(root,"inactive-settings-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Settings.HideIsland=true;
        data.Settings.DisablePetWallpaper=true;
        data.Settings.IslandWidgetMode=IslandWidget.Off;
        data.Settings.HideDock=true;
        data.Settings.TopBarItems=TopBarItem.None;
        store.Save(data);
        // Hold the same shortcut in a second fixture, unless it is already occupied.
        using(var other=new Launcher(Path.Combine(folder,"other")))
        using(var launcher=new Launcher(folder))
        {
            Assert(!(bool)typeof(Launcher).GetField("hotkey",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(launcher),
                "the unchanged global shortcut is unavailable");
            var owner=launcher.Main;
            Action open=()=>typeof(Launcher).GetMethod("OpenSettingsPage",BindingFlags.NonPublic|BindingFlags.Instance)
                .Invoke(launcher,new object[]{"OptionsTab"});
            WithDialog(owner,"启格设置",open,w=>{
                var box=Find<TextBox>(w,"FindSetting");
                var matches=Find<ListBox>(w,"SettingMatches");
                var tabs=new[]{"Library","Options","Island","Dock","Appearance","Cursor","About"};
                var controls=new HashSet<string>();
                w.Width=w.MinWidth;
                w.Height=w.MinHeight;
                foreach(string id in tabs)
                {
                    var tab=Find<RadioButton>(w,id+"Tab");
                    tab.IsChecked=true;
                    box.Text=(string)tab.Content;
                    w.UpdateLayout();
                    var hits=matches.Items.Cast<SettingsFinder.Result>().Where(r=>r.Tab==tab).ToList();
                    Assert(hits.Count>0 && hits.All(r=>r.Control.IsVisible && controls.Add(r.Control.Name)),
                        id+" exposes every indexed target once even when features are off ("+hits.Count+")");
                    foreach(var hit in hits)
                    {
                        box.Focus();
                        box.Text=hit.Title;
                        Assert(matches.SelectedItem==hit && PressKey(w,Key.Enter),"locate "+hit.Title);
                        w.UpdateLayout();
                        var pos=hit.Control.TranslatePoint(new Point(),w);
                        var footer=Find<Button>(w,"Done").TranslatePoint(new Point(),w).Y;
                        Assert(pos.Y>=0 && pos.Y<footer && pos.X>=0 && pos.X<w.ActualWidth,
                            hit.Title+" is reachable at minimum size");
                    }
                }
                box.Text="倒影长度";
                w.UpdateLayout();
                var row=(ListBoxItem)matches.ItemContainerGenerator.ContainerFromIndex(0);
                row.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.MouseUpEvent});
                w.UpdateLayout();
                Assert(box.Text=="" && Find<Slider>(w,"DockReflectionLength").IsVisible &&
                    Find<ScrollViewer>(w,"DockPane").VerticalOffset>0,"selecting a search result scrolls to it without switching on the Dock");
                var editor=(DockSettingsEditor)typeof(Launcher).GetField("activeDockEditor",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(launcher);
                var empty=Find<TextBlock>(w,"DockNoResults");
                Find<TextBox>(w,"DockSearch").Text="no-such-application";
                editor.RefreshEntries(new[]{new AppEntry{Name="sample",Target=Path.Combine(folder,"sample.exe")}},new string[0]);
                Assert(empty.Text.Contains("没有匹配"),"an unmatched search explains the filter after the first app is added");
                editor.RefreshEntries(new AppEntry[0],new string[0]);
                Assert(empty.Text.Contains("收纳软件"),"removing the last app restores the empty library hint");
                Find<Slider>(w,"DockReflectionLength").Value=18;
                Find<RadioButton>(w,"IslandTab").IsChecked=true;
                Find<ListBox>(w,"PetWallpaperSource").SelectedIndex=1;
                Find<TextBox>(w,"IslandCity").Text="杭州";
                Find<RadioButton>(w,"OptionsTab").IsChecked=true;
                Find<CheckBox>(w,"TopBarNews").IsChecked=true;
                Find<TextBox>(w,"TopBarCity").Text="南京";
                Click(Find<Button>(w,"Apply"));
                Assert(!w.IsVisible,"an occupied shortcut does not block unrelated saves from Panel and Startup");
            });
            var saved=store.Load().Settings;
            Assert(!saved.ShowTopBar && saved.BarItems==TopBarItem.News && saved.TopBarCity=="南京" &&
                saved.HideDock && !saved.Dock.ShowReflection && saved.Dock.ReflectionLength==18 &&
                saved.HideIsland && saved.DisablePetWallpaper && saved.UseWallpaperEngine &&
                saved.IslandCity=="杭州" && saved.IslandWidgetMode==IslandWidget.Off,
                "saving dependent options preserves the master switches across a reload");
        }
    }

    static void CheckSettingsFinder(Window dialog)
    {
        var box=Find<TextBox>(dialog,"FindSetting");
        var matches=Find<ListBox>(dialog,"SettingMatches");
        box.Text="倒影";
        dialog.UpdateLayout();
        Assert(matches.Items.Count>=3 && dialog.FindName("DockReflection")!=null,
            "the first search binds the deferred editors before matching");
        box.Clear();
        var nav=Find<ScrollViewer>(dialog,"SettingsNavigationScroll");
        var sections=Find<Grid>(dialog,"SettingSections");
        var top=Find<CheckBox>(dialog,"ShowTopBar");
        var reflection=Find<CheckBox>(dialog,"DockReflection");
        var source=Find<CheckBox>(dialog,"PetClickWallpaper");
        var widget=Find<ListBox>(dialog,"IslandWidgetChoice");
        bool? wasTop=top.IsChecked,wasReflection=reflection.IsChecked,wasSource=source.IsChecked;
        int wasWidget=widget.SelectedIndex;
        dialog.Width=dialog.MinWidth;
        dialog.Height=dialog.MinHeight;
        dialog.UpdateLayout();
        Assert(nav.ScrollableHeight<1 && box.IsVisible,"all seven pages and settings search fit at minimum size");
        Action<string,string> locate=(term,control)=>{
            box.Focus();
            box.Text=term;
            dialog.UpdateLayout();
            var result=matches.SelectedItem as SettingsFinder.Result;
            Assert(matches.IsVisible && result!=null && result.Control.Name==control,"settings match "+term+" -> "+control);
            Assert(PressKey(dialog,Key.Enter) && box.Text=="" && nav.IsVisible && result.Tab.IsChecked==true,
                "Enter restores navigation and selects "+result.Page);
            dialog.UpdateLayout();
            var target=result.Control;
            var pos=target.TranslatePoint(new Point(),dialog);
            Assert(target.IsVisible && pos.Y>=0 && pos.Y+target.ActualHeight<=Find<Button>(dialog,"Done").TranslatePoint(new Point(),dialog).Y,
                control+" is in view above the footer");
        };
        box.Focus();
        box.Text="no-matching-preference";
        dialog.UpdateLayout();
        Assert(!matches.HasItems && Find<TextBlock>(dialog,"NoSettingMatch").IsVisible && PressKey(dialog,Key.Escape) &&
            nav.IsVisible && dialog.IsVisible,"empty settings search can be dismissed without closing the window");
        box.Text="倒影";
        dialog.UpdateLayout();
        Assert(matches.Items.Count>=3 && PressKey(dialog,Key.Down) && matches.SelectedIndex==1 &&
            PressKey(dialog,Key.Up) && matches.SelectedIndex==0,"arrow keys move between search results");
        Render(dialog,"settings-find");
        Click(Find<Button>(dialog,"ClearSettingSearch"));
        Assert(nav.IsVisible && box.Text=="","clearing restores the original settings navigation");
        locate("分组标签","TabStyle");
        locate("日历","TopBarDate");
        locate("顶栏运行","TopBarRunningApps");
        locate("顶栏分区","TopBarSplitApps");
        locate("wifi","TopBarNetwork");
        locate("顶栏 天气城市","TopBarCity");
        locate("任务栏","HideWindowsTaskbar");
        locate("桌面消息","MessageReminders");
        locate("wallpaper engine","PetWallpaperSource");
        locate("投屏","AutoUsbMirror");
        locate("运行软件","DockOpenApps");
        locate("扇形展开","DockHoverStyle");
        locate("倒影长度","DockReflectionLength");
        Render(dialog,"settings-reflections");
        var dock=Find<ScrollViewer>(dialog,"DockPane");
        var jumps=sections.Children.OfType<UniformGrid>().Single(group=>group.IsVisible);
        Click(jumps.Children.OfType<Button>().First());
        dialog.UpdateLayout();
        Assert(dock.VerticalOffset<1,"Dock section navigation returns to the pin shelf");
        Click(jumps.Children.OfType<Button>().Last());
        dialog.UpdateLayout();
        Assert(dock.VerticalOffset>0 && reflection.TranslatePoint(new Point(),dock).Y<dock.ViewportHeight,
            "the reflection shortcut scrolls to controls without toggling them");
        var oldGrid=Find<ListBox>(dialog,"DockAvailableApps").ItemsSource;
        locate("神灯","DockGenie");
        locate("指针","CursorFilter");
        locate("更新源","AboutUpdateSource");
        locate("Dock 大小","DockScale");
        Assert(ReferenceEquals(oldGrid,Find<ListBox>(dialog,"DockAvailableApps").ItemsSource),
            "returning to an unchanged Dock reuses its filtered grid");
        Assert(top.IsChecked==wasTop && reflection.IsChecked==wasReflection && source.IsChecked==wasSource &&
            widget.SelectedIndex==wasWidget,"finding settings does not alter master switches or the selected widget");
    }

    static void CheckSettingsLayout(Window dialog)
    {
        var title=Find<TextBlock>(dialog,"PageTitle");
        var tabs=new[]{"LibraryTab","OptionsTab","IslandTab","DockTab","AppearanceTab","CursorTab","AboutTab"}
            .Select(id=>Find<RadioButton>(dialog,id)).ToArray();
        double previousBottom=0;
        foreach(var tab in tabs)
        {
            var origin=tab.TranslatePoint(new Point(),dialog);
            Assert(tab.IsVisible && origin.Y>=previousBottom && origin.X+tab.ActualWidth<=title.TranslatePoint(new Point(),dialog).X,
                tab.Name+" is in the left navigation without overlapping another tab or the page");
            previousBottom=origin.Y+tab.ActualHeight;
        }

        var pointers=Find<ListBox>(dialog,"CursorList");
        Assert(pointers==null || pointers.Items.Count==0,"the cursor gallery stays unloaded until first use");
        Find<RadioButton>(dialog,"CursorTab").IsChecked=true;
        pointers=Find<ListBox>(dialog,"CursorList");
        dialog.UpdateLayout();
        Assert(title.Text=="鼠标美化" && pointers.IsVisible && pointers.Items.Count==44 &&
            Find<ListBox>(dialog,"CursorFilter").Items.Count==6 &&
            Find<ItemsControl>(dialog,"CursorSamples").Items.Count==6 &&
            Find<Button>(dialog,"ApplyCursor").IsVisible && Find<Button>(dialog,"RestoreCursor").IsVisible &&
            !Find<Button>(dialog,"ResetAppearance").IsVisible,"the cursor page has local previews and separate system actions");
        Render(dialog,"settings-cursors");
        var islandTab=Find<RadioButton>(dialog,"IslandTab");
        islandTab.IsChecked=true;
        dialog.UpdateLayout();
        Assert(!pointers.IsVisible && !Find<Button>(dialog,"ApplyCursor").IsVisible,
            "cursor actions leave the header on tab change");
        var islandControls=new[]{"ShowIsland","IslandAlwaysVisible","IslandWidgetChoice","IslandCity","IslandMascotChoice","ImportIslandGif",
            "IslandPetPreview","PetClickWallpaper","PetWallpaperSource","IslandMusicChoice","PickIslandMusic","AutoUsbMirror"}
            .Select(id=>Find<FrameworkElement>(dialog,id)).ToArray();
        Assert(title.Text=="灵动岛" && Find<ScrollViewer>(dialog,"IslandPane").IsVisible &&
            islandControls.All(control=>control.IsVisible) && !Find<ScrollViewer>(dialog,"OptionsPane").IsVisible &&
            Find<Button>(dialog,"Apply").IsVisible,"the Island page groups display, widgets, weather, pet, music and USB settings");
        Assert(Find<Border>(dialog,"IslandDrop").AllowDrop && Find<Border>(dialog,"WallpaperDrop").AllowDrop,
            "the pet and wallpaper previews support dragging in a local image");
        Render(dialog,"settings-island");
        tabs[0].IsChecked=true;
        dialog.UpdateLayout();
        var library=Find<Grid>(dialog,"LibraryPane");
        var display=new FrameworkElement[]{Find<CheckBox>(dialog,"ShowSettingsButton"),
            Find<ListBox>(dialog,"TabStyle"),Find<ComboBox>(dialog,"DefaultGroup")};
        Assert(display.All(control=>library.IsAncestorOf(control) && control.IsVisible) &&
            Find<Button>(dialog,"Apply").IsVisible,"group position, startup group and gear can be saved from software management");
        var filter=Find<TextBox>(dialog,"Filter");
        var clear=Find<Button>(dialog,"ClearFilter");
        filter.Text="no-match";
        dialog.UpdateLayout();
        Assert(clear.IsVisible && clear.ActualWidth>=32,"library search exposes a clear action while filtering");
        Render(dialog,"settings-no-results");
        Click(clear);
        dialog.UpdateLayout();
        Assert(filter.IsKeyboardFocused && filter.Text=="" && !clear.IsVisible,
            "clearing the library query returns focus to search and hides its reset action");
        filter.Text="second search";
        Assert(PressKey(dialog,Key.Escape) && filter.Text=="" && dialog.IsVisible,
            "Escape clears the focused library search before dismissing settings");

        foreach(var name in new[]{"Library","Options","Dock","Appearance"})
        {
            Find<RadioButton>(dialog,name+"Tab").IsChecked=true;
            dialog.UpdateLayout();
            Assert(Find<Button>(dialog,"ScanFolder").IsVisible==(name=="Library") &&
                Find<CheckBox>(dialog,"ShowDock").IsVisible==(name=="Dock") &&
                Find<CheckBox>(dialog,"ShowSystemTray").IsVisible==(name=="Dock") &&
                Find<CheckBox>(dialog,"ShowQuickSettings").IsVisible==(name=="Dock") &&
                Find<CheckBox>(dialog,"DockOpenApps").IsVisible==(name=="Dock") &&
                Find<CheckBox>(dialog,"DockGenie").IsVisible==(name=="Appearance") &&
                Find<StackPanel>(dialog,"DockAnimationOptions").IsVisible==(name=="Appearance") &&
                Find<Button>(dialog,"ResetAppearance").IsVisible==(name=="Appearance") &&
                !Find<CheckBox>(dialog,"ShowIsland").IsVisible,
                name+" shows only the current page's header actions");
            Render(dialog,"settings-"+name.ToLowerInvariant()+"-default");
        }
        Assert(Find<ItemsControl>(dialog,"SampleIcons").Items.Count==5 &&
            Find<TextBlock>(dialog,"GlassHex").Text=="#DFEBFA" && Find<TextBlock>(dialog,"AccentHex").Text=="#514B9E",
            "appearance previews five icons and both default colors");

        dialog.Width=dialog.MinWidth;
        dialog.Height=dialog.MinHeight;
        tabs[1].IsChecked=true;
        dialog.UpdateLayout();
        var pane=Find<ScrollViewer>(dialog,"OptionsPane");
        Assert(title.Text=="面板与启动" && pane.IsVisible && islandControls.All(control=>!control.IsVisible) &&
            display.All(control=>!control.IsVisible) && Find<CheckBox>(dialog,"ShowTopBar").IsVisible &&
            Find<TextBox>(dialog,"Hotkey").IsVisible && Find<ListBox>(dialog,"DefaultScope").IsVisible,
            "panel and startup keeps shortcuts and search separate from Island controls");
        var save=Find<Button>(dialog,"Apply");
        var position=save.TranslatePoint(new Point(),dialog);
        pane.ScrollToEnd();
        dialog.UpdateLayout();
        Assert(pane.VerticalOffset>0 && save.IsVisible && position==save.TranslatePoint(new Point(),dialog) &&
            pane.TranslatePoint(new Point(0,pane.ActualHeight),dialog).Y<=position.Y &&
            position.Y+save.ActualHeight<=dialog.ActualHeight && tabs.All(tab=>tab.IsVisible),
            "narrow settings scroll the options while navigation and save stay in view");
        Render(dialog,"settings-narrow");
        foreach(var name in new[]{"Library","Island","About","Appearance","Dock"})
        {
            Find<RadioButton>(dialog,name+"Tab").IsChecked=true;
            dialog.UpdateLayout();
            var content=Find<FrameworkElement>(dialog,name+"Pane");
            Assert(content.IsVisible && content.ActualWidth>0 && content.TranslatePoint(new Point(0,content.ActualHeight),dialog).Y<=
                Find<Button>(dialog,"Done").TranslatePoint(new Point(),dialog).Y,
                name+" content stays above the footer at minimum size");
            Render(dialog,"settings-"+name.ToLowerInvariant()+"-narrow");
        }
        var dockPane=Find<ScrollViewer>(dialog,"DockPane");
        var dockSwitch=Find<CheckBox>(dialog,"ShowDock");
        var dockHeader=Find<StackPanel>(dialog,"DockVisibility");
        var headerStart=dockHeader.TranslatePoint(new Point(),dialog);
        Assert(headerStart.X>=title.TranslatePoint(new Point(title.ActualWidth,0),dialog).X &&
            headerStart.X+dockHeader.ActualWidth<=dialog.ActualWidth,"all Dock switches fit at minimum width");
        var switchPosition=dockSwitch.TranslatePoint(new Point(),dialog);
        dockPane.ScrollToEnd();
        dialog.UpdateLayout();
        Assert(dockSwitch.IsVisible && dockSwitch.TranslatePoint(new Point(),dialog)==switchPosition &&
            Find<ListBox>(dialog,"DockPinnedApps").IsVisible,"Dock switch stays accessible while editing pins");
        Find<RadioButton>(dialog,"AppearanceTab").IsChecked=true;
        var appearancePane=Find<ScrollViewer>(dialog,"AppearancePane");
        appearancePane.ScrollToEnd();
        dialog.UpdateLayout();
        var animationOptions=Find<StackPanel>(dialog,"DockAnimationOptions");
        Assert(appearancePane.VerticalOffset>0 && Find<CheckBox>(dialog,"DockGenie").TranslatePoint(new Point(),appearancePane).Y>=0 &&
            animationOptions.TranslatePoint(new Point(0,animationOptions.ActualHeight),dialog).Y<=save.TranslatePoint(new Point(),dialog).Y &&
            save.IsVisible,"window animation controls stay above Save at minimum size");
        Render(dialog,"appearance-animation-narrow");
        CheckSettingsFinder(dialog);
        islandTab.IsChecked=true;
        dialog.UpdateLayout();
        var islandPane=Find<ScrollViewer>(dialog,"IslandPane");
        islandPane.ScrollToEnd();
        dialog.UpdateLayout();
        var usb=Find<CheckBox>(dialog,"AutoUsbMirror");
        Assert(Find<CheckBox>(dialog,"ShowIsland").TranslatePoint(new Point(),dialog).Y <
            islandPane.TranslatePoint(new Point(),dialog).Y, "Island visibility is pinned above the scrolled settings");
        Assert(usb.TranslatePoint(new Point(0,usb.ActualHeight),dialog).Y<=save.TranslatePoint(new Point(),dialog).Y &&
            islandPane.VerticalOffset>0 && save.IsVisible,"the last Island setting remains reachable at minimum window size");
        Find<ComboBox>(dialog,"IslandMascotChoice").SelectedIndex=IslandMascot.GifChoice;
        Find<RadioButton>(dialog,"AppearanceTab").IsChecked=true;
        Click(save);
        Assert(dialog.IsVisible && islandTab.IsChecked==true && Find<TextBlock>(dialog,"Feedback").Text.Contains("GIF"),
            "saving an incomplete GIF choice from another page returns to Island settings");
    }

    static void CheckSettingsTheme()
    {
        var folder=Path.Combine(root,"theme-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Settings.Appearance=new AppearanceSettings { LabelSize=16, Opacity=40 };
        data.Entries.Add(new AppEntry { Name="示例软件", Target=Path.Combine(folder,"App.exe"), Category="常用",
            IconPng=BuiltInIcon.All[0].Png, KeepOnPanel=true });
        store.Save(data);
        var launcher=new Launcher(folder);
        var w=launcher.Main;
        try
        {
            launcher.Show();
            Action<Action<Window,ListBox>> edit=inspect=>WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),dialog=>{
                Find<RadioButton>(dialog,"AppearanceTab").IsChecked=true;
                dialog.UpdateLayout();
                dialog.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
                inspect(dialog,Find<ListBox>(dialog,"SettingsTheme"));
            });
            Func<Window,bool> dark=dialog=>((SolidColorBrush)dialog.Background).Color.R<80 &&
                ((SolidColorBrush)Find<TextBlock>(dialog,"PageTitle").Foreground).Color.R>200 &&
                ((SolidColorBrush)Find<Button>(dialog,"ExitButton").Foreground).Color.R>180;
            edit((dialog,theme)=>{
                Assert(theme.IsVisible && theme.SelectedIndex==0 && theme.Items.Cast<string>().SequenceEqual(new[]{"跟随系统","浅色","暗色"}) &&
                    dark(dialog)==AppearanceEditor.SystemUsesDarkApps(),"older libraries follow the Windows app theme by default");
                Render(dialog,"settings-system");
                theme.SelectedIndex=1;
                Render(dialog,"settings-light");
                Assert(!dark(dialog),"explicit light settings override Windows");
                theme.SelectedIndex=2;
                Render(dialog,"settings-dark");
                Assert(dark(dialog) && !store.Load().Settings.Appearance.DarkSettings.HasValue,"dark settings preview does not save early");
                foreach(var name in new[]{"Library","Options","Dock","Island","About"})
                {
                    Find<RadioButton>(dialog,name+"Tab").IsChecked=true;
                    Render(dialog,"dark-"+name);
                    Assert(dark(dialog),"dark settings remain active on "+name);
                }
                Click(Find<Button>(dialog,"Done"));
            });
            edit((dialog,theme)=>{
                Assert(dark(dialog)==AppearanceEditor.SystemUsesDarkApps() && theme.SelectedIndex==0,"dismiss discards the settings preview");
                theme.SelectedIndex=2;
                Click(Find<Button>(dialog,"Apply"));
            });
            var saved=store.Load().Settings.Appearance;
            Assert(saved.DarkSettings==true && saved.Opacity==40 && saved.LabelSize==16,"saving dark settings preserves launcher appearance");
            edit((dialog,theme)=>{
                Assert(dark(dialog) && theme.SelectedIndex==2,"the saved theme is restored on reopen");
                theme.SelectedIndex=1;
                Assert(!dark(dialog),"switching back restores the light palette");
                Click(Find<Button>(dialog,"Apply"));
            });
            Assert(store.Load().Settings.Appearance.DarkSettings==false,"explicit light survives serialization even on a light desktop");
            edit((dialog,theme)=>{
                Assert(theme.SelectedIndex==1 && !dark(dialog),"the saved light override is restored on reopen");
                Click(Find<Button>(dialog,"ResetAppearance"));
                Assert(theme.SelectedIndex==0 && dark(dialog)==AppearanceEditor.SystemUsesDarkApps(),"reset restores follow system");
                Click(Find<Button>(dialog,"Done"));
            });
            edit((dialog,theme)=>{
                theme.SelectedIndex=0;
                Click(Find<Button>(dialog,"Apply"));
            });
            Assert(!store.Load().Settings.Appearance.DarkSettings.HasValue,"saving follow system clears the override");

            // Send theme messages only to our own window. Never change Windows personalization.
            Window preview;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
                preview=(Window)System.Windows.Markup.XamlReader.Load(stream);
            preview.Resources.MergedDictionaries.Add(w.Resources);
            bool systemDark=false;
            var editor=new AppearanceEditor(preview,null,()=>DefaultBackdrop.StarTide.Image,()=>systemDark);
            try
            {
                preview.Show();
                var choices=Find<ListBox>(preview,"SettingsTheme");
                Action<int> notify=message=>{
                    SendMessage(new WindowInteropHelper(preview).Handle,message,IntPtr.Zero,IntPtr.Zero);
                    preview.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
                };
                systemDark=true;
                notify(0x001A);
                Assert(dark(preview) && !editor.ThemeChanged && choices.SelectedIndex==0,"Windows can turn a live settings window dark without dirtying preferences");
                choices.SelectedIndex=1;
                notify(0x031A);
                Assert(!dark(preview) && editor.ThemeChanged,"a light override ignores system notifications");
                choices.SelectedIndex=0;
                Assert(dark(preview),"returning to follow system reads the current app mode immediately");
                systemDark=false;
                notify(0x031A);
                Assert(!dark(preview) && !editor.ThemeChanged,"Windows can turn a live settings window light");
                choices.SelectedIndex=2;
                notify(0x001A);
                Assert(dark(preview),"a dark override ignores system notifications");
            }
            finally { preview.Close(); }
        }
        finally { launcher.Dispose(); w.Close(); }
    }

    static async Task CheckLabelContrast()
    {
        var folder=Path.Combine(root,"labels-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        var pixels=Enumerable.Range(0,6000).Select(i=>i%100<50 ? unchecked((int)0xFF101010) : -1).ToArray();
        var split=BitmapSource.Create(100,60,96,96,PixelFormats.Bgra32,null,pixels,400);
        var original=CustomIcons.Encode(split);
        data.Settings.Appearance=new AppearanceSettings { BackgroundPng=original,Opacity=100,Fit=2 };
        for (int i=0;i<48;i++)
            data.Entries.Add(new AppEntry {Name=i==0 ? "App 00 软件名称换行" : "App "+i.ToString("00"),
                Target=Path.Combine(folder,i+".exe"),IconPng=BuiltInIcon.All[i%5].Png});
        store.Save(data);
        var launcher=new Launcher(folder);
        var w=launcher.Main;
        try
        {
            w.WindowStartupLocation=WindowStartupLocation.Manual; w.Left=-4800; w.Width=1180; w.Height=686;
            launcher.Show();
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var list=Find<ListBox>(w,"Results");
            Func<int,TextBlock> name=i=>FindVisual<TextBlock>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i),"AppName");
            Func<int,Color> ink=i=>((SolidColorBrush)name(i).Foreground).Color;
            Assert(name(0).FontSize==14 && ink(0)==Colors.White && ink(7)==Colors.Black,
                "old settings use 14 and independently pick white and black on one wallpaper");
            Render(w,"label-split");
            var search=Find<TextBox>(w,"Search");
            search.Text="App 07";
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Assert(list.Items.Count==1 && name(0).Text=="App 07" && ink(0)==Colors.White,
                "searching moves the name to the dark area and recomputes its contrast");
            search.Clear();
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Action settle=()=>w.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
            Action<Action<Window>> edit=inspect=>WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),dialog=>{
                Find<RadioButton>(dialog,"AppearanceTab").IsChecked=true;
                settle();
                inspect(dialog);
            });
            edit(dialog=>{
                var mode=Find<ListBox>(dialog,"LabelMode");
                var size=Find<Slider>(dialog,"LabelSize");
                var sample=Find<ItemsControl>(dialog,"SampleIcons");
                var preview=FindVisual<TextBlock>(sample,"AppName");
                Assert(mode.SelectedIndex==0 && size.Value==14 && ((SolidColorBrush)preview.Foreground).Color==Colors.White,
                    "appearance preview defaults to local contrast at 14");
                Render(dialog,"label-options");
                Find<Slider>(dialog,"BackgroundOpacity").Value=0;
                settle();
                Assert(ink(0)==Colors.Black,"hiding the dark wallpaper reveals a light glass background");
                Find<Slider>(dialog,"BackgroundOpacity").Value=100;
                size.Value=20;
                mode.SelectedIndex=1;
                settle();
                Assert(name(0).FontSize==20 && name(0).ActualHeight>=46 && ink(0)==Colors.Black &&
                    preview.FontSize==20 && ((SolidColorBrush)preview.Foreground).Color==Colors.Black,
                    "a two-line title and the preview both follow a larger fixed black font");
                mode.SelectedIndex=2;
                settle();
                Assert(ink(7)==Colors.White && store.Load().Settings.Appearance.LabelColor==null,
                    "fixed white previews before saving");
                Click(Find<Button>(dialog,"Done"));
            });
            settle();
            Assert(name(0).FontSize==14 && ink(0)==Colors.White && ink(7)==Colors.Black,
                "cancel restores automatic captions and the original size");
            edit(dialog=>{
                Find<ListBox>(dialog,"LabelMode").SelectedIndex=2;
                Find<Slider>(dialog,"LabelSize").Value=10;
                Click(Find<Button>(dialog,"Apply"));
            });
            var saved=store.Load().Settings.Appearance;
            Assert(saved.LabelFontSize==10 && saved.FixedLabelColor==Colors.White,"saved caption choices survive reloading");
            edit(dialog=>{
                Click(Find<Button>(dialog,"ResetLabels"));
                settle();
                Assert(ink(0)==Colors.White && ink(7)==Colors.Black && name(0).FontSize==14,
                    "resetting just the captions previews the original automatic contrast");
                Click(Find<Button>(dialog,"Apply"));
            });
            saved=store.Load().Settings.Appearance;
            Assert(saved.LabelColor==null && saved.LabelFontSize==14 && saved.BackgroundPng==original && saved.Opacity==100 && saved.Fit==2,
                "caption reset preserves wallpaper and fit");
            Assert(new AppearanceSettings {LabelColor="#13579B"}.FixedLabelColor==Color.FromRgb(19,87,155) &&
                new AppearanceSettings {LabelColor="invalid",LabelSize=999}.FixedLabelColor==null &&
                new AppearanceSettings {LabelSize=999}.LabelFontSize==14,"custom RGB and invalid caption preferences are handled");
        }
        finally {launcher.Dispose();w.Close();}
    }

    static void CheckLowMemoryLibrary()
    {
        string dir=Path.Combine(root,"lowMemory-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,"library.json");
        var store=new LibraryStore(dir);
        var data=store.Load();
        data.Settings.Appearance=new AppearanceSettings { Opacity=42,WallpaperId="StarTide.jpg" };
        data.Settings.IslandTodos=new List<IslandTodo> {new IslandTodo { Text="读书 / \"测试\"\n🍂" }};
        data.Settings.IslandSourceClearedThroughUtcTicks=new Dictionary<string,long> {{"示例:abc",639000111222333444L}};
        data.Settings.Dock=new DockSettings { HideSystemTray=true,HideOpenApps=true };
        data.CategoryOrder=new List<string>{"工具","示例/💡"};
        var serializer=new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(LibraryData));
        var random=new Random(42);
        foreach(int size in new[]{131071,131072,131073,196608,245761,2300000})
        {
            var bytes=new byte[size];
            random.NextBytes(bytes);
            string expected=Convert.ToBase64String(bytes);
            data.Settings.Appearance.BackgroundPng=expected;
            using(var original=File.Create(file)) serializer.WriteObject(original,data);
            var loaded=store.Load();
            Assert(store.Warning==null && expected==loaded.Settings.Appearance.BackgroundPng,
                "original escaped background reads byte-for-byte at "+size);
            store.Save(loaded);
            using(var savedFile=File.OpenRead(file))
            {
                var decoded=(LibraryData)serializer.ReadObject(savedFile);
                Assert(expected==decoded.Settings.Appearance.BackgroundPng && decoded.Settings.Appearance.Opacity==42 &&
                    decoded.Settings.IslandTodos[0].Text==data.Settings.IslandTodos[0].Text &&
                    decoded.Settings.IslandSourceClearedThroughUtcTicks["示例:abc"]==639000111222333444L &&
                    decoded.Settings.Dock.HideSystemTray && decoded.Settings.Dock.HideOpenApps &&
                    decoded.CategoryOrder.SequenceEqual(data.CategoryOrder),"streamed wallpaper and metadata round-trip at "+size);
            }
            Assert(store.Load().Settings.Appearance.BackgroundPng==expected &&
                loaded.Settings.Appearance.BackgroundPng==expected,"save leaves the original wallpaper intact");
        }
        File.WriteAllText(file,"{");
        var recovered=store.Load();
        Assert(store.Warning!=null && recovered.Settings.Appearance.BackgroundPng==data.Settings.Appearance.BackgroundPng,
            "the previous self-contained library still recovers a large background");
        string invalid="not-an-image!"+new string('a',150000);
        data.Settings.Appearance.BackgroundPng=invalid;
        store.Save(data);
        Assert(store.Load().Settings.Appearance.BackgroundPng==invalid && store.Warning==null,
            "large unreadable background strings survive unchanged");
        var a=Discovery.ExecutableIcon(Assembly.GetExecutingAssembly().Location);
        if(a!=null) Assert(a.IsFrozen && Object.ReferenceEquals(a,Discovery.ExecutableIcon(Assembly.GetExecutingAssembly().Location)),
            "visible surfaces share a live, frozen executable icon");
    }

    static void CheckWallpaperGallery()
    {
        var folder=Path.Combine(root,"wallpaper-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        var original=BuiltInIcon.All[0].Png;
        data.Settings.Appearance=new AppearanceSettings {BackgroundPng=original,Opacity=61,DesktopTransparency=17,Fit=1};
        store.Save(data);
        var launcher=new Launcher(folder);
        var w=launcher.Main;
        try
        {
            w.WindowStartupLocation=WindowStartupLocation.Manual; w.Left=-4800;
            launcher.Show();
            Action<Action<Window>> edit=inspect=>WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),dialog=>{
                Find<RadioButton>(dialog,"AppearanceTab").IsChecked=true;
                dialog.UpdateLayout();
                inspect(dialog);
            });
            Func<ImageSource> panel=()=>((ImageBrush)Find<Border>(w,"WallpaperLayer").Background).ImageSource;
            var before=panel();
            edit(dialog=>{
                var gallery=Find<ListBox>(dialog,"WallpaperGallery");
                Assert(gallery.Items.Count==10 && gallery.SelectedIndex==9 && ((WallpaperChoice)gallery.SelectedItem).Id==null,
                    "an imported wallpaper from an older library stays selected alongside nine bundled options");
                foreach(var preset in DefaultBackdrop.Presets)
                {
                    gallery.SelectedItem=preset;
                    var preview=(ImageBrush)Find<Border>(dialog,"ImagePreview").Background;
                    int minimumWidth=preset==DefaultBackdrop.StarTide ? 1200 : 1600;
                    Assert(preset.Thumbnail.PixelWidth==240 && preset.Image.PixelWidth>=minimumWidth && preset.Image.IsFrozen &&
                        preview.ImageSource==panel() && preview.ImageSource==preset.Image && preview.Opacity==0.61 &&
                        preview.Stretch==Stretch.Uniform && Find<Slider>(dialog,"DesktopTransparency").Value==17,
                        "bundled wallpaper "+preset.Id+" uses a small thumbnail and previews on the panel with existing settings");
                }
                Assert(store.Load().Settings.Appearance.WallpaperId==null,"previewing the gallery does not save a choice");
                Click(Find<Button>(dialog,"Done"));
            });
            Assert(panel()==before,"canceling the wallpaper gallery restores the original image");
            edit(dialog=>{
                var gallery=Find<ListBox>(dialog,"WallpaperGallery");
                gallery.SelectedIndex=0;
                Render(dialog,"wallpaper-gallery");
                Click(Find<Button>(dialog,"Apply"));
            });
            var saved=store.Load().Settings.Appearance;
            Assert(saved.WallpaperId=="WallpaperLantern.jpg" && saved.BackgroundPng==original && saved.Wallpaper()==panel(),
                "saving a preset stores its id and retains the last imported picture");
            edit(dialog=>{
                var gallery=Find<ListBox>(dialog,"WallpaperGallery");
                Assert(gallery.SelectedIndex==0,"the saved wallpaper is marked on reopen");
                dialog.Width=dialog.MinWidth; dialog.Height=dialog.MinHeight; dialog.UpdateLayout();
                var last=(ListBoxItem)gallery.ItemContainerGenerator.ContainerFromIndex(9);
                Assert(last.ActualWidth>=40 && last.TranslatePoint(new Point(last.ActualWidth,0),gallery).X<=gallery.ActualWidth+1,
                    "all wallpaper choices fit the minimum settings width");
                Render(dialog,"wallpaper-small");
                gallery.SelectedIndex=9;
                Assert(panel()==before,"the saved custom wallpaper can be reselected without the original file");
                Click(Find<Button>(dialog,"ResetAppearance"));
                Assert(gallery.SelectedItem==DefaultBackdrop.StarTide && gallery.Items.Count==9 && panel()==DefaultBackdrop.Load(),
                    "reset returns to Star Tide even with a custom image");
                gallery.SelectedIndex=1;
                var imported=Path.Combine(folder,"new.png");
                File.WriteAllBytes(imported,Convert.FromBase64String(BuiltInIcon.All[1].Png));
                var drop=new DataObject(DataFormats.FileDrop,new[]{imported});
                FileDrag(Find<Border>(dialog,"WallpaperDrop"),DragDrop.PreviewDropEvent,drop,DragDropEffects.Copy);
                Assert(gallery.SelectedIndex==9 && ((WallpaperChoice)gallery.SelectedItem).Image==panel(),
                    "dropping a picture after a preset switches the preview back to the custom slot");
                Click(Find<Button>(dialog,"Done"));
            });
        }
        finally {launcher.Dispose();w.Close();}
    }

    static async Task<uint> CheckSettings(Window owner,Launcher launcher,string root)
    {
        await Task.Delay(100);
        var settings=owner.OwnedWindows.Cast<Window>().Single(w=>w.Title=="启格设置");
        try{
            foreach(var id in new[]{"ScanFolder","AddFile","ImportMenu","EditEntry","RemoveEntry","Hotkey","DefaultScope","AutoStart"})
                Assert(settings.FindName(id)!=null,"settings entry "+id);
            Render(settings,"settings-library");
            double previousWidth=settings.Width,previousHeight=settings.Height;
            settings.Width=settings.MinWidth;
            settings.Height=settings.MinHeight;
            settings.UpdateLayout();
            var entries=Find<ListBox>(settings,"Entries");
            entries.SelectAll();
            settings.UpdateLayout();
            var libraryScroll=Find<ScrollViewer>(settings,"LibraryScroll");
            var save=Find<Button>(settings,"Apply");
            Assert(save.IsVisible && Find<ComboBox>(settings,"DefaultGroup").IsVisible,
                "initial software management page shows group preferences and Save");
            var savePoint=save.TranslatePoint(new Point(),settings);
            libraryScroll.ScrollToEnd();
            settings.UpdateLayout();
            Assert(savePoint==save.TranslatePoint(new Point(),settings) && entries.ActualHeight>160 &&
                Find<TextBox>(settings,"Filter").TranslatePoint(new Point(),libraryScroll).Y>=0,
                "short settings keep the filter and list usable and Save pinned");
            var letters=(AlphabetBar)Find<ContentControl>(settings,"EntryAlphabet").Content;
            var lastLetter=(Button)letters.Children[25];
            var lastAction=Find<Button>(settings,"RemoveEntry");
            Assert(lastLetter.ActualHeight>=18 && lastLetter.TranslatePoint(new Point(0,lastLetter.ActualHeight),settings).Y<=
                lastAction.TranslatePoint(new Point(),settings).Y && lastAction.TranslatePoint(new Point(lastAction.ActualWidth,0),settings).X<=settings.ActualWidth,
                "short library gives letters space and keeps the final selection action in view");
            Render(settings,"settings-library-compact");
            entries.UnselectAll();
            settings.Width=previousWidth;
            settings.Height=previousHeight;
            settings.UpdateLayout();
            Find<RadioButton>(settings,"DockTab").IsChecked=true;
            settings.UpdateLayout();
            var editor=(DockSettingsEditor)typeof(Launcher).GetField("activeDockEditor",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(launcher);
            var initialPins=editor.Pins;
            var catalog=Find<ListBox>(settings,"DockAvailableApps").Items.Cast<Row[]>().SelectMany(line=>line).Select(row=>row.Entry).ToList();
            editor.RefreshEntries(catalog,catalog.Select(entry=>entry.Target));
            settings.UpdateLayout();
            var pinned=Find<ListBox>(settings,"DockPinnedApps");
            var scroll=FindVisual<ScrollViewer>(pinned,"PinScroll");
            if(catalog.Count>16)
                Assert(scroll.ScrollableWidth>0 && scroll.ViewportWidth>0,"long pin shelves scroll horizontally without widening the settings page");
            editor.RefreshEntries(catalog,catalog.Skip(1).Take(6).Select(entry=>entry.Target));
            settings.UpdateLayout();
            await Task.Delay(250);
            Render(settings,"settings-dock-library");
            editor.RefreshEntries(catalog,initialPins);
            Find<RadioButton>(settings,"LibraryTab").IsChecked=true;
            Find<ListBox>(settings,"TabStyle").SelectedIndex=2;
            var defaultGroup=Find<ComboBox>(settings,"DefaultGroup");
            defaultGroup.SelectedItem=defaultGroup.Items.Cast<CategoryItem>().Single(item=>item.Key=="新建分组");
            var shortcut=Find<TextBox>(settings,"Hotkey");
            var toggle=Find<CheckBox>(settings,"ShowSettingsButton");
            Assert(toggle.IsChecked==true,"existing libraries show the settings gear by default");
            toggle.IsChecked=false;
            Find<RadioButton>(settings,"OptionsTab").IsChecked=true;
            Assert(!Find<CheckBox>(settings,"AutoStart").IsEnabled,
                "test launchers cannot read or rewrite the user's Windows login task");
            string previousShortcut=shortcut.Text;
            PressF5(settings,shortcut);
            Assert(shortcut.Text==previousShortcut && Find<TextBlock>(settings,"Feedback").Text.Contains("F5"),
                "shortcut capture reserves unmodified F5 for settings");
            var customKey=new[]{Key.F9,Key.F10,Key.F11,Key.F13}.First(key=>RegisterHotKey(IntPtr.Zero,7241,0x4000,(uint)KeyInterop.VirtualKeyFromKey(key)));
            try
            {
                shortcut.Focus();
                shortcut.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(settings),0,customKey)
                    {RoutedEvent=Keyboard.PreviewKeyDownEvent});
                Assert(shortcut.Text==customKey.ToString(),"settings records a shortcut outside the old presets");
                Click(Find<Button>(settings,"Apply"));
                Assert(settings.IsVisible && Find<TextBlock>(settings,"Feedback").Text.Contains("占用"),
                    "occupied shortcut leaves settings open with feedback");
            }
            finally {UnregisterHotKey(IntPtr.Zero,7241);}
            Render(settings,"settings-options");
            Find<Button>(settings,"Apply").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return (uint)KeyInterop.VirtualKeyFromKey(customKey);
        }finally{if(settings.IsVisible)settings.Close();}
    }
    static async Task CheckLibraryActions(Window owner,LibraryStore lib)
    {
        await Task.Delay(100);
        var settings=owner.OwnedWindows.Cast<Window>().Single(w=>w.Title=="启格设置");
        try
        {
            var editGroup=settings.Dispatcher.BeginInvoke(new Action(()=>{
                var dialog=settings.OwnedWindows.Cast<Window>().Single(w=>w.Title=="管理分组");
                var order=FindVisual<ListBox>(dialog,"GroupOrder");
                order.SelectedItem=order.Items.Cast<ListBoxItem>().Single(item=>(string)item.Tag=="新建分组");
                FindVisual<TextBox>(dialog,"GroupName").Text="创意工具";
                for(int i=0;i<order.Items.Count && order.SelectedIndex>0;i++) Click(FindVisual<Button>(dialog,"MoveGroupUp"));
                Render(dialog,"groups");
                Click(FindVisual<Button>(dialog,"SaveGroups"));
            }),DispatcherPriority.Background);
            Click(Find<Button>(settings,"ManageGroups"));
            await editGroup.Task;

            var entries=Find<ListBox>(settings,"Entries");
            var example=(Row)entries.Items[0];
            Func<AppEntry> reload=()=>lib.Load().Entries.Single(e=>e.Target==example.Entry.Target);
            Action selectExample=()=>entries.SelectedItem=entries.Items.Cast<Row>().Single(r=>r.Entry.Target==example.Entry.Target);
            selectExample();
            settings.UpdateLayout();
            var selectedRow=(ListBoxItem)entries.ItemContainerGenerator.ContainerFromItem(entries.SelectedItem);
            Assert(FindVisual<Border>(selectedRow,"SelectionCheck").IsVisible &&
                FindVisual<TextBlock>(selectedRow,"FileLeaf").Text==Path.GetFileName(example.Entry.Target) &&
                example.LocationPrefix+example.FileLeaf==example.Detail,
                "a selected library row shows its check and preserves the filename separately from the directory");
            Render(settings,"settings-library-selected");
            await EditIcon(settings, dialog=>{
                var palette=FindVisual<UniformGrid>(dialog,"IconPalette");
                Assert(palette.Children.Count==12 && BuiltInIcon.All.Select(i=>i.Png).Distinct().Count()==12,
                    "twelve distinct built-in icons are available");
                ((RadioButton)palette.Children[0]).IsChecked=true;
                Assert(CustomIcons.Encode((BitmapSource)FindVisual<Image>(dialog,"IconPreview").Source)==
                    CustomIcons.Encode(CustomIcons.Read(BuiltInIcon.All[0].Png)),"choosing a preset updates its preview");
                Render(dialog,"icon-palette");
                Assert(palette.TranslatePoint(new Point(0,palette.ActualHeight),dialog).Y < dialog.ActualHeight-100 ||
                    dialog.ActualHeight >= SystemParameters.WorkArea.Height - 14,
                    "the preset rows fit above the editor footer or can scroll on a short display");
                Click(FindVisual<Button>(dialog,"SaveEntry"));
            });
            Assert(reload().IconPng==BuiltInIcon.All[0].Png,"chosen built-in icon persists");
            selectExample();
            await EditIcon(settings, dialog=>{
                var palette=FindVisual<UniformGrid>(dialog,"IconPalette");
                Assert(((RadioButton)palette.Children[0]).IsChecked==true,"reopening editor marks saved preset");
                var category=FindVisual<ComboBox>(dialog,"AppGroup");
                var input=(TextBox)category.Template.FindName("PART_EditableTextBox",category);
                input.Text="临时分组";
                Assert(input.IsVisible && category.Text=="临时分组","software editor accepts a typed group in the themed combo box");
                ((RadioButton)palette.Children[1]).IsChecked=true;
                dialog.DialogResult=false;
            });
            Assert(reload().IconPng==BuiltInIcon.All[0].Png,"cancel keeps the saved icon");
            selectExample();
            await EditIcon(settings, dialog=>{
                Click(FindVisual<Button>(dialog,"ResetIcon"));
                Click(FindVisual<Button>(dialog,"SaveEntry"));
            });
            Assert(reload().IconPng==null,"restore original icon clears a saved preset");
            var selectedGroup=entries.Items.Cast<Row>().Where(row=>row.Entry.Category!="创意工具")
                .GroupBy(row=>row.Entry.Category).OrderByDescending(group=>group.Count()).First().Key;
            Find<TextBox>(settings,"Filter").Text=selectedGroup;
            Click(Find<Button>(settings,"SelectEntries"));
            var targets=entries.SelectedItems.Cast<Row>().Select(row=>row.Entry.Target).ToList();
            var onDisk=targets.Where(File.Exists).ToList();
            Assert(targets.Count>=2 && targets.Count<lib.Load().Entries.Count && !Find<Button>(settings,"EditEntry").IsEnabled,
                "filtered select-all enables batch removal and disables single editing");
            Render(settings,"settings-batch");
            WithDialog(settings,"移动到分组",()=>Click(Find<Button>(settings,"MoveEntries")),dialog=>{
                FindVisual<ComboBox>(dialog,"DestinationGroup").Text="批量整理";
                Render(dialog,"move-group");
                Click(FindVisual<Button>(dialog,"ConfirmMove"));
            });
            Assert(lib.Load().Entries.Where(entry=>targets.Contains(entry.Target)).All(entry=>entry.Category=="批量整理"),
                "batch move persists every selected entry in the typed group");
            Find<TextBox>(settings,"Filter").Text="批量整理";
            Click(Find<Button>(settings,"SelectEntries"));
            var remove=settings.Dispatcher.BeginInvoke(new Action(()=>{
                var dialog=settings.OwnedWindows.Cast<Window>().Single(w=>w.Title=="移出软件");
                Render(dialog,"remove-confirm");
                var buttons=((DockPanel)dialog.Content).Children.OfType<StackPanel>().First();
                Click(buttons.Children.OfType<Button>().Single(button=>(string)button.Content=="移出收纳库"));
            }),DispatcherPriority.Background);
            Click(Find<Button>(settings,"RemoveEntry"));
            await remove.Task;
            Assert(!lib.Load().Entries.Any(entry=>targets.Contains(entry.Target)) && onDisk.All(File.Exists),
                "batch removal persists and preserves original files");
            Find<RadioButton>(settings,"AppearanceTab").IsChecked=true;
            Assert(Find<Slider>(settings,"BackgroundOpacity").Value==45,"appearance settings reload saved opacity");
            var imageLayer=Find<Border>(settings,"ImagePreview");
            CheckOpaqueWallpaper((FrameworkElement)VisualTreeHelper.GetParent(imageLayer),imageLayer,
                "fully opaque wallpaper preview renders the same original color");
            Click(Find<Button>(settings,"ResetAppearance"));
            var slider=Find<Slider>(settings,"BackgroundOpacity");
            var fit=Find<ListBox>(settings,"BackgroundFit");
            var preview=Find<Border>(settings,"ImagePreview");
            Assert(slider.IsEnabled && fit.IsEnabled && slider.Value==32 && ((ImageBrush)preview.Background).Opacity==0.32,
                "restoring appearance enables controls for the built-in wallpaper at thirty-two percent");
            slider.Value=0;
            Assert(((ImageBrush)preview.Background).Opacity==0 && Find<Border>(settings,"AccentPreview").Opacity==1,
                "zero wallpaper opacity leaves the foreground visible");
            slider.Value=100;
            Assert(((ImageBrush)preview.Background).Opacity==1,"wallpaper can be fully opaque");
            var transparency=Find<Slider>(settings,"DesktopTransparency");
            transparency.Value=100;
            Assert(owner.AllowsTransparency && Find<Grid>(owner,"PanelBackdrop").Opacity==0 && owner.Opacity==1 &&
                Find<ListBox>(owner,"Results").Opacity==1 && ((ImageBrush)preview.Background).Opacity==1,
                "desktop visibility fades the complete layered background independently of wallpaper and icons");
            transparency.Value=65;
            slider.Value=37;fit.SelectedIndex=1;
            Render(settings,"settings-appearance");
            Click(Find<Button>(settings,"Apply"));
            var savedAppearance=lib.Load().Settings.Appearance;
            var actual=(ImageBrush)Find<Border>(owner,"WallpaperLayer").Background;
            Assert(savedAppearance.BackgroundPng==null && savedAppearance.Opacity==37 && savedAppearance.DesktopTransparency==65 &&
                actual.Opacity==0.37 && actual.Stretch==Stretch.Uniform,"built-in wallpaper preview matches saved settings and launcher");
        }
        finally{if(settings.IsVisible)settings.Close();}
    }
    static void CheckTileOrder(Preferences settings)
    {
        var folder=Path.Combine(root,"tile-order-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Settings=settings.Copy();
        data.CategoryOrder=new List<string>{"First","Second"};
        foreach (var name in new[]{"D","B","A","C","E"})
            data.Entries.Add(new AppEntry{Name=name,Target=Path.Combine(folder,name+".exe"),
                Category="ACE".Contains(name) ? "First" : "Second"});
        store.Save(data);
        var launcher=new Launcher(folder);
        var w=launcher.Main;
        try
        {
            w.WindowStartupLocation=WindowStartupLocation.Manual; w.Left=-4800;
            launcher.Show(); w.UpdateLayout();
            var list=Find<ListBox>(w,"Results");
            var groups=Find<ListBox>(w,"Groups");
            var gesture=(TileReorder)typeof(Launcher).GetField("tileReorder",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(launcher);
            Func<string> names=()=>String.Concat(list.Items.Cast<Row>().Select(r=>r.Name));
            Func<int,ListBoxItem> tile=i=>(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i);
            Func<int,double,Point> point=(i,x)=>tile(i).TranslatePoint(new Point(tile(i).ActualWidth*x,tile(i).ActualHeight/2),list);
            Action<int> begin=i=>gesture.Begin((Row)list.Items[i],point(i,0.5));
            Assert(names()=="ABCDE" && !store.Load().Settings.CustomTileOrder,"existing libraries initially keep their displayed alphabetical order");
            groups.SelectedIndex=0; w.UpdateLayout();
            Assert(names()=="ACE","clicking a dock group still filters the grid");
            begin(0); gesture.Track(point(0,0.5));
            Assert(!gesture.Finish(point(0,0.5)) && !store.Load().Settings.CustomTileOrder,"stationary clicks remain launch gestures");
            var launchButton=FindVisual<Grid>(tile(0),"AppTile").Children.OfType<Button>().First();
            launchButton.CaptureMouse();
            begin(0);
            var target=point(2,0.75);
            gesture.Track(target);
            var line=FindVisual<Border>(tile(2),"InsertionLine");
            Assert(Find<Grid>(w,"TileArea").IsMouseCaptured && !launchButton.IsMouseCaptured && line.IsVisible && line.HorizontalAlignment==HorizontalAlignment.Right,
                "drag takes capture from the launcher button and shows the insertion edge");
            PressKey(w,Key.Escape);
            Assert(!gesture.Dragging && !line.IsVisible && w.IsVisible && names()=="ACE","Escape cancels the drag and keeps the panel open");
            begin(0); gesture.Track(target);
            var dockPoint=groups.TranslatePoint(new Point(groups.ActualWidth/2,groups.ActualHeight/2),list);
            Assert(gesture.Finish(dockPoint) && names()=="ACE" && !store.Load().Settings.CustomTileOrder,
                "dropping over the group dock leaves both software and tabs in place");
            begin(0); gesture.Track(target); gesture.Finish(target);
            Assert(names()=="CEA" && ((Row)list.SelectedItem).Name=="A" && w.IsVisible,
                "drop after a grouped app moves and selects the source without launching it");
            var saved=store.Load();
            Assert(String.Concat(saved.Entries.Select(e=>e.Name))=="CBEDA" &&
                saved.Settings.CustomTileOrder && saved.CategoryOrder.SequenceEqual(new[]{"First","Second"}),
                "group reordering preserves other groups' slots and the dock order on disk");
            var selectedGroup=(ListBoxItem)groups.ItemContainerGenerator.ContainerFromItem(groups.SelectedItem);
            selectedGroup.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) {RoutedEvent=Mouse.PreviewMouseDownEvent});
            w.UpdateLayout();
            Assert(names()=="CBEDA","opening the full collection uses the saved tile positions");
            begin(4); target=point(1,0.25); gesture.Track(target); gesture.Finish(target);
            Assert(names()=="CABED","drop on the left inserts before the target in the full collection");
            var search=Find<TextBox>(w,"Search");
            search.Text="A"; w.UpdateLayout();
            begin(0); gesture.Track(new Point(2,2));
            Assert(!gesture.Dragging && names()=="A","filtered results keep their search order");
        }
        finally {launcher.Dispose(); w.Close();}
        launcher=new Launcher(folder); w=launcher.Main;
        try
        {
            w.WindowStartupLocation=WindowStartupLocation.Manual; w.Left=-4800; launcher.Show(); w.UpdateLayout();
            Assert(String.Concat(Find<ListBox>(w,"Results").Items.Cast<Row>().Select(r=>r.Name))=="CABED",
                "software order survives a fresh launcher instance");
        }
        finally {launcher.Dispose(); w.Close();}

        data=store.Load();
        foreach(var entry in data.Entries) entry.IsNew=entry.Name=="B" || entry.Name=="E";
        store.Save(data);
        launcher=new Launcher(folder); w=launcher.Main;
        try
        {
            w.WindowStartupLocation=WindowStartupLocation.Manual; w.Left=-4800; launcher.Show(); w.UpdateLayout();
            var list=Find<ListBox>(w,"Results");
            Func<string> names=()=>String.Concat(list.Items.Cast<Row>().Select(r=>r.Name));
            Assert(names()=="EBCAD","all apps promotes the newest entries first after restart");
            var groups=Find<ListBox>(w,"Groups");
            groups.SelectedIndex=0;
            Assert(names()=="CAE","a group keeps its custom order even with new apps");
            var flags=BindingFlags.NonPublic|BindingFlags.Instance;
            typeof(Launcher).GetMethod("ClearGroupFilter",flags).Invoke(launcher,null);
            typeof(Launcher).GetMethod("MoveTile",flags).Invoke(launcher,new object[]{list.Items[4],list.Items[2],false});
            Assert(names()=="EBDCA" && String.Concat(store.Load().Entries.Select(e=>e.Name))=="DCBEA",
                "reordering regular tiles does not save the temporary new app positions");
            var opened=(Row)list.Items[0];
            typeof(Launcher).GetMethod("RecordLaunch",flags).Invoke(launcher,new object[]{opened.Entry,true});
            launcher.Show();
            Assert(names()=="BDCEA","the opened app returns to its custom slot while the other new app stays first");
        }
        finally {launcher.Dispose(); w.Close();}
    }
    static void CheckGridInsets(Window w, ListBox list, ListBox groups)
    {
        w.UpdateLayout();
        var start=list.TranslatePoint(new Point(),w);
        var end=list.TranslatePoint(new Point(list.ActualWidth,list.ActualHeight),w);
        var edges=new[]{start.X,start.Y,w.ActualWidth-end.X,w.ActualHeight-end.Y};
        Assert(edges.Max()-edges.Min()<=1.6 && edges.Min()>0,
            "grid insets match on all sides (left, top, right, bottom: "+String.Join(", ",edges)+")");
        var center=groups.TranslatePoint(new Point(groups.ActualWidth/2,0),w);
        var gap=w.ActualHeight-center.Y-groups.ActualHeight;
        Assert(groups.IsVisible && groups.ActualHeight<=37 && Math.Abs(center.X-w.ActualWidth/2)<=1.5 &&
            gap>=0 && gap<=3 && center.Y>=end.Y,
            "compact tabs meet the bottom frame and stay centered below the grid");
    }

    static async Task CheckEdgeTabs(Preferences settings)
    {
        string folder=Path.Combine(root,"edge-tabs-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Settings=settings.Copy();
        data.Settings.TabMode=4;
        data.CategoryOrder=Enumerable.Range(1,12).Select(i=>"软件分组 "+i).ToList();
        data.CategoryOrder[0]="常用软件";
        data.CategoryOrder[1]="BinaryCode";
        for(int i=0;i<44;i++)
            data.Entries.Add(new AppEntry {Name="Sample "+i,Category=data.CategoryOrder[i%3],
                IconPng=BuiltInIcon.All[i%5].Png,Target=Path.Combine(folder,i+".exe")});
        store.Save(data);
        var launcher=new Launcher(folder);
        var w=launcher.Main;
        try
        {
            w.WindowStartupLocation=WindowStartupLocation.Manual; w.Left=-4800; w.Width=720; w.Height=510;
            launcher.Show();
            var list=Find<ListBox>(w,"Results");
            var groups=Find<ListBox>(w,"Groups");
            CheckGridInsets(w,list,groups);
            var scroll=FindVisual<ScrollViewer>(groups,"GroupScroll");
            var later=FindVisual<RepeatButton>(groups,"Later");
            Assert(scroll.ScrollableWidth>0 && later.IsVisible && ((RoutedCommand)later.Command).CanExecute(null,later.CommandTarget),
                "overflowing groups offer horizontal navigation at minimum window width");
            var wheel=new MouseWheelEventArgs(Mouse.PrimaryDevice,0,-120){RoutedEvent=Mouse.PreviewMouseWheelEvent};
            groups.RaiseEvent(wheel);
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var offset=scroll.HorizontalOffset;
            Assert(wheel.Handled && offset>0,"the wheel scrolls overflowing tabs horizontally");
            ((RoutedCommand)later.Command).Execute(null,later.CommandTarget);
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Assert(scroll.HorizontalOffset>offset,"the forward arrow reveals more groups");
            Render(w,"edge-tabs");
            var save=typeof(Launcher).GetMethod("Save",BindingFlags.NonPublic|BindingFlags.Instance);
            Func<FrameworkElement,Rect> bounds=v=>v.TransformToAncestor(w).TransformBounds(new Rect(v.RenderSize));
            var grid=bounds(list);
            var search=Find<TextBox>(w,"Search");
            foreach(int mode in new[]{1,2,4})
            {
                var prefs=data.Settings.Copy();
                prefs.TabMode=mode;
                save.Invoke(launcher,new object[]{data.Entries,prefs});
                scroll.ScrollToLeftEnd();
                await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var area=bounds(groups);
                bool left=mode==2, top=mode==1;
                var gap=left ? area.Left : top ? area.Top : w.ActualHeight-area.Bottom;
                var center=left ? area.Top+area.Height/2-w.ActualHeight/2 : area.Left+area.Width/2-w.ActualWidth/2;
                var edge=left ? "left" : top ? "top" : "bottom";
                Render(w,"rail-"+edge);
                Assert(gap>=0 && gap<=3 && Math.Abs(center)<1.6 && Math.Abs((left ? area.Width : area.Height)-36)<1.6 &&
                    grid==bounds(list) && !area.IntersectsWith(grid) && !area.IntersectsWith(bounds(Find<Button>(w,"CloseButton"))),
                    edge+" rail stays flush and centered without displacing the icon grid or covering close");
                var first=(ListBoxItem)groups.ItemContainerGenerator.ContainerFromIndex(0);
                if(left)
                {
                    var title=bounds(FindVisual<TextBlock>(first,"GroupName"));
                    var count=bounds(FindVisual<Border>(first,"CountBadge"));
                    Assert(title.Width<=20 && title.Height>=60 && title.Bottom<=count.Top,
                        "left rail shows all four Chinese characters upright above the count");
                }
                var point=first.TranslatePoint(new Point(first.ActualWidth/2,first.ActualHeight/2),w);
                Assert(ItemsControl.ContainerFromElement(groups,w.InputHitTest(point) as DependencyObject)==first &&
                    System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(groups),
                    edge+" rail is clickable inside the window chrome");
                var next=new MouseWheelEventArgs(Mouse.PrimaryDevice,0,-120){RoutedEvent=Mouse.PreviewMouseWheelEvent};
                groups.RaiseEvent(next);
                await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                Assert(next.Handled && scroll.HorizontalOffset>0 && later.IsVisible,edge+" overflow supports both wheel and arrow navigation");
                search.Text="Sample";
                await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var editor=bounds(Find<Grid>(w,"SearchBar"));
                Render(w,"rail-search-"+edge);
                Assert(!editor.IntersectsWith(bounds(groups)) && !editor.IntersectsWith(bounds(Find<StackPanel>(w,"Pager"))) &&
                    !editor.IntersectsWith(bounds(Find<TextBlock>(w,"ResultSummary"))) && grid==bounds(list),
                    edge+" groups, search, paging and result count fit simultaneously");
                search.Clear();
            }
        }
        finally {launcher.Dispose(); w.Close();}
    }

    static async Task CheckDenseGrid(Preferences settings)
    {
        string folder = Path.Combine(root,"dense-"+Guid.NewGuid().ToString("N"));
        var store = new LibraryStore(folder);
        var data = store.Load();
        data.Settings = settings.Copy();
        data.CategoryOrder = new List<string>{"常用","空组"};
        for (int i=0; i<48; i++)
            data.Entries.Add(new AppEntry { Name="App "+i.ToString("00"), Category="常用",
                Target=Path.Combine(folder,i+".exe"), IconPng=i==0 ? null : BuiltInIcon.All[0].Png });
        data.Entries[1].Name = "App 01 PixLab 系列华为打印";
        data.Entries[45].Name = "微信";
        data.Entries[46].Name = "Zoom";
        data.Entries[47].Name = "Zotero";
        store.Save(data);
        var launcher = new Launcher(folder);
        var w = launcher.Main;
        try
        {
            w.WindowStartupLocation=WindowStartupLocation.Manual; w.Left=-4800; w.Width=1180; w.Height=686;
            launcher.Show();
            w.UpdateLayout();
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var list = Find<ListBox>(w,"Results");
            var groups = Find<ListBox>(w,"Groups");
            var last = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count-1);
            Assert((int)list.Tag==8 && list.Items.Count==40 && last.TranslatePoint(new Point(0,last.ActualHeight),w).Y<=groups.TranslatePoint(new Point(),w).Y,
                "five complete rows of eight icons fit above the bottom dock at default size");
            CheckGridInsets(w,list,groups);
            Assert(!FindVisual<RepeatButton>(groups,"Later").IsVisible &&
                Math.Abs(last.TranslatePoint(new Point(0,last.ActualHeight),list).Y-list.ActualHeight)<1.6,
                "a full page fills the available grid height and short tab lists hide scrolling controls");
            var firstTile=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var secondTile=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
            var shortLabel=FindVisual<TextBlock>(firstTile,"AppName");
            var wrappedLabel=FindVisual<TextBlock>(secondTile,"AppName");
            Assert(new[]{shortLabel,wrappedLabel}.All(label=>label.FontFamily.Source.Split(',')[0]=="Microsoft YaHei UI" &&
                label.FontSize==14 && label.FontWeight==FontWeights.Normal && ((SolidColorBrush)label.Foreground).Color==Colors.Black),
                "desktop icon labels use 14-DIP regular Microsoft YaHei UI for short and wrapped names");
            Assert(shortLabel.Background==null && ((Grid)shortLabel.Parent).Background==null &&
                wrappedLabel.ActualHeight>=shortLabel.ActualHeight+16 &&
                wrappedLabel.ActualHeight<=wrappedLabel.MaxHeight+1/VisualTreeHelper.GetDpi(wrappedLabel).DpiScaleY+0.01 &&
                shortLabel.ActualWidth<wrappedLabel.ActualWidth,"short and two-line names render directly on the wallpaper");
            Render(w,"grid-font");
            var firstRing=FindVisual<Border>(firstTile,"SelectionRing");
            var secondRing=FindVisual<Border>(secondTile,"SelectionRing");
            var search=Find<TextBox>(w,"Search");
            search.Focus();
            Action<UIElement> hover = target => target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0)
                {RoutedEvent=Mouse.PreviewMouseMoveEvent});
            var lift=(TranslateTransform)((Grid)secondRing.Parent).RenderTransform;
            var labelPosition=wrappedLabel.TranslatePoint(new Point(),w);
            hover(wrappedLabel);
            hover(shortLabel);
            hover(wrappedLabel);
            // Let WPF finish the selection transition even when the UI thread is busy.
            for (int frame=0;frame<60 && (firstRing.Opacity!=0 || secondRing.Opacity!=1 || lift.Y!=-1);frame++)
                await Task.Delay(25);
            var selectedSurface=((SolidColorBrush)secondRing.Background).Color;
            Assert(list.SelectedIndex==1 && firstRing.Opacity==0 && secondRing.Opacity==1 &&
                !secondRing.IsHitTestVisible && selectedSurface.R>=240 && secondRing.Margin==new Thickness(0) &&
                Math.Abs(secondRing.ActualWidth-secondRing.ActualHeight)<1 &&
                secondRing.ActualWidth>=64 && secondRing.ActualWidth<=68 &&
                secondRing.TranslatePoint(new Point(),list).Y>=0 &&
                secondRing.TranslatePoint(new Point(0,secondRing.ActualHeight),w).Y<=wrappedLabel.TranslatePoint(new Point(),w).Y,
                "hover transfers a single close-fitting outline without clipping the first row or covering its label"+
                " (index "+list.SelectedIndex+", opacity "+firstRing.Opacity+"/"+secondRing.Opacity+", lift "+lift.Y+")");
            Assert(lift.Y==-1 && wrappedLabel.TranslatePoint(new Point(),w)==labelPosition && search.IsKeyboardFocusWithin,
                "hover lifts the icon without moving its label or taking typing focus");
            search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.Left)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent});
            hover(wrappedLabel);
            for (int frame=0;frame<60 && (firstRing.Opacity!=1 || secondRing.Opacity!=0 || lift.Y!=0);frame++)
                await Task.Delay(25);
            Assert(list.SelectedIndex==0 && firstRing.Opacity==1 && secondRing.Opacity==0 && lift.Y==0,
                "arrow navigation starts at the hovered app and a stationary pointer leaves its selection in place");
            var area=Find<Grid>(w,"TileArea");
            var rail=Find<Border>(w,"AlphabetFrame");
            var letters=(AlphabetBar)Find<ContentControl>(w,"TileAlphabet").Content;
            Func<char,Button> letter=key=>(Button)letters.Children[key-'A'];
            Assert(rail.IsVisible && letters.Columns==1 && letters.Children.Count==26 &&
                rail.TranslatePoint(new Point(),w).X>=list.TranslatePoint(new Point(list.ActualWidth,0),w).X &&
                !Find<ScrollBar>(w,"TileScroll").IsVisible && !Find<StackPanel>(w,"Pager").IsVisible &&
                letter('A').IsEnabled && !letter('B').IsEnabled && letter('W').IsEnabled && letter('Z').IsEnabled,
                "the quick grid has a slim alphabet with only matching initials enabled");
            var glyph=FindVisual<TextBlock>(letter('W'),"Letter");
            var colors=letters.Children.Cast<Button>().Select(button=>((SolidColorBrush)FindVisual<TextBlock>(button,"Letter").Foreground).Color).ToList();
            Assert(colors.Distinct().Count()==26 && colors.Any(c=>c.R>200 && c.G<80) &&
                colors.Any(c=>c.G>120 && c.R<80) && colors.Any(c=>c.B>200 && c.R<80),
                "the transparent alphabet spans red, green and blue with a distinct color per initial");
            var scale=(ScaleTransform)glyph.RenderTransform;
            var nextScale=(ScaleTransform)FindVisual<TextBlock>(letter('Z'),"Letter").RenderTransform;
            var slot=letter('W').RenderSize;
            var nextPosition=letter('Z').TranslatePoint(new Point(),w);
            var gridSize=list.RenderSize;
            Assert(rail.Background==null && rail.BorderBrush==null && rail.BorderThickness==new Thickness(0) &&
                ((SolidColorBrush)((Grid)glyph.Parent).Background).Color.A==0 && !glyph.IsHitTestVisible,
                "the panel alphabet draws only letters with transparent, fixed hit targets");
            Action<char,RoutedEvent> pointAt=(key,routed)=>letter(key).RaiseEvent(
                new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=routed});
            pointAt('W',Mouse.MouseEnterEvent);
            for(int frame=0;frame<40 && scale.ScaleX<1.54;frame++) await Task.Delay(20);
            Assert(scale.ScaleX>1.5 && scale.ScaleX==scale.ScaleY && nextScale.ScaleX==1 &&
                letter('W').RenderSize==slot && letter('Z').TranslatePoint(new Point(),w)==nextPosition &&
                list.RenderSize==gridSize,"hover magnifies one letter without moving the grid or neighboring letters");
            Render(w,"alphabet-hover");
            pointAt('W',Mouse.MouseLeaveEvent);
            pointAt('Z',Mouse.MouseEnterEvent);
            for(int frame=0;frame<40 && (scale.ScaleX!=1 || nextScale.ScaleX<1.54);frame++) await Task.Delay(20);
            Assert(scale.ScaleX==1 && nextScale.ScaleX>1.5,"hover follows the pointer to the next letter");
            pointAt('Z',Mouse.MouseLeaveEvent);
            for(int frame=0;frame<40 && nextScale.ScaleX!=1;frame++) await Task.Delay(20);
            Assert(nextScale.ScaleX==1 && nextScale.ScaleY==1,"leaving the alphabet restores the original size");
            Click(letter('W'));
            w.UpdateLayout();
            Assert(list.Items.Count==1 && ((Row)list.SelectedItem).Name=="微信" && area.IsKeyboardFocused &&
                Find<Grid>(w,"SearchBar").Opacity==0 && search.Text=="" && rail.IsVisible &&
                glyph.TextDecorations.Count>0 && letter('Z').IsEnabled && !letter('B').IsEnabled,
                "a pinyin filter shows only matching apps and keeps the other available initials accessible");
            Render(w,"alphabet-filter");
            Click(letter('Z'));
            Assert(list.Items.Count==2 && ((Row)list.SelectedItem).Name=="Zoom" &&
                PressKey(w,Key.Right) && ((Row)list.SelectedItem).Name=="Zotero" && glyph.TextDecorations.Count==0,
                "switching initials replaces the filter and hands navigation back to the grid");
            Click(letter('Z'));
            Assert(list.Items.Count==40 && list.SelectedIndex==0 && ((Row)list.SelectedItem).Name=="App 00",
                "repeating a letter restores the original grid");
            Click(letter('A'));
            Assert(PressKey(w,Key.PageDown) && list.Items.Cast<Row>().All(row=>row.SortInitial==1) &&
                ((Row)list.Items[list.Items.Count-1]).Name=="App 44",
                "paging through a letter never shows apps from another initial");
            Click(letter('A'));
            search.Focus();
            search.Text="App 0";
            search.CaretIndex=search.Text.Length;
            Assert(list.Items.Count>=5 && list.Items.Count<40,"query narrows the grid to several navigable results");
            CheckGridInsets(w,list,groups);
            Assert(list.RenderSize==gridSize,"showing search and hiding the alphabet keep the grid in place");
            foreach (var direction in new[]{Key.Down,Key.Up})
            {
                search.Focus();
                list.SelectedIndex=2;
                var selected=list.SelectedItem;
                Assert(PressKey(w,direction) && area.IsKeyboardFocused && list.SelectedItem==selected,
                    direction+" leaves the query editor without moving the selected result");
                PressKey(w,Key.Right);
                PressKey(w,Key.Right);
                PressKey(w,Key.Left);
                Assert(list.SelectedIndex==3 && area.IsKeyboardFocused && search.Text=="App 0" && search.CaretIndex==5,
                    "successive horizontal arrows navigate the filtered list after "+direction);
            }
            PressKey(w,Key.Back);
            Assert(search.IsKeyboardFocusWithin && search.Text=="App ","backspace from result navigation continues editing the query");
            search.Text="App 0";
            search.CaretIndex=2;
            Assert(!PressKey(w,Key.Left) && search.IsKeyboardFocusWithin,"horizontal editing keys remain with the focused query editor");
            var blank=(UIElement)w.InputHitTest(new Point(12,150));
            blank.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.MouseDownEvent});
            Assert(area.IsKeyboardFocused && PressKey(w,Key.Right) && list.SelectedIndex==1,"clicking panel space enables horizontal result navigation");
            // Reopen for a fresh pointer gesture after the off-screen keyboard tests.
            launcher.Show();
            search.Text="App 0";search.CaretIndex=search.Text.Length;
            list.UpdateLayout();
            var resultLabel=FindVisual<TextBlock>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(3),"AppName");
            hover(resultLabel);
            Assert(area.IsKeyboardFocused && list.SelectedIndex==3 && PressKey(w,Key.Left) && list.SelectedIndex==2,
                "hovering a filtered result hands it to the arrow keys");
            PressKey(w,Key.D7);
            PostMessage(new WindowInteropHelper(w).Handle,0x0102,new IntPtr('7'),IntPtr.Zero);
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Assert(search.IsKeyboardFocusWithin && search.Text=="App 07" && list.Items.Count==1,
                "typing from the results resumes the same query and refilters it");
            search.Text="NoSuchMatch";
            Assert(list.Items.Count==0 && PressKey(w,Key.Down) && area.IsKeyboardFocused && list.SelectedIndex==-1,
                "the editor also releases focus when the filtered list is empty");
            search.Clear();
            var first = (Row)list.Items[0];
            for (int i=0; i<40 && !first.IconHint.Contains("原路径不可用"); i++) await Task.Delay(50);
            Assert(first.Icon==null && first.IconHint.Contains("原路径不可用") && first.IconHint.Contains(first.Entry.Target),
                "a missing launcher displays a generic icon with its unavailable path");
            groups.SelectedIndex=0; w.UpdateLayout();
            Assert(rail.IsVisible && letter('W').IsEnabled,"the current group keeps its own alphabet when it overflows");
            Click(letter('W'));
            Assert(groups.SelectedIndex==0 && list.Items.Count==1,"filtering by initial retains the current group");
            groups.SelectedIndex=1; w.UpdateLayout();
            Assert(letters.FilterInitial==0 && !rail.IsVisible && !letter('W').IsEnabled,"an empty group hides and clears the alphabet");
            groups.SelectedIndex=0; w.UpdateLayout();
            var tile=FindVisual<Grid>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0),"AppTile");
            var menu=tile.ContextMenu; menu.PlacementTarget=tile; menu.IsOpen=true;
            await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var chooser=menu.Items.OfType<MenuItem>().Single(item=>(string)item.Header=="加入分组");
            var options=chooser.Items.Cast<MenuItem>().ToList();
            if (!SystemParameters.HighContrast)
            {
                chooser.IsSubmenuOpen=true;
                await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var flyout = (Popup)chooser.Template.FindName("PART_Popup",chooser);
                Assert(flyout.IsOpen && options.All(item=>item.Style!=null),"the group picker opens with styled rows");
                Render((FrameworkElement)flyout.Child,"menu-groups");
                for(int i=0;i<20;i++) chooser.Items.Add(new MenuItem { Header=new string('组',40)+i });
                await w.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                var scroll=FindVisual<ScrollViewer>(flyout.Child,"");
                Assert(scroll.ScrollableHeight>0 && ((FrameworkElement)flyout.Child).ActualWidth<=355,
                    "long group names and many groups stay within a scrollable submenu");
                Render((FrameworkElement)flyout.Child,"menu-groups-long");
                while (chooser.Items.Count>options.Count) chooser.Items.RemoveAt(options.Count);
                chooser.IsSubmenuOpen=false;
            }
            Assert(options.Select(item=>(string)item.Header).SequenceEqual(groups.Items.Cast<CategoryItem>().Select(g=>g.Name)) &&
                options[0].IsChecked && !options[0].IsEnabled && options[1].IsEnabled,
                "tile menu mirrors dock order, checks the current group and includes empty destinations");
            options[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.IsOpen=false;
            var counts=groups.Items.Cast<CategoryItem>().Select(g=>g.Count).ToArray();
            Assert(store.Load().Entries.Single(e=>e.Target==first.Entry.Target).Category=="空组" &&
                !list.Items.Contains(first) && counts.SequenceEqual(new[]{47,1}),
                "right-click assignment persists and refreshes both counts and the active filter");
            list.UpdateLayout();
            var gesture=(TileReorder)typeof(Launcher).GetField("tileReorder",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(launcher);
            var moving=(Row)list.Items[0];
            // The non-interactive desktop cannot own the hardware mouse.
            // Drive both capture outcomes without moving it or switching desktops.
            var edge=new Point(list.ActualWidth/2,list.ActualHeight-5);
            gesture.Begin(moving,new Point(50,40));
            gesture.Track(edge,()=>false);
            Assert(!gesture.Dragging && list.Items[0]==moving,"failed capture cancels the gesture without scrolling");
            gesture.Begin(moving,new Point(50,40));
            if(Environment.GetEnvironmentVariable("QIGE_ISOLATED_INPUT")=="1") gesture.Track(edge,()=>true);
            else gesture.Track(edge);
            for(int i=0;i<15 && list.Items.Contains(moving);i++) await Task.Delay(80);
            Assert(gesture.Dragging && !list.Items.Contains(moving),"holding a tile near the bottom scrolls to the next grid row");
            var destination=(Row)list.Items[list.Items.Count-1];
            last=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(list.Items.Count-1);
            var release=last.TranslatePoint(new Point(last.ActualWidth*0.75,last.ActualHeight/2),list);
            gesture.Finish(release);
            var groupOrder=store.Load().Entries.Where(entry=>entry.Category=="常用").Select(entry=>entry.Name).ToList();
            Assert(groupOrder.IndexOf(moving.Name)==groupOrder.IndexOf(destination.Name)+1 && list.SelectedItem==moving,
                "a cross-page drop persists the source after the off-screen destination and restores selection");
        }
        finally {launcher.Dispose(); w.Close();}
    }
    static async Task CheckIslandWidgets()
    {
        var store=new LibraryStore(Path.Combine(root,"widgets-"+Guid.NewGuid().ToString("N")));
        var data=store.Load();
        var prefs=data.Settings;
        int reads=0;
        var headlines=new TaskCompletionSource<List<IslandHeadline>>();
        CancellationToken token=CancellationToken.None;
        using(var island=new DesktopIsland(()=>{},(source,cutoff)=>null,null,saveTodos:tasks=>{
            data.Settings.IslandTodos=tasks;
            store.Save(data);
            return true;
        },readNews:ct=>{reads++;token=ct;return headlines.Task;}))
        {
            var w=(Window)typeof(DesktopIsland).GetField("window",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(island);
            island.Apply(prefs);
            w.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            w.UpdateLayout();
            Assert(Find<StackPanel>(w,"IslandWeatherPanel").IsVisible && reads==0,"existing settings show weather without loading news");
            prefs.IslandWidgetMode=IslandWidget.Todos;
            island.Apply(prefs);
            Assert(Find<StackPanel>(w,"IslandTodoPanel").IsVisible && !Find<StackPanel>(w,"IslandWeatherPanel").IsVisible,"todo replaces the weather panel");
            var input=Find<TextBox>(w,"TodoInput");
            var add=Find<Button>(w,"AddTodo");
            input.Text="  "; Assert(!add.IsEnabled,"empty todo input cannot be added");
            input.Text="  核对清单  "; Click(add);
            var items=Find<ItemsControl>(w,"TodoItems");
            w.UpdateLayout();
            FindVisual<CheckBox>(items,"").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(store.Load().Settings.IslandTodos.Single().Done && ((IslandTodo)items.Items[0]).Text=="核对清单" && input.Text=="",
                "adding and checking a todo persists its trimmed title and completion");
            w.UpdateLayout();
            Assert(FindVisual<FrameworkElement>(items,"Check").IsVisible && input.ActualHeight>=32,
                "the checked todo has a visible tick and the input keeps a stable target");
            Render(w,"island-todos-done");
            prefs.IslandWidgetMode=IslandWidget.Off;
            island.Apply(prefs);
            Assert(!Find<Border>(w,"IslandWidgetSlot").IsVisible && Find<Button>(w,"SystemNotifications").IsVisible && reads==0,
                "turning off the widget removes its complete section and leaves notifications available");
            prefs.IslandWidgetMode=IslandWidget.Todos;
            island.Apply(prefs);w.UpdateLayout();
            FindVisual<CheckBox>(items,"").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert(!store.Load().Settings.IslandTodos.Single().Done,"a completed todo survives mode changes and can be reopened");
            Render(w,"island-todos");
            w.UpdateLayout();Click(FindVisual<Button>(items,""));
            Assert(items.Items.Count==0 && store.Load().Settings.IslandTodos.Count==0,"deleting a todo also removes its saved entry");
            prefs.IslandWidgetMode=IslandWidget.News;
            island.Apply(prefs);
            Assert(reads==1 && Find<StackPanel>(w,"IslandNewsPanel").IsVisible && Find<TextBlock>(w,"NewsSource").Text=="IT之家",
                "opening the news component starts its feed and shows IT Home as the source");
            prefs.IslandWidgetMode=IslandWidget.Off;
            island.Apply(prefs);
            Assert(token.IsCancellationRequested,"switching off cancels an in-flight news request");
            string rss="<rss version=\"2.0\"><channel><title>IT之家</title><item><title>不可打开</title><link>file:///test</link></item>"+
                "<item><title><![CDATA[今日科技资讯]]></title><link>https://www.ithome.com/0/000/037.htm</link></item>"+
                "<item><title>重复</title><link>https://www.ithome.com/0/000/037.htm</link></item></channel></rss>";
            List<IslandHeadline> parsed;
            using(var stream=new MemoryStream(System.Text.Encoding.UTF8.GetBytes(rss))) parsed=IslandNews.Parse(stream);
            Assert(parsed.Count==1 && parsed[0].Title=="今日科技资讯" && parsed[0].Link.Host=="www.ithome.com",
                "IT Home RSS returns distinct readable headlines with original article links");
            headlines.SetResult(parsed);await Task.Yield();
            var links=Find<ItemsControl>(w,"NewsItems");
            Assert(links.Items.Count==0,"late news results are discarded after switching components");
            prefs.IslandWidgetMode=IslandWidget.News;
            island.Apply(prefs);
            Assert(links.Items.Count==1 && reads==2,"switching back displays the requested headlines");
            Render(w,"island-news");
            headlines=new TaskCompletionSource<List<IslandHeadline>>();
            Click(Find<Button>(w,"RefreshNews"));
            headlines.SetException(new IOException());await Task.Yield();
            Assert(links.Items.Count==1 && Find<TextBlock>(w,"NewsStatus").Text.Contains("重试") && Find<Button>(w,"RefreshNews").IsEnabled,
                "a failed manual refresh preserves the last news and allows retry");
        }
    }

    static async Task WaitForUsb(Func<bool> condition)
    {
        var timer=Stopwatch.StartNew();
        while(!condition() && timer.ElapsedMilliseconds<3500) await Task.Delay(15);
        if(!condition()) throw new Exception("USB operation timed out");
    }

    static async Task CheckIslandUsb()
    {
        string fixture=Directory.CreateDirectory(Path.Combine(root,"usb-"+Guid.NewGuid().ToString("N"))).FullName;
        string first=Directory.CreateDirectory(Path.Combine(fixture,"one")).FullName+"\\";
        string second=Directory.CreateDirectory(Path.Combine(fixture,"two")).FullName+"\\";
        string original=Path.Combine(fixture,"资料.txt");
        File.WriteAllText(original,"副本内容");
        var one=new UsbVolume("U:\\",first,"随身盘");
        var two=new UsbVolume("V:\\",second,"备份盘");
        var connected=new UsbVolume[0];
        var opened=new List<string>();
        using(var island=new DesktopIsland(()=>{},(channel,time)=>null,null,readUsb:()=>connected,openUsbFolder:opened.Add))
        {
            var prefs=Preferences.Default();prefs.IslandWidgetMode=IslandWidget.Off;prefs.IslandAlwaysVisible=true;
            island.Apply(prefs);
            var w=(Window)typeof(DesktopIsland).GetField("window",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(island);
            var badge=Find<TextBlock>(w,"UsbBadge");
            var choices=Find<WrapPanel>(w,"UsbChoices");
            var status=Find<TextBlock>(w,"UsbStatus");
            var cancel=Find<Button>(w,"CancelUsb");
            var openSingle=Find<Button>(w,"UsbOpenSingle");
            var data=new DataObject(DataFormats.FileDrop,new[]{original});
            Action changed=()=>PostMessage(new WindowInteropHelper(w).Handle,0x219,new IntPtr(7),IntPtr.Zero);
            Assert(!badge.IsVisible && FileDrag(w,DragDrop.PreviewDropEvent,data,DragDropEffects.Copy)==DragDropEffects.None,
                "an empty island cannot accept a disk copy");
            connected=new[]{one};changed();
            await WaitForUsb(()=>badge.IsVisible);
            Assert(Find<TextBlock>(w,"UsbTitle").Text.Contains("U:") && badge.ToolTip.ToString().Contains("随身盘"),
                "hot-plug detection shows the drive letter and volume label with the widget disabled");
            File.WriteAllText(first+"资料.txt","原有内容");
            Assert(FileDrag(w,DragDrop.PreviewDropEvent,data,DragDropEffects.Move)==DragDropEffects.None,"the island refuses move-only disk drops");
            Assert(FileDrag(w,DragDrop.PreviewDropEvent,data,DragDropEffects.Copy)==DragDropEffects.Copy,"a single drive accepts a file dropped onto the island");
            await WaitForUsb(()=>status.Text.Contains("已复制 1 个"));
            Assert(File.ReadAllText(original)=="副本内容" && File.ReadAllText(first+"资料.txt")=="原有内容" &&
                File.ReadAllText(first+"资料 (2).txt")=="副本内容","copy writes to the drive root, preserves its source, and numbers duplicate names");
            w.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            Render(w,"island-usb-open");
            foreach(var text in new[]{Find<TextBlock>(w,"UsbTitle"),status})
            {
                var hit=w.InputHitTest(text.TranslatePoint(new Point(6,text.ActualHeight/2),w)) as DependencyObject;
                Assert(openSingle.IsVisible && hit!=null && (hit==openSingle || openSingle.IsAncestorOf(hit)),
                    "clicking the USB card reaches the open button from "+text.Name);
            }
            Click(openSingle);
            await WaitForUsb(()=>opened.Count==1);
            Assert(opened[0]==one.Mount,"clicking the single USB card opens the drive root after a copy");

            // The second drive appears after the last scan but before the drop.
            connected=new[]{one,two};
            FileDrag(w,DragDrop.PreviewDropEvent,data,DragDropEffects.Copy);
            await WaitForUsb(()=>choices.Children.Count==2);
            Assert(!File.Exists(second+"资料.txt") && Directory.GetFiles(first).Length==2,
                "a fresh scan at drop time requires an explicit destination when a second drive has appeared");
            Render(w,"island-usb-picker");
            Click(cancel);
            Assert(choices.Children.Count==2 && !cancel.IsVisible && !File.Exists(second+"资料.txt"),"cancelling the disk chooser returns to the connected drives without copying");
            Render(w,"island-usb-browse");
            Click((Button)choices.Children[1]);
            await WaitForUsb(()=>opened.Count==2);
            Assert(opened[1]==two.Mount && !File.Exists(second+"资料.txt"),"clicking the second connected drive opens only its root");
            FileDrag(w,DragDrop.PreviewDropEvent,data,DragDropEffects.Copy);
            await WaitForUsb(()=>choices.Children.Count==2);
            connected=new[]{two};changed();
            await WaitForUsb(()=>choices.Children.Count==1);
            Assert(!File.Exists(second+"资料.txt"),"unplugging a drive while choosing does not implicitly select the remaining disk");
            Click((Button)choices.Children[0]);
            await WaitForUsb(()=>status.Text.Contains("已复制 1 个") && status.Text.Contains("V:"));
            Assert(File.ReadAllText(second+"资料.txt")=="副本内容" && opened.Count==2,"choosing a destination copies the files without opening Explorer");

            var batch=new DataObject(DataFormats.FileDrop,new[]{original,Path.Combine(fixture,"missing.txt")});
            FileDrag(w,DragDrop.PreviewDropEvent,batch,DragDropEffects.Copy);
            await WaitForUsb(()=>status.Text.Contains("1/2") && status.Text.Contains("missing.txt"));
            Assert(File.Exists(second+"资料 (2).txt") && Directory.GetFiles(second,"*.tmp").Length==0,
                "a partial batch reports the failed file and completed count, without a partial destination file");
            connected=new[]{new UsbVolume(two.Mount,first,"替换盘")};
            Click(openSingle);
            await WaitForUsb(()=>status.Text.Contains("已拔出"));
            Assert(opened.Count==2,"a different volume reusing the old drive letter is never opened by a stale click");
            connected=new UsbVolume[0];changed();
            await WaitForUsb(()=>!badge.IsVisible);
            Assert(File.Exists(original),"unplugging clears the indicator and preserves the original file");
        }
    }

    static void EscapeIsland(Window window)
    {
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),0,Key.Escape)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent});
        window.UpdateLayout();
    }

    static async Task CheckIslandWindowModes()
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var folder=Path.Combine(root,"island-display-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        var prefs=data.Settings;
        Assert(!prefs.HideIsland && !prefs.IslandAlwaysVisible,"the island defaults to enabled and tucked");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"library.json"),
            "{\"Entries\":[],\"Settings\":{\"IslandManualTuck\":true,\"IslandCity\":\"杭州\"}}");
        var previous=store.Load().Settings;
        Assert(!previous.IslandAlwaysVisible && previous.IslandCity=="杭州","old manual tuck settings load in edge mode without losing other preferences");
        int settingsOpened=0,phoneOpened=0;
        // Supply an idle monitor rather than polling the user's notification feed.
        using(var monitor=new NoticeMonitor(folder))
        using(var island=new DesktopIsland(()=>settingsOpened++,(key,time)=>null,null,readUsb:()=>new UsbVolume[0],showPhone:()=>phoneOpened++,sharedMonitor:monitor))
        {
            var window=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var edge=Find<FrameworkElement>(window,"IslandEdge");
            var clock=Find<FrameworkElement>(window,"IslandToggle");
            var details=Find<FrameworkElement>(window,"IslandDetails");
            island.Apply(prefs);
            window.UpdateLayout();
            Assert(edge.IsVisible && !clock.IsVisible && Math.Abs(window.ActualHeight-6)<1 && Math.Abs(window.Top)<1,
                "startup leaves a reachable edge without needing a maximized app");
            island.ShowWidgetPreview();
            window.UpdateLayout();
            Assert(details.IsVisible && !edge.IsVisible,"the tucked island can still expand");
            island.EndWidgetPreview();
            window.UpdateLayout();
            Assert(!details.IsVisible && edge.IsVisible,"closing details returns to the edge");
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            window.UpdateLayout();
            Click((Button)clock);
            Assert(details.IsVisible && !edge.IsVisible,"a clock click keeps the edge island expanded");
            Click((Button)clock);
            Assert(details.IsVisible && !edge.IsVisible,"repeated clicks keep the edge island expanded");
            Click(Find<Button>(window,"OpenPhone"));
            Assert(phoneOpened==1 && details.IsVisible,"the phone shortcut opens without folding the island");
            window.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"灵动岛设置"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(settingsOpened==1 && details.IsVisible,"the settings action does not force a collapse");
            EscapeIsland(window);
            Assert(!details.IsVisible && edge.IsVisible,"Escape still returns the expanded island to its edge");
            prefs.IslandAlwaysVisible=true;
            island.Apply(prefs);
            store.Save(data);
            await Task.Delay(1100);
            Assert(clock.IsVisible && !edge.IsVisible && !details.IsVisible && store.Load().Settings.IslandAlwaysVisible,
                "the always-visible preference persists and keeps the clock visible across ticks");
            island.ShowWidgetPreview();
            window.UpdateLayout();
            island.EndWidgetPreview();
            window.UpdateLayout();
            Assert(clock.IsVisible && !details.IsVisible,"collapsing details keeps the clock when always visible");
            prefs.HideIsland=true;
            island.Apply(prefs);
            Assert(!window.IsVisible,"the island master switch takes precedence over always visible");
            prefs.HideIsland=false;
            prefs.IslandAlwaysVisible=false;
            island.Apply(prefs);
            window.UpdateLayout();
            store.Save(data);
            Assert(edge.IsVisible && !store.Load().Settings.IslandAlwaysVisible,"turning off always visible restores edge hiding");
        }
    }
    static byte[] WallpaperPhoto(int width,int height,bool jpeg=false)
    {
        var pixels=BitmapSource.Create(width,height,96,96,PixelFormats.Gray8,null,new byte[width*height],width);
        BitmapEncoder encoder=jpeg ? (BitmapEncoder)new JpegBitmapEncoder() : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(pixels));
        using(var stream=new MemoryStream()) { encoder.Save(stream);return stream.ToArray(); }
    }

    static async Task CheckWallpaperOriginals()
    {
        const string photo="<script type=\"application/ld+json\">{\"@type\":\"ImageObject\",\"width\":2560,\"height\":1440,\"contentUrl\":\"https://img.haowallpaper.com/pre_cache_file/123.png\"}</script>";
        const string one="<a href=\"/homeViewLook/20067049465271872\">";
        const string two="<a href=\"/homeViewLook/20067049465271873\">";
        var folder=Path.Combine(root,"online-"+Guid.NewGuid().ToString("N"));
        var screen=new System.Drawing.Size(2560,1440);
        var small=WallpaperPhoto(1100,624);
        var png=WallpaperPhoto(2560,1440);
        var jpg=WallpaperPhoto(2600,1440,true);
        Assert(OnlineWallpaper.PhotoSize(photo)==screen && OnlineWallpaper.PhotoSize(photo.Replace("ImageObject","VideoObject")).IsEmpty,
            "read dimensions of static originals even when the only advertised CDN link is a preview");
        Assert(!WallpaperOriginals.Fits(small,screen) && WallpaperOriginals.Fits(png,screen) &&
            !WallpaperOriginals.Fits(WallpaperPhoto(3000,1439),screen) && !WallpaperOriginals.Fits(WallpaperPhoto(2559,1600),screen) &&
            !WallpaperOriginals.Fits(WallpaperPhoto(2700,2800),screen),"both dimensions must cover the screen in landscape");
        Assert(HaoPage.IsDownload("blob:https://haowallpaper.com/a") && HaoPage.IsDownload("https://img.haowallpaper.com/a.jpg") &&
            !HaoPage.IsDownload("https://not-haowallpaper.com/a") && !HaoPage.IsDownload("file:///C:/foo.jpg") &&
            !HaoPage.IsDownload("http://haowallpaper.com/a.png"),"download only from the official HTTPS page or its blob");

        int visits=0,sets=0;
        string detail=photo,catalog=one+one+two+"<a href=\"https://foreign.test/homeViewLook/123456789\">";
        byte[] image=png;
        var requested=new List<string>();
        var source=new OnlineWallpaper((link,token)=>{
            requested.Add(link);
            return Task.FromResult(image);
        },(link,token)=>{
            if(link==OnlineWallpaper.Home){visits++;return Task.FromResult(catalog);}
            if(link==OnlineWallpaper.Home+"Look/20067049465271872" || link==OnlineWallpaper.Home+"Look/20067049465271873")
                return Task.FromResult(detail);
            throw new Exception("unexpected wallpaper source");
        });
        using(var service=new PetWallpaper(t=>source.Next(screen,t),(bytes,t)=>{if(bytes.SequenceEqual(png))sets++;source.Applied();}))
        {
            service.Enable(true);
            Assert(visits==0 && requested.Count==0,"no web request or local library read on startup");
            Assert(await service.Change()==true && visits==1 && requested.Count==1 && sets==1,
                "one click visits Hao and obtains one original from the official download action");
            Assert(await service.Change()==true && visits==2 && requested.Count==2 && requested[0]!=requested[1] && sets==2,
                "a new catalog request per click, without repeating the previous photo");
            image=small;
            Assert(await service.Change()==false && requested.Count==3 && sets==2,
                "a 1100x624 file never replaces the desktop and never spends a second download");
            image=jpg;
            Assert(await service.Change()==false && requested.Count==4 && sets==2,
                "reject dimensions different from the selected original");
            image=null;
            Assert(await service.Change()==false && requested.Count==5 && sets==2,
                "no local fallback when the website declines the download");
            detail=photo.Replace("2560","1920");
            Assert(await service.Change()==false && requested.Count==5 && sets==2,
                "skip unsuitable sizes before the official download");
            detail=photo.Replace("ImageObject","VideoObject");
            Assert(await service.Change()==false && requested.Count==5 && sets==2,"videos never trigger a download");
            catalog="";
            Assert(await service.Change()==false && sets==2 && visits==8,"empty catalog leaves current wallpaper unchanged");
            catalog=one+two;image=png;detail=photo;
            Assert(await service.Change()==true && visits==9 && sets==3,"network recovery takes effect on the next click without cooldown");
        }
        var history=Path.Combine(folder,"hao-round.txt");
        var photos=new List<string>();
        catalog=String.Concat(Enumerable.Range(0,5).Select(i=>one.Replace("1872","187"+i)))+one;
        Func<OnlineWallpaper> reopen=()=>new OnlineWallpaper((link,token)=>{
            photos.Add(link);
            return Task.FromResult(png);
        },(link,token)=>Task.FromResult(link==OnlineWallpaper.Home ? catalog : photo),history);
        for(int i=0;i<10;i++)
        {
            var online=reopen();
            using(var pet=new PetWallpaper(t=>online.Next(screen,t),(bytes,t)=>online.Applied()))
            {
                pet.Enable(true);
                if((await pet.Change())!=true) throw new Exception("Hao rotation stalled");
            }
        }
        Assert(photos.Count==10 && photos.Take(5).Distinct().Count()==5 && photos.Skip(5).Distinct().Count()==5 &&
            photos[4]!=photos[5],"Hao rotates distinct displayed IDs across restarts and skips the previous round's final image");

        catalog+=String.Concat(Enumerable.Range(5,6).Select(i=>one.Replace("1872","187"+i)));
        var videos=new OnlineWallpaper((link,token)=>{photos.Add(link);return Task.FromResult(png);},
            (link,token)=>Task.FromResult(link==OnlineWallpaper.Home ? catalog :
                photos.Contains(link) ? photo : photo.Replace("ImageObject","VideoObject")),history);
        using(var service=new PetWallpaper(t=>videos.Next(screen,t),(bytes,t)=>videos.Applied()))
        {
            service.Enable(true);
            Assert((await service.Change())==false && (await service.Change())==true && photos.Count==11 && photos[9]!=photos[10],
                "a page ending in more than five videos does not permanently block the next round");
        }

        foreach(var bytes in new[]{png,jpg})
        {
            string file=PetWallpaper.SavePhoto(folder,bytes,true);
            Assert(File.ReadAllBytes(file).SequenceEqual(bytes) && Path.GetExtension(file)==(bytes==png ? ".png" : ".jpg") &&
                File.ReadAllText(Path.Combine(Path.GetDirectoryName(file),"index.html")).Contains(Path.GetFileName(file)),
                "desktop and local Wallpaper Engine project use the same unmodified "+Path.GetExtension(file));
        }
    }

    static async Task CheckEngineWallpapers()
    {
        var apps=Path.Combine(root,"engine-"+Guid.NewGuid().ToString("N"),"steamapps");
        var install=Path.Combine(apps,"common","wallpaper_engine");
        var exe=Path.Combine(install,"wallpaper64.exe");
        var workshop=Path.Combine(apps,"workshop","content","431960");
        Action<string,string,string,string> make=(dir,type,file,asset)=>{
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir,"project.json"),"{\"type\":\""+type+"\",\"file\":\""+file+"\"}");
            if(asset!=null) File.WriteAllBytes(Path.Combine(dir,asset),new byte[]{1});
        };
        var scene=Path.Combine(workshop,"101");
        var video=Path.Combine(workshop,"102");
        make(scene,"scene","scene.json","scene.pkg");
        make(video,"Video","sample.mp4","sample.mp4");
        make(Path.Combine(workshop,"103"),"video","missing.mp4",null);
        make(Path.Combine(workshop,"104"),"application","app.exe","app.exe");
        make(Path.Combine(workshop,"105"),"video","../102/sample.mp4",null);
        make(Path.Combine(workshop,"other"),"web","index.html","index.html");
        make(Path.Combine(install,"projects","defaultprojects","test"),"web","index.html","index.html");
        File.WriteAllText(Path.Combine(workshop,"103","project.json"),"{");
        var valid=WallpaperEngine.Folders(exe).Where(WallpaperEngine.Playable).ToList();
        Assert(valid.Count==2 && valid.Contains(scene) && valid.Contains(video),
            "only playable Workshop projects are eligible, including packed scenes");
        int starts=0,downloads=0;
        var current=Path.Combine(scene,"scene.pkg");
        var opened=new List<string>();
        Func<string,string,string> control=(path,project)=>{
            Assert(path==exe,"controls target the active engine");
            if(project==null) return current;
            opened.Add(project);
            current=project;
            return null;
        };
        var engine=new WallpaperEngine(()=>exe,()=>starts++,control);
        using(var pet=new PetWallpaper(t=>{downloads++;return Task.FromResult(new byte[]{1});},(b,t)=>downloads++,engine))
        {
            pet.Enable(true,true);
            Assert(opened.Count==0 && starts==0,"choosing Wallpaper Engine does not launch or change it");
            Assert((await pet.Change())==true && current==Path.Combine(video,"project.json"),"the pet skips the current scene");
            current=null;
            Assert((await pet.Change())==true && current==Path.Combine(scene,"project.json") && starts==0 && downloads==0,
                "no repeat without a current path, no Steam restart and no photo request");
            File.Delete(Path.Combine(video,"sample.mp4"));
            Assert((await pet.Change())==false && pet.Failure.Contains("订阅") && opened.Count==2,
                "a missing asset and no alternatives keep the current wallpaper");
            var mine=Path.Combine(install,"projects","myprojects","我的作品");
            make(mine,"web","index.html","index.html");
            Assert((await pet.Change())==true && current==Path.Combine(mine,"project.json"),"local creations are eligible");
        }
        string active=null;
        var messages=new List<string>();
        var startup=new WallpaperEngine(()=>active,()=>{starts++;active=exe;},control);
        using(var pet=new PetWallpaper(null,null,startup))
        {
            pet.Enable(true,true);
            var task=pet.Change(messages.Add);
            Assert((await pet.Change())==null && (await task)==true && starts==1 && opened.Count==4 &&
                messages.Any(text=>text.Contains("Steam")),"one login prompt, one switch after startup even with repeated clicks");
        }
        var waiting=new WallpaperEngine(()=>null,()=>starts++,control);
        using(var pet=new PetWallpaper(null,null,waiting))
        {
            pet.Enable(true,true);
            var task=pet.Change();
            for(int i=0;i<100 && starts<2;i++) await Task.Delay(10);
            pet.Enable(true,false);
            Assert(starts==2 && (await task)==null && !pet.Changing && opened.Count==4,
                "changing source cancels the pending Steam login");
        }
    }

    static async Task CheckWallpaperRounds()
    {
        string path=Path.Combine(root,"round-"+Guid.NewGuid().ToString("N"));
        string apps=Path.Combine(path,"steamapps");
        string exe=Path.Combine(apps,"common","wallpaper_engine","wallpaper64.exe");
        string state=Path.Combine(path,"rounds","engine.txt");
        string workshop=Path.Combine(apps,"workshop","content","431960");
        Action<string> add=id=>{
            var dir=Path.Combine(workshop,id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir,"project.json"),"{\"type\":\"scene\",\"file\":\"scene.json\"}");
            File.WriteAllBytes(Path.Combine(dir,"scene.pkg"),new byte[]{1});
        };
        var expected=new HashSet<string>(new[]{"101","102","103","104"});
        foreach(var id in expected) add(id);
        Directory.CreateDirectory(Path.Combine(workshop,"105"));
        var opened=new List<string>();
        bool fail=false;
        Func<WallpaperEngine> restart=()=>new WallpaperEngine(()=>exe,null,(engine,project)=>{
            if(project==null) return ""; // Some engine versions give no current path.
            if(fail) throw new IOException("engine refused the command");
            opened.Add(Path.GetFileName(Path.GetDirectoryName(project)));
            return null;
        },state);
        var source=restart();
        for(int round=0;round<3;round++)
        {
            int begin=opened.Count;
            for(int i=0;i<expected.Count;i++)
            {
                if(i==2 || i==0) source=restart();
                if(await source.Change(null,CancellationToken.None)!=null) throw new Exception("rotation unexpectedly stopped");
            }
            var drawn=opened.Skip(begin).ToList();
            Assert(drawn.Count==expected.Count && expected.SetEquals(drawn) &&
                (begin==0 || opened[begin-1]!=drawn[0]),"each available project once per round across restarts, round "+round);
        }
        string previous=File.ReadAllText(state);
        fail=true;
        try { await source.Change(null,CancellationToken.None); throw new Exception("command should have failed"); }
        catch(IOException) { }
        fail=false;
        Assert(previous==File.ReadAllText(state),"a failed first pick of the next round does not reset progress");
        add("106");
        await restart().Change(null,CancellationToken.None);
        Assert(opened.Last()=="106","a newly downloaded wallpaper joins the current round before any repeat");
        File.Delete(Path.Combine(workshop,"106","scene.pkg"));
        int offset=opened.Count;
        source=restart();
        for(int i=0;i<expected.Count;i++) await source.Change(null,CancellationToken.None);
        Assert(expected.SetEquals(opened.Skip(offset)) && opened.Count==offset+expected.Count,
            "removed files and incomplete projects do not block the next round");
    }

    static async Task CheckPetWallpaper()
    {
        await CheckWallpaperOriginals();
        await CheckEngineWallpapers();
        await CheckWallpaperRounds();
        int attempts=0,unexpected=0;
        using(var unavailable=new PetWallpaper(token=>{ Interlocked.Increment(ref attempts);throw new IOException(); },
            (bytes,token)=>Interlocked.Increment(ref unexpected)))
        {
            unavailable.Enable(true);
            Assert((await unavailable.Change())==false && (await unavailable.Change())==false && attempts>=2 && unexpected==0,
                "network errors can be retried on click without using a built-in image");
        }

        var folder=Path.Combine(root,"pet-wall-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var data=store.Load();
        var prefs=data.Settings;
        prefs.IslandAlwaysVisible=true;
        prefs.IslandWidgetMode=IslandWidget.Off;
        Assert(!prefs.DisablePetWallpaper && !prefs.UseWallpaperEngine,"the original online source stays enabled by default");
        int downloads=0,sets=0,steamLaunches=0;
        var unavailableSteam=new WallpaperEngine(()=>null,()=>{steamLaunches++;throw new FileNotFoundException();},
            (exe,project)=>{throw new Exception("unexpected engine control");});
        var slow=new TaskCompletionSource<byte[]>();
        var service=new PetWallpaper(token=>Interlocked.Increment(ref downloads)==1 ? Task.FromResult(new byte[]{1}) : slow.Task,
            (bytes,token)=>Interlocked.Increment(ref sets),unavailableSteam);
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        using(var monitor=new NoticeMonitor(folder))
        using(var island=new DesktopIsland(()=>{},(key,time)=>null,null,readUsb:()=>new UsbVolume[0],wallpaper:service,sharedMonitor:monitor))
        {
            island.Apply(prefs);
            var w=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var drag=(IslandPetDrag)typeof(DesktopIsland).GetField("petDrag",members).GetValue(island);
            var details=Find<StackPanel>(w,"IslandDetails");
            w.UpdateLayout();
            Assert(downloads==0 && sets==0,"enabling the pet does not preload any image");
            var start=new Point(25,20);
            drag.Begin(start);
            drag.End(new Point(45,20));
            Assert(!service.Changing && downloads==0 && sets==0 && Find<TextBlock>(w,"PetHint").Text.Contains("壁纸"),
                "dragging the pet makes no download and does not replace the desktop");
            var before=details.Visibility;
            drag.Begin(start);
            drag.End(start);
            for(int i=0;i<100 && service.Changing;i++) await Task.Delay(10);
            Assert(sets==1 && downloads==1 && details.Visibility==before,"one click applies one image without fetching another");
            drag.Begin(start);
            drag.End(new Point(500,20));
            Assert(!drag.AlwaysVisible && sets==1,"a committed drag switches mode without changing the wallpaper");
            var pending=service.Change();
            Assert((await service.Change())==null && downloads==2,"rapid clicks never request a second download");
            prefs.DisablePetWallpaper=true;
            island.Apply(prefs);
            slow.SetResult(new byte[]{2});
            Assert((await pending)==null && !service.Enabled && sets==1,"disabling cancels the pending wallpaper");
            w.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            drag.Begin(start);
            drag.End(start);
            Assert(details.IsVisible && downloads==2 && sets==1,"with wallpaper off, pet clicks leave the island open without downloading");
            prefs.UseWallpaperEngine=true;
            prefs.DisablePetWallpaper=false;
            island.Apply(prefs);
            drag.Begin(start);
            drag.End(start);
            for(int i=0;i<100 && service.Changing;i++) await Task.Delay(10);
            Assert(steamLaunches==1 && service.Failure.Contains("Steam") && downloads==2 && sets==1,
                "clicking the pet with Steam missing gives guidance without changing the wallpaper or visiting Hao");
            prefs.DisablePetWallpaper=true;
            island.Apply(prefs);
            store.Save(data);
            var saved=store.Load().Settings;
            Assert(saved.DisablePetWallpaper && saved.UseWallpaperEngine && service.UseEngine && !service.Enabled,
                "the pet switch and wallpaper source are independent and survive relaunch");
        }
    }

    static async Task CheckIslandPetDrag()
    {
        await CheckPetWallpaper();
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var prefs=Preferences.Default();
        prefs.IslandAlwaysVisible=true;
        bool writable=true;
        int saves=0;
        using(var island=new DesktopIsland(()=>{},(channel,cutoff)=>null,null,saveAlwaysVisible:value=>{
            if(!writable) return false;
            saves++;
            prefs.IslandAlwaysVisible=value;
            return true;
        }))
        {
            island.Apply(prefs);
            var w=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var drag=(IslandPetDrag)typeof(DesktopIsland).GetField("petDrag",members).GetValue(island);
            var bar=Find<Grid>(w,"IslandBar");
            var handle=Find<Border>(w,"PetHandle");
            var bubble=Find<Grid>(w,"PetBubble");
            var details=Find<StackPanel>(w,"IslandDetails");
            var actions=Find<StackPanel>(w,"IslandActions");
            var mark=Find<Border>(w,"ManualTuckMark");
            var hint=Find<TextBlock>(w,"PetHint");
            var toggle=Find<Button>(w,"IslandToggle");
            var edge=Find<Grid>(w,"IslandEdge");
            Action<UIElement> enter=target=>target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            Func<Point> pet=()=>handle.TranslatePoint(new Point(30,20),bar);
            Func<double,Point> fromScreenLeft=x=>w.TranslatePoint(new Point(x,22),bar);
            enter(w);
            w.UpdateLayout();
            enter(handle);
            await Task.Delay(375);
            w.UpdateLayout();
            Assert(bubble.IsVisible && hint.Text.Contains("右边") && hint.Text.Contains("左边") &&
                bubble.TranslatePoint(new Point(bubble.ActualWidth,0),w).X<=actions.TranslatePoint(new Point(),w).X &&
                !toggle.IsHitTestVisible,"hovering the pet explains both directions without covering header actions");
            Render(w,"island-pet-hint");
            handle.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseLeaveEvent});
            Assert(!bubble.IsVisible && toggle.IsHitTestVisible && toggle.Opacity==1,"leaving the pet restores the clock and notification target");
            var origin=pet();
            drag.Begin(origin);
            drag.End(origin);
            Assert(details.IsVisible && saves==0,"clicking the pet keeps the island expanded without changing display mode");
            enter(w);
            w.UpdateLayout();
            Action press=()=>handle.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left)
                {RoutedEvent=UIElement.MouseLeftButtonDownEvent});
            press();
            Assert(handle.IsMouseCaptured && drag.Pressed,"pet press captures the pointer independently of the header button");
            var escape=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.Escape)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent};
            w.RaiseEvent(escape);
            Assert(escape.Handled && !handle.IsMouseCaptured && !drag.Pressed && details.IsVisible && saves==0,
                "Escape releases the pet without folding the island or changing modes");
            press();
            handle.ReleaseMouseCapture();
            Assert(!drag.Pressed && saves==0,"lost mouse capture cancels the pending pet drag");
            drag.Begin(origin);
            drag.End(fromScreenLeft(92));
            Assert(details.IsVisible && drag.AlwaysVisible && saves==0,"a short drag does not toggle or save");
            drag.Begin(origin);
            drag.Move(fromScreenLeft(285));
            w.UpdateLayout();
            Assert(!edge.IsVisible && details.IsVisible && !actions.IsVisible && Find<TextBlock>(w,"PetFeedback").Text.Contains("松开") &&
                handle.TranslatePoint(new Point(),w).X>200,"dragging previews the new mode without committing it until release");
            Render(w,"island-pet-drag");
            drag.End(origin);
            Assert(actions.IsVisible && drag.AlwaysVisible && saves==0,"dragging back before release cancels the switch");
            enter(w);
            w.UpdateLayout();
            drag.Begin(pet());
            drag.End(fromScreenLeft(310));
            w.UpdateLayout();
            Assert(!prefs.IslandAlwaysVisible && saves==1 && edge.IsVisible && mark.IsVisible && Math.Abs(w.ActualHeight-6)<1 &&
                Math.Abs(w.Top)<1,"a right drag selects the marked six-pixel edge");
            Render(w,"island-pet-edge");
            enter(w);
            w.UpdateLayout();
            Assert(handle.TranslatePoint(new Point(),w).X>290 && actions.TranslatePoint(new Point(),w).X<40 && hint.Text.Contains("一直显示"),
                "edge hover places the pet on the right and keeps the shortcuts usable on the left");
            typeof(IslandPetDrag).GetMethod("ShowHint",members).Invoke(drag,null);
            Render(w,"island-pet-return");
            drag.Begin(pet());
            drag.End(fromScreenLeft(440));
            Assert(!drag.AlwaysVisible && saves==1,"dragging outward does not release the manual tuck");
            drag.Begin(pet());
            drag.Move(fromScreenLeft(74));
            w.UpdateLayout();
            Assert(Math.Abs(handle.TranslatePoint(new Point(30,20),w).X-74)<2,"the mirrored pet follows the pointer back to the left");
            Render(w,"island-pet-drag-back");
            drag.End(fromScreenLeft(74));
            w.UpdateLayout();
            Assert(drag.AlwaysVisible && saves==2 && !mark.IsVisible && Math.Abs(w.Top-SystemParameters.WorkArea.Top-8)<1 &&
                handle.TranslatePoint(new Point(),w).X<20,"left drag restores the always-visible clock");
            enter(w);
            w.UpdateLayout();
            writable=false;
            drag.Menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(drag.AlwaysVisible && !edge.IsVisible && saves==2,"a failed save leaves the previous edge mode intact");
            writable=true;
            drag.Begin(pet());
            drag.Move(fromScreenLeft(300));
            prefs.HideIsland=true;
            island.Apply(prefs);
            Assert(!drag.Pressed && drag.AlwaysVisible && !w.IsVisible && saves==2,"disabling the island cancels a pending pet drag");
        }
        prefs.HideIsland=false;
        prefs.IslandAlwaysVisible=false;
        using(var reopened=new DesktopIsland(()=>{},(channel,cutoff)=>null,null))
        {
            reopened.Apply(prefs);
            var w=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(reopened);
            Assert(Find<Border>(w,"ManualTuckMark").IsVisible,"edge hiding starts at the edge even on an empty desktop");
        }
    }
    static void CheckIslandEdges(Grid frame, int wing, Dock? joined)
    {
        foreach(int dpi in new[]{96,120,144,192})
        {
            double scale=dpi/96.0;
            int width=(int)Math.Floor(frame.ActualWidth*scale), height=(int)Math.Floor(frame.ActualHeight*scale);
            int inset=(int)Math.Round(wing*scale);
            var pixels=new RenderTargetBitmap(width,height,dpi,dpi,PixelFormats.Pbgra32);
            pixels.Render(frame);
            var row=new byte[width*4];
            var column=new byte[height*4];
            pixels.CopyPixels(new Int32Rect(0,height/2,width,1),row,row.Length,0);
            pixels.CopyPixels(new Int32Rect(width/4,0,1,height),column,4,0);
            string label=(joined.HasValue ? joined.ToString() : "floating")+" at "+dpi+" dpi";
            foreach(Dock side in Enum.GetValues(typeof(Dock)))
            {
                Func<int,int> alpha=d=>side==Dock.Left ? row[(inset+d)*4+3] :
                    side==Dock.Right ? row[(width-1-inset-d)*4+3] :
                    side==Dock.Top ? column[d*4+3] : column[(height-1-d)*4+3];
                int outer=alpha(0), middle=alpha((int)Math.Round(scale)), inner=alpha((int)Math.Ceiling(3*scale));
                Assert(inner>210 && (side==joined ? outer>190 && middle>190 :
                    outer>0 && outer<190 && middle>outer+15 && inner>=middle-3),
                    "short inward transition on free edges only, "+side+" "+label);
            }
            // At fractional scales the right edge may cross one partial pixel.
            if(inset>0)
                Assert(row[(inset-1)*4+3]==0 && row[(width-inset+1)*4+3]==0,
                    "no haze outside the island sides, "+label);
            if (wing>0)
            {
                // Inspect the actual composited pixels, including the old seam at the panel boundary.
                pixels.CopyPixels(new Int32Rect(0,joined==Dock.Top ? 0 : height-1,width,1),row,row.Length,0);
                foreach (bool left in new[]{true,false})
                {
                    bool smooth=true;
                    int alpha=0;
                    for(int x=0;x<=inset+10;x++)
                    {
                        int i=(left ? x : width-1-x)*4;
                        int next=row[i+3];
                        if (next+3<alpha || row[i]>next/2+3 || row[i+1]>next/2+3 || row[i+2]>next/2+3)
                            smooth=false;
                        if (x==inset-2 && next<70) smooth=false;
                        alpha=next;
                    }
                    Assert(smooth && alpha>190,"the "+label+" shoulder blends into the panel without a gap or white seam");
                }
            }
        }
    }
    static void CheckIslandOutline()
    {
        Window w;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Island.xaml"))
            w=(Window)System.Windows.Markup.XamlReader.Load(stream);
        var frame=Find<Grid>(w,"IslandFrame");
        var surface=Find<Border>(w,"IslandSurface");
        var fill=Find<Border>(w,"IslandFill");
        using(var glass=new IslandGlass(w))
        {
            Assert(surface.BorderThickness==new Thickness(0) && surface.BorderBrush==null &&
                surface.Effect==null && surface.OpacityMask==null && !fill.IsHitTestVisible &&
                fill.Effect==null && fill.Margin==new Thickness(0),
                "island outline has no blur, rim or input overlay");
            var details=Find<StackPanel>(w,"IslandDetails");
            var area=new Rect(0,0,1200,800);
            foreach(Dock? joined in new Dock?[]{Dock.Top,Dock.Right,Dock.Bottom,Dock.Left,null})
            {
                var pointer=new Point(joined==Dock.Left ? 0 : joined==Dock.Right ? area.Width : 600,
                    joined==Dock.Top ? 0 : joined==Dock.Bottom ? area.Height : 400);
                var anchor=joined.HasValue ? IslandAnchor.Drop("test",area,pointer,new Rect(0,0,370,120)) : null;
                details.Visibility=Visibility.Visible;
                glass.SetState(false,true,anchor);
                frame.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                frame.Arrange(new Rect(frame.DesiredSize));
                frame.UpdateLayout();
                // Sample whole pixels when the layout uses a fractional desktop scale.
                int width=(int)Math.Floor(frame.ActualWidth), height=(int)Math.Floor(frame.ActualHeight);
                int wing=(int)surface.Margin.Left;
                bool attached=joined==Dock.Top || joined==Dock.Bottom;
                Assert((attached ? wing>0 : wing==0) && surface.Margin==new Thickness(wing,0,wing,0),
                    "only the top and bottom islands have symmetric shoulders");
                CheckIslandEdges(frame,wing,joined);
                var from=attached ? new Size(260,6) : joined.HasValue ? new Size(6,76) : new Size(260,48);
                var clock=glass.Reveal(from);
                var clip=(RectangleGeometry)frame.Clip;
                Assert(clip.Rect.Size==from,"the island starts at the previous size before the first animation tick");
                clock.Controller.Pause();
                foreach(int ms in new[]{0,16,48,104,192,204})
                {
                    clock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(ms),
                        System.Windows.Media.Animation.TimeSeekOrigin.BeginTime);
                    Rect rect=clip.Rect;
                    if(!joined.HasValue)
                    {
                        Assert(clip.RadiusX==24 && fill.RenderTransform.Value.IsIdentity,"floating island stays rounded at "+ms);
                        continue;
                    }
                    var transform=(ScaleTransform)fill.RenderTransform;
                    var actual=transform.TransformBounds(new Rect(-fill.Margin.Left,-fill.Margin.Top,frame.ActualWidth,frame.ActualHeight));
                    actual.Offset(fill.Margin.Left,fill.Margin.Top);
                    Assert(clip.RadiusX==0 && clip.RadiusY==0 && (actual.TopLeft-rect.TopLeft).Length<0.01 &&
                        (actual.BottomRight-rect.BottomRight).Length<0.01,
                        "both "+joined+" corners follow one reveal clock at "+ms+" ms");
                    if(!attached) continue;
                    var sample=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
                    sample.Render(frame);
                    var row=new byte[width*4];
                    sample.CopyPixels(new Int32Rect(0,joined==Dock.Top ? 0 : height-1,width,1),row,row.Length,0);
                    int left=(int)Math.Round(rect.Left)+10, right=(int)Math.Round(rect.Right)-11;
                    Assert(row[left*4+3]>50 && row[right*4+3]>50 &&
                        Math.Abs(row[(left+7)*4+3]-row[(right-7)*4+3])<40,
                        "the "+joined+" reveal keeps both shoulders visible at "+ms+" ms");
                }
                glass.SetState(true,false,null);
                Assert(frame.Clip==null && surface.Clip==null && fill.RenderTransform.Value.IsIdentity,
                    "tucking during the reveal resets the entire outline");

                details.Visibility=Visibility.Collapsed;
                glass.SetState(false,false,anchor);
                frame.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                frame.Arrange(new Rect(frame.DesiredSize));
                frame.UpdateLayout();
                CheckIslandEdges(frame,0,joined);
            }
            glass.SetState(true,false,null);
            var edge=Find<Grid>(w,"IslandEdge");
            Assert(edge.Effect==null && edge.Children[0].Effect==null && edge.Children[0].OpacityMask!=null,
                "parked island softens only the background edge");
            Assert(fill.Visibility==Visibility.Collapsed && surface.Visibility==Visibility.Collapsed,
                "tucking hides the entire island fill");
        }
        w.Close();
    }
    static async Task CheckIslandPlacement()
    {
        CheckIslandOutline();
        const BindingFlags members=BindingFlags.NonPublic|BindingFlags.Instance;
        var store=new LibraryStore(Path.Combine(root,"island-edges-"+Guid.NewGuid().ToString("N")));
        var data=store.Load();
        var area=SystemParameters.WorkArea;
        bool writable=true;
        data.Settings.IslandAlwaysVisible=true;
        int saves=0;
        Func<IslandAnchor,bool> save=position=>{
            if(!writable) return false;
            data.Settings.IslandPosition=position;
            store.Save(data);
            saves++;
            return true;
        };
        Func<DesktopIsland> create=()=>new DesktopIsland(()=>{},(key,cutoff)=>null,null,
            readUsb:()=>new UsbVolume[0],savePosition:save);
        Func<DesktopIsland,Window> window=island=>(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
        var outside=new Rect(-1600,-250,1600,900);
        var far=IslandAnchor.Drop("missing",outside,new Point(-1600,649),new Rect(-1600,570,370,80));
        Assert(far.Side==Dock.Left && far.Locate(outside,new Size(370,280))==new Point(-1600,370),
            "an anchor on a negative-coordinate monitor stays inside its corner after expansion");
        using(var island=create())
        {
            island.Apply(data.Settings);
            var w=window(island);
            var move=(IslandPlacement)typeof(DesktopIsland).GetField("placement",members).GetValue(island);
            var clock=Find<Button>(w,"IslandToggle");
            var details=Find<StackPanel>(w,"IslandDetails");
            var guide=Find<Border>(w,"IslandSnapGuide");
            Action expand=()=>{
                w.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
                w.UpdateLayout();
            };
            Func<Point> start=()=>new Point(w.Left+w.ActualWidth/2,w.Top+clock.TranslatePoint(new Point(0,20),w).Y);
            expand();
            var down=new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left){RoutedEvent=Mouse.PreviewMouseDownEvent};
            Find<FrameworkElement>(w,"IslandClockSlot").RaiseEvent(down);
            Assert(down.Handled && move.Pressed && w.IsMouseCaptured,"pressing the time routes to island dragging before the clock button");
            w.ReleaseMouseCapture();
            foreach(string name in new[]{"PetHandle","OpenPhone","IslandMusic","OpenIslandPrompt","TodoInput","ClearNotices"})
                Assert(!move.Begin(Find<FrameworkElement>(w,name),start()),name+" keeps its own input when moving the island");
            var press=start();
            Assert(move.Begin(clock,press) && w.IsMouseCaptured,"the clock captures a potential island drag");
            move.End(new Point(press.X+1,press.Y));
            Assert(details.IsVisible && saves==0 && !w.IsMouseCaptured,"a clock click with minor movement leaves the island expanded");
            expand();
            var original=new Point(w.Left,w.Top);
            move.Begin(clock,start());
            move.Move(new Point(area.Left+4,area.Top+100));
            Assert(guide.IsVisible && guide.HorizontalAlignment==HorizontalAlignment.Left && saves==0,
                "the screen-edge hint previews a drag without writing preferences");
            w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),0,Key.Escape)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent});
            Assert(!guide.IsVisible && !move.Pressed && !w.IsMouseCaptured && details.IsVisible &&
                (new Point(w.Left,w.Top)-original).Length<0.01 && saves==0,"Escape cancels the drag at the original position");
            move.Begin(clock,start());
            move.Move(new Point(area.Right-1,area.Top+200));
            w.ReleaseMouseCapture();
            Assert(!move.Pressed && (new Point(w.Left,w.Top)-original).Length<0.01 && saves==0,"lost capture rolls back an unfinished move");
            foreach(Dock side in new[]{Dock.Left,Dock.Top,Dock.Right,Dock.Bottom})
            {
                expand();
                bool vertical=side==Dock.Left || side==Dock.Right;
                var pointer=new Point(side==Dock.Left ? area.Left+1 : side==Dock.Right ? area.Right-1 : area.Left+area.Width*0.71,
                    side==Dock.Top ? area.Top+1 : side==Dock.Bottom ? area.Bottom-1 : area.Top+area.Height*0.38);
                Func<bool> snapped=()=>Math.Abs(side==Dock.Left ? w.Left-area.Left : side==Dock.Top ? w.Top-area.Top :
                    side==Dock.Bottom ? w.Top+w.ActualHeight-area.Bottom : w.Left+w.ActualWidth-area.Right)<1.5;
                int before=saves;
                Assert(move.Begin(side==Dock.Top ? (FrameworkElement)details : clock,start()),"press on the island for "+side);
                move.Move(pointer);
                move.End(pointer);
                w.UpdateLayout();
                Assert(!guide.IsVisible && snapped() && saves==before+1 && move.Anchor.Side==side &&
                    details.IsVisible && store.Load().Settings.IslandPosition.Side==side,"dragging the island saves one "+side+" anchor");
                var surface=Find<Border>(w,"IslandSurface");
                Assert((vertical ? surface.Margin.Left==0 : surface.Margin.Left>0) &&
                    Math.Abs(surface.ActualWidth+2*surface.Margin.Left-Find<Grid>(w,"IslandFrame").ActualWidth)<1,
                    "the island reserves only the shoulder width at "+side);
                Click(clock);
                w.UpdateLayout();
                Assert(details.IsVisible && snapped(),"clicking the clock keeps the island expanded on "+side);
                EscapeIsland(w);
                Assert(!details.IsVisible && snapped(),"Escape keeps the compact clock on "+side);
                data.Settings.IslandAlwaysVisible=false;
                island.Apply(data.Settings);
                w.UpdateLayout();
                Assert(snapped() && Math.Abs((vertical ? w.ActualWidth : w.ActualHeight)-6)<1,
                    "edge hiding keeps a reachable thin indicator on "+side);
                // Let WPF dispatch any real pointer exit caused by moving the HWND
                // away from the previous edge before simulating hover on this one.
                await w.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                expand();
                await Task.Delay(250);
                w.UpdateLayout();
                Assert(snapped() && details.IsVisible && w.Left>=area.Left-1 && w.Top>=area.Top-1 &&
                    w.Left+w.ActualWidth<=area.Right+1 && w.Top+w.ActualHeight<=area.Bottom+1,
                    "hover expands inwards on "+side);
                Render(w,"island-position-"+side);
                data.Settings.IslandAlwaysVisible=true;
                island.Apply(data.Settings);
                w.UpdateLayout();
            }
            writable=false;
            move.Begin(clock,start());
            move.End(new Point(area.Left+2,area.Top+100));
            w.UpdateLayout();
            Assert(move.Anchor.Side==Dock.Bottom && Math.Abs(w.Top+w.ActualHeight-area.Bottom)<1.5,
                "a failed position save restores the previous anchor");
        }
        writable=true;
        using(var island=create())
        {
            island.Apply(store.Load().Settings);
            var w=window(island);
            w.UpdateLayout();
            Assert(Math.Abs(w.Top+w.ActualHeight-area.Bottom)<1.5 && w.Left+w.ActualWidth/2>area.Left+area.Width/2,
                "restarting the island restores its side and offset");
            var reset=w.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"复原位置"));
            reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            w.UpdateLayout();
            Assert(store.Load().Settings.IslandPosition==null && Math.Abs(w.Left+w.ActualWidth/2-area.Left-area.Width/2)<2 &&
                Math.Abs(w.Top-area.Top-8)<1,"the context menu clears the saved position and returns to the original top centre");
        }
    }
    static void CheckIslandNoticeDay()
    {
        const BindingFlags members = BindingFlags.NonPublic | BindingFlags.Instance;
        var midnight = DateTime.Today.AddDays(2);
        var now = midnight.AddSeconds(-1);
        using (var island = new DesktopIsland(() => {},(source,cutoff) => null,null,localNow: () => now))
        {
            var prefs=Preferences.Default();
            prefs.IslandAlwaysVisible=true;
            island.Apply(prefs);
            var window = (Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var toasts = (List<IslandNotice>)typeof(DesktopIsland).GetField("windowsNotices",members).GetValue(island);
            var taskbar = (IslandTaskbarNotices)typeof(DesktopIsland).GetField("taskbarNotices",members).GetValue(island);
            var refresh = typeof(DesktopIsland).GetMethod("UpdateCombinedNotifications",members);
            var tick = typeof(DesktopIsland).GetMethod("UpdateClock",members);
            var list = Find<ItemsControl>(window,"IslandNotices");
            var prompt = Find<TextBlock>(window,"IslandNoticePrompt");
            var dot = Find<FrameworkElement>(window,"NotificationDot");
            var categories = Find<FrameworkElement>(window,"NoticeFilters");
            var yesterday = new IslandNotice { Id=901,Source="邮件",Created=new DateTimeOffset(now.AddDays(-1)) };
            var beforeMidnight = new IslandNotice { Id=902,Source="邮件",Created=new DateTimeOffset(now) };

            toasts.AddRange(new[]{yesterday,beforeMidnight});
            refresh.Invoke(island,null);
            taskbar.Record("DingTalk",new DateTimeOffset(now));
            Assert(list.Items.Count==2 && list.Items.Contains(beforeMidnight) && !list.Items.Contains(yesterday) && prompt.IsVisible,
                "the island skips earlier local dates and shows the last second of the current day");
            island.SetUpdateNotice(new Version(65000,0,0),new DateTimeOffset(now));
            Assert(list.Items.Count==3 && list.Items.Cast<IslandNotice>().Any(item=>item.UpdateVersion!=null),
                "the update reminder is included in the current day's notifications independently of Windows toasts");

            now = midnight;
            tick.Invoke(island,null);
            Assert(list.Items.Count==1 && ((IslandNotice)list.Items[0]).IsUpdate && !Find<Button>(window,"ClearNotices").IsEnabled,
                "midnight expires ordinary messages but preserves the pinned version until the next successful check");
            island.SetUpdateNotice(AppUpdate.CurrentVersion,null);
            Assert(list.Items.Count==0 && !prompt.IsVisible && dot.Visibility==Visibility.Hidden &&
                categories.Visibility==Visibility.Collapsed && !Find<Button>(window,"ClearNotices").IsEnabled && toasts.Count==0,
                "the clock clears yesterday's notifications, prompt, badge and categories at midnight without polling Windows");

            var afterMidnight = new IslandNotice { Id=903,Source="邮件",Created=new DateTimeOffset(now) };
            toasts.AddRange(new[]{beforeMidnight,afterMidnight});
            refresh.Invoke(island,null);
            taskbar.Record("DingTalk",new DateTimeOffset(now));
            Assert(list.Items.Count==2 && list.Items.Contains(afterMidnight) && !list.Items.Contains(beforeMidnight) &&
                list.Items.Cast<IslandNotice>().Single(item => item.TaskbarSourceKey!=null).LocalDay==now.Date,
                "midnight itself belongs to the new day and yesterday's alerts stay hidden on the next refresh");
        }
    }

    static async Task CheckIslandNoticePrompt()
    {
        Window window;
        using (var markup = Assembly.GetExecutingAssembly().GetManifestResourceStream("Island.xaml"))
            window = (Window)System.Windows.Markup.XamlReader.Load(markup);
        window.Left = -4800;
        window.Top = 0;
        var slot = Find<Grid>(window,"IslandClockSlot");
        var clock = Find<TextBlock>(window,"IslandClock");
        var prompt = Find<TextBlock>(window,"IslandNoticePrompt");
        var banner = new IslandNoticePrompt(slot,clock,prompt);
        var timer = (DispatcherTimer)typeof(IslandNoticePrompt).GetField("hold", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(banner);
        timer.Interval = TimeSpan.FromMilliseconds(1200);
        clock.Text = "2026年1月2日";
        var time=Find<TextBlock>(window,"IslandClockTime");
        time.Text="08:31";
        try
        {
            window.Show();
            window.UpdateLayout();
            double width = window.ActualWidth;
            banner.Start();
            var now = DateTimeOffset.UtcNow.AddMilliseconds(5);
            var old = new IslandNotice { Id=4, Source="Windows", Created=now.AddMinutes(-1) };
            banner.Observe(new[]{old});
            Assert(prompt.Visibility==Visibility.Hidden,"previous notifications do not animate when the island starts");

            var flash = new IslandNotice { Id=5, Source="微信", TaskbarSourceKey="taskbar:微信", Created=now };
            banner.Observe(new[]{flash});
            Assert(prompt.IsVisible && prompt.Text=="叮……收到新通知啦" &&
                ((TranslateTransform)prompt.RenderTransform).HasAnimatedProperties==SystemParameters.ClientAreaAnimation,
                "a new notification flips into the clock slot and respects Windows animation preferences");
            var enriched = flash.WithConversation(6,IslandConversation.FromRow("测试联系人 [3条]","test-row"),now);
            var toast = new IslandNotice { Id=7, Source="WeChat", AppId="Tencent.WeChat", Created=now };
            banner.Observe(new[]{enriched});
            var action = Find<Button>(window,"OpenIslandPrompt");
            Assert(action.DataContext == enriched,"a prompt follows the enriched conversation instead of the original taskbar flash");
            banner.Observe(new[]{toast});
            banner.Observe(new[]{toast});
            Assert(prompt.Text=="叮……收到新通知啦" && action.IsVisible && action.DataContext == toast,
                "conversation details, a matching toast and repeated polling keep one greeting with a live target");

            var another = new IslandNotice { Id=8, Source="邮件", Created=now };
            banner.Observe(new[]{another,toast});
            window.UpdateLayout();
            Assert(prompt.Text=="叮……2 条新通知" && Math.Abs(window.ActualWidth-width)<1 &&
                Math.Abs(prompt.ActualWidth-clock.ActualWidth)<1,"notifications arriving together share a fixed-width flip page");
            await Task.Delay(280);
            Render(window,"island-notice-prompt");
            for (int attempt=0; attempt<35 && prompt.IsVisible; attempt++) await Task.Delay(60);
            Assert(!prompt.IsVisible && !action.IsVisible && action.DataContext==null &&
                ReferenceEquals(time.RenderTransform,clock.RenderTransform) && ((TranslateTransform)clock.RenderTransform).Y==0,
                "the flip animation returns automatically to the clock");
            banner.Observe(new[]{another,toast});
            Assert(!prompt.IsVisible,"the next notification poll does not replay the greeting");
            var update=new IslandNotice { Source="启格", UpdateVersion=new Version(65000,0,0), Created=DateTimeOffset.UtcNow };
            banner.Observe(new[]{update});
            Assert(!prompt.IsVisible && !action.IsVisible,"an update only appears in All and does not take over the clock");
            var mail=new IslandNotice { Id=9, Source="邮件", AppId="Mail", Created=update.Created.AddMilliseconds(1) };
            banner.Observe(new[]{mail,update});
            Assert(prompt.Text=="叮……收到新通知啦" && action.IsVisible && action.DataContext==mail,
                "updates do not redirect the clock or inflate the ordinary notification count");
        }
        finally { banner.Stop(); window.Close(); }
    }

    static async Task CheckLatestAboutActions()
    {
        string folder=Path.Combine(root,"about-actions-"+Guid.NewGuid().ToString("N"));
        var current=AppUpdate.FromMetadata(AppUpdate.CurrentVersion,1024,new string('a',64));
        var old=AppUpdate.FromMetadata(new Version(65000,0,0),2048,new string('b',64));
        var newest=AppUpdate.FromMetadata(new Version(65000,0,1),3072,new string('c',64));
        old.Changes="上一版说明";
        newest.Changes="新版说明\n上一版说明";
        Window w;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
            w=(Window)System.Windows.Markup.XamlReader.Load(stream);
        var refresh=Find<Button>(w,"AboutRefresh");
        var update=Find<Button>(w,"AboutUpdate");
        var latest=Find<TextBlock>(w,"AboutLatestVersion");
        int checks=0,restarts=0;
        var downloads=new List<UpdateRelease>();
        var response=Task.FromResult(old);
        string stage=Path.Combine(folder,"fixture");
        using(var background=new BackgroundUpdate((item,progress,token)=>{
            downloads.Add(item);
            if(item==old)
            {
                Directory.CreateDirectory(stage);
                return Task.FromResult(new AppUpdate.PreparedUpdate(stage,AppUpdate.InstallationPath,item));
            }
            throw new IOException("stop before installing");
        }))
        using(var reminder=new UpdateReminder(folder,token=>{checks++;return response;},(item,time)=>background.SetRelease(item)))
        try
        {
            var editor=new AboutSettings(w,()=>restarts++,reminder,background);
            Click(refresh);
            var changes=Find<StackPanel>(w,"AboutChanges");
            var log=Find<TextBlock>(w,"AboutChangeText");
            Assert(changes.Visibility==Visibility.Visible && log.Text==old.Changes,"refresh displays the matching changelog");
            var disclosure=Find<Expander>(w,"AboutChangeLog");
            Assert(!disclosure.IsExpanded,"the changelog starts collapsed");
            disclosure.IsExpanded=true;
            editor.PresentRelease(old);
            Assert(disclosure.IsExpanded,"same-version progress does not close the changelog");
            disclosure.IsExpanded=false;
            Assert(!disclosure.IsExpanded,"the changelog can be collapsed again");
            disclosure.IsExpanded=true;
            Assert(checks==1 && latest.Text=="v"+old.Version && downloads.Count==0 &&
                AutomationProperties.GetName(refresh).Contains("刷新") && (string)update.Content=="立即更新",
                "refresh shows the latest version without downloading it");
            var waiting=new TaskCompletionSource<UpdateRelease>();
            response=waiting.Task;
            Click(update);
            Click(refresh);
            Click(update);
            Assert(editor.Busy && !refresh.IsEnabled && !update.IsEnabled && checks==2 && downloads.Count==0,
                "update checks again before transfer and blocks duplicate clicks");
            waiting.SetResult(newest);
            for(int i=0;i<100 && editor.Busy;i++) await Task.Delay(10);
            Assert(downloads.Single()==newest && latest.Text=="v"+newest.Version && update.IsEnabled && refresh.IsEnabled,
                "update downloads the newer release returned at click time, not the displayed version");
            Assert(log.Text==newest.Changes && !disclosure.IsExpanded,"a different release starts with its own collapsed changelog");
            var failed=new TaskCompletionSource<UpdateRelease>();
            failed.SetException(new IOException("offline"));
            response=failed.Task;
            Click(update);
            Assert(checks==3 && downloads.Count==1 && latest.Text=="获取失败" && restarts==0,
                "a failed check never downloads the stale version");
            Assert(changes.Visibility==Visibility.Collapsed,"a failed check hides the stale log");
            response=Task.FromResult(current);
            Click(update);
            Assert(checks==4 && downloads.Count==1 && latest.Text=="v"+current.Version &&
                Find<TextBlock>(w,"AboutUpdateStatus").Text.Contains("已是最新"),
                "an up-to-date installation needs no transfer or restart");
            response=Task.FromResult(old);
            Click(refresh);
            Assert(await background.Prepare(),"a staged update is available");
            editor.PresentRelease(old);
            Click(refresh);
            Assert(background.State==UpdateState.Ready && downloads.Count==2 && restarts==0,
                "refresh keeps an identical staged package without installing it");
            response=Task.FromResult(newest);
            Click(update);
            Assert(downloads.Count==3 && downloads.Last()==newest && !Directory.Exists(stage) && restarts==0,
                "install revalidates and replaces an outdated staged package");
        }
        finally { w.Close(); }
    }

    private sealed class SourceResponse : HttpMessageHandler
    {
        internal readonly List<Uri> Requests=new List<Uri>();
        internal readonly List<long?> Offsets=new List<long?>();
        internal Func<Uri,HttpResponseMessage> Reply;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Requests.Add(request.RequestUri);
            Offsets.Add(request.Headers.Range==null ? null : request.Headers.Range.Ranges.Single().From);
            return Task.FromResult(Reply(request.RequestUri));
        }
    }

    private sealed class DownloadReports : List<UpdateProgress>,IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) { Add(value); }
    }

    private sealed class PausedDownload : MemoryStream
    {
        public PausedDownload(byte[] bytes):base(bytes) {}
        public override async Task<int> ReadAsync(byte[] buffer,int offset,int count,CancellationToken token)
        {
            if(Position==0) return Read(buffer,offset,Math.Min(count,16));
            if(Position==16) await Task.Delay(2100,token).ConfigureAwait(false);
            return Read(buffer,offset,count);
        }
    }

    static async Task CheckAutomaticTransfer(UpdateRelease release,string target,byte[] bytes)
    {
        var auto=AppUpdate.Route(AppUpdate.FromMetadata(release.Version,release.Size,release.Hash),UpdateSource.Auto);
        var sources=new[]{"github.com","gh-proxy.com","gitee.com"};
        var failed=new SourceResponse { Reply=uri=>uri.Host=="github.com" ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) :
            new HttpResponseMessage(HttpStatusCode.OK){ Content=new ByteArrayContent(uri.Host=="gitee.com"?bytes:new byte[bytes.Length]) } };
        var reports=new DownloadReports();
        using(await AppUpdate.Download(auto,target,reports,CancellationToken.None,new HttpClient(failed)))
            Assert(failed.Requests.Select(u=>u.Host).SequenceEqual(sources),"HTTP failure and a corrupt mirror fall through to Gitee");
        Assert(reports.Where(p=>p.Received==0).Select(p=>p.Channel).Distinct().SequenceEqual(new[]{"GitHub","国内镜像","Gitee"}) &&
            reports.Last().Channel=="Gitee" && reports.Last().Percent==100,
            "each new connection immediately reports the active download source");
        var paused=new SourceResponse { Reply=uri=>new HttpResponseMessage(HttpStatusCode.OK){
            Content=new StreamContent(new PausedDownload(bytes)) } };
        reports.Clear();
        using(await AppUpdate.Download(auto,target,reports,CancellationToken.None,new HttpClient(paused)))
        {
            var first=reports.FindIndex(p=>p.Received==16 && p.BytesPerSecond>0);
            Assert(first>=0 && reports.Skip(first+1).Any(p=>p.Received==16 && p.Speed=="0 B/s"),
                "speed updates and drops to zero while the transferred bytes and percentage stay fixed");
        }
        int split=bytes.Length/2;
        foreach(bool resume in new[]{true,false})
        {
            var stream=new SourceResponse { Reply=uri=>{
                if(uri.Host=="github.com") return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes,0,split)};
                if(!resume) return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
                var part=new ByteArrayContent(bytes,split,bytes.Length-split);
                part.Headers.ContentRange=new System.Net.Http.Headers.ContentRangeHeaderValue(split,bytes.Length-1,bytes.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent){Content=part};
            }};
            reports.Clear();
            using(await AppUpdate.Download(auto,target,reports,CancellationToken.None,new HttpClient(stream)))
                Assert(stream.Offsets.SequenceEqual(new long?[]{null,split}),
                    resume ? "the mirror resumes a truncated download at the exact byte" : "a server ignoring Range safely restarts the file");
            var switched=reports.First(p=>p.Channel=="国内镜像");
            Assert(switched.Received==split && switched.BytesPerSecond==0 && reports.Last().Channel=="国内镜像",
                "a new route preserves the byte offset without carrying over the previous speed");
        }
        int attempt=0;
        var badPrefix=new SourceResponse { Reply=uri=>{
            if(++attempt==1) return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[split])};
            if(attempt==2)
            {
                var tail=new ByteArrayContent(bytes,split,bytes.Length-split);
                tail.Headers.ContentRange=new System.Net.Http.Headers.ContentRangeHeaderValue(split,bytes.Length-1,bytes.Length);
                return new HttpResponseMessage(HttpStatusCode.PartialContent){Content=tail};
            }
            return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
        }};
        using(await AppUpdate.Download(auto,target,null,CancellationToken.None,new HttpClient(badPrefix)))
            Assert(badPrefix.Offsets.SequenceEqual(new long?[]{null,split,null}) &&
                badPrefix.Requests[1]==badPrefix.Requests[2],"a corrupt partial file is retried from zero on the new source");
        using(var stop=new CancellationTokenSource())
        {
            var cancelled=new SourceResponse { Reply=uri=>{stop.Cancel();return new HttpResponseMessage(HttpStatusCode.BadGateway);} };
            bool aborted=false;
            try { using(await AppUpdate.Download(auto,target,null,stop.Token,new HttpClient(cancelled))){} }
            catch(OperationCanceledException){aborted=true;}
            Assert(aborted && cancelled.Requests.Count==1,"cancelling a download stops all automatic retries");
        }
    }

    static async Task CheckUpdateSources()
    {
        Assert(AppUpdate.IsSlow(128*1024,TimeSpan.FromSeconds(8),1024*1024) &&
            !AppUpdate.IsSlow(128*1024,TimeSpan.FromSeconds(7),1024*1024) &&
            !AppUpdate.IsSlow(128*1024,TimeSpan.FromSeconds(8),1024) &&
            !AppUpdate.IsSlow(256*1024*8,TimeSpan.FromSeconds(8),1024*1024*5),
            "only sustained slowness with substantial time remaining triggers a source change");
        var installed=new Version(3,2,142);
        string prefix=AppUpdate.ProjectUrl+"/releases/download/v3.2.143/";
        string json="{\"tag_name\":\"v3.2.143\",\"assets\":["+String.Join(",",new[]{"Qige.exe","Qige-from-v3.2.142.delta"}
            .Select(name=>"{\"name\":\""+name+"\",\"state\":\"uploaded\",\"size\":"+(name=="Qige.exe"?1024:512)+
                ",\"digest\":\"sha256:"+new string('a',64)+"\",\"browser_download_url\":\""+prefix+name+"\"}"))+"]}";
        var mock=new SourceResponse();
        using(var client=new HttpClient(mock))
        {
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)};
            var github=await AppUpdate.CheckLatest(client,CancellationToken.None,installed);
            Assert(github.Download.Host=="github.com" && github.Automatic && github.Delta.Automatic &&
                github.Fallbacks.Select(u=>u.Host).SequenceEqual(new[]{"gh-proxy.com","gitee.com"}) &&
                github.Delta.Fallbacks.Last().AbsoluteUri==AppUpdate.GiteeUrl+"/releases/download/v3.2.143/Qige-from-v3.2.142.delta",
                "automatic full and delta updates prefer GitHub then the mirror and Gitee");
            var direct=await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.GitHub);
            Assert(!direct.Automatic && direct.Delta.Fallbacks.Single().Host=="gh-proxy.com",
                "manual GitHub keeps the existing failure fallback without speed-based switching");
            var mirror=await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.GitHubMirror);
            Assert(mock.Requests.All(url=>url.Host=="api.github.com") && mirror.Download.Host=="gh-proxy.com" &&
                mirror.Delta.Fallbacks.Single()==github.Delta.Download,"the proxy never supplies trusted update metadata");
            mock.Requests.Clear();
            string pin=new string('b',40);
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
                url.AbsolutePath.EndsWith("/qige-updates") ? "{\"commit\":{\"sha\":\""+pin+"\"}}" : json)};
            var gitee=await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.Gitee);
            Assert(mock.Requests.Count==2 && mock.Requests.All(url=>url.Host=="gitee.com") &&
                gitee.Download.AbsoluteUri==AppUpdate.GiteeUrl+"/releases/download/v3.2.143/Qige.exe" &&
                gitee.Delta.Download.AbsoluteUri==AppUpdate.GiteeUrl+"/releases/download/v3.2.143/Qige-from-v3.2.142.delta" &&
                gitee.Delta.Fallbacks.Single().AbsoluteUri==AppUpdate.GiteeUrl+"/raw/"+pin+"/Qige-from-v3.2.142.delta",
                "Gitee uses release attachments even for large patches and pins the raw fallback to the manifest commit");
            mock.Requests.Clear();
            mock.Reply=url=>url.AbsolutePath.EndsWith("/qige-updates") ?
                new HttpResponseMessage(HttpStatusCode.Forbidden) :
                new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)};
            var limited=await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.Gitee);
            Assert(mock.Requests.Count==2 && mock.Requests.Last().AbsoluteUri==AppUpdate.GiteeUrl+"/raw/qige-updates/Qige-update.json" &&
                limited.Download==gitee.Download && limited.Delta.Download==gitee.Delta.Download && limited.Delta.Hash==gitee.Delta.Hash,
                "a rate-limited Gitee API falls back to the first-party feed with versioned assets and matching digests");
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
                "{\"commit\":{\"sha\":\"../outside\"}}")};
            bool rejected=false;
            try { await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.Gitee); }
            catch(InvalidDataException) { rejected=true; }
            Assert(rejected,"Gitee commit references cannot redirect the manifest path");
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.Redirect){Headers={Location=new Uri("https://example.org/file")}};
            rejected=false;
            try { await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.Gitee); }
            catch(InvalidDataException) { rejected=true; }
            Assert(rejected,"a Gitee metadata redirect outside the trusted hosts is refused");

            string single=json.Substring(0,json.IndexOf("},{",StringComparison.Ordinal)+1)+"]}";
            string notes=single.Replace("\"assets\":","\"change_format\":\"product\",\"changes\":["+
                "{\"tag_name\":\"v3.2.138\",\"summary\":\"优化搜索\"},"+
                "{\"tag_name\":\"v3.2.139\",\"summary\":\"新增快捷键\"},"+
                "{\"tag_name\":\"v3.2.140\",\"summary\":\"优化托盘\"},"+
                "{\"tag_name\":\"v3.2.141\",\"summary\":\"已安装\"},"+
                "{\"tag_name\":\"v3.2.142\",\"summary\":\"修复顶栏\"},"+
                "{\"tag_name\":\"v3.2.143\",\"summary\":\"更新日志\"},"+
                "{\"tag_name\":\"v3.2.144\",\"summary\":\"未发布\"}],\"assets\":");
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
                url.Host=="api.github.com" ? single : notes)};
            var history=await AppUpdate.CheckLatest(client,CancellationToken.None,new Version(3,2,141));
            Assert(history.Delta==null && history.Changes=="v3.2.143    更新日志\nv3.2.142    修复顶栏\nv3.2.141    已安装\nv3.2.140    优化托盘\nv3.2.139    新增快捷键\nv3.2.138    优化搜索",
                "past product changes are retained beyond five releases and future versions are ignored");
            Assert(ParseUpdate(notes,history.Version).Changes==history.Changes,"up-to-date clients see the same complete history");
            Assert(String.IsNullOrEmpty(ParseUpdate(notes.Replace("\"change_format\":\"product\",",""),installed).Changes),
                "legacy commit subjects are never used as product notes");
            string feed=json.Replace("\"assets\":","\"update_branch\":\"qige-updates\",\"assets\":")
                .Replace(prefix+"Qige-from-",AppUpdate.GitHubUpdates+"Qige-from-");
            mock.Requests.Clear();
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
                url.Host=="api.github.com" ? single : feed)};
            var split=await AppUpdate.CheckLatest(client,CancellationToken.None,installed);
            Assert(mock.Requests.Count==2 && mock.Requests.Last().AbsoluteUri==AppUpdate.GitHubUpdates+"Qige-update.json" &&
                split.Download.AbsoluteUri==prefix+"Qige.exe" && split.Delta.Download.AbsoluteUri==AppUpdate.GitHubUpdates+"Qige-from-v3.2.142.delta" &&
                split.Delta.Fallbacks.Last().AbsoluteUri==AppUpdate.GiteeUrl+"/raw/qige-updates/Qige-from-v3.2.142.delta",
                "single-asset release obtains matching patches from separate first-party branches");
            Assert(ParseUpdate(feed.Replace("v3.2.142","v3.2.139"),new Version(3,2,139)).Delta!=null,
                "dedicated feeds can explicitly support more than three previous versions");
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
                url.Host=="api.github.com" ? single : feed.Replace(new string('a',64),new string('c',64)))};
            var mismatch=await AppUpdate.CheckLatest(client,CancellationToken.None,installed);
            Assert(mismatch.Delta==null && mismatch.Hash==split.Hash,"a stale branch cannot replace the release hash");
            mock.Reply=url=>url.Host=="api.github.com" ? new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(single)} :
                new HttpResponseMessage(HttpStatusCode.NotFound);
            var full=await AppUpdate.CheckLatest(client,CancellationToken.None,installed);
            Assert(full.Delta==null && full.Download==split.Download,"a missing branch preserves full-package updates");
            mock.Reply=url=>url.Host=="api.github.com" ? new HttpResponseMessage(HttpStatusCode.Forbidden) :
                new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(feed)};
            var fromBranch=await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.GitHub);
            Assert(fromBranch.Delta.Download==split.Delta.Download,"GitHub API throttling falls back to its update branch");
            mock.Reply=url=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(
                url.AbsolutePath.EndsWith("/qige-updates") ? "{\"commit\":{\"sha\":\""+pin+"\"}}" : feed)};
            var pinned=await AppUpdate.CheckLatest(client,CancellationToken.None,installed,UpdateSource.Gitee);
            Assert(pinned.Download==gitee.Download && pinned.Delta.Download==gitee.Delta.Fallbacks.Single() &&
                pinned.Delta.Fallbacks.Single()==split.Delta.Download,"Gitee branch patches are pinned and full packages remain release attachments");
            var untrusted=ParseUpdate(feed.Replace(AppUpdate.GitHubUpdates,"https://example.org/"),installed);
            Assert(untrusted.Delta==null,"untrusted patch links are not imported");
        }
        var folder=Path.Combine(root,"update-source-"+Guid.NewGuid().ToString("N"));
        int calls=0;
        using(var reminder=new UpdateReminder(folder,t=>{calls++;var item=ParseUpdate(json);item.Changes="优化软件搜索";return Task.FromResult(item);},(r,a)=>{}))
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
        {
            var window=(Window)System.Windows.Markup.XamlReader.Load(stream);
            try
            {
                new AboutSettings(window,()=>{},reminder);
                var source=Find<ComboBox>(window,"AboutUpdateSource");
                Assert(source.SelectedIndex==0 && source.Items.Count==4 && reminder.Source==UpdateSource.Auto,
                    "About defaults to automatic selection and retains three explicit choices");
                source.SelectedIndex=3;
                Assert(reminder.Source==UpdateSource.Gitee && calls==1,"changing the update source refreshes it without installing");
            }
            finally { window.Close(); }
        }
        using(var reopened=new UpdateReminder(folder,null,(r,a)=>{}))
            Assert(reopened.Source==UpdateSource.Gitee && reopened.Latest.Download.Host=="gitee.com" && reopened.Latest.Changes=="优化软件搜索",
                "a restart restores the selected source, download route and product history");
        var cachePath=Path.Combine(folder,"update-reminder.txt");
        var cacheLines=File.ReadAllLines(cachePath);
        cacheLines[11]=Convert.ToBase64String(Encoding.UTF8.GetBytes("旧版内部发布记录"));
        File.WriteAllLines(cachePath,cacheLines);
        using(var legacy=new UpdateReminder(folder,null,(r,a)=>{}))
            Assert(String.IsNullOrEmpty(legacy.Latest.Changes),"discard old cached subjects without losing release metadata");
        File.WriteAllText(Path.Combine(folder,"update-source.txt"),"GitHub");
        using(var previous=new UpdateReminder(folder,null,(r,a)=>{}))
        {
            Assert(previous.Source==UpdateSource.GitHub,"an explicit GitHub preference survives the addition of Auto");
            previous.SelectSource(UpdateSource.Auto);
        }
        using(var saved=new UpdateReminder(folder,null,(r,a)=>{}))
            Assert(saved.Source==UpdateSource.Auto,"an explicit automatic selection persists across launches");
    }

    static async Task CheckUpdateIndicators()
    {
        await CheckUpdateSources();
        await CheckLatestAboutActions();
        var folder=Path.Combine(root,"update-indicators-"+Guid.NewGuid().ToString("N"));
        var current=AppUpdate.FromMetadata(AppUpdate.CurrentVersion,1024,new string('a',64));
        var next=AppUpdate.FromMetadata(new Version(65000,0,0),1024,new string('b',64));
        var response=new TaskCompletionSource<UpdateRelease>();
        int calls=0,received=0;
        AboutSettings editor=null;
        Window settings;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
            settings=(Window)System.Windows.Markup.XamlReader.Load(stream);
        try
        {
            var dot=Find<FrameworkElement>(settings,"AboutUpdateDot");
            var tab=Find<RadioButton>(settings,"AboutTab");
            Assert(Find<Border>(settings,"SettingsRail").Background==null &&
                Find<Border>(settings,"SettingsContent").Background==null &&
                ((SolidColorBrush)tab.Foreground).Color.R<100 &&
                ((SolidColorBrush)Find<Button>(settings,"ExitButton").Foreground).Color.R<100,
                "settings navigation and content share the window background and dark navigation labels");
            using(var reminder=new UpdateReminder(folder,token=>{calls++;return response.Task;},
                (release,time)=>{received++;editor.PresentRelease(release);}))
            {
                editor=new AboutSettings(settings,()=>{},reminder);
                reminder.SetEnabled(true);
                var startup=reminder.CheckNow();
                Assert(dot.Visibility==Visibility.Collapsed,"an unconfirmed update has no red dot");
                Click(Find<Button>(settings,"AboutRefresh"));
                Assert(calls==1 && editor.Busy,"About shares an in-flight startup check");
                Click(Find<Button>(settings,"AboutCancelUpdate"));
                for(int i=0;i<20 && editor.Busy;i++) await Task.Delay(10);
                Assert(!editor.Busy,"cancelling the manual check stops waiting without cancelling startup");
                response.SetResult(next);
                await startup;
                Assert(received==1 && reminder.Arrival.HasValue && dot.Visibility==Visibility.Visible && !dot.IsHitTestVisible &&
                    (string)tab.Content=="关于" && AutomationProperties.GetName(tab).Contains(next.Version.ToString()),
                    "an open settings window gets an accessible badge without changing the About title or click target");
                response=new TaskCompletionSource<UpdateRelease>();
                response.SetResult(current);
                await reminder.CheckRelease(CancellationToken.None);
                Assert(!reminder.Arrival.HasValue && dot.Visibility==Visibility.Collapsed && tab.ToolTip==null,
                    "a current release clears the update notice and About indicator");
                response=new TaskCompletionSource<UpdateRelease>();
                response.SetResult(next);
                Click(Find<Button>(settings,"AboutRefresh"));
                Assert(calls==3 && received==3 && dot.Visibility==Visibility.Visible && reminder.Arrival.HasValue,
                    "a manual check refreshes both the About dot and notification state");
            }
            bool connected=false;
            using(var offline=new UpdateReminder(folder,token=>{
                if(!connected) throw new IOException("offline");
                return Task.FromResult(next);
            },(release,time)=>received++))
            {
                offline.SetEnabled(true);
                await offline.CheckNow();
                Assert(received==3 && !offline.Arrival.HasValue,"an offline restart never replays the previous update bubble from disk");
                var retry=(DispatcherTimer)typeof(UpdateReminder).GetField("timer",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(offline);
                Assert(retry.IsEnabled && retry.Interval==TimeSpan.FromMinutes(5),"a failed startup check schedules a delayed retry");
                connected=true;
                await offline.CheckNow();
                Assert(received==4 && offline.Arrival.HasValue,"a failed startup check can recover the same day");
            }
        }
        finally { settings.Close(); }
    }

    static async Task CheckUpdateReminder()
    {
        const BindingFlags members=BindingFlags.Instance|BindingFlags.NonPublic;
        var next=AppUpdate.FromMetadata(new Version(65000,0,0),1024,new string('a',64));
        var folder=Path.Combine(root,"update-reminder-"+Guid.NewGuid().ToString("N"));
        int calls=0;
        Func<CancellationToken,Task<UpdateRelease>> check=token=>{calls++;return Task.FromResult(next);};
        DateTimeOffset? arrival;
        using(var launcher=new Launcher(folder))
        {
            int downloads=0;
            UpdateRelease requested=null;
            launcher.StartIsland();
            launcher.StartUpdateChecks(check,download:(item,progress,token)=>{
                downloads++;
                requested=item;
                var pending=new TaskCompletionSource<AppUpdate.PreparedUpdate>();
                token.Register(()=>pending.TrySetCanceled());
                return pending.Task;
            });
            var reminder=(UpdateReminder)typeof(Launcher).GetField("updateReminder",members).GetValue(launcher);
            var island=(DesktopIsland)typeof(Launcher).GetField("island",members).GetValue(launcher);
            var window=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var timer=(DispatcherTimer)typeof(UpdateReminder).GetField("timer",members).GetValue(reminder);
            Assert(timer.IsEnabled && timer.Interval<=TimeSpan.FromSeconds(3),"a background update check is scheduled shortly after launch");
            await reminder.CheckNow();
            arrival=reminder.Arrival;
            var list=Find<ItemsControl>(window,"IslandNotices");
            var notice=list.Items.Cast<IslandNotice>().Single(item=>item.UpdateVersion!=null);
            Assert(calls==1 && arrival.HasValue && notice.UpdateVersion==next.Version && notice.CanOpen && reminder.Latest==next,
                "a successful startup check creates a real Island update notification with cached verified release metadata");
            await reminder.CheckNow();
            Assert(calls==1 && list.Items.Cast<IslandNotice>().Single(item=>item.UpdateVersion!=null)==notice,
                "repeated checks on the same calendar day do not contact GitHub or replay the reminder");
            typeof(DesktopIsland).GetMethod("SetExpanded",members).Invoke(island,new object[]{true});
            var taskbar=(IslandTaskbarNotices)typeof(DesktopIsland).GetField("taskbarNotices",members).GetValue(island);
            taskbar.Record("启格",arrival.Value);
            taskbar.Record("Qige.exe",arrival.Value);
            Assert(taskbar.Merge(new List<IslandNotice>()).Count==0,"Qige taskbar flashes never produce generic alerts");
            var refresh=typeof(DesktopIsland).GetMethod("UpdateNotifications",members);
            var categories=Find<WrapPanel>(window,"NoticeCategories");
            var mail=new IslandNotice { Id=8, Source="邮件", Title="启格", Message="启格有更新", Created=arrival.Value.AddTicks(1) };
            var own=new IslandNotice { Id=9, Source="启格", Created=arrival.Value };
            var ownId=new IslandNotice { Id=10, Source="Windows 通知", AppId="Qige.Launcher", Created=arrival.Value };
            refresh.Invoke(island,new object[]{new List<IslandNotice>{mail,own,ownId}});
            window.UpdateLayout();
            Assert(list.Items.Count==2 && categories.Children.Count==1 && Find<FrameworkElement>(window,"NoticeFilters").IsVisible &&
                (string)((RadioButton)categories.Children[0]).ToolTip=="邮件","only external senders get categories alongside a genuine update");
            ((RadioButton)categories.Children[0]).IsChecked=true;
            Assert(list.Items.Count==1 && list.Items[0]==mail,"an app category excludes updates and keeps messages mentioning Qige");
            Find<RadioButton>(window,"AllNotices").IsChecked=true;
            window.UpdateLayout();
            Assert(list.Items.Count==2 && list.Items[0]==notice,"All pins the update above newer notifications");
            Render(window,"island-update-mixed");
            refresh.Invoke(island,new object[]{Enumerable.Range(1,25).Select(id=>new IslandNotice {
                Id=(uint)id, Source="邮件", Created=arrival.Value.AddTicks(id) }).ToList()});
            Assert(list.Items.Count>1 && list.Items[0]==notice,"the preview limit never displaces the update");
            var clear=Find<Button>(window,"ClearNotices");
            Click(clear);
            Assert(list.Items.Count==1 && list.Items[0]==notice && !clear.IsEnabled,"clear all only removes ordinary messages");
            window.UpdateLayout();
            var row=FindVisual<Button>(list,"OpenNotice");
            Assert(categories.Children.Count==0 && !Find<FrameworkElement>(window,"NoticeFilters").IsVisible &&
                FindVisual<Border>(list,"UpdateBubble").IsVisible && notice.IconRow==null && FindVisual<Image>(list,"NoticeIcon")==null && FindVisual<Border>(list,"NoticeFallback")==null &&
                FindVisual<TextBlock>(row,"NoticeHeading").Text=="启格有更新" &&
                FindVisual<TextBlock>(row,"NoticeSummary").Text=="v"+next.Version &&
                FindVisual<Button>(list,"BackgroundUpdate").IsVisible && notice.UpdateAction=="立即更新",
                "a standalone update has no source chip, icon or fallback and offers both update actions");
            Render(window,"island-update");
            WithDialog(launcher.Main,"启格设置",()=>Click(row),dialog=>{
                dialog.UpdateLayout();
                Assert(Find<RadioButton>(dialog,"AboutTab").IsChecked==true && Find<ScrollViewer>(dialog,"AboutPane").IsVisible &&
                    Find<FrameworkElement>(dialog,"AboutUpdateDot").IsVisible &&
                    Find<TextBlock>(dialog,"AboutLatestVersion").Text=="v"+next.Version &&
                    Find<TextBlock>(dialog,"AboutUpdateStatus").Text.Contains("1 KB") &&
                    !Find<Button>(dialog,"AboutUpdate").IsEnabled && Find<Button>(dialog,"AboutCancelUpdate").IsVisible &&
                    requested==next && downloads==1 && list.Items.Contains(notice),
                    "clicking the pinned update opens About and starts downloading the verified release automatically");
                Find<RadioButton>(dialog,"LibraryTab").IsChecked=true;
                Click(row);
                Assert(Find<RadioButton>(dialog,"AboutTab").IsChecked==true && downloads==1,
                    "another click returns to About in the existing settings window without starting a duplicate transfer");
                Click(Find<Button>(dialog,"AboutCancelUpdate"));
            });
        }
        using(var reopened=new Launcher(folder))
        {
            reopened.StartIsland();
            reopened.StartUpdateChecks(check);
            var reminder=(UpdateReminder)typeof(Launcher).GetField("updateReminder",members).GetValue(reopened);
            var island=(DesktopIsland)typeof(Launcher).GetField("island",members).GetValue(reopened);
            var window=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            await reminder.CheckNow();
            Assert(calls==3 && reminder.Latest.Version==next.Version && reminder.Arrival>arrival &&
                Find<ItemsControl>(window,"IslandNotices").Items.Cast<IslandNotice>().Count(item=>item.UpdateVersion!=null)==1,
                "a same-day restart checks again and shows exactly one fresh pinned update");
        }
        var local=DateTimeOffset.Now;
        int daily=0;
        var later=next;
        using(var reminder=new UpdateReminder(Path.Combine(root,"update-daily-"+Guid.NewGuid().ToString("N")),
            token=>{daily++;return Task.FromResult(later);},(release,time)=>{},()=>local))
        {
            reminder.SetEnabled(true);
            await reminder.CheckNow();
            var first=reminder.Arrival;
            local=local.AddDays(1);
            await reminder.CheckNow();
            Assert(daily==2 && reminder.Arrival==first,"the next calendar day checks once without reannouncing the same version");
            local=local.AddDays(1);
            later=AppUpdate.FromMetadata(new Version(65000,0,1),1024,new string('b',64));
            await reminder.CheckNow();
            Assert(daily==3 && reminder.Arrival==local && reminder.Latest.Version==later.Version,
                "a later version produces a fresh update reminder on the next daily check");
        }
    }

    static async Task CheckIslandReadNotices()
    {
        const BindingFlags members=BindingFlags.NonPublic|BindingFlags.Instance;
        var directory=Path.Combine(root,"notice-read-"+Guid.NewGuid().ToString("N"));
        var opened=new List<IslandNotice>();
        Task<IslandNoticeOpen> result=Task.FromResult(IslandNoticeOpen.Application);
        using(var island=new DesktopIsland(()=>{},(key,time)=>null,null,noticeDirectory:directory,
            openNotice:(notice,token)=>{opened.Add(notice);return result;}))
        {
            var prefs=Preferences.Default();
            prefs.IslandAlwaysVisible=true;
            island.Apply(prefs);
            var window=(Window)typeof(DesktopIsland).GetField("window",members).GetValue(island);
            var update=typeof(DesktopIsland).GetMethod("UpdateNotifications",members);
            Action<IslandNotice[]> refresh=items=>{update.Invoke(island,new object[]{items.ToList()});window.UpdateLayout();};
            var list=Find<ItemsControl>(window,"IslandNotices");
            var prompt=Find<Button>(window,"OpenIslandPrompt");
            var details=Find<StackPanel>(window,"IslandDetails");
            var now=DateTimeOffset.UtcNow.AddMilliseconds(10);
            var older=new IslandNotice{Id=801,Source="邮件",AppId="Test.Mail",Created=now};
            var latest=new IslandNotice{Id=802,Source="邮件",AppId="Test.Mail",Created=now.AddSeconds(1),Message="私密测试正文"};
            var site=new IslandNotice{Id=803,Source="网页",AppId="MSEdge.Profile.Default",Created=now.AddSeconds(2)};
            refresh(new[]{site,latest,older});
            var hit=window.InputHitTest(prompt.TranslatePoint(new Point(prompt.ActualWidth/2,prompt.ActualHeight/2),window)) as FrameworkElement;
            Assert(prompt.IsVisible && prompt.DataContext==latest && hit!=null && (hit==prompt || hit.TemplatedParent==prompt),
                "the visible flip prompt receives pointer input and targets the latest arrival in a batch");
            Click(prompt);
            Assert(opened.SequenceEqual(new[]{latest}) && !details.IsVisible && list.Items.Count==1 && list.Items[0]==older,
                "opening the flip prompt skips the newer browser toast and removes only the selected email");
            refresh(new[]{latest,older});
            var history=new IslandNoticeHistory(directory);
            Assert(list.Items.Count==1 && history.IsRead(latest) && !history.IsRead(older) &&
                !File.ReadAllText(Path.Combine(directory,"island-read.txt")).Contains(latest.Message),
                "Windows polling and restarting the island keep opened toasts hidden without storing their text");

            result=Task.FromResult(IslandNoticeOpen.ForegroundDenied);
            Click(Find<Button>(window,"IslandToggle"));
            window.UpdateLayout();
            Click(FindVisual<Button>(list,"OpenNotice"));
            Assert(details.IsVisible && opened.Last()==older && list.Items.Count==1 && Find<TextBlock>(window,"NoticeOpenStatus").Visibility==Visibility.Visible,
                "failed activation keeps the exact notification available for another attempt");

            var pending=new TaskCompletionSource<IslandNoticeOpen>();
            result=pending.Task;
            Click(Find<Button>(window,"IslandToggle"));
            window.UpdateLayout();
            Click(FindVisual<Button>(list,"OpenNotice"));
            var next=new IslandNotice{Id=latest.Id,Source=latest.Source,AppId=latest.AppId,Created=now.AddSeconds(2)};
            refresh(new[]{next,older});
            pending.SetResult(IslandNoticeOpen.Application);
            await Task.Yield();
            Assert(list.Items.Count==1 && list.Items[0]==next && prompt.DataContext==next && !history.IsRead(next),
                "a delayed row activation leaves a newer toast with a reused ID intact");

            var source=new IslandNotice{Id=9,Source="微信",TaskbarSourceKey="taskbar:微信",Created=now,TargetWindow=new IntPtr(1),
                TargetExecutable=Assembly.GetExecutingAssembly().Location};
            var first=source.WithConversation(10,new IslandConversation("甲","1","row1"),now);
            var second=source.WithConversation(11,new IslandConversation("乙","2","row2"),now);
            refresh(new[]{first,second});
            Click(Find<Button>(window,"IslandToggle"));
            window.UpdateLayout();
            Assert(first.IconRow!=null && first.IconRow==second.IconRow && !Find<FrameworkElement>(window,"NoticeFilters").IsVisible &&
                FindVisual<FrameworkElement>(list,"NoticeChevron").IsVisible,
                "two conversations share one local application icon and a single source needs no filter bar");
            result=Task.FromResult(IslandNoticeOpen.TrayRequired);
            Click(FindVisual<Button>(list,"OpenNotice"));
            Assert(list.Items.Count==2 && list.Items[0]==first && Find<TextBlock>(window,"NoticeOpenStatus").Text.Contains("系统托盘"),
                "a failed WeChat wake keeps the reminder unread and shows the tray recovery action");
            result=Task.FromResult(IslandNoticeOpen.Conversation);
            Click(Find<Button>(window,"IslandToggle"));
            window.UpdateLayout();
            Click(FindVisual<Button>(list,"OpenNotice"));
            refresh(new[]{first.WithToastSource(older),second});
            Assert(opened.Last()==first && list.Items.Count==1 && list.Items[0]==second,
                "opening one conversation does not remove sibling reminders even when their time and app match");
            result=Task.FromResult(IslandNoticeOpen.Application);
            Click(prompt);
            refresh(new[]{first,second});
            Assert(opened.Last()==second && list.Items.Count==0 && !prompt.IsVisible &&
                !Find<Button>(window,"ClearNotices").IsEnabled && !Find<FrameworkElement>(window,"NotificationDot").IsVisible &&
                !Find<FrameworkElement>(window,"NoticeFilters").IsVisible,
                "the final app jump clears the last row, prompt, badge and empty filters together");
        }
    }

    static void CheckIslandBrowserNotices()
    {
        foreach(var id in new[]{"Chrome", "chrome.Profile.Main", "MSEdge._crx_example", "Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MicrosoftEdge",
            "FirefoxToast-308046B0AF4A39CB", "FirefoxPortableToast-BC7263892AF97FE2", @"C:\Apps\Brave\brave.exe"})
            Assert(IslandBrowserSource.Matches(new IslandNotice{Source="网页通知",AppId=id}),
                "the browser app ID identifies a site notification from "+id);
        Assert(IslandBrowserSource.Matches(new IslandNotice{Source="Google Chrome"}) &&
            IslandBrowserSource.Matches(new IslandNotice{Source="Microsoft Edge"}) &&
            IslandBrowserSource.Matches(new IslandNotice{Source="Mozilla Firefox"}) &&
            IslandBrowserSource.Matches(new IslandNotice{Source="网页",TargetProcessName="QQBrowser"}),
            "browser display names and a browser process are recognized without an app ID");
        Assert(!IslandBrowserSource.Matches(new IslandNotice{Source="微信",Title="Chrome",Message="Microsoft Edge 浏览器"}) &&
            !IslandBrowserSource.Matches(new IslandNotice{Source="Microsoft Edge WebView2",TargetProcessName="msedgewebview2"}) &&
            !IslandBrowserSource.Matches(new IslandNotice{Source="Chrome Remote Desktop",AppId="ChromeRemoteDesktop"}) &&
            !IslandBrowserSource.Matches(new IslandNotice{Source="Codex",AppId="OpenAI.Codex_123!App"}),
            "message content, embedded web views and similar app names do not mute unrelated software");

        var alerts=new IslandTaskbarNotices();
        int changed=0,received=0;
        alerts.Changed+=()=>changed++;
        alerts.Received+=notice=>received++;
        foreach(var app in new[]{"chrome","msedge.exe","FIREFOX","360se","QQ浏览器","搜狗高速浏览器","Brave","Opera","Vivaldi"})
            alerts.Record(app,DateTimeOffset.Now);
        Assert(changed==0 && received==0 && alerts.Merge(new List<IslandNotice>()).Count==0,
            "browser taskbar flashes never enter the notification cache or trigger an update");
    }

    static void CheckDesktopMessages()
    {
        Assert(MessageReminders.AppName(@"D:\Tencent\Weixin.exe")=="微信" &&
            MessageReminders.AppName("QQNT")=="QQ" && MessageReminders.AppName("WeCom")=="企业微信" &&
            MessageReminders.AppName("chrome")==null && MessageReminders.AppName("explorer")==null,
            "message reminders normalize chat apps and exclude unrelated software");
        var prefs=Preferences.Default();
        Assert(!prefs.DisableMessageReminders,"desktop message reminders are independent and enabled by default");
        prefs.TopBarItems=TopBarItem.None;
        var bar=new TopBarView();
        bar.Configure(prefs);
        var stack=new StackPanel();
        var artwork=new Grid();
        var image=new Image { Width=40,Height=40 };
        artwork.Children.Add(image);
        var start=DateTimeOffset.Now;
        var notice=new IslandNotice { Source="微信",Title="private sender",Message="private text",Created=start };
        int opened=0;
        var hint=new MessageHint("微信",notice,item=>opened++);
        hint.Display(image,true,bar,stack,start);
        Assert(!SystemParameters.ClientAreaAnimation || (image.RenderTransform is TranslateTransform &&
            image.RenderTransform.HasAnimatedProperties),"a visible Dock icon bounces on the first message");
        Assert(artwork.Children.Count==2 && stack.Children.Count==0 && bar.Reminders.Children.Count==0,
            "visible Dock gets one unread badge without a duplicate edge card");
        hint.Display(image,false,bar,stack,start.AddSeconds(1));
        Assert(stack.Children.Count==1 && bar.Reminders.Children.Count==0,"an obscured Dock uses a single edge card");
        hint.Receive(new IslandNotice { Source="微信",Created=start.AddSeconds(3) });
        hint.Display(image,false,bar,stack,start.AddMilliseconds(3999));
        Assert(stack.Children.Count==1 && bar.Reminders.Children.Count==0,"a burst does not shorten the four-second preview");
        hint.Display(image,false,bar,stack,start.AddSeconds(4));
        var button=bar.Reminders.Children.OfType<Button>().Single();
        Assert(stack.Children.Count==0 && bar.Status.Visibility==Visibility.Collapsed && bar.Reminders.Visibility==Visibility.Visible &&
            (!SystemParameters.ClientAreaAnimation || button.HasAnimatedProperties),
            "after four seconds an animated app icon appears even with all top bar status items disabled");
        hint.Display(image,false,bar,stack,start.AddMinutes(12));
        Assert(bar.Reminders.Children.Count==1 && bar.Reminders.Children[0]==button,
            "unread app stays in the bar without duplicate buttons");
        prefs.TopBarItems=TopBarItem.Default;
        bar.SetTime(new DateTime(2026,12,29,16,35,0));
        foreach(TopBarClockPosition position in Enum.GetValues(typeof(TopBarClockPosition)))
        {
            prefs.TopBarClock=position;
            bar.Configure(prefs);
            bar.Root.Measure(new Size(1000,34));
            bar.Root.Arrange(new Rect(0,0,1000,34));
            bar.Root.UpdateLayout();
            double end=position==TopBarClockPosition.Right ? Canvas.GetLeft(bar.Clock) : Canvas.GetLeft(bar.Input);
            Assert(bar.Reminders.Parent==bar.Root && bar.Reminders.IsHitTestVisible && bar.Reminders.ActualWidth>0 &&
                Math.Abs(Canvas.GetLeft(bar.Reminders)+bar.Reminders.ActualWidth-end)<1,
                "notification icons occupy the right clock slot or precede a right-aligned clock at "+position);
        }
        prefs.TopBarItems=TopBarItem.None;
        Click(button);
        Assert(opened==1,"top bar reminder routes the click to its app");
        prefs.TopBarEdge=AppBarEdge.Right;
        bar.Configure(prefs);
        Assert(bar.Reminders.Orientation==Orientation.Vertical,"reminders follow the vertical bar");
        hint.Display(image,false,null,stack,start.AddMinutes(13));
        Assert(stack.Children.Count==1 && bar.Reminders.Children.Count==0 && bar.Status.Visibility==Visibility.Collapsed,
            "turning off the bar transfers the reminder to the edge");
        hint.Hide();
        Assert(stack.Children.Count==0 && artwork.Children.Count==1,"clearing removes the Dock badge and the edge card");
    }

    static void CheckIslandTaskbarNotices()
    {
        var history = new IslandNoticeHistory(null);
        var alerts = new IslandTaskbarNotices(history.IsRead);
        var now = DateTimeOffset.Now;
        var windows = new List<IslandNotice>();
        int changes=0;
        alerts.Changed += () => changes++;
        alerts.Record("Weixin",now);
        alerts.Record("WeChat",now.AddSeconds(1));
        alerts.Record("DingTalk",now.AddSeconds(2));
        alerts.Record("Another Messenger",now.AddSeconds(3));
        var snapshot=alerts.Merge(windows);
        Assert(changes==3 && snapshot.Select(item=>item.Source).SequenceEqual(new[]{"Another Messenger","钉钉","微信"}),
            "taskbar hints use dynamic application categories and debounce successive flashes");

        var hint=snapshot.Single(item=>item.Source=="微信");
        var toast=new IslandNotice { Id=hint.Id, Source="WeChat", AppId="Tencent.WeChat", Title="测试消息", Created=now.AddMinutes(-1) };
        windows.Add(toast);
        var grouped=alerts.Merge(windows).First(item=>item.TaskbarSourceKey==hint.TaskbarSourceKey);
        Assert(grouped.SourceKey==toast.SourceKey && grouped.NoticeKey!=toast.NoticeKey &&
            alerts.Merge(new List<IslandNotice>()).Any(item=>item.SourceKey==toast.SourceKey),
            "a matching toast groups the taskbar hint without colliding with or forgetting the original sender");

        var preferences=Preferences.Default();
        preferences.ClearIslandNotices(hint.SourceKey,now.UtcDateTime.Ticks);
        Assert(grouped.Created.UtcDateTime.Ticks<=preferences.IslandNoticeCutoff(grouped),
            "cleared taskbar notices stay cleared when the matching Windows sender becomes known");
        toast.Created=now.AddSeconds(4);
        Assert(alerts.Merge(windows).Count==3 && !alerts.Merge(new List<IslandNotice>()).Any(item=>item.Source=="WeChat"),
            "a matching Windows toast replaces its taskbar hint without replaying it when the toast disappears");

        var debounce=alerts.Merge(windows).Single(item=>item.Source=="钉钉");
        preferences.ClearIslandNotices(debounce.SourceKey,now.AddSeconds(3).UtcDateTime.Ticks);
        alerts.Record("DingTalk",now.AddSeconds(8));
        var fresh=alerts.Merge(windows).Single(item=>item.Source=="钉钉");
        Assert(fresh.NoticeKey!=debounce.NoticeKey && fresh.Created.UtcDateTime.Ticks>preferences.IslandNoticeCutoff(fresh),
            "new taskbar reminders are visible after clearing that source");

        var chat = IslandConversation.FromRow("测试联系人 已置顶 [3条] 消息预览","row/3");
        var group = IslandConversation.FromRow("测试群聊 [99+条] 消息预览","row/8");
        Assert(chat.Name=="测试联系人" && chat.Count=="3" && group.Count=="99+" &&
            IslandConversation.FromRow("测试联系人 18:03 消息预览","row/3")==null,
            "conversation summaries use explicit unread badges and omit chat previews");
        alerts.Record("Weixin",now.AddSeconds(14));
        var chatArrival=alerts.Merge(new List<IslandNotice>()).Single(item=>item.Source=="微信");
        alerts.SetConversations(chatArrival,new List<IslandConversation>{chat,group});
        var summarized=alerts.Merge(new List<IslandNotice>()).Where(item=>item.Source=="微信").ToArray();
        Assert(summarized.Length==2 && summarized[0].Heading=="测试联系人" && summarized[0].Summary=="微信 · 3 条新消息" &&
            String.IsNullOrEmpty(summarized[0].Message) && summarized[1].Summary=="微信 · 99+ 条新消息",
            "the notice feed lists exact conversation unread counts by sender without adding a generic duplicate");
        alerts.Record("Weixin",now.AddSeconds(20));
        Assert(alerts.Merge(new List<IslandNotice>()).Any(item=>item.NoticeKey==summarized[0].NoticeKey),
            "another application flash does not make unchanged conversation counts new again");
        history.MarkRead(summarized[0],summarized);
        IslandNotice nextFlash=null;
        alerts.Received+=item=>nextFlash=item;
        alerts.Record("Weixin",now.AddSeconds(25));
        alerts.SetConversations(nextFlash,new List<IslandConversation>{chat,group});
        var refreshed=alerts.Merge(new List<IslandNotice>()).Where(item=>item.Source=="微信").ToArray();
        Assert(refreshed.Length==2 && !history.IsRead(refreshed[0]) && refreshed[0].Created==nextFlash.Created &&
            refreshed[1].NoticeKey==summarized[1].NoticeKey,
            "a new message with the same badge count reopens only the previously read conversation");
    }

    static async Task CheckTrayActivation()
    {
        // A tray flash can refer to a hidden callback window, separate from the
        // interactive window the application shows in response to its URI.
        var callback=new Window { ShowInTaskbar=false };
        var editor=new TextBox();
        var action=new Button { Content="查看" };
        var panel=new StackPanel();
        panel.Children.Add(action);
        panel.Children.Add(editor);
        var main=new Window { Content=panel, Width=220,Height=120,Left=-4100,Top=60,
            WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false };
        var clicked=false;
        action.Click+=(s,e)=>{clicked=true;editor.Focus();};
        try
        {
            using(var process=Process.GetCurrentProcess())
            {
                var notice=new IslandNotice { TargetWindow=new WindowInteropHelper(callback).EnsureHandle(),
                    TargetProcess=(uint)process.Id,TargetProcessName=process.ProcessName,TargetProcessStarted=process.StartTime };
                var handle=new WindowInteropHelper(main).EnsureHandle();
                Assert(IslandNoticeActions.NeedsWeChatWake(notice.TargetWindow) &&
                    IslandNoticeActions.RestoreWeChat(notice,()=>false,()=>handle)==IslandNoticeOpen.TrayRequired && !callback.IsVisible,
                    "a missing tray protocol never forces a hidden callback window on screen");
                // Model the foreground handoff without requiring Windows to let an
                // off-screen test take focus from whichever program the user is in.
                int polls=0;
                var ready=await Task.Run(()=>IslandNoticeActions.RestoreWeChat(notice,()=>{
                    main.Dispatcher.Invoke(()=>{main.Show();main.Activate();editor.Focus();});
                    return true;
                },()=>++polls==1 ? notice.TargetWindow : handle));
                Assert(ready==IslandNoticeOpen.Application && !callback.IsVisible && !IslandNoticeActions.NeedsWeChatWake(handle) &&
                    polls>=3 && editor.IsKeyboardFocused,
                    "tray activation waits for the original process to present a responsive, focused main window");
                Click(action);
                PostMessage(handle,0x0102,new IntPtr('7'),IntPtr.Zero);
                await main.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                Assert(clicked && editor.Text=="7","the restored fixture handles button clicks and keyboard input");
                main.WindowState=WindowState.Minimized;
                Assert(IslandNoticeActions.NeedsWeChatWake(handle),"a minimized chat must be restored before accessing its conversations");
            }
        }
        finally {main.Close();callback.Close();}
    }

    static async Task CheckIslandNoticeOpen()
    {
        var target=new Window { Title="通知打开验证", Width=200, Height=80, Left=-4100, Top=50,
            WindowStartupLocation=WindowStartupLocation.Manual, ShowActivated=false, ShowInTaskbar=false };
        var first=new ChatFixtureButton { Content="测试联系人 [3条] 示例" };
        var second=new ChatFixtureButton { Content="另一位联系人 [1条] 示例" };
        var panel=new StackPanel();
        panel.Children.Add(first);
        panel.Children.Add(second);
        target.Content=panel;
        int opened=0;
        first.Click+=(sender,args)=>opened++;
        second.Click+=(sender,args)=>opened+=10;
        target.Show();
        try
        {
            using(var process=Process.GetCurrentProcess())
            {
                var notice=new IslandNotice
                {
                    Source="通知打开验证", TargetWindow=new WindowInteropHelper(target).Handle,
                    TargetProcess=(uint)process.Id, TargetProcessName=process.ProcessName, TargetProcessStarted=process.StartTime
                };
                var native = await Task.Run(()=>IslandNoticeActions.Open(notice));
                Assert(notice.CanOpen && (native==IslandNoticeOpen.Application || native==IslandNoticeOpen.ForegroundDenied),
                    "clicking a taskbar reminder requests its exact window and respects the system foreground lock");
                notice.Conversation=await Task.Run(()=>{
                    var window=AutomationElement.FromHandle(notice.TargetWindow);
                    var row=window.FindFirst(TreeScope.Descendants,new PropertyCondition(
                        AutomationElement.NameProperty,"测试联系人 [3条] 示例"));
                    return IslandConversation.FromRow(row.Current.Name,String.Join("/",row.GetRuntimeId()));
                });
                Assert(await Task.Run(()=>IslandNoticeActions.OpenWeChatConversation(notice,()=>true)), "a conversation reminder resolves and invokes its one matching accessibility row");
                for (int attempt=0; opened==0 && attempt<50; attempt++) await Task.Delay(20);
                Assert(opened==1,"conversation activation opened only the selected fixture chat");
                second.Content=first.Content;
                Assert(!await Task.Run(()=>IslandNoticeActions.OpenWeChatConversation(notice,()=>true)) && opened==1,
                    "conversation activation leaves same-name chats untouched when the result is ambiguous");
                var prompt = new Window { Owner=target, Content=new TextBox(), Width=160, Height=80, Left=-4100, Top=50,
                    WindowStartupLocation=WindowStartupLocation.Manual, ShowInTaskbar=false };
                prompt.Show();
                var promptHandle = new WindowInteropHelper(prompt).Handle;
                EnableWindow(notice.TargetWindow,false);
                try
                {
                    var modal = (await IslandNoticeWorker.Run(notice,true,CancellationToken.None)).Opened;
                    Assert(IslandNoticeActions.InputWindow(notice)==promptHandle &&
                        (modal==IslandNoticeOpen.ForegroundDenied || modal==IslandNoticeOpen.Application && GetForegroundWindow()==promptHandle),
                        "a notification selects the enabled dialog of a disabled owner and honors focus restrictions");
                }
                finally { EnableWindow(notice.TargetWindow,true); prompt.Close(); }

                string marker = Path.Combine(root,"stalled-notice-worker.pid");
                Environment.SetEnvironmentVariable("QIGE_TEST_STALLED_NOTICE",marker);
                try
                {
                    var slow = IslandNoticeWorker.Run(notice,true,CancellationToken.None);
                    await Task.Delay(150);
                    Assert(!slow.IsCompleted && target.Dispatcher.CheckAccess(),"the UI can process input while a notification worker is stalled");
                    Assert((await slow).Opened == IslandNoticeOpen.TimedOut && File.Exists(marker),"a stalled notification worker times out");
                    int pid = Int32.Parse(File.ReadAllText(marker));
                    bool stopped;
                    try { using(var child=Process.GetProcessById(pid)) stopped=child.WaitForExit(1000); }
                    catch (ArgumentException) { stopped=true; }
                    Assert(stopped,"timed-out automation cannot keep running or steal focus later");
                }
                finally { Environment.SetEnvironmentVariable("QIGE_TEST_STALLED_NOTICE",null); }
                var next = (await IslandNoticeWorker.Run(notice,true,CancellationToken.None)).Opened;
                Assert(next==IslandNoticeOpen.Application || next==IslandNoticeOpen.ForegroundDenied,
                    "the next notification can activate its target after a stalled application");
                notice.TargetProcessStarted=notice.TargetProcessStarted.AddSeconds(-1);
                Assert(await Task.Run(()=>IslandNoticeActions.Open(notice))==IslandNoticeOpen.Unavailable,
                    "notification activation rejects a stale app window identity");
            }
        }
        finally { target.Close(); }
    }

    [DllImport("user32.dll")] static extern bool EnableWindow(IntPtr window,bool enable);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    private sealed class ChatFixtureButton : Button
    {
        protected override AutomationPeer OnCreateAutomationPeer() { return new ChatFixturePeer(this); }
    }

    private sealed class ChatFixturePeer : ButtonAutomationPeer
    {
        internal ChatFixturePeer(Button owner) : base(owner) { }
        protected override string GetClassNameCore() { return "mmui::ChatSessionCell"; }
    }

    static void CheckIsland()
    {
        bool openedSettings=false;
        var musicActions=new List<MusicWindowAction>();
        int nextTracks=0,previousTracks=0,pauses=0;
        var musicTrack=new IslandTrack { Title="海边的早晨",Artist="测试歌手",Playing=true,
            Previous=()=>{previousTracks++;return Task.FromResult(true);},
            Next=()=>{nextTracks++;return Task.FromResult(true);} };
        musicTrack.PlayPause=()=>{pauses++;musicTrack.Playing=false;return Task.FromResult(true);};
        var store=new LibraryStore(Path.Combine(root,"island-"+Guid.NewGuid().ToString("N")));
        var data=store.Load();
        var settings=data.Settings;
        var arrival=DateTimeOffset.UtcNow.AddSeconds(-5);
        settings.IslandAlwaysVisible=true;
        settings.IslandCodexClearedThroughUtcTicks=arrival.AddSeconds(-1).Ticks;
        using(var island=new DesktopIsland(()=>openedSettings=true,(channel,cutoff)=>{
            settings.ClearIslandNotices(channel,cutoff);
            store.Save(data);
            return store.Load().Settings;
        },action=>{musicActions.Add(action);return Task.FromResult<string>(null);},key=>Task.FromResult(musicTrack)))
        {
            island.Apply(settings);
            var window=(Window)typeof(DesktopIsland).GetField("window",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(island);
            window.UpdateLayout();
            var workArea=SystemParameters.WorkArea;
            Assert(window.IsVisible && window.Topmost && !window.ShowActivated && !window.ShowInTaskbar &&
                Math.Abs(window.Left+window.ActualWidth/2-(workArea.Left+workArea.Width/2))<2 && Math.Abs(window.Top-workArea.Top-8)<1,
                "always-visible mode uses a non-activating window at the primary top center");
            Assert(Find<TextBlock>(window,"IslandClock").Text.StartsWith(DateTime.Now.ToString("yyyy年M月d日")),
                "desktop island clock includes year, month and day");
            var shell=Find<Border>(window,"IslandSurface");
            Assert(Math.Abs(window.ActualWidth-260)<2 && Math.Abs(window.ActualHeight-48)<2 &&
                shell.CornerRadius==new CornerRadius(24) && !Find<Button>(window,"OpenPhone").IsVisible,
                "the idle clock uses a fully rounded capsule with the phone shortcut tucked away");
            Render(window,"island-capsule");
            var update=typeof(DesktopIsland).GetMethod("UpdateNotifications",BindingFlags.NonPublic|BindingFlags.Instance);
            const BindingFlags privateInstance=BindingFlags.NonPublic|BindingFlags.Instance;
            var reminder=new IslandNotice { Id=141,Source="微信",TargetWindow=new IntPtr(1),Created=DateTimeOffset.UtcNow.AddMinutes(-2) };
            typeof(DesktopIsland).GetMethod("ReadConversations",privateInstance).Invoke(island,new object[]{reminder});
            Assert(typeof(DesktopIsland).GetField("chatRead",privateInstance).GetValue(island)==null &&
                ReferenceEquals(typeof(DesktopIsland).GetField("pendingChatAlert",privateInstance).GetValue(island),reminder),
                "a collapsed island records an arrival without contacting the sender's UI");
            update.Invoke(island,new object[]{new List<IslandNotice>{reminder}});
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            window.UpdateLayout();
            var noticeButton=FindVisual<Button>(Find<ItemsControl>(window,"IslandNotices"),"OpenNotice");
            Click(noticeButton);
            Assert(Find<StackPanel>(window,"IslandDetails").IsVisible,
                "clicking a reminder keeps the island open while the sender responds");
            EscapeIsland(window);
            update.Invoke(island,new object[]{new List<IslandNotice>()});
            var categories=Find<WrapPanel>(window,"NoticeCategories");
            var filters=Find<FrameworkElement>(window,"NoticeFilters");
            Assert(categories.Children.Count==0 && filters.Visibility==Visibility.Collapsed,"an empty notification feed has no category chips");
            var browser=new IslandNotice { Id=70, Source="网页推送", AppId="Chrome.Profile.Main", Created=DateTimeOffset.UtcNow.AddSeconds(1) };
            var dot=Find<FrameworkElement>(window,"NotificationDot");
            update.Invoke(island,new object[]{new List<IslandNotice>{browser}});
            Assert(!dot.IsVisible && !Find<TextBlock>(window,"IslandNoticePrompt").IsVisible &&
                Find<ItemsControl>(window,"IslandNotices").Items.Count==0 && categories.Children.Count==0 &&
                !Find<Button>(window,"ClearNotices").IsEnabled,
                "browser-only traffic leaves the clock, badge, categories and notification list empty");
            var calendar=new IslandNotice { Id=7, Source="Calendar", AppId="Calendar.Profile.Main", Title="日程提醒", Message="仅用于验证灵动岛", Created=arrival };
            var codex=new IslandNotice { Id=8, Source="Codex", AppId="OpenAI.Codex_2p2nqsd0c76g0!App", Title="任务完成", Message="用于验证独立清除", Created=arrival };
            var oldCodex=new IslandNotice { Id=6, Source="ChatGPT", AppId=codex.AppId, Title="已清除的旧通知", Created=arrival.AddSeconds(-2) };
            var outlook=new IslandNotice { Id=9, Source="Outlook", Title="新邮件", Message="用于验证动态分类", Created=DateTimeOffset.UtcNow };
            update.Invoke(island,new object[]{new List<IslandNotice>{browser,outlook,calendar,codex,oldCodex}});
            Assert(dot.IsVisible,"new Windows notification produces a red dot in the collapsed island");
            Assert(Find<TextBlock>(window,"IslandNoticePrompt").Text=="叮……收到新通知啦" &&
                Find<Button>(window,"OpenIslandPrompt").DataContext==outlook,
                "a newer browser toast does not change the greeting count or redirect the prompt from the real message");
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            window.UpdateLayout();
            Assert(Find<StackPanel>(window,"IslandDetails").IsVisible && !dot.IsVisible &&
                Find<ItemsControl>(window,"IslandNotices").Items.Count==3 && Find<TextBlock>(window,"WeatherLine").Text.Contains("城市"),
                "hover opens notification details and weather and acknowledges the red dot");
            Assert(filters.IsVisible && categories.Children.Cast<RadioButton>().Select(button=>(string)button.ToolTip)
                .SequenceEqual(new[]{"Calendar","Codex","Outlook"}),"notification categories exclude browsers and still include senders without an app ID");
            var musicIcon=Find<Button>(window,"IslandMusic");
            var musicBar=(ScaleTransform)Find<Border>(window,"MusicBarCenter").RenderTransform;
            Assert(musicIcon.Content is Grid && (string)musicIcon.ToolTip=="展开音乐卡片" &&
                window.FindName("WeatherSettings")==null && Find<Button>(window,"SystemNotifications").Content is Viewbox &&
                musicBar.HasAnimatedProperties==SystemParameters.ClientAreaAnimation,
                "island actions use labeled icons and the music animation respects system preferences");
            Render(window,"desktop-island");
            var dayLabel=Find<TextBlock>(window,"IslandDate");
            var weatherLabel=Find<TextBlock>(window,"WeatherLine");
            Assert(Math.Abs(dayLabel.TranslatePoint(new Point(0,dayLabel.ActualHeight/2),window).Y-
                weatherLabel.TranslatePoint(new Point(0,weatherLabel.ActualHeight/2),window).Y)<2 &&
                dayLabel.TranslatePoint(new Point(dayLabel.ActualWidth,0),window).X<weatherLabel.TranslatePoint(new Point(),window).X,
                "the unconfigured weather hint shares a line with the weekday without overlapping it");
            var notices=Find<ItemsControl>(window,"IslandNotices");
            var noticeCount=Find<TextBlock>(window,"NoticeCount");
            Assert(noticeCount.Text=="3" && noticeCount.IsVisible &&
                !FindVisual<Border>(notices.ItemContainerGenerator.ContainerFromIndex(0),"NoticeRule").IsVisible &&
                FindVisual<Border>(notices.ItemContainerGenerator.ContainerFromIndex(1),"NoticeRule").IsVisible,
                "the grouped notification list counts current items and separates adjacent rows only");
            Assert(FindVisual<TextBlock>(notices,"NoticeHeading").Text=="新邮件" &&
                FindVisual<TextBlock>(notices,"NoticeSummary").Text=="Outlook · 用于验证动态分类" &&
                FindVisual<Border>(notices,"NoticeFallback").IsVisible && outlook.Initial=="O" &&
                !FindVisual<FrameworkElement>(notices,"NoticeChevron").IsVisible &&
                calendar.IconRow.Entry.Target==AppEntry.ShellPrefix+calendar.AppId,
                "toast cards show title, source and body, fall back to an initial and omit an unavailable action");
            var clear=Find<Button>(window,"ClearNotices");
            var calendarFilter=categories.Children.Cast<RadioButton>().Single(button=>(string)button.ToolTip=="Calendar");
            calendarFilter.IsChecked=true;
            update.Invoke(island,new object[]{new List<IslandNotice>{browser,outlook,calendar,codex,oldCodex}});
            window.UpdateLayout();
            Assert(noticeCount.Text=="1" && !FindVisual<Border>(notices,"NoticeRule").IsVisible,
                "a filtered single notification has an updated count and no divider");
            Render(window,"island-filtered");
            Assert(notices.Items.Count==1 && notices.Items[0]==calendar && clear.IsEnabled && calendarFilter.IsChecked==true &&
                categories.Children.Contains(calendarFilter),"refresh preserves the selected source and offers its own clear action");
            Click(clear);
            island.Apply(store.Load().Settings);
            var renamedCalendar=new IslandNotice { Id=calendar.Id, Source="My Calendar", AppId="calendar.profile.main", Created=arrival };
            update.Invoke(island,new object[]{new List<IslandNotice>{outlook,renamedCalendar,codex,oldCodex}});
            Assert(notices.Items.Cast<IslandNotice>().SequenceEqual(new[]{outlook,codex}) && Find<RadioButton>(window,"AllNotices").IsChecked==true &&
                categories.Children.Count==2 && store.Load().Settings.IslandSourceClearedThroughUtcTicks.ContainsKey(calendar.SourceKey),
                "per-source clears survive a restart and sender rename, hide empty categories, and preserve other sources");
            Click(clear);
            update.Invoke(island,new object[]{new List<IslandNotice>{outlook,renamedCalendar,codex,oldCodex}});
            Assert(notices.Items.Count==0 && !filters.IsVisible && !clear.IsEnabled,"one-click clear suppresses older items from all sources");
            window.UpdateLayout();
            Assert(!noticeCount.IsVisible && !Find<Border>(window,"NoticeListSurface").IsVisible,
                "clearing all notices removes the count and empty list background");
            Render(window,"island-empty");
            settings.IslandAlwaysVisible=false;
            island.Apply(settings);
            window.UpdateLayout();
            Assert(Find<FrameworkElement>(window,"IslandEdge").IsVisible && !Find<Button>(window,"IslandToggle").IsVisible &&
                Math.Abs(window.Top)<1 && window.ActualHeight<12 && !musicBar.HasAnimatedProperties,
                "disabling always visible tucks the island and stops hidden music animation");
            Assert(Math.Abs(window.ActualHeight-6)<1 && Math.Abs(window.ActualWidth-260)<2 && !shell.IsVisible,
                "only the six pixel lower arc remains at the edge");
            Render(window,"island-tucked");
            var fresh=new IslandNotice { Id=10, Source="Docker Desktop", AppId="DockerDesktop", Title="新消息", Message="", Created=DateTimeOffset.Now.AddSeconds(2) };
            var edgeToast=new IslandNotice { Id=71, Source="Microsoft Edge", Created=fresh.Created.AddSeconds(1) };
            update.Invoke(island,new object[]{new List<IslandNotice>{edgeToast}});
            Assert(!Find<FrameworkElement>(window,"EdgeNotificationDot").IsVisible && notices.Items.Count==0,
                "a browser toast cannot light the tucked edge indicator");
            update.Invoke(island,new object[]{new List<IslandNotice>{edgeToast,fresh,renamedCalendar,codex}});
            Assert(Find<FrameworkElement>(window,"EdgeNotificationDot").IsVisible && !Find<TextBlock>(window,"IslandNoticePrompt").IsVisible,
                "new notifications still show a dot on the tucked island without revealing the clock prompt");
            Render(window,"island-tucked-unread");
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            Assert(Find<StackPanel>(window,"IslandDetails").IsVisible && notices.Items.Count==1 && notices.Items[0]==fresh &&
                categories.Children.Count==1 && (string)((RadioButton)categories.Children[0]).ToolTip=="Docker Desktop",
                "screen-edge hover reveals newly arrived notifications and their new category after a global clear");
            window.UpdateLayout();
            Assert(shell.CornerRadius==new CornerRadius(0,0,28,28) && shell.Margin.Left>0 && shell.Margin.Left==shell.Margin.Right &&
                Find<Button>(window,"OpenPhone").IsVisible && Math.Abs(window.Top)<1,
                "edge expansion has two shoulders, rounded lower corners and a visible phone shortcut");
            Render(window,"island-attached");
            var taskbar = new IslandTaskbarNotices();
            taskbar.Record("Weixin",fresh.Created.AddSeconds(2));
            taskbar.Record("DingTalk",fresh.Created.AddSeconds(1));
            var weChat=taskbar.Merge(new List<IslandNotice>()).First();
            taskbar.SetConversations(weChat,new List<IslandConversation>{IslandConversation.FromRow("测试联系人 [3条]","preview-row")});
            update.Invoke(island,new object[]{taskbar.Merge(new List<IslandNotice>{fresh})});
            window.UpdateLayout();
            var headings = new[]{"测试联系人","钉钉","Docker Desktop"};
            var summaries=new[]{"微信 · 3 条新消息","有新消息，请在应用中查看",fresh.Title};
            for(int index=0;index<headings.Length;index++)
            {
                var row = notices.ItemContainerGenerator.ContainerFromIndex(index);
                var heading = FindVisual<TextBlock>(row,"NoticeHeading");
                var summary = FindVisual<TextBlock>(row,"NoticeSummary");
                Assert(heading.Text==headings[index] && summary.IsVisible && summary.Text==summaries[index] &&
                    FindVisual<TextBlock>(row,"NoticeTime").Text==((IslandNotice)notices.Items[index]).TimeLabel,
                    "notification shows the source, details and timestamp for "+headings[index]);
            }
            Render(window,"island-notification-sources");
            var longToast=new IslandNotice { Id=15,Source="邮件",Title=new String('长',48),Message=new String('文',100),Created=fresh.Created };
            update.Invoke(island,new object[]{new List<IslandNotice>{longToast,fresh}});
            window.UpdateLayout();
            var preview=FindVisual<TextBlock>(notices,"NoticeSummary");
            var firstTime=FindVisual<TextBlock>(notices,"NoticeTime");
            var secondTime=FindVisual<TextBlock>(notices.ItemContainerGenerator.ContainerFromIndex(1),"NoticeTime");
            Assert(preview.ActualHeight>=preview.LineHeight*2 && preview.ActualHeight<preview.LineHeight*3 &&
                Math.Abs(firstTime.TranslatePoint(new Point(firstTime.ActualWidth,0),notices).X-
                    secondTime.TranslatePoint(new Point(secondTime.ActualWidth,0),notices).X)<1,
                "long summaries fit two lines and time stays aligned with or without a launch arrow");
            Render(window,"island-long");
            var many=Enumerable.Range(1,20).Select(i=>new IslandNotice { Id=(uint)(150+i), Source="邮件",
                Title="通知 "+i,Message="用于检查滚动和筛选",Created=fresh.Created }).ToList();
            many.Add(fresh);
            update.Invoke(island,new object[]{many});
            window.UpdateLayout();
            var noticeScroll=Find<ScrollViewer>(window,"NoticeScroll");
            noticeScroll.ScrollToEnd();
            window.UpdateLayout();
            Assert(noticeCount.Text=="21" && noticeCount.ToolTip!=null && notices.Items.Count==16 && noticeScroll.VerticalOffset>0,
                "the notification total includes items beyond the sixteen visible previews");
            Render(window,"island-scroll");
            categories.Children.Cast<RadioButton>().Single(button=>(string)button.ToolTip==fresh.Source).IsChecked=true;
            window.UpdateLayout();
            Assert(noticeScroll.VerticalOffset==0 && noticeCount.Text=="1","changing source returns to the first matching message");
            update.Invoke(island,new object[]{new List<IslandNotice>{fresh,renamedCalendar,codex}});
            Assert(!filters.IsVisible && Find<RadioButton>(window,"AllNotices").IsChecked==true && notices.Items.Count==1,
                "when only the selected source remains the hidden filter reverts to all notifications");
            Click(musicIcon);
            var card=Find<Border>(window,"MusicCard");
            Assert(musicActions.SequenceEqual(new[]{MusicWindowAction.Background}) && card.IsVisible &&
                Find<TextBlock>(window,"TrackTitle").Text==musicTrack.Title && Find<TextBlock>(window,"TrackArtist").Text==musicTrack.Artist &&
                Find<Button>(window,"PreviousTrack").IsEnabled && Find<Button>(window,"NextTrack").IsEnabled,
                "the music icon shows the card and starts the player in the background");
            Click(Find<Button>(window,"PlayPause")); Click(Find<Button>(window,"NextTrack")); Click(Find<Button>(window,"PreviousTrack"));
            Assert(pauses==1 && nextTracks==1 && previousTracks==1 && (string)Find<Button>(window,"PlayPause").ToolTip=="播放",
                "the music card can pause and move to both the next and previous tracks");
            var cover=Find<Button>(window,"ShowPlayer");
            Assert(cover.Content is Grid && (string)cover.ToolTip=="打开播放器","the album cover is the player window button");
            Click(cover);
            Click(musicIcon); Click(musicIcon);
            Assert(card.IsVisible && (string)musicIcon.ToolTip=="收起音乐卡片" && musicActions.SequenceEqual(new[]{
                MusicWindowAction.Background,MusicWindowAction.Show,MusicWindowAction.Hide,MusicWindowAction.Background}),
                "only the album cover shows the player window and the music icon keeps it in the background");
            Render(window,"island-music-card");
            EscapeIsland(window);
            settings.IslandAlwaysVisible=true;
            island.Apply(settings);
            Assert(Find<Button>(window,"IslandToggle").IsVisible && !Find<FrameworkElement>(window,"IslandEdge").IsVisible &&
                Math.Abs(window.Top-workArea.Top-8)<1,"always-visible mode restores the clock and normal island position");
            Assert(card.IsVisible && !Find<StackPanel>(window,"IslandDetails").IsVisible,
                "music stays visible when the normal island details are folded");
            var islandButton=Find<Button>(window,"IslandToggle");
            OpenContextMenuAt(window,islandButton.TranslatePoint(new Point(islandButton.ActualWidth/2,islandButton.ActualHeight/2),window));
            Assert(window.ContextMenu.IsOpen,"right-clicking the island header shows its settings menu");
            Render(window.ContextMenu,"island-menu");
            var settingsItem=window.ContextMenu.Items.Cast<MenuItem>().Single(item=>(string)item.Header=="灵动岛设置");
            window.ContextMenu.IsOpen=false;
            settingsItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(openedSettings,"the island context menu opens settings without a permanent gear button");
            var phoneItem=window.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"手机投屏"));
            phoneItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var phone=app.Windows.Cast<Window>().Single(item=>item.Title=="手机投屏 · 启格");
            phone.Close();
            Click(Find<Button>(window,"OpenPhone"));
            Assert(phone.IsVisible && app.Windows.Cast<Window>().Count(item=>item.Title==phone.Title)==1,
                "both island phone entries open the same mirroring window");
            phone.Close();
            var mascot=Find<ContentControl>(window,"IslandMascot");
            var blackCat=mascot.Content;
            settings.IslandMascot=3; island.Apply(settings);
            Assert(blackCat is Viewbox && mascot.Content is Viewbox && !ReferenceEquals(blackCat,mascot.Content),"animated mascot can switch between built-in characters");
            string gif=PetGifFixture();
            settings.IslandMascotGif=IslandMascot.ImportGif(gif);
            settings.IslandMascot=IslandMascot.GifChoice; island.Apply(settings);
            Assert(mascot.Content is Image && ((Image)mascot.Content).Source!=null,"a local GIF can replace the built-in mascot");
            var gifSource=(WriteableBitmap)((Image)mascot.Content).Source;
            var pixel=new byte[4];
            gifSource.CopyPixels(pixel,4,0);
            byte beforeFrame=pixel[0];
            const BindingFlags gifMembers=BindingFlags.NonPublic|BindingFlags.Instance;
            var animator=typeof(DesktopIsland).GetField("mascot",gifMembers).GetValue(island);
            typeof(IslandMascot).GetMethod("DrawGifFrame",gifMembers).Invoke(animator,null);
            gifSource.CopyPixels(pixel,4,0);
            Assert(ReferenceEquals(gifSource,((Image)mascot.Content).Source) && pixel[0]!=beforeFrame,
                "the next animated GIF frame updates the same surface with new pixels");
            settings.HideIsland=true;
            island.Apply(settings);
            Assert(!window.IsVisible,"turning the island off hides its window");
            Assert(IslandWeather.Describe(0)=="晴" && IslandWeather.Describe(73)=="下雪","weather conditions have localized labels");
        }
    }
    static async Task CheckIslandColdPlay()
    {
        var starting=new TaskCompletionSource<string>();
        int opens=0,plays=0;
        string player=null;
        using(var island=new DesktopIsland(()=>{},(source,cutoff)=>null,action=>{opens++;return starting.Task;},
            target=>Task.FromResult<IslandTrack>(null),target=>{player=target;plays++;return Task.FromResult(true);}))
        {
            var prefs=Preferences.Default();
            prefs.IslandAlwaysVisible=true;
            island.Apply(prefs);
            var window=(Window)typeof(DesktopIsland).GetField("window",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(island);
            Click(Find<Button>(window,"IslandMusic"));
            var play=Find<Button>(window,"PlayPause");
            Assert(play.IsEnabled,"the music card offers Play before the selected player publishes a session");
            Click(play);
            Assert(opens==1 && !play.IsEnabled && plays==0,"a cold playback click waits for the pending launch and cannot send a duplicate command");
            starting.SetResult(null);
            for(int i=0;i<15 && (!play.IsEnabled || plays==0);i++) await Task.Delay(40);
            Assert(opens==1 && plays==1 && player=="" && play.IsEnabled && !Find<TextBlock>(window,"MusicFeedback").IsVisible,
                "the play button starts the configured NetEase player without any Windows media session or manual steps");
            Render(window,"island-cold-play");
        }
    }
    static async Task CheckIslandMusic(Preferences prefs)
    {
        Assert(IslandPlayback.Matches(IslandPlayback.PlayerKey(null),@"D:\Program\CloudMusic\cloudmusic.exe") &&
            !IslandPlayback.Matches("cloudmusic","Chrome.exe") && !IslandPlayback.Matches("cloudmusic","uninstall-cloudmusic.exe") &&
            IslandPlayback.Matches("mswindowsmusic:","Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic"),
            "the music card identifies the configured session without taking over an unrelated media app");
        var localTrack=new IslandTrack();
        Func<Task<bool>> sessionNext=()=>Task.FromResult(true);
        localTrack.Next=sessionNext;
        IslandPlayback.AddNetEaseControls(localTrack,"");
        Assert(localTrack.Previous!=null && localTrack.PlayPause!=null && localTrack.Next==sessionNext,
            "NetEase fills missing track commands without replacing existing session controls");
        IslandPlayback.NativePoint back,toggle,next;
        Assert(IslandPlayback.TryNetEaseFooterPoint(1358,940,120,-52,out back) &&
            IslandPlayback.TryNetEaseFooterPoint(1358,940,120,0,out toggle) &&
            IslandPlayback.TryNetEaseFooterPoint(1358,940,120,52,out next) &&
            back.X==614 && toggle.X==679 && next.X==744 && back.Y==890 && toggle.Y==890 && next.Y==890,
            "background NetEase transport follows the standard desktop footer at scaled DPI");
        Assert(!IslandPlayback.TryNetEaseFooterPoint(420,140,120,52,out next),
            "NetEase's mini window is excluded from the desktop footer controls");
        CheckNetEaseHistory();
        string folder=Path.Combine(root,"island-music-"+Guid.NewGuid().ToString("N"));
        string netEase=Path.Combine(folder,"netease","cloudmusic.exe"), alternate=Path.Combine(folder,"qq","QQMusic.exe");
        foreach(string player in new[]{netEase,alternate})
        {
            Directory.CreateDirectory(Path.GetDirectoryName(player));
            File.Copy(Path.Combine(dir,"QigeMarker.exe"),player);
        }
        var settings=prefs.Copy();
        settings.IslandMusicTarget=null;
        settings.IslandAlwaysVisible=true;
        settings.DisableAutoUsbMirror=true;
        var store=new LibraryStore(folder);
        store.Save(new LibraryData { Settings=settings,Entries=new List<AppEntry>
        {
            new AppEntry { Target=netEase,Name="自定义的云音乐",KeepOnPanel=true },
            new AppEntry { Target=alternate,Name="QQ 音乐",KeepOnPanel=true }
        }});
        Window panel=null;
        try
        {
            using(var launcher=new Launcher(folder))
            {
                panel=launcher.Main;
                launcher.StartIsland();
                const BindingFlags PrivateInstance=BindingFlags.NonPublic|BindingFlags.Instance;
                var island=(DesktopIsland)typeof(Launcher).GetField("island",PrivateInstance).GetValue(launcher);
                var window=(Window)typeof(DesktopIsland).GetField("window",PrivateInstance).GetValue(island);
                var music=Find<Button>(window,"IslandMusic");
                Click(music);
                await CheckExternalLaunch(Path.GetDirectoryName(netEase),"Island background NetEase player","--min");
                launcher.Show();
                var islandSettings=window.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"灵动岛设置"));
                WithDialog(panel,"启格设置",()=>islandSettings.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)),dialog=>{
                    Assert(Find<RadioButton>(dialog,"IslandTab").IsChecked==true && Find<ScrollViewer>(dialog,"IslandPane").IsVisible,
                        "the Island context menu opens its own settings page");
                    Find<CheckBox>(dialog,"AutoStart").IsEnabled=false;
                    var choice=Find<ComboBox>(dialog,"IslandMusicChoice");
                    Assert((string)choice.SelectedValue=="" && (string)choice.SelectionBoxItem=="网易云音乐（默认）" &&
                        Find<Button>(dialog,"PickIslandMusic")!=null,
                        "music settings show the default and support choosing another program");
                    choice.SelectedValue=alternate;
                    Click(Find<Button>(dialog,"Apply"));
                });
                Assert(store.Load().Settings.IslandMusicTarget==alternate,"the chosen player persists in settings");
                Click(music);
                await CheckExternalLaunch(Path.GetDirectoryName(alternate),"Island replacement player");
                Assert((string)music.ToolTip=="收起音乐卡片","the music card remains open after starting the replacement player");
            }
        }
        finally { if(panel!=null) panel.Close(); }
    }
    static void CheckNetEaseHistory()
    {
        string path=Path.Combine(root,"netease-history-"+Guid.NewGuid().ToString("N")+".dat");
        IntPtr database;
        Assert(TestSqliteOpen(System.Text.Encoding.UTF8.GetBytes(path+"\0"),out database)==0,"NetEase history fixture can be opened");
        try
        {
            const string sql="CREATE TABLE historyTracks (playtime INTEGER,id TEXT,jsonStr TEXT);"+
                "INSERT INTO historyTracks VALUES (20,'2','{\"name\":\"新曲目\",\"artists\":[{\"name\":\"测试歌手\"}],"+
                "\"album\":{\"picUrl\":\"http://p3.music.126.net/test/cover.jpg\"}}');"+
                "INSERT INTO historyTracks VALUES (10,'1','{\"name\":\"旧曲目\"}');";
            if(TestSqliteExec(database,System.Text.Encoding.UTF8.GetBytes(sql+"\0"),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)!=0)
                throw new InvalidOperationException("Could not seed the NetEase history fixture.");
        }
        finally {TestSqliteClose(database);}
        var record=IslandNetEaseMetadata.ReadLatest(path);
        var cover=record==null || record.Album==null ? null : IslandNetEaseMetadata.CoverUri(record.Album.Picture);
        Assert(record!=null && record.Title=="新曲目" && record.Artists.Single().Name=="测试歌手" && cover!=null &&
            cover.Scheme=="https" && cover.Host=="p3.music.126.net" && IslandNetEaseMetadata.ReadLatest(path+".missing")==null,
            "NetEase fallback reads the most recently played song, artist, and cover from the local database");
        if(TestSqliteOpen(System.Text.Encoding.UTF8.GetBytes(path+"\0"),out database)!=0)
            throw new InvalidOperationException("Could not update the NetEase history fixture.");
        try
        {
            const string changed="INSERT INTO historyTracks VALUES (30,'3','{\"name\":\"切换后的曲目\"}');";
            if(TestSqliteExec(database,System.Text.Encoding.UTF8.GetBytes(changed+"\0"),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)!=0)
                throw new InvalidOperationException("Could not record the changed NetEase track.");
        }
        finally {TestSqliteClose(database);}
        Assert(IslandNetEaseMetadata.ReadLatest(path).Title=="切换后的曲目","NetEase fallback refreshes the song after a change in the player");
        Assert(IslandNetEaseMetadata.CoverUri("https://p3.music.126.net.example.org/cover.png")==null &&
            IslandNetEaseMetadata.CoverUri("file:///private.png")==null,"NetEase history artwork is restricted to the provider's HTTPS image hosts");
    }

    [DllImport("winsqlite3.dll",EntryPoint="sqlite3_open",CallingConvention=CallingConvention.Cdecl)]
    static extern int TestSqliteOpen(byte[] path,out IntPtr handle);
    [DllImport("winsqlite3.dll",EntryPoint="sqlite3_exec",CallingConvention=CallingConvention.Cdecl)]
    static extern int TestSqliteExec(IntPtr handle,byte[] sql,IntPtr callback,IntPtr context,IntPtr error);
    [DllImport("winsqlite3.dll",EntryPoint="sqlite3_close",CallingConvention=CallingConvention.Cdecl)]
    static extern int TestSqliteClose(IntPtr handle);
    static string PetGifFixture()
    {
        // Two one-pixel frames (coral and cyan), each with an explicit 100 ms delay.
        string gif=Path.Combine(root,"island-test.gif");
        File.WriteAllBytes(gif,Convert.FromBase64String("R0lGODlhAQABAIAAAP9ba2DP/yH/C05FVFNDQVBFMi4wAwEAAAAh+QQACgAAACwAAAAAAQABAAACAkQBACH5BAAKAAAALAAAAAABAAEAAAICTAEAOw=="));
        return gif;
    }

    static async Task CheckPetSettings(Preferences settings)
    {
        string folder=Path.Combine(root,"pet-preview-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var library=store.Load();
        library.Settings=settings.Copy();
        library.Settings.IslandMascotGif=IslandMascot.ImportGif(PetGifFixture());
        library.Settings.DisableAutoUsbMirror=true;
        store.Save(library);
        var launcher=new Launcher(folder);
        try
        {
            var owner=launcher.Main;
            owner.WindowStartupLocation=WindowStartupLocation.Manual; owner.Left=-4800;
            launcher.Show();
            launcher.StartIsland();
            var island=typeof(Launcher).GetField("island",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(launcher);
            var window=(Window)typeof(DesktopIsland).GetField("window",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(island);
            var desktop=Find<ContentControl>(window,"IslandMascot");
            Action open=()=>Click(Find<Button>(owner,"SettingsButton"));
            WithDialog(owner,"启格设置",()=>PressF5(window,window),dialog=>{
                Assert(Find<RadioButton>(dialog,"IslandTab").IsChecked==true && Find<ScrollViewer>(dialog,"IslandPane").IsVisible,
                    "F5 on the Island opens the Island page");
                var choice=Find<ComboBox>(dialog,"IslandMascotChoice");
                var preview=Find<ContentControl>(dialog,"IslandPetPreview");
                for(int i=0;i<IslandMascot.Names.Length;i++)
                {
                    if(i==IslandMascot.GifChoice) continue;
                    choice.SelectedIndex=i;
                    var pet=(IslandPet)((Viewbox)preview.Content).Child;
                    Assert(pet.Choice==i && !PetPixels(pet,1.2).SequenceEqual(PetPixels(pet,3.35)),
                        "the settings preview renders moving full-body poses for "+IslandMascot.Names[i]);
                }
                choice.SelectedIndex=IslandMascot.GifChoice;
                Assert(preview.Content is Image && ((Image)preview.Content).Source!=null &&
                    desktop.Content is Image && ((Image)desktop.Content).Source!=null && store.Load().Settings.IslandMascot==0,
                    "switching to a stored GIF immediately updates the real desktop and preserves saved preferences");
                Click(Find<Button>(dialog,"Done"));
            });
            WithDialog(owner,"启格设置",open,dialog=>{
                Find<RadioButton>(dialog,"IslandTab").IsChecked=true;
                var choice=Find<ComboBox>(dialog,"IslandMascotChoice");
                Assert(choice.SelectedIndex==0 && desktop.Content is Viewbox &&
                    ((IslandPet)((Viewbox)desktop.Content).Child).Choice==0,"closing the preview restores the saved desktop mascot");
                choice.SelectedIndex=IslandMascot.LuoXiaoheiChoice;
                Find<CheckBox>(dialog,"IslandAlwaysVisible").IsChecked=true;
                Click(Find<Button>(dialog,"Apply"));
            });
            Assert(store.Load().Settings.IslandAlwaysVisible && store.Load().Settings.IslandMascot==IslandMascot.LuoXiaoheiChoice &&
                ((IslandPet)((Viewbox)desktop.Content).Child).Choice==IslandMascot.LuoXiaoheiChoice,
                "saving commits the selected Luo Xiaohei pet to the live island and the library together");
            window.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice,0){RoutedEvent=Mouse.MouseEnterEvent});
            var activePet=(IslandPet)((Viewbox)desktop.Content).Child;
            var initial=PetPixels(activePet,3.35);
            Assert(Enumerable.Range(0,initial.Length/4).All(pixel=>{
                int offset=pixel*4;
                return initial[offset]==initial[offset+1] && initial[offset+1]==initial[offset+2];
            }),"the Luo Xiaohei pose and its companion use a grayscale palette");
            Render(window,"island-xiaohei");
            bool advanced=false;
            for(int i=0;i<20 && !advanced;i++)
            {
                await Task.Delay(100);
                advanced=!initial.SequenceEqual(PetPixels(activePet));
            }
            Assert(advanced,"the visible island advances its pet animation automatically");
            var gifPrefs=store.Load().Settings;
            gifPrefs.IslandMascot=IslandMascot.GifChoice;
            ((DesktopIsland)island).Apply(gifPrefs);
            var gif=(Image)desktop.Content;
            var first=new byte[4]; var current=new byte[4];
            ((BitmapSource)gif.Source).CopyPixels(first,4,0);
            for(int i=0;i<18;i++)
            {
                await Task.Delay(30);
                ((BitmapSource)gif.Source).CopyPixels(current,4,0);
                if(!first.SequenceEqual(current)) break;
            }
            Assert(!first.SequenceEqual(current),"imported multi-frame GIFs advance on the same island surface");
            var placement=(IslandPlacement)typeof(DesktopIsland).GetField("placement",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(island);
            var area=SystemParameters.WorkArea;
            Assert(placement.Begin(Find<Button>(window,"IslandToggle"),new Point(window.Left+125,window.Top+20)),
                "the island captures the pointer before dragging");
            placement.End(new Point(area.Right-1,area.Top+area.Height/2));
            Assert(store.Load().Settings.IslandPosition.Side==Dock.Right,"the launcher persists a drag to the right edge");
            var manual=window.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"贴边隐藏"));
            manual.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(!store.Load().Settings.IslandAlwaysVisible && Equals(manual.Header,"始终显示灵动岛") &&
                Find<Border>(window,"ManualTuckMark").IsVisible,"the island menu persists manual tucking through the launcher");
            var reset=window.ContextMenu.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,"复原位置"));
            reset.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var restored=store.Load().Settings;
            Assert(restored.IslandPosition==null && !restored.IslandAlwaysVisible && Equals(manual.Header,"始终显示灵动岛"),
                "restoring the default location preserves the manual tuck preference");
            manual.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert(store.Load().Settings.IslandAlwaysVisible && store.Load().Settings.IslandMascot==IslandMascot.LuoXiaoheiChoice,
                "restoring the always-visible clock saves without changing the user's pet choice");
        }
        finally { launcher.Dispose(); launcher.Main.Close(); }
    }
    static byte[] PetPixels(IslandPet pet,double? seconds=null)
    {
        if (seconds.HasValue) pet.Pose(seconds.Value);
        pet.Measure(new Size(pet.Width,pet.Height));
        pet.Arrange(new Rect(0,0,pet.Width,pet.Height)); pet.UpdateLayout();
        var bitmap=new RenderTargetBitmap((int)pet.Width,(int)pet.Height,96,96,PixelFormats.Pbgra32);
        bitmap.Render(pet);
        var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
        bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0); return pixels;
    }
    static void CheckNameSearch(Preferences settings)
    {
        string folder=Path.Combine(root,"name-search-"+Guid.NewGuid().ToString("N"));
        var data=new LibraryData { Settings=settings.Copy(), Entries=new List<AppEntry> {
            new AppEntry { Name="We", Target=Path.Combine(folder,"exact.exe"), KeepOnPanel=true },
            new AppEntry { Name="wegame", Target=Path.Combine(folder,"game.exe"), KeepOnPanel=true },
            new AppEntry { Name="Twelve Tools", Target=Path.Combine(folder,"tools.exe"), KeepOnPanel=true },
            new AppEntry { Name="pdshell15", Target=Path.Combine(folder,"web","pdshell15.exe"), KeepOnPanel=true },
            new AppEntry { Name="腾讯会议", Target=Path.Combine(folder,"wemeetapp.exe"), KeepOnPanel=true },
            new AppEntry { Name="微信", Target=Path.Combine(folder,"Weixin.exe"), KeepOnPanel=true },
            new AppEntry { Name="向日葵", Target=Path.Combine(folder,"AweSun.exe"), KeepOnPanel=true },
            new AppEntry { Name="分组工具", Target=Path.Combine(folder,"client.exe"), Category="web" },
            new AppEntry { Name="我的设计入口", Target=Path.Combine(dir,"工具","独立工作区.lnk"), KeepOnPanel=true }
        }};
        data.Settings.SearchEntireIndex=false;
        data.Settings.DisplayCategory=null;
        new LibraryStore(folder).Save(data);
        var launcher=new Launcher(folder);
        var window=launcher.Main;
        try
        {
            window.WindowStartupLocation=WindowStartupLocation.Manual;window.Left=-4800;window.ShowInTaskbar=false;
            launcher.Show();
            var results=Find<ListBox>(window,"Results");
            var query=Find<TextBox>(window,"Search");
            query.Text="wE";
            Assert(results.Items.Cast<Row>().Select(row=>row.Name).SequenceEqual(new[]{"We","wegame","Twelve Tools","腾讯会议","微信","向日葵"}),
                "display name ranks before executable filename and directory or group keywords do not match");
            query.Text="wemeetapp.exe";
            Assert(results.Items.Cast<Row>().Single().Name=="腾讯会议","an exact file name including its extension finds the renamed app");
            foreach (string keyword in new[]{"设计入口","独立工作区","QigeStudio"})
            {
                query.Text=keyword;
                Assert(results.Items.Cast<Row>().Single().Name=="我的设计入口","the custom name, shortcut filename and argument-bearing target find the same app: "+keyword);
            }
            query.Text="twelve tools";
            Assert(results.Items.Cast<Row>().Single().Name=="Twelve Tools","all keywords must occur in the same display name");
            query.Text="微";
            Assert(results.Items.Cast<Row>().Single().Name=="微信","Chinese display names support substring search");
        }
        finally {launcher.Dispose();window.Close();}
    }
    // Exercise the real settings dialog without touching the Windows login task.
    sealed class TestLoginTask : ILoginTask
    {
        public bool Enabled;
        public int Changes;
        public bool IsEnabled() { return Enabled; }
        public void Configure(bool enabled,Preferences prefs) { Enabled=enabled;Changes++; }
        public void Repair(Preferences prefs) { }
    }

    static void CheckAutoStart(Preferences settings)
    {
        string folder=Path.Combine(root,"login-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        store.Save(new LibraryData { Entries=new List<AppEntry>(),Settings=settings.Copy() });
        var task=new TestLoginTask();
        var launcher=new Launcher(folder,loginTask:task);
        var owner=launcher.Main;
        try
        {
            owner.WindowStartupLocation=WindowStartupLocation.Manual;
            owner.Left=-4800;
            launcher.Show();
            Action<Action<Window,CheckBox>> options=check=>WithDialog(owner,"启格设置",
                ()=>Click(Find<Button>(owner,"SettingsButton")),dialog=>{
                    Find<RadioButton>(dialog,"OptionsTab").IsChecked=true;
                    dialog.UpdateLayout();
                    check(dialog,Find<CheckBox>(dialog,"AutoStart"));
                });
            Action<CheckBox> toggle=box=>((IToggleProvider)new CheckBoxAutomationPeer(box)
                .GetPattern(PatternInterface.Toggle)).Toggle();
            options((dialog,box)=>{
                Assert(box.IsVisible && box.IsEnabled && box.IsChecked==false && Equals(box.Content,"开机自启") &&
                    Find<TextBlock>(dialog,"StartState").Text.Contains("手动"),"the named auto-start switch reflects a disabled login task");
                Render(dialog,"startup-off");
                toggle(box);
                dialog.UpdateLayout();
                Assert(Find<TextBlock>(dialog,"StartState").Text.Contains("后台启动") && task.Changes==0,
                    "toggling auto-start previews background login without changing the scheduled task");
                Render(dialog,"startup-on");
                Click(Find<Button>(dialog,"Done"));
            });
            options((dialog,box)=>{
                Assert(box.IsChecked==false && task.Changes==0,"closing without saving preserves the login task");
                toggle(box);
                Find<RadioButton>(dialog,"LibraryTab").IsChecked=true;
                Assert(Find<Button>(dialog,"Apply").IsVisible,"pending auto-start changes can be saved after switching tabs");
                Click(Find<Button>(dialog,"Apply"));
            });
            options((dialog,box)=>{
                Assert(box.IsChecked==true && task.Enabled && task.Changes==1,"saving enables auto-start and reopening shows the saved state");
                toggle(box);
                Click(Find<Button>(dialog,"Apply"));
            });
            Assert(!task.Enabled && task.Changes==2 && owner.IsVisible && store.Load().Settings.Key==settings.Key,
                "disabling auto-start keeps the current launcher and shortcut intact");
        }
        finally { launcher.Dispose();owner.Close(); }
    }

    static async Task CheckDockShortcuts()
    {
        string folder=Path.Combine(root,"dock-links-"+Guid.NewGuid().ToString("N"));
        string menu=Path.Combine(folder,"Programs");
        string desktop=Path.Combine(folder,"Desktop");
        Directory.CreateDirectory(menu);
        Directory.CreateDirectory(desktop);
        string removed=Path.Combine(desktop,"Old pin.lnk");
        string match=Path.Combine(menu,"Old pin.lnk");
        string exe=Path.Combine(dir,"QigeMarker.exe");
        string other=Path.Combine(dir,"PortableStudio.exe");
        string profile=Path.Combine(dir,"工具","独立工作区.lnk");
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Entries.Add(AppEntry.FromFile(other,"工具"));
        data.Entries.Add(AppEntry.FromFile(exe,"工具",false));
        data.Entries.Add(AppEntry.FromFile(removed,"工具"));
        data.Settings.DockPins=new List<string>{other,removed};
        data.Settings.IslandMusicTarget=removed;
        File.Copy(profile,match);
        Assert(!DockShortcuts.Repair(data,new[]{menu}),"a missing Dock pin cannot be redirected to a different launch profile");
        File.Copy(Path.Combine(dir,"QigeMarker.lnk"),match,true);
        string duplicate=Path.Combine(folder,"CommonPrograms");
        Directory.CreateDirectory(duplicate);
        File.Copy(match,Path.Combine(duplicate,"Old pin.lnk"));
        Assert(!DockShortcuts.Repair(data,new[]{menu,duplicate}) && data.Settings.DockPins[1]==removed,
            "ambiguous Start Menu names leave the original pin alone");
        Assert(DockShortcuts.Repair(data,new[]{menu}) && data.Entries.Count==2 && data.Entries[1].Name=="Old pin" &&
            data.Settings.DockPins.SequenceEqual(new[]{other,exe}) &&
            data.Settings.IslandMusicTarget==exe && !DockShortcuts.Repair(data,new[]{menu}),
            "a unique verified Start Menu entry repairs a missing alias once, keeping its Dock slot");

        string temp=Path.Combine(desktop,"Temporary profile.lnk");
        File.Copy(profile,temp);
        string plain=Path.Combine(desktop,"Desktop link.lnk");
        File.Copy(match,plain);
        data.Entries.Clear();
        var collected=AppEntry.FromFile(plain,"原分组");
        collected.Name="原名称";
        data.Entries.Add(collected);
        data.Settings.DockPins=new List<string>{plain};
        data.Settings.Dock=new DockSettings { DisableGenie=true };
        store.Save(data);
        var files=new DataObject(DataFormats.FileDrop,new[]{temp,plain,temp});
        using(var launcher=new Launcher(folder))
        {
            launcher.StartDock();
            var dock=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="启格 Dock");
            Assert(FileDrag(dock,DragDrop.PreviewDragOverEvent,files,DragDropEffects.Move)==DragDropEffects.None,
                "the Dock never requests a move of the original shortcut");
            var invalid=new DataObject(DataFormats.FileDrop,new[]{Path.Combine(dir,"工具","损坏的快捷方式.lnk"),removed});
            Assert(FileDrag(dock,DragDrop.PreviewDropEvent,invalid,DragDropEffects.Copy)==DragDropEffects.None,
                "a damaged or vanished file does not add a broken pin");
            Assert(FileDrag(dock,DragDrop.PreviewDropEvent,files,DragDropEffects.Link,()=>{
                File.Delete(temp); File.Delete(plain);
            })==DragDropEffects.Link,"a link-only drop captures Start Menu shortcuts before the drag source cleans up");
        }
        var saved=store.Load();
        Assert(saved.Entries.Count==2 && saved.Settings.DockPins.Count==2 && saved.Settings.DockPins.All(File.Exists) &&
            saved.Entries[0].ComparisonTarget==exe && saved.Entries[0].Name=="原名称" && saved.Entries[0].Category=="原分组" &&
            saved.Settings.DockPins[0]==saved.Entries[0].Target,
            "after restart both cached shortcuts survive and the collected pin retains its name, group and position");
        using(var launcher=new Launcher(folder))
        {
            launcher.StartDock();
            var dock=Application.Current.Windows.Cast<Window>().Single(w=>w.Title=="启格 Dock");
            var tiles=FindVisual<StackPanel>(dock,"DockItems");
            string sub=Path.Combine(dir,"工具");
            File.WriteAllText(Path.Combine(sub,"opened.ok"),"");
            Click(tiles.Children.OfType<Button>().Single(button=>AutomationProperties.GetName(button)=="Temporary profile"));
            await CheckExternalLaunch(sub,"dropped Dock shortcut after source removal","--workspace","test");
        }
    }
    static void CheckMissingShortcut()
    {
        string folder=Path.Combine(root,"missing-link-"+Guid.NewGuid().ToString("N"));
        string file=Path.Combine(folder,"library.json");
        string missing=Path.Combine(folder,"removed-link.lnk");
        string valid=Path.Combine(dir,"QigeCLI.exe");
        var store=new LibraryStore(folder);
        var data=store.Load();
        data.Entries.Add(new AppEntry { Target=valid, Name="常用工具", Category="工具" });
        store.Save(data);
        data.Entries.Add(new AppEntry { Target=missing, Name="我的快捷方式", Category="工具", KeepOnPanel=true });
        data.CategoryOrder=new List<string>{"工具"};
        data.Settings.Modifiers=0;
        data.Settings.Key=0x73;
        data.Settings.DockPins=new List<string>{valid,missing};
        data.Settings.HideSettingsButton=true;
        store.Save(data);
        string original=File.ReadAllText(file), backup=File.ReadAllText(file+".bak");
        var loaded=store.Load();
        Assert(store.Warning==null && loaded.Entries.Count==2 && loaded.Entries[1].ComparisonTarget==missing &&
            loaded.Entries[1].Matches("removed-link") && loaded.Entries[1].Matches("我的快捷方式") &&
            loaded.Entries[0].Target==valid && loaded.CategoryOrder.Single()=="工具",
            "a deleted shortcut keeps its name and group without falling back to a stale library");
        Assert(loaded.Settings.Modifiers==0 && loaded.Settings.Key==0x73 && loaded.Settings.HideSettingsButton &&
            loaded.Settings.DockPins.SequenceEqual(new[]{valid,missing}) && File.ReadAllText(file)==original &&
            File.ReadAllText(file+".bak")==backup,"a missing shortcut preserves hotkeys, Dock pins and both files on load");
        Assert(LauncherFiles.ReadShortcut(missing,true)==null && LauncherFiles.ReadShortcut(missing,false)==null,
            "shortcut resolution tolerates missing files during scans and library indexing");
        store.Save(loaded);
        File.WriteAllText(file,"{");
        var recovered=new LibraryStore(folder).Load();
        Assert(recovered.Entries.Count==2 && recovered.Settings.Key==0x73 && recovered.Entries[1].Target==missing &&
            File.ReadAllText(file)=="{" && File.ReadAllText(file+".bak")==original,
            "a valid backup with a deleted shortcut is still usable when the primary file is damaged");
    }

    static void CheckCollectedOnly(Preferences settings)
    {
        string folder=Path.Combine(root,"collection-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,"library.json");
        string local=Path.Combine(dir,"QigeCLI.exe");
        var store=new LibraryStore(folder);
        var collection=new LibraryData { Settings=settings.Copy(), Entries=new List<AppEntry> {
            new AppEntry { Name="手动收纳", Target=AppEntry.ShellPrefix+"Manual", KeepOnPanel=true },
            new AppEntry { Name="我的分组项", Target=AppEntry.ShellPrefix+"Grouped", Category="常用" },
            new AppEntry { Name="我的工具", Target=AppEntry.ShellPrefix+"Utility", KeepOnPanel=true },
            new AppEntry { Name="我的图标", Target=AppEntry.ShellPrefix+"Custom", IconPng=BuiltInIcon.All[0].Png }
        }};
        store.Save(collection);
        var original=File.ReadAllText(file);
        var launcher=new Launcher(folder);
        try {
            var w=launcher.Main;
            w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-4800;w.ShowInTaskbar=false;
            launcher.Show();
            var library=store.Load();
            Assert(library.Entries.Count==4 && library.Entries.Single(e=>e.Name=="我的工具").KeepOnPanel &&
                library.Entries.Single(e=>e.Name=="我的分组项").Category=="常用",
                "opening the launcher retains collected apps and their groups");
            var results=Find<ListBox>(w,"Results");
            Assert(results.Items.Count==4,"hotkey grid contains only collected entries on first display");
            var query=Find<TextBox>(w,"Search");query.Text="本机程序";
            Assert(results.Items.Count==0,"library search excludes an uncollected path");
            query.Clear();launcher.Show();
            WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),dialog=>{
                var entries=Find<ListBox>(dialog,"Entries");
                Assert(entries.Items.Count==4 && Find<TextBlock>(dialog,"EntryCount").Text=="4 项",
                    "settings list and count agree with the collected library");
                Find<TextBox>(dialog,"Filter").Text="系统工具";
                Assert(entries.Items.Count==0 && !Find<Button>(dialog,"SelectEntries").IsEnabled,
                    "management search and batch selection exclude uncollected tools");
                Find<TextBox>(dialog,"Filter").Clear();
                var drop=new DataObject(DataFormats.FileDrop,new[]{local});
                FileDrag(Find<TextBox>(dialog,"Filter"),DragDrop.PreviewDropEvent,drop,DragDropEffects.Copy);
                Assert(entries.Items.Count==5 && store.Load().Entries.Count(entry=>entry.Target==local)==1,
                    "dropping an app collects it once without a group");
            });
        } finally {launcher.Dispose();launcher.Main.Close();}
        File.WriteAllText(file+".bak",original);
        File.WriteAllText(file,"{");
        var recovered=store.Load();
        Assert(recovered.Entries.Count==4 && recovered.Entries[1].Category=="常用" && store.Warning!=null,
            "a corrupt primary file recovers the saved collection and groups from backup");
    }
    static void CheckGroupDrops(Preferences testSettings)
    {
        var folder=Path.Combine(root,"group-drop-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var seed=store.Load();
        seed.Settings=testSettings.Copy();
        store.Save(seed);
        var launcher=new Launcher(folder);
        try
        {
            var w=launcher.Main;
            w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-4800;w.Top=0;w.ShowInTaskbar=false;
            launcher.Show();
            WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),settings=>{
                var manage=Find<Button>(settings,"ManageGroups");
                Assert(manage.IsEnabled,"an empty library can open group management");
                WithDialog(settings,"管理分组",()=>Click(manage),dialog=>{
                    Click(FindVisual<Button>(dialog,"AddGroup"));
                    FindVisual<TextBox>(dialog,"GroupName").Text="桌面软件";
                    Click(FindVisual<Button>(dialog,"SaveGroups"));
                });
                var firstTab=Find<ListBox>(w,"Groups");
                Assert(firstTab.IsVisible && ((CategoryItem)firstTab.SelectedItem).Key=="桌面软件",
                    "first new group becomes an immediately usable drop target");
                WithDialog(settings,"管理分组",()=>Click(manage),dialog=>{
                    var add=FindVisual<Button>(dialog,"AddGroup");
                    var name=FindVisual<TextBox>(dialog,"GroupName");
                    var save=FindVisual<Button>(dialog,"SaveGroups");
                    Click(add);name.Text=" 桌面软件 ";Click(save);
                    Assert(dialog.IsVisible,"duplicate group name is rejected before saving");
                    name.Text="其他工具";Click(save);
                });
                WithDialog(settings,"管理分组",()=>Click(manage),dialog=>{
                    Click(FindVisual<Button>(dialog,"AddGroup"));
                    dialog.DialogResult=false;
                });
                Find<RadioButton>(settings,"LibraryTab").IsChecked=true;
                var startup=Find<ComboBox>(settings,"DefaultGroup");
                Assert(startup.IsVisible && Find<Button>(settings,"Apply").IsVisible,"the library can save the startup group directly");
                startup.SelectedItem=startup.Items.Cast<CategoryItem>().Single(g=>g.Key=="桌面软件");
                Click(Find<Button>(settings,"Apply"));
            });
        }
        finally{launcher.Dispose();launcher.Main.Close();}
        var saved=store.Load();
        Assert(saved.Entries.Count==0 && saved.CategoryOrder.SequenceEqual(new[]{"桌面软件","其他工具"}) &&
            saved.Settings.DisplayCategory=="桌面软件","empty named groups and startup choice persist, cancelled group is discarded");
        launcher=new Launcher(folder);
        try
        {
            var w=launcher.Main;
            w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-4800;w.Top=0;w.ShowInTaskbar=false;
            launcher.Show();w.UpdateLayout();
            var tabs=Find<ListBox>(w,"Groups");
            var other=tabs.Items.Cast<CategoryItem>().Single(g=>g.Key=="其他工具");
            var tab=(ListBoxItem)tabs.ItemContainerGenerator.ContainerFromItem(other);
            Assert(tabs.IsVisible && other.Count==0 && ((CategoryItem)tabs.SelectedItem).Key=="桌面软件","empty group tabs survive launcher restart");
            string exe=Path.Combine(dir,"QigeCLI.exe"), link=Path.Combine(dir,"工具","独立工作区.lnk");
            var files=new DataObject(DataFormats.FileDrop,new[]{exe,link,exe,Path.Combine(dir,"notes.txt")});
            Assert(FileDrag(tab,DragDrop.PreviewDragOverEvent,files,DragDropEffects.Move)==DragDropEffects.None,"external drag never promises to move the original");
            Assert(FileDrag(tab,DragDrop.PreviewDropEvent,files,DragDropEffects.Copy|DragDropEffects.Link)==DragDropEffects.Link,
                "group tab accepts an Explorer file drop");
            var imported=store.Load().Entries;
            Assert(imported.Count==2 && imported.All(e=>e.Category=="其他工具" && !e.AllOnly && e.IsNew && File.Exists(e.Target)) &&
                imported.Any(e=>e.Target==exe) && imported.Any(e=>e.Target==link),"tab drop imports multiple launch files once into the target group");
            WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),settings=>{
                string desktopLink=Path.Combine(dir,"QigeMarker.lnk");
                var shortcut=new DataObject(DataFormats.FileDrop,new[]{desktopLink});
                Assert(FileDrag(Find<TextBox>(settings,"Filter"),DragDrop.PreviewDropEvent,shortcut,DragDropEffects.Copy)==DragDropEffects.Copy &&
                    store.Load().Entries.Any(e=>e.Target==desktopLink && e.AllOnly && e.IsNew) &&
                    Find<ListBox>(settings,"Entries").Items.Count==3,"settings drops default to all apps even with an active group");
            });
            Assert(tabs.SelectedItem==null && tabs.Items.Count==2 && Find<ListBox>(w,"Results").Items.Count==3 &&
                store.Load().Settings.DisplayCategory=="桌面软件","adding to all shows the full grid without a new tab or changing the startup group");
            tabs.SelectedItem=tabs.Items.Cast<CategoryItem>().Single(g=>g.Key=="其他工具");
            var folderDrop=new DataObject(DataFormats.FileDrop,new[]{dir});
            WithDialog(w,"扫描文件夹",()=>FileDrag(w,DragDrop.PreviewDropEvent,folderDrop,DragDropEffects.Copy),
                dialog=>{
                    Assert(FindVisual<TextBox>(dialog,"ImportCategory").Text=="","folder drops do not prefill the current group or folder name");
                    dialog.DialogResult=false;
                });
            Assert(store.Load().Entries.Count==3,"folder drop opens a cancellable scan preview");
            var plainDrop=new DataObject(DataFormats.FileDrop,new[]{Path.Combine(dir,"PortableStudio.exe")});
            FileDrag(w,DragDrop.PreviewDropEvent,plainDrop,DragDropEffects.Copy);
            var collected=store.Load().Entries;
            Assert(collected.Count==4 && collected.Last().AllOnly && collected.Last().IsNew && tabs.SelectedItem==null &&
                tabs.Items.Count==2,"dropping on the panel keeps the existing groups and puts new software in all apps");
            Assert(((Row)Find<ListBox>(w,"Results").Items[0]).Entry.Target==collected.Last().Target,
                "a new drop immediately takes the first tile ahead of other new apps");
            w.UpdateLayout();
            Render(w,"new-apps");
        }
        finally{launcher.Dispose();launcher.Main.Close();}
    }
    static void CheckGroupDeletion(Preferences testSettings)
    {
        string folder=Path.Combine(root,"group-delete-"+Guid.NewGuid().ToString("N"));
        var store=new LibraryStore(folder);
        var seed=store.Load();
        seed.Settings=testSettings.Copy();
        seed.CategoryOrder=new List<string>{"空组","工具"};
        seed.Settings.DisplayCategory="工具";
        var entry=AppEntry.FromFile(Path.Combine(dir,"QigeMarker.exe"),"工具");
        entry.Name="我的软件";entry.IconPng=BuiltInIcon.All[0].Png;entry.KeepOnPanel=true;
        seed.Entries.Add(entry);
        store.Save(seed);
        var launcher=new Launcher(folder);
        try
        {
            var w=launcher.Main;
            w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-4800;w.ShowInTaskbar=false;
            launcher.Show();
            WithDialog(w,"启格设置",()=>Click(Find<Button>(w,"SettingsButton")),settings=>{
                Action openGroups=()=>Click(Find<Button>(settings,"ManageGroups"));
                WithDialog(settings,"管理分组",openGroups,dialog=>{
                    Click(FindVisual<Button>(dialog,"DeleteGroup"));
                    dialog.DialogResult=false;
                });
                Assert(store.Load().Entries.Single().Category=="工具" && store.Load().CategoryOrder.Count==2,
                    "cancelling deletion preserves the populated group and its membership");
                WithDialog(settings,"管理分组",openGroups,dialog=>{
                    var list=FindVisual<ListBox>(dialog,"GroupOrder");
                    var remove=FindVisual<Button>(dialog,"DeleteGroup");
                    FindVisual<TextBox>(dialog,"GroupName").Text="修改中的名称";
                    Click(remove);
                    Assert(list.Items.Count==1 && (string)((ListBoxItem)list.SelectedItem).Tag=="空组",
                        "deleting a renamed draft selects the remaining group");
                    Click(remove);
                    var save=FindVisual<Button>(dialog,"SaveGroups");
                    Assert(list.Items.Count==0 && !remove.IsEnabled && save.IsEnabled,"last named group can be deleted");
                    Click(save);
                });
                var persisted=store.Load();
                var appEntry=persisted.Entries.Single();
                Assert(persisted.CategoryOrder.Count==0 && appEntry.Category=="" && appEntry.Target==entry.Target &&
                    appEntry.Name==entry.Name && appEntry.IconPng==entry.IconPng && appEntry.KeepOnPanel && File.Exists(entry.Target),
                    "saving deletion moves the app to uncategorized with all its settings intact");
                var tabs=Find<ListBox>(w,"Groups");
                var startup=(CategoryItem)Find<ComboBox>(settings,"DefaultGroup").SelectedItem;
                Assert(tabs.Items.Cast<CategoryItem>().Single().Key=="" && tabs.SelectedItem==null &&
                    startup.Key==null && persisted.Settings.DisplayCategory==null,
                    "deleted active and startup group fall back to the full collection");
                WithDialog(settings,"管理分组",openGroups,dialog=>{
                    Assert(!FindVisual<Button>(dialog,"DeleteGroup").IsEnabled,"the uncategorized destination is protected");
                });
            });
        }
        finally{launcher.Dispose();launcher.Main.Close();}
    }
    static DragDropEffects FileDrag(UIElement target,RoutedEvent route,IDataObject data,DragDropEffects allowed,Action afterDrop=null)
    {
        var constructor=typeof(DragEventArgs).GetConstructors(BindingFlags.Instance|BindingFlags.NonPublic).Single();
        var args=(DragEventArgs)constructor.Invoke(new object[]{data,DragDropKeyStates.None,allowed,target,new Point()});
        args.RoutedEvent=route;
        target.RaiseEvent(args);
        if(afterDrop!=null) afterDrop();
        target.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.Background);
        return args.Effects;
    }
    static void WithDialog(Window owner,string title,Action open,Action<Window> inspect)
    {
        var driver=owner.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=owner.OwnedWindows.Cast<Window>().Single(w=>w.Title==title);
            try{dialog.UpdateLayout();inspect(dialog);}
            finally{if(dialog.IsVisible)dialog.Close();}
        }));
        open();
        driver.Task.GetAwaiter().GetResult();
    }
    static async Task EditIcon(Window settings,Action<Window> action)
    {
        var driver=settings.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
            var dialog=settings.OwnedWindows.Cast<Window>().Single(w=>w.Title=="编辑软件");
            try{dialog.UpdateLayout();action(dialog);}
            finally{if(dialog.IsVisible)dialog.Close();}
        }));
        Click(Find<Button>(settings,"EditEntry"));
        await driver.Task;
    }
    static void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    static bool PressKey(Window window,Key key)
    {
        var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),0,key)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
        Keyboard.FocusedElement.RaiseEvent(args);
        return args.Handled;
    }
    static void OpenContextMenuAt(Window window,Point point)
    {
        // Use WPF's mouse context-menu dispatch on the off-screen test window without moving the system pointer.
        window.UpdateLayout();
        var target=(UIElement)window.InputHitTest(point);
        var local=window.TranslatePoint(point,target);
        var service=typeof(ContextMenu).Assembly.GetType("System.Windows.Controls.PopupControlService",true);
        const BindingFlags members=BindingFlags.NonPublic | BindingFlags.Public;
        var current=service.GetProperty("Current",members|BindingFlags.Static).GetValue(null,null);
        var open=service.GetMethod("RaiseContextMenuOpeningEvent",members|BindingFlags.Instance,null,
            new[]{typeof(IInputElement),typeof(double),typeof(double),typeof(bool)},null);
        open.Invoke(current,new object[]{target,local.X,local.Y,true});
    }
    static async Task CheckMenuSettings(Window owner,ContextMenu menu,string message)
    {
        var item=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,"设置") && i.InputGestureText=="F5");
        var driver=owner.Dispatcher.InvokeAsync(()=>{
            var dialog=owner.OwnedWindows.Cast<Window>().SingleOrDefault(w=>w.IsVisible && w.Title=="启格设置");
            if(dialog==null)return false;
            dialog.Close();
            return true;
        },DispatcherPriority.Background);
        var peer=new MenuItemAutomationPeer(item);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        Assert(await driver.Task,message);
    }
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);

    static void CheckPanelShortcuts(Window window)
    {
        var search=Find<TextBox>(window,"Search");
        var bar=Find<Grid>(window,"SearchBar");
        var owner=new WindowInteropHelper(window).Handle;
        var original=new byte[256];
        GetKeyboardState(original);
        var control=new byte[256];
        control[0x11]=control[0xA2]=128;
        Action<Key> press=key=>{
            SetKeyboardState(control); // just the test UI thread, no system-wide key injection
            search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),0,key)
                {RoutedEvent=Keyboard.PreviewKeyDownEvent});
        };
        try
        {
            press(Key.F);
            Assert(bar.Opacity==1,"Ctrl+F reveals search");
            search.Text="marker";
            press(Key.F);
            Assert(bar.Opacity==0 && search.Text.Length==0 && window.IsVisible,"Ctrl+F again clears the filter and closes search");
            using (var timer=new System.Windows.Forms.Timer {Interval=100})
            {
                int ticks=0;
                bool sent=false,timeout=false;
                timer.Tick+=(s,e)=>{
                    var picker=GetActiveWindow();
                    if (picker==IntPtr.Zero || GetWindow(picker,4)!=owner) return;
                    if (++ticks==2)
                    {
                        SetKeyboardState(control);
                        sent=PostMessage(GetFocus(),0x100,new IntPtr('O'),new IntPtr(1));
                    }
                    if (ticks>25)
                    {
                        timeout=true;
                        PostMessage(picker,0x10,IntPtr.Zero,IntPtr.Zero);
                    }
                };
                timer.Start();
                press(Key.O);
                Assert(sent && !timeout && window.IsVisible,"Ctrl+O again cancels the native add-software picker");
            }
        }
        finally { SetKeyboardState(original); }
    }

    static void PressF5(Window window,UIElement target)
    {
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(window),0,Key.F5)
            {RoutedEvent=Keyboard.PreviewKeyDownEvent});
    }
    static void ClickSettingsAction(Window owner, string action)
    {
        owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(()=>{
            var settings=owner.OwnedWindows.Cast<Window>().Single(window=>window.Title=="启格设置");
            Click(Find<Button>(settings,action));
        }));
        Click(Find<Button>(owner,"SettingsButton"));
    }
    static T FindVisual<T>(DependencyObject node,string name) where T:FrameworkElement
    {
        var element=node as T;
        if(element!=null && element.Name==name)return element;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var child=FindVisual<T>(VisualTreeHelper.GetChild(node,i),name);
            if(child!=null)return child;
        }
        return null;
    }
    [DllImport("user32.dll")]static extern bool RegisterHotKey(IntPtr hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")]static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]static extern bool PostMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
    static Button FindLaunch(DependencyObject node)
    {
        if(node is Button)return (Button)node;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var b=FindLaunch(VisualTreeHelper.GetChild(node,i));if(b!=null)return b;}
        return null;
    }
}
