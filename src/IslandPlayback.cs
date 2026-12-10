using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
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

        internal async Task<IslandTrack> Read(string target)
        {
            if (manager==null)
            {
                var type=Type.GetType(ManagerName);
                if (type==null) throw new NotSupportedException();
                manager=await WinRtOperation.Call(null,type.GetMethod("RequestAsync"));
            }
            if (playerKey==null || lastTarget!=target) { playerKey=PlayerKey(target); lastTarget=target; }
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
                        var image=new BitmapImage();
                        image.BeginInit(); image.CacheOption=BitmapCacheOption.OnLoad; image.DecodePixelWidth=96;
                        image.StreamSource=stream; image.EndInit(); image.Freeze(); return image;
                    }
                }
            }
            catch (Exception) { return null; } // Artwork is optional, including for live streams.
        }
    }
}
