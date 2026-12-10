using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qige
{
    internal enum MusicWindowAction { Background, Hide, Show }

    internal sealed class IslandTrack
    {
        public string Title, Artist;
        public bool Playing;
        public ImageSource Cover;
        public Func<Task<bool>> Previous, PlayPause, Next;
    }

    internal sealed class IslandPlayback
    {
        private const string ManagerName="Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows, ContentType=WindowsRuntime";
        private readonly IslandNetEaseMetadata netEase=new IslandNetEaseMetadata();
        private object manager;
        private string lastTarget, playerKey, coverKey;
        private ImageSource cover;
        private DateTime nextCoverAttempt;

        private static object Property(object obj,string name) { return obj.GetType().GetProperty(name).GetValue(obj); }
        private static object Invoke(object obj,string name) { return obj.GetType().GetMethod(name).Invoke(obj,null); }
        private static Task<object> Call(object obj,string name) { return WinRtOperation.Call(obj,obj.GetType().GetMethod(name)); }

        internal static string PlayerKey(string target)
        {
            if (String.IsNullOrWhiteSpace(target)) return "cloudmusic";
            if (target.StartsWith(AppEntry.ShellPrefix,StringComparison.OrdinalIgnoreCase)) return target.Substring(AppEntry.ShellPrefix.Length);
            if (target=="mswindowsmusic:") return target;
            if (target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
            {
                var link=LauncherFiles.ReadShortcut(target,false);
                if (link!=null) target=link.Target;
            }
            return Path.GetFileNameWithoutExtension(target);
        }

        internal static bool Matches(string key,string id)
        {
            if (String.IsNullOrEmpty(key) || String.IsNullOrEmpty(id)) return false;
            var comparison=StringComparison.OrdinalIgnoreCase;
            if (key.Equals(id,comparison)) return true;
            if (key=="mswindowsmusic:")
                return id.StartsWith("Microsoft.ZuneMusic_8wekyb3d8bbwe!",comparison) ||
                    id.StartsWith("Microsoft.WindowsMediaPlayer_8wekyb3d8bbwe!",comparison);
            string leaf=id.Split('\\','/').Last();
            if (leaf.EndsWith(".exe",comparison)) leaf=leaf.Substring(0,leaf.Length-4);
            if (leaf.Equals(key,comparison) || leaf.EndsWith("!"+key,comparison)) return true;
            if (!key.Equals("cloudmusic",comparison)) return false;
            return leaf.Equals("Netease.CloudMusic",comparison) || leaf.Equals("com.netease.cloudmusic",comparison) ||
                leaf.Equals("NetEaseMusic",comparison) || leaf.Equals("NetEaseCloudMusic",comparison) ||
                leaf.Equals("网易云音乐",comparison) || leaf.StartsWith("NetEase.CloudMusic_",comparison);
        }

        internal static Task<bool> ToggleNetEaseWithoutSession(string target) { return Task.FromResult(SendNetEaseControl(target,0)); }
        internal static Task<bool> PreviousNetEaseWithoutSession(string target) { return Task.FromResult(SendNetEaseControl(target,-52)); }
        internal static Task<bool> NextNetEaseWithoutSession(string target) { return Task.FromResult(SendNetEaseControl(target,52)); }

        private static bool SendNetEaseControl(string target,int offset)
        {
            if (!Matches("cloudmusic",PlayerKey(target))) return false;
            IntPtr player=NetEaseWindow(MusicExecutable(target));
            if (player==IntPtr.Zero) return false;

            IntPtr popup=GetLastActivePopup(player);
            if (popup!=player && IsWindowVisible(popup)) return false;
            var renderer=NetEaseRenderer(player);
            NativeRect main,render;
            if (renderer==IntPtr.Zero || !GetClientRect(player,out main) || !GetClientRect(renderer,out render)) return false;
            int dpi=(int)GetDpiForWindow(player);
            NativePoint point;
            if (!TryNetEaseFooterPoint(main.Right,main.Bottom,dpi,offset,out point)) return false;

            // The standard desktop player uses a renderer that fills the main client area. Mini windows use another layout.
            if (Math.Abs(render.Right-main.Right)>4 || Math.Abs(render.Bottom-main.Bottom)>4) return false;
            MapWindowPoints(player,renderer,ref point,1);
            if (point.X<0 || point.X>=render.Right || point.Y<0 || point.Y>=render.Bottom) return false;

            // Send the click directly to the NetEase renderer. The window can stay hidden and the pointer stays put.
            var position=new IntPtr((point.Y<<16)|(point.X&0xffff));
            const int MouseMove=0x0200,LeftDown=0x0201,LeftUp=0x0202;
            if (!PostMessage(renderer,MouseMove,IntPtr.Zero,position) || !PostMessage(renderer,LeftDown,new IntPtr(1),position)) return false;
            return PostMessage(renderer,LeftUp,IntPtr.Zero,position);
        }

        internal static bool TryNetEaseFooterPoint(int width,int height,int dpi,int offset,out NativePoint point)
        {
            point=new NativePoint();
            if (dpi<=0 || width<720*dpi/96 || height<420*dpi/96) return false;
            point.X=width/2+(int)Math.Round(offset*dpi/96.0);
            point.Y=height-(int)Math.Round(40*dpi/96.0);
            return true;
        }

        private static IntPtr NetEaseRenderer(IntPtr player)
        {
            IntPtr renderer=IntPtr.Zero;
            EnumChildWindows(player,(window,state)=>{
                var kind=new StringBuilder(40);
                GetClassName(window,kind,kind.Capacity);
                if (kind.ToString()!="Chrome_RenderWidgetHostHWND") return true;
                renderer=window;
                return false;
            },IntPtr.Zero);
            return renderer;
        }

        internal static string MusicExecutable(string target)
        {
            if (String.IsNullOrEmpty(target) || target.StartsWith(AppEntry.ShellPrefix,StringComparison.OrdinalIgnoreCase)) return null;
            if (target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
            {
                var link=LauncherFiles.ReadShortcut(target,false);
                target=link==null ? null : link.Target;
            }
            return target!=null && target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ? target : null;
        }

        internal static async Task<bool> SetNetEaseWindow(string executable,bool show)
        {
            IntPtr window=NetEaseWindow(executable);
            if (window==IntPtr.Zero) return false;
            if (show)
            {
                if (IsIconic(window) || !IsWindowVisible(window))
                {
                    ShowWindowAsync(window,IsIconic(window) ? 9 : 5);
                    for (int i=0; i<5 && (!IsWindowVisible(window) || IsIconic(window)); i++) await Task.Delay(30);
                }
                SetForegroundWindow(window);
            }
            else if (IsWindowVisible(window)) ShowWindowAsync(window,0);
            return true;
        }

        internal static bool MinimizeRunningPlayer(string executable)
        {
            if (String.IsNullOrEmpty(executable)) return false;
            var processes=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        var window=process.MainWindowHandle;
                        if (window==IntPtr.Zero || !IsExecutable(process,executable)) continue;
                        if (!IsIconic(window)) ShowWindowAsync(window,6);
                        return true;
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
                return false;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static bool IsExecutable(Process process,string executable)
        {
            return executable==null || String.Equals(process.MainModule.FileName,executable,StringComparison.OrdinalIgnoreCase);
        }

        private static IntPtr NetEaseWindow(string executable)
        {
            var processes=Process.GetProcessesByName("cloudmusic");
            try
            {
                var ids=new HashSet<uint>();
                foreach (var process in processes)
                {
                    try
                    {
                        if (IsExecutable(process,executable))
                            ids.Add((uint)process.Id);
                    }
                    catch (System.ComponentModel.Win32Exception) { }
                    catch (InvalidOperationException) { }
                }
                if (ids.Count==0) return IntPtr.Zero;
                IntPtr player=IntPtr.Zero;
                EnumWindows((window,state)=>{
                    uint owner;
                    GetWindowThreadProcessId(window,out owner);
                    if (!ids.Contains(owner) || GetWindow(window,4)!=IntPtr.Zero) return true;
                    var kind=new StringBuilder(32);
                    GetClassName(window,kind,kind.Capacity);
                    if (kind.ToString()!="OrpheusBrowserHost") return true;
                    player=window;
                    return false;
                },IntPtr.Zero);
                return player;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left,Top,Right,Bottom; }
        [StructLayout(LayoutKind.Sequential)] internal struct NativePoint { public int X,Y; }

        private delegate bool EnumWindowCallback(IntPtr window,IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback,IntPtr state);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent,EnumWindowCallback callback,IntPtr state);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window,uint command);
        [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window,out NativeRect rect);
        [DllImport("user32.dll")] private static extern int MapWindowPoints(IntPtr source,IntPtr destination,ref NativePoint point,uint count);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll",EntryPoint="PostMessageW")] private static extern bool PostMessage(IntPtr window,int message,IntPtr keyState,IntPtr position);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window,int command);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int length);

        internal async Task<IslandTrack> Read(string target)
        {
            if (playerKey==null || lastTarget!=target) { playerKey=PlayerKey(target); lastTarget=target; }
            if (!Matches("cloudmusic",playerKey)) return await ReadSession();

            IslandTrack session=null;
            try { session=await ReadSession(); }
            catch (NotSupportedException) { }
            catch (UnauthorizedAccessException) { }
            catch (COMException) { }
            catch (System.Reflection.TargetInvocationException) { }
            if (session!=null && session.Cover!=null && session.PlayPause!=null &&
                !String.IsNullOrWhiteSpace(session.Title) && !String.IsNullOrWhiteSpace(session.Artist))
            {
                AddNetEaseControls(session,target);
                return session;
            }

            var local=await netEase.Read(target);
            if (session==null) return local;
            AddNetEaseControls(session,target);
            if (local==null) return session;
            if (String.IsNullOrWhiteSpace(session.Title)) session.Title=local.Title;
            if (String.Equals(session.Title,local.Title,StringComparison.Ordinal) &&
                (String.IsNullOrWhiteSpace(session.Artist) || String.Equals(session.Artist,local.Artist,StringComparison.Ordinal)))
            {
                if (String.IsNullOrWhiteSpace(session.Artist)) session.Artist=local.Artist;
                if (session.Cover==null) session.Cover=local.Cover;
            }
            return session;
        }

        internal static void AddNetEaseControls(IslandTrack track,string target)
        {
            if (track.Previous==null) track.Previous=()=>PreviousNetEaseWithoutSession(target);
            if (track.PlayPause==null) track.PlayPause=()=>ToggleNetEaseWithoutSession(target);
            if (track.Next==null) track.Next=()=>NextNetEaseWithoutSession(target);
        }

        private async Task<IslandTrack> ReadSession()
        {
            if (manager==null)
            {
                var type=Type.GetType(ManagerName);
                if (type==null) throw new NotSupportedException();
                manager=await WinRtOperation.Call(null,type.GetMethod("RequestAsync"));
            }
            object session=((IEnumerable)Invoke(manager,"GetSessions")).Cast<object>().FirstOrDefault(
                item=>Matches(playerKey,(string)Property(item,"SourceAppUserModelId")));
            if (session==null) { coverKey=null; cover=null; return null; }
            object info=Invoke(session,"GetPlaybackInfo"), controls=Property(info,"Controls");
            object meta=await Call(session,"TryGetMediaPropertiesAsync");
            var track=new IslandTrack { Title=(string)Property(meta,"Title"), Artist=(string)Property(meta,"Artist"),
                Playing=Property(info,"PlaybackStatus").ToString()=="Playing" };
            string action=track.Playing ? "Pause" : "Play";
            track.PlayPause=Command(session,controls,action,action);
            if(track.PlayPause==null) track.PlayPause=Command(session,controls,"PlayPauseToggle","TogglePlayPause");
            track.Previous=Command(session,controls,"Previous","SkipPrevious");
            track.Next=Command(session,controls,"Next","SkipNext");
            string key=String.Join("\n",new[]{(string)Property(session,"SourceAppUserModelId"),track.Title,track.Artist,(string)Property(meta,"AlbumTitle")});
            var thumbnail=Property(meta,"Thumbnail");
            if (key!=coverKey || (cover==null && thumbnail!=null && DateTime.UtcNow>=nextCoverAttempt))
            {
                cover=await LoadCover(thumbnail);
                coverKey=key;
                nextCoverAttempt=thumbnail==null ? DateTime.MinValue : DateTime.UtcNow.AddSeconds(10);
            }
            track.Cover=cover;
            return track;
        }

        private static Func<Task<bool>> Command(object session,object controls,string capability,string verb)
        {
            if (!(bool)Property(controls,"Is"+capability+"Enabled")) return null;
            return async ()=>(bool)await Call(session,"Try"+verb+"Async");
        }

        private static async Task<ImageSource> LoadCover(object thumbnail)
        {
            if (thumbnail==null) return null;
            try
            {
                // OpenReadAsync is declared on the WinRT interface even for thumbnail subclasses.
                var type=Type.GetType("Windows.Storage.Streams.IRandomAccessStreamReference, Windows, ContentType=WindowsRuntime",true);
                using (var input=(IDisposable)await WinRtOperation.Call(thumbnail,type.GetMethod("OpenReadAsync")).ConfigureAwait(false))
                {
                    var convert=typeof(WindowsRuntimeStreamExtensions).GetMethods().Single(m=>m.Name=="AsStreamForRead" && m.GetParameters().Length==1);
                    using (var stream=(Stream)convert.Invoke(null,new object[]{input}))
                    {
                        if (!stream.CanSeek || stream.Length>4*1024*1024 || stream.Length==0) return null;
                        return DecodeCover(stream);
                    }
                }
            }
            catch (Exception) { return null; } // Artwork is optional, including for live streams.
        }

        internal static ImageSource DecodeCover(Stream input)
        {
            var image=new BitmapImage();
            image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad; image.DecodePixelWidth=96;
            image.StreamSource=input; image.EndInit(); image.Freeze(); return image;
        }
    }
}
