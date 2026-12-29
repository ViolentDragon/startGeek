using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Qige;

// Exercise the upgrade assistant against the actual, previously verified release cache.
internal static class UpgradeAssistantTests
{
    private static string cache, work;
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new Exception(message);
        Console.WriteLine("PASS "+message);
    }

    private sealed class Assets : HttpMessageHandler
    {
        public readonly List<string> Names=new List<string>();
        public bool Broken;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            string name=Path.GetFileName(request.RequestUri.AbsolutePath);
            string path="/releases/download/v3.2.70/"+name;
            string direct=AppUpdate.ProjectUrl+path;
            if(request.RequestUri.AbsoluteUri!=direct && request.RequestUri.AbsoluteUri!="https://gh-proxy.com/"+direct &&
                request.RequestUri.AbsoluteUri!=AppUpdate.GiteeUrl+path)
                throw new Exception("Unexpected asset URL");
            Names.Add(name);
            string file=name=="Qige.exe" ? "download-v3.2.70.exe" : "download-v3.2.70-"+name;
            var bytes=File.ReadAllBytes(Path.Combine(cache,file));
            if(Broken && name!="Qige.exe") bytes[0]^=1;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content=new ByteArrayContent(bytes) });
        }
    }

    private sealed class Transfers : List<UpdateProgress>, IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) { Add(value); }
    }

    private sealed class Throttled : HttpMessageHandler
    {
        internal string Manifest;
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            Requests++;
            if(Requests==1 && request.RequestUri.Host=="api.github.com")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            if(Requests==2 && request.RequestUri.AbsoluteUri==AppUpdate.ProjectUrl+"/releases/latest/download/Qige-update.json")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Manifest)});
            throw new Exception("Unexpected request "+request.RequestUri);
        }
    }

    // This historical feed contains three patches and an unrelated helper asset.
    // The selected launcher's version chooses the patch, regardless of the assistant's version.
    private static UpdateRelease ArchivedRelease(Version from)
    {
        var names=new List<string>();
        foreach(string name in new[]{"Qige.exe","Qige-from-v3.2.67.delta","Qige-from-v3.2.68.delta","Qige-from-v3.2.69.delta"})
        {
            string file=Path.Combine(cache,name=="Qige.exe" ? "download-v3.2.70.exe" : "download-v3.2.70-"+name);
            names.Add("{\"name\":\""+name+"\",\"size\":"+new FileInfo(file).Length+
                ",\"state\":\"uploaded\",\"digest\":\"sha256:"+UpgradeAssistant.Fingerprint(file).Replace("-","").ToLowerInvariant()+
                "\",\"browser_download_url\":\""+AppUpdate.ProjectUrl+"/releases/download/v3.2.70/"+name+"\"}");
        }
        string json="{\"tag_name\":\"v3.2.70\",\"assets\":[{\"name\":\"Qige-Upgrade.exe\"},"+String.Join(",",names)+"]}";
        var throttled=new Throttled { Manifest=json };
        using(var client=new HttpClient(throttled))
        {
            var release=AppUpdate.CheckLatest(client,CancellationToken.None,from).GetAwaiter().GetResult();
            Check(throttled.Requests==2 && release.Version==new Version(3,2,70),"HTTP 403 falls back to the official release manifest");
            return release;
        }
    }

    private static void TestUpgrade(int build,bool broken,bool rollback)
    {
        var from=new Version(3,2,build);
        var stage=Path.Combine(work,".qige-update-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        string target=Path.Combine(work,"启格 旧版.exe"), package=Path.Combine(stage,"Qige.exe");
        File.Copy(Path.Combine(cache,"download-v"+from+".exe"),target);
        File.SetAttributes(target,FileAttributes.ReadOnly);
        string original=UpgradeAssistant.Fingerprint(target);
        try
        {
            Check(UpgradeAssistant.Inspect(target)==from,"recognizes a renamed "+from);
            var assets=new Assets { Broken=broken };
            var transfers=new Transfers();
            var release=ArchivedRelease(from);
            AppUpdate.DownloadPackage(release,target,package,transfers,CancellationToken.None,new HttpClient(assets))
                .GetAwaiter().GetResult();
            var last=transfers[transfers.Count-1];
            Check(last.Label.Contains("GitHub") && last.Label.Contains("/s") && last.BytesPerSecond>0,
                "the assistant displays the transfer rate and actual source");
            Check(transfers[0].Received==0 && transfers[0].Total==(release.Delta ?? release).Size &&
                last.Total==last.Received && last.Percent==100 && last.IsDelta==(build>=67 && !broken) &&
                last.Total==(last.IsDelta ? release.Delta.Size : release.Size) && last.Label.Contains(" / "),
                "actual download size and completed transfer match "+last.Label);
            if(broken) Check(transfers.Exists(p=>!p.IsDelta && p.Received==0 && p.Total==release.Size),
                "a failed patch resets bytes and total before the full transfer");
            string patch=UpdateDelta.AssetName(from);
            string expected=build<67 ? "Qige.exe" : broken ? String.Join(",",patch,patch,patch,"Qige.exe") : patch;
            Check(String.Join(",",assets.Names)==expected && UpgradeAssistant.Fingerprint(target)==original,
                "verified download leaves old app intact, requested "+expected);
            if(build==69 && !broken)
            {
                bool rejected=false;
                try { UpgradeAssistant.Install(target,"changed",stage,release,p=>{}); }
                catch(InvalidDataException) { rejected=true; }
                Check(rejected && UpgradeAssistant.Fingerprint(target)==original,"changed source cannot be overwritten");
                var preview=UpgradeAssistant.CreateWindow(target,(token,v)=>Task.FromResult(release));
                Show(preview);
                Check(((Button)preview.FindName("Upgrade")).IsEnabled && ((TextBlock)preview.FindName("Heading")).Text.Contains("3.2.70"),
                    "the installed program and available version populate the update window");
                preview.Close();
            }
            bool launched=false;
            try
            {
                UpgradeAssistant.Install(target,original,stage,release,path=>{
                    launched=path==target && UpgradeAssistant.Inspect(path)==release.Version;
                    if(rollback) throw new IOException("Simulated start failure");
                });
            }
            catch(IOException) { if(!rollback) throw; }
            if(rollback)
                Check(launched && UpgradeAssistant.Fingerprint(target)==original,"startup failure restores the exact original");
            else
            {
                AppUpdate.VerifyPackage(target,release.Version,release.Hash);
                Check(launched && UpgradeAssistant.Fingerprint(Path.Combine(stage,"previous.exe"))==original,
                    "read-only "+from+" upgraded in place to the selected release with a backup");
                if(build==69)
                {
                    var current=UpgradeAssistant.CreateWindow(target,(token,v)=>Task.FromResult(release));
                    Show(current);
                    Check(!((Button)current.FindName("Upgrade")).IsEnabled && ((TextBlock)current.FindName("Heading")).Text=="无需更新",
                        "already current version cannot be installed again");
                    current.Close();
                }
            }
        }
        finally
        {
            AppUpdate.CleanStage(stage);
            File.SetAttributes(target,FileAttributes.Normal);
            File.Delete(target);
        }
        Check(!Directory.Exists(stage),"read-only backup and stage cleaned");
    }

    private static void Show(Window window)
    {
        window.WindowStartupLocation=WindowStartupLocation.Manual;
        window.Left=-5000;
        window.ShowActivated=false;
        window.ShowInTaskbar=false;
        window.Show();
        window.UpdateLayout();
        window.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
    }

    private static void Render(Window window,string name)
    {
        window.UpdateLayout();
        var view=(FrameworkElement)window.Content;
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),96,96,PixelFormats.Pbgra32);
        bmp.Render(view);
        var enc=new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(Path.Combine(work,name+".png"))) enc.Save(f);
    }

    private static void WaitUntil(Window window,Func<bool> done)
    {
        var start=DateTime.UtcNow;
        while(!done())
        {
            window.Dispatcher.Invoke(new Action(()=>{}),DispatcherPriority.ApplicationIdle);
            if(DateTime.UtcNow-start>TimeSpan.FromSeconds(100)) throw new TimeoutException(((TextBlock)window.FindName("Status")).Text);
            Thread.Sleep(25);
        }
    }

    private static void OnlineClick()
    {
        string target=Path.Combine(work,"旧版 启格.exe");
        File.Copy(Path.Combine(cache,"download-v3.2.69.exe"),target);
        File.SetAttributes(target,FileAttributes.ReadOnly);
        bool started=false;
        UpdateRelease latest=null;
        var window=UpgradeAssistant.CreateWindow(target,async (token,installed)=>{
            latest=await AppUpdate.Check(token,installed);
            return latest;
        },()=>null,path=>started=path==target);
        try
        {
            Show(window);
            var button=(Button)window.FindName("Upgrade");
            var status=(TextBlock)window.FindName("Status");
            WaitUntil(window,()=>button.IsEnabled);
            Check(latest!=null && latest.Version>new Version(3,2,70) && button.Content.ToString()=="立即更新",
                "resolved latest official release from GitHub: "+(latest==null ? status.Text : latest.Version.ToString()));
            Render(window,"preview");
            // Model a real WPF click on the dispatcher's UI synchronization context.
            window.Dispatcher.Invoke(new Action(()=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))),
                DispatcherPriority.Normal);
            WaitUntil(window,()=>button.Visibility!=Visibility.Visible || button.IsEnabled);
            Check(started,"single click downloads, verifies, replaces and requests a restart: "+status.Text);
            AppUpdate.VerifyPackage(target,latest.Version,latest.Hash);
            Check(Directory.GetDirectories(work,".qige-update-*").Length==0,"the live upgrade leaves no staged files");
        }
        finally
        {
            window.Close();
            File.SetAttributes(target,FileAttributes.Normal);
            File.Delete(target);
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            cache=Path.GetFullPath(args[0]);
            work=Path.Combine(cache,"upgrade-assistant","check-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            Console.WriteLine(work);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            foreach(int build in new[]{66,67,68,69}) TestUpgrade(build,false,false);
            TestUpgrade(69,true,true);
            if(args.Length>1 && args[1]=="--online") OnlineClick();
            bool rejected=false;
            try { UpgradeAssistant.Inspect(typeof(UpgradeAssistantTests).Assembly.Location); } catch(InvalidDataException) { rejected=true; }
            Check(rejected,"refuses a different product");
            using(var running=UpgradeAssistant.Running())
                Console.WriteLine(running==null ? "No running launcher detected." : "Detected Qige "+UpgradeAssistant.Inspect(running.MainModule.FileName));
            app.Shutdown();
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error.GetType().Name+" "+error.Message); Console.Error.WriteLine(error.StackTrace); return 1; }
    }
}
