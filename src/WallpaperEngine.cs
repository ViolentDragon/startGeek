using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Qige
{
    // Steam handles account access. Only installed Workshop items and the user's own
    // projects are eligible, never the bundled wallpapers or an application's EXE.
    internal sealed class WallpaperEngine
    {
        private readonly Func<string> running;
        private readonly Action start;
        private readonly Func<string,string,string> control;
        private readonly WallpaperRotation rotation;
        private readonly object switching=new object();

        internal WallpaperEngine(Func<string> running=null,Action start=null,Func<string,string,string> control=null,string rotationFile=null)
        {
            this.running=running ?? Active;
            this.start=start ?? StartSteam;
            this.control=control ?? Control;
            rotation=new WallpaperRotation(rotationFile);
        }

        internal static string Active()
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

        private static void StartSteam()
        {
            using(var key=Registry.ClassesRoot.OpenSubKey(@"steam\shell\open\command"))
                if(key==null) throw new FileNotFoundException("未安装 Steam");
            DesktopShell.Open("steam://rungameid/431960");
        }

        internal async Task<string> Change(Action<string> status,CancellationToken token)
        {
            var engine=await Task.Run(running,token);
            token.ThrowIfCancellationRequested();
            if(engine==null)
            {
                if(status!=null) status("正在启动壁纸引擎\n如需登录，请在 Steam 完成");
                try { start(); }
                catch(Exception e)
                {
                    Trace.TraceWarning("Steam "+e.Message);
                    return "请先安装并打开 Steam\n启动 Wallpaper Engine";
                }
                var wait=Stopwatch.StartNew();
                while(engine==null && wait.Elapsed<TimeSpan.FromMinutes(2))
                {
                    await Task.Delay(1000,token);
                    engine=await Task.Run(running,token);
                }
                if(engine==null) return "请在 Steam 登录并启动\nWallpaper Engine";
                // The engine process appears before its command channel is ready.
                await Task.Delay(1500,token);
            }
            token.ThrowIfCancellationRequested();
            if(status!=null) status("正在从你的壁纸库随机选择…");
            return await Task.Run(()=>{
                lock(switching)
                {
                    token.ThrowIfCancellationRequested();
                    return Switch(engine,token);
                }
            },token);
        }

        private string Switch(string engine,CancellationToken token)
        {
            var current=(control(engine,null) ?? "").Trim().Trim('"').Replace('/','\\');
            // Workshop numbers and local project names are separate namespaces.
            var entries=Folders(engine).ToDictionary(
                dir=>Path.GetFileName(Path.GetDirectoryName(dir))+"/"+Path.GetFileName(dir),
                StringComparer.OrdinalIgnoreCase);
            var currentId=entries.FirstOrDefault(pair=>current.StartsWith(pair.Value+"\\",StringComparison.OrdinalIgnoreCase)).Key;
            foreach(var id in rotation.Candidates(entries.Keys,currentId))
            {
                token.ThrowIfCancellationRequested();
                var dir=entries[id];
                if(!Playable(dir)) continue;
                token.ThrowIfCancellationRequested();
                control(engine,Path.Combine(dir,"project.json"));
                rotation.Record(id);
                return null;
            }
            return "没有其他可用壁纸\n请在创意工坊订阅并下载";
        }

        internal static IEnumerable<string> Folders(string engine)
        {
            var install=Path.GetDirectoryName(engine);
            var steamApps=Directory.GetParent(install).Parent.FullName;
            var workshop=Path.Combine(steamApps,"workshop","content","431960");
            var own=Path.Combine(install,"projects","myprojects");
            if(Directory.Exists(workshop))
                foreach(var dir in Directory.EnumerateDirectories(workshop))
                    if(Path.GetFileName(dir).All(c=>c>='0' && c<='9')) yield return dir;
            if(Directory.Exists(own))
                foreach(var dir in Directory.EnumerateDirectories(own)) yield return dir;
        }

        [DataContract]
        private sealed class Project
        {
            [DataMember(Name="type")] public string Type {get;set;}
            [DataMember(Name="file")] public string File {get;set;}
        }

        internal static bool Playable(string folder)
        {
            try
            {
                var json=Path.Combine(folder,"project.json");
                if(!File.Exists(json)) return false;
                Project item;
                using(var input=File.OpenRead(json))
                {
                    if(input.Length>4*1024*1024) return false;
                    item=(Project)new DataContractJsonSerializer(typeof(Project)).ReadObject(input);
                }
                if(item==null || String.IsNullOrWhiteSpace(item.File) || Path.IsPathRooted(item.File) || item.File.Contains(":")) return false;
                var file=Path.GetFullPath(Path.Combine(folder,item.File));
                if(!file.StartsWith(folder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) return false;
                string extension=Path.GetExtension(file).ToLowerInvariant();
                switch((item.Type ?? "").ToLowerInvariant())
                {
                    case "scene":
                        return (extension==".json" || extension==".pkg") &&
                            (File.Exists(file) || File.Exists(Path.Combine(folder,"scene.pkg")));
                    case "video":
                        return (extension==".mp4" || extension==".webm" || extension==".mkv" || extension==".avi" || extension==".mov") && File.Exists(file);
                    case "web":
                        return (extension==".html" || extension==".htm") && File.Exists(file);
                    default: return false;
                }
            }
            catch(IOException) { return false; }
            catch(UnauthorizedAccessException) { return false; }
            catch(SerializationException) { return false; }
            catch(ArgumentException) { return false; }
            catch(NotSupportedException) { return false; }
        }

        // A null project requests the primary monitor's current wallpaper.
        internal static string Control(string engine,string project)
        {
            var args=project==null ? "-control getWallpaper" : "-control openWallpaper -file \""+project+"\"";
            var info=new ProcessStartInfo(engine,args) {
                UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=Path.GetDirectoryName(engine),RedirectStandardOutput=project==null
            };
            if(project==null) info.StandardOutputEncoding=Encoding.UTF8;
            using(var process=Process.Start(info))
            {
                if(process==null) throw new InvalidOperationException("Wallpaper Engine 未启动");
                var result=project==null ? process.StandardOutput.ReadToEndAsync() : null;
                if(!process.WaitForExit(3000) || process.ExitCode!=0)
                    throw new InvalidOperationException("Wallpaper Engine 未响应");
                return result!=null && result.Wait(500) ? result.Result.Trim() : null;
            }
        }
    }
}
