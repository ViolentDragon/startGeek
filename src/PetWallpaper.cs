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
        private Task<byte[]> prepared;
        private bool changing;

        internal PetWallpaper(string dataDirectory) : this(new OnlineWallpaper(WallpaperOriginals.Folder(dataDirectory)).Next,
            (bytes,token)=>SetDesktop(Path.Combine(dataDirectory,"PetWallpapers"),bytes,token)) {}

        internal PetWallpaper(Func<CancellationToken,Task<byte[]>> download,Action<byte[],CancellationToken> apply)
        {
            this.download=download;
            this.apply=apply;
        }

        internal bool Enabled { get { return session!=null; } }
        internal bool Missing { get { return prepared!=null && prepared.IsCompleted && !Ready; } }

        internal void Refresh()
        {
            if(!Enabled) return;
            Dispose();
            Enable(true);
        }
        internal bool Ready { get { return prepared!=null && prepared.Status==TaskStatus.RanToCompletion && prepared.Result!=null; } }

        internal void Enable(bool value)
        {
            if(Enabled==value) return;
            if(!value) { Dispose();return; }
            session=new CancellationTokenSource();
            Prepare(session.Token);
        }

        // Hold just the next encoded image in memory. Prefetch never applies it.
        private void Prepare(CancellationToken token)
        {
            prepared=Task.Run(async ()=>{
                try
                {
                    token.ThrowIfCancellationRequested();
                    return await download(token).ConfigureAwait(false);
                }
                catch(OperationCanceledException) { return null; }
                catch(Exception e) { Trace.TraceWarning("壁纸下载失败 "+e.Message);return null; }
            });
        }

        internal async Task<bool?> Change()
        {
            if(!Enabled || changing) return null;
            changing=true;
            var current=session;
            var token=current.Token;
            try
            {
                if(prepared.IsCompleted && !Ready) Prepare(token);
                var bytes=await prepared;
                token.ThrowIfCancellationRequested();
                if(bytes==null) return false;
                await Task.Run(()=>apply(bytes,token),token);
                token.ThrowIfCancellationRequested();
                Prepare(token);
                return true;
            }
            catch(OperationCanceledException) { return null; }
            catch(Exception e)
            {
                Trace.TraceWarning("壁纸设置失败 "+e.Message);
                if(current==session && e is InvalidDataException) Prepare(token);
                return false;
            }
            finally { if(current==session) changing=false; }
        }

        public void Dispose()
        {
            if(session==null) return;
            var old=session;
            session=null;
            prepared=null;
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
            // A monitor can change between prefetch and the click.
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
