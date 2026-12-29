using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed class PetWallpaper : IDisposable
    {
        private readonly Func<CancellationToken,Task<byte[]>> download;
        private readonly Action<byte[],CancellationToken> apply;
        private CancellationTokenSource session;
        private bool changing;

        internal PetWallpaper(string dataDirectory) : this(new OnlineWallpaper(new HaoDownload(dataDirectory).Fetch).Next,
            (bytes,token)=>SetDesktop(Path.Combine(dataDirectory,"PetWallpapers"),bytes,token)) {}

        internal PetWallpaper(Func<CancellationToken,Task<byte[]>> download,Action<byte[],CancellationToken> apply)
        {
            this.download=download;
            this.apply=apply;
        }

        internal bool Enabled { get { return session!=null; } }
        internal bool Changing { get { return changing; } }
        internal string Failure { get;private set; }

        internal void Enable(bool value)
        {
            if(value==Enabled) return;
            if(value) session=new CancellationTokenSource();
            else Dispose();
        }

        internal async Task<bool?> Change()
        {
            if(!Enabled || changing) return null;
            changing=true;
            var current=session;
            var token=current.Token;
            Failure="未获取到高清原图\n已保留当前壁纸";
            try
            {
                var bytes=await download(token);
                token.ThrowIfCancellationRequested();
                if(bytes==null) return false;
                await Task.Run(()=>apply(bytes,token),token);
                token.ThrowIfCancellationRequested();
                return true;
            }
            catch(OperationCanceledException)
            {
                if(token.IsCancellationRequested) return null;
                Failure="已取消换壁纸";
                return false;
            }
            catch(Exception e)
            {
                if(current!=session) return null;
                Trace.TraceWarning("哲风壁纸 "+e.Message);
                if(e is System.Net.Http.HttpRequestException || e is TimeoutException)
                    Failure="哲风暂时无法连接\n请稍后再试";
                else if(e is FileNotFoundException || e is DllNotFoundException)
                    Failure="请检查系统 WebView2 运行时";
                return false;
            }
            finally { if(current==session) changing=false; }
        }

        public void Dispose()
        {
            if(session==null) return;
            var old=session;
            session=null;
            changing=false;
            old.Cancel();
            old.Dispose();
        }

        [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern bool SystemParametersInfo(uint action,uint param,string value,uint flags);

        private static string ActiveEngine()
        {
            foreach(string name in new[]{"wallpaper32","wallpaper64"})
            {
                foreach(var process in Process.GetProcessesByName(name))
                using(process)
                {
                    try
                    {
                        var exe=process.MainModule.FileName;
                        if(exe.EndsWith(@"\steamapps\common\wallpaper_engine\"+name+".exe",StringComparison.OrdinalIgnoreCase) &&
                            FileVersionInfo.GetVersionInfo(exe).ProductName=="Wallpaper Engine") return exe;
                    }
                    catch(Win32Exception) { }
                    catch(InvalidOperationException) { }
                    catch(IOException) { }
                }
            }
            return null;
        }

        internal static string SavePhoto(string root,byte[] bytes,bool engine)
        {
            Directory.CreateDirectory(root);
            // Alternate paths so both Windows and the live renderer notice a change.
            string a=Path.Combine(root,"A"),b=Path.Combine(root,"B");
            string dir=LastWrite(a)>LastWrite(b) ? b : a;
            Directory.CreateDirectory(dir);
            var extension=WallpaperOriginals.Extension(bytes);
            if(extension==".webp")
            {
                bytes=WallpaperOriginals.WebPToPng(bytes);
                extension=".png";
            }
            string file="desktop"+extension;
            string image=Path.Combine(dir,file);
            File.WriteAllBytes(image,bytes);
            if(engine)
            {
                // Only our local, script-free page is passed to Wallpaper Engine.
                File.WriteAllText(Path.Combine(dir,"index.html"),
                    "<!doctype html><style>body{margin:0;background:#111 url("+file+") center/cover no-repeat;height:100vh}</style>");
                File.WriteAllText(Path.Combine(dir,"project.json"),
                    "{\"title\":\"Qige Wallpaper\",\"type\":\"web\",\"file\":\"index.html\",\"preview\":\""+file+"\"}");
            }
            return image;
        }

        private static DateTime LastWrite(string folder)
        {
            DateTime jpg=File.GetLastWriteTimeUtc(Path.Combine(folder,"desktop.jpg"));
            DateTime png=File.GetLastWriteTimeUtc(Path.Combine(folder,"desktop.png"));
            return jpg>png ? jpg : png;
        }

        private static void SetDesktop(string root,byte[] bytes,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // The user may have changed displays while the official site was downloading.
            if(!WallpaperOriginals.Fits(bytes,WallpaperOriginals.RequiredSize())) throw new InvalidDataException();
            string engine=ActiveEngine();
            string path=SavePhoto(root,bytes,engine!=null);
            token.ThrowIfCancellationRequested();
            if(!SystemParametersInfo(0x0014,0,path,0x0001|0x0002))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if(engine==null || token.IsCancellationRequested) return;
            var project=Path.Combine(Path.GetDirectoryName(path),"project.json");
            using(var control=Process.Start(new ProcessStartInfo(engine,"-control openWallpaper -file \""+project+"\"") {
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=Path.GetDirectoryName(engine)
            }))
            {
                if(control==null || (control.WaitForExit(1500) && control.ExitCode!=0))
                    throw new InvalidOperationException("Wallpaper Engine 未响应");
            }
        }
    }
}
