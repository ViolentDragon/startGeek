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
using Qige;

// Exercise the upgrade assistant against the actual, previously verified release cache.
internal static class Upgrade70Tests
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
            if(request.RequestUri.AbsoluteUri!=AppUpdate.ProjectUrl+"/releases/download/v3.2.70/"+name)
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

    private static void TestUpgrade(int build,bool broken,bool rollback)
    {
        var from=new Version(3,2,build);
        var stage=Path.Combine(work,".qige-update-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        string target=Path.Combine(work,"启格 旧版.exe"), package=Path.Combine(stage,"Qige.exe");
        File.Copy(Path.Combine(cache,"download-v"+from+".exe"),target);
        File.SetAttributes(target,FileAttributes.ReadOnly);
        string original=Upgrade70.Fingerprint(target);
        try
        {
            Check(Upgrade70.Inspect(target)==from,"recognizes a renamed "+from);
            var assets=new Assets { Broken=broken };
            var transfers=new Transfers();
            var release=Upgrade70.Release(from);
            AppUpdate.DownloadPackage(release,target,package,transfers,CancellationToken.None,new HttpClient(assets))
                .GetAwaiter().GetResult();
            var last=transfers[transfers.Count-1];
            Check(transfers[0].Received==0 && transfers[0].Total==(release.Delta ?? release).Size &&
                last.Total==last.Received && last.Percent==100 && last.IsDelta==(build>=67 && !broken) &&
                last.Total==(last.IsDelta ? release.Delta.Size : release.Size) && last.Label.Contains(" / "),
                "actual download size and completed transfer match "+last.Label);
            if(broken) Check(transfers.Exists(p=>!p.IsDelta && p.Received==0 && p.Total==release.Size),
                "a failed patch resets bytes and total before the full transfer");
            string expected=build<67 ? "Qige.exe" : UpdateDelta.AssetName(from)+(broken ? ",Qige.exe" : "");
            Check(String.Join(",",assets.Names)==expected && Upgrade70.Fingerprint(target)==original,
                "verified download leaves old app intact, requested "+expected);
            if(build==69 && !broken)
            {
                bool rejected=false;
                try { Upgrade70.Install(target,"changed",stage,p=>{}); }
                catch(InvalidDataException) { rejected=true; }
                Check(rejected && Upgrade70.Fingerprint(target)==original,"changed source cannot be overwritten");
                Render(Upgrade70.CreateWindow(target),"preview");
            }
            bool launched=false;
            try
            {
                Upgrade70.Install(target,original,stage,path=>{
                    launched=path==target && Upgrade70.Inspect(path)==Upgrade70.Destination;
                    if(rollback) throw new IOException("Simulated start failure");
                });
            }
            catch(IOException) { if(!rollback) throw; }
            if(rollback)
                Check(launched && Upgrade70.Fingerprint(target)==original,"startup failure restores the exact original");
            else
            {
                AppUpdate.VerifyPackage(target,Upgrade70.Destination,Upgrade70.Digest);
                Check(launched && Upgrade70.Fingerprint(Path.Combine(stage,"previous.exe"))==original,
                    "read-only "+from+" upgraded in place to the pinned release with a backup");
                if(build==69)
                {
                    var current=Upgrade70.CreateWindow(target);
                    Check(!((Button)current.FindName("Upgrade")).IsEnabled,"already current version cannot be installed again");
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

    private static void Render(Window window,string name)
    {
        window.WindowStartupLocation=WindowStartupLocation.Manual;
        window.Left=-5000;
        window.ShowActivated=false;
        window.ShowInTaskbar=false;
        window.Show();
        window.UpdateLayout();
        var view=(FrameworkElement)window.Content;
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth),(int)Math.Ceiling(view.ActualHeight),96,96,PixelFormats.Pbgra32);
        bmp.Render(view);
        var enc=new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(Path.Combine(work,name+".png"))) enc.Save(f);
        window.Close();
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            cache=Path.GetFullPath(args[0]);
            work=Path.Combine(cache,"upgrade70","check-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            Console.WriteLine(work);
            var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
            foreach(int build in new[]{66,67,68,69}) TestUpgrade(build,false,false);
            TestUpgrade(69,true,true);
            if(args.Length>1 && args[1]=="--online")
            {
                string original=Path.Combine(cache,"download-v3.2.69.exe");
                string package=Path.Combine(work,"Qige.exe");
                var online=Upgrade70.Release(Upgrade70.Inspect(original));
                AppUpdate.DownloadPackage(online,original,package,null,CancellationToken.None).GetAwaiter().GetResult();
                AppUpdate.VerifyPackage(package,Upgrade70.Destination,Upgrade70.Digest);
                Check(true,"public GitHub download verifies against the original v3.2.70 digest");
                File.Delete(package);
            }
            bool rejected=false;
            try { Upgrade70.Inspect(typeof(Upgrade70Tests).Assembly.Location); } catch(InvalidDataException) { rejected=true; }
            Check(rejected,"refuses a different product");
            using(var running=Upgrade70.Running())
                Console.WriteLine(running==null ? "No running launcher detected." : "Detected Qige "+Upgrade70.Inspect(running.MainModule.FileName));
            app.Shutdown();
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
