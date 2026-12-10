using System;
using System.Collections;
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

        internal static async Task<bool> ToggleNetEaseWithoutSession(string target)
        {
            if (!String.Equals(PlayerKey(target),"cloudmusic",StringComparison.OrdinalIgnoreCase)) return false;
            IntPtr player=NetEaseWindow();
            if (player==IntPtr.Zero) return false;

            IntPtr previous=GetForegroundWindow();
            bool minimized=IsIconic(player);
            try
            {
                if (minimized) ShowWindowAsync(player,9);
                if (previous!=player)
                {
                    SetForegroundWindow(player);
                    await Task.Delay(75);
                }
                // Ctrl+P is NetEase's in-app shortcut. Never send it to another foreground window.
                if (GetForegroundWindow()!=player || ShortcutKeysDown()) return false;
                const byte Control=0x11, P=0x50;
                KeyEvent(Control,0,0,UIntPtr.Zero);
                KeyEvent(P,0,0,UIntPtr.Zero);
                KeyEvent(P,0,2,UIntPtr.Zero);
                KeyEvent(Control,0,2,UIntPtr.Zero);
                await Task.Delay(90);
                return true;
            }
            finally
            {
                bool playerHasFocus=GetForegroundWindow()==player;
                if (minimized && playerHasFocus) ShowWindowAsync(player,6);
                if (playerHasFocus && previous!=IntPtr.Zero && previous!=player) SetForegroundWindow(previous);
            }
        }

        private static IntPtr NetEaseWindow()
        {
            var processes=Process.GetProcessesByName("cloudmusic");
            try
            {
                foreach (var process in processes)
                {
                    IntPtr window=process.MainWindowHandle;
                    if (window==IntPtr.Zero) continue;
                    var kind=new StringBuilder(32);
                    GetClassName(window,kind,kind.Capacity);
                    if (kind.ToString()=="OrpheusBrowserHost") return window;
                }
                return IntPtr.Zero;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static bool ShortcutKeysDown()
        {
            return new[]{0x10,0x11,0x12,0x50,0x5B,0x5C}.Any(key => GetAsyncKeyState(key)<0);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window,int command);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int length);
        [DllImport("user32.dll",EntryPoint="keybd_event")]
        private static extern void KeyEvent(byte key,byte scan,uint flags,UIntPtr extra);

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
                !String.IsNullOrWhiteSpace(session.Title) && !String.IsNullOrWhiteSpace(session.Artist)) return session;

            var local=await netEase.Read(target);
            if (session==null || local==null) return session ?? local;
            if (String.IsNullOrWhiteSpace(session.Title)) session.Title=local.Title;
            if (String.Equals(session.Title,local.Title,StringComparison.Ordinal) &&
                (String.IsNullOrWhiteSpace(session.Artist) || String.Equals(session.Artist,local.Artist,StringComparison.Ordinal)))
            {
                if (String.IsNullOrWhiteSpace(session.Artist)) session.Artist=local.Artist;
                if (session.Cover==null) session.Cover=local.Cover;
            }
            if (session.PlayPause==null) session.PlayPause=local.PlayPause;
            return session;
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
