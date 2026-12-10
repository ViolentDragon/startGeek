using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace Qige
{
    internal sealed class IslandNetEaseMetadata
    {
        private const int MaxCoverBytes=2*1024*1024;
        private static readonly HttpClient Pictures=new HttpClient(new HttpClientHandler
            { AllowAutoRedirect=false,UseCookies=false,SslProtocols=SslProtocols.Tls12 });
        private readonly string database=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Netease","CloudMusic","Library","webdb.dat");
        private Uri artwork;
        private Task<ImageSource> cover;
        private DateTime nextCoverAttempt,lastSound;

        internal async Task<IslandTrack> Read(string target)
        {
            var snapshot=await Task.Run(()=>ReadSnapshot(database));
            if (snapshot==null)
            {
                lastSound=DateTime.MinValue;
                return null;
            }

            var now=DateTime.UtcNow;
            if (!snapshot.Audio.Active) lastSound=DateTime.MinValue;
            else if (snapshot.Audio.Peak>0.001f) lastSound=now;
            bool playing=snapshot.Audio.Active && now-lastSound<TimeSpan.FromSeconds(2.5);
            var record=snapshot.Record;
            var uri=record==null || record.Album==null ? null : CoverUri(record.Album.Picture) ?? CoverUri(record.Album.Cover);
            if (!Equals(artwork,uri))
            {
                artwork=uri;
                cover=null;
                nextCoverAttempt=DateTime.MinValue;
            }
            if (artwork!=null && (cover==null || (cover.IsCompleted && cover.Result==null && now>=nextCoverAttempt)))
            {
                cover=DownloadCover(artwork);
                nextCoverAttempt=now.AddSeconds(30);
            }
            var track=new IslandTrack
            {
                Title=record==null ? null : record.Title,
                Artist=record==null || record.Artists==null ? null : String.Join(" / ",record.Artists
                    .Where(artist=>artist!=null && !String.IsNullOrWhiteSpace(artist.Name)).Select(artist=>artist.Name)),
                Playing=playing,
                Cover=cover!=null && cover.IsCompleted ? cover.Result : null
            };
            IslandPlayback.AddNetEaseShortcuts(track,target);
            return track;
        }

        private static Snapshot ReadSnapshot(string path)
        {
            var processes=Process.GetProcessesByName("cloudmusic");
            try
            {
                if (processes.Length==0) return null;
                return new Snapshot { Record=ReadLatest(path),Audio=IslandAudioOutput.Read(processes.Select(process=>process.Id).ToArray()) };
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private sealed class Snapshot
        {
            public HistoryTrack Record;
            public IslandAudioOutput.Level Audio;
        }

        internal static HistoryTrack ReadLatest(string path)
        {
            if (!File.Exists(path)) return null;
            IntPtr connection=IntPtr.Zero,statement=IntPtr.Zero;
            try
            {
                const int ReadOnly=1, Row=100;
                if (sqlite3_open_v2(Utf8(path),out connection,ReadOnly,IntPtr.Zero)!=0) return null;
                byte[] query=Utf8("SELECT jsonStr FROM historyTracks ORDER BY playtime DESC LIMIT 1");
                if (sqlite3_prepare_v2(connection,query,query.Length,out statement,IntPtr.Zero)!=0 || sqlite3_step(statement)!=Row) return null;
                IntPtr json=sqlite3_column_text(statement,0);
                int length=sqlite3_column_bytes(statement,0);
                if (json==IntPtr.Zero || length<1 || length>1024*1024) return null;
                var bytes=new byte[length];
                Marshal.Copy(json,bytes,0,length);
                using (var stream=new MemoryStream(bytes,false))
                    return (HistoryTrack)new DataContractJsonSerializer(typeof(HistoryTrack)).ReadObject(stream);
            }
            catch (SerializationException) { return null; }
            catch (DllNotFoundException) { return null; }
            finally
            {
                if (statement!=IntPtr.Zero) sqlite3_finalize(statement);
                if (connection!=IntPtr.Zero) sqlite3_close(connection);
            }
        }

        internal static Uri CoverUri(string source)
        {
            Uri uri;
            if (!Uri.TryCreate(source,UriKind.Absolute,out uri) || (uri.Scheme!="http" && uri.Scheme!="https") ||
                !uri.IsDefaultPort || uri.UserInfo.Length!=0 || !uri.IdnHost.EndsWith(".music.126.net",StringComparison.OrdinalIgnoreCase)) return null;
            var secured=new UriBuilder(uri) { Scheme=Uri.UriSchemeHttps,Port=-1 };
            if (uri.Query.Length==0) secured.Query="param=96y96";
            return secured.Uri;
        }

        private static async Task<ImageSource> DownloadCover(Uri uri)
        {
            try
            {
                using (var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                using (var response=await Pictures.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength>MaxCoverBytes) return null;
                    using (var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var buffer=new MemoryStream())
                    {
                        var block=new byte[16384];
                        int count;
                        while ((count=await input.ReadAsync(block,0,block.Length,timeout.Token).ConfigureAwait(false))>0)
                        {
                            if (buffer.Length+count>MaxCoverBytes) return null;
                            buffer.Write(block,0,count);
                        }
                        if (buffer.Length==0) return null;
                        buffer.Position=0;
                        return IslandPlayback.DecodeCover(buffer);
                    }
                }
            }
            catch (HttpRequestException) { return null; }
            catch (OperationCanceledException) { return null; }
            catch (IOException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (ArgumentException) { return null; }
            catch (FormatException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (COMException) { return null; }
            catch (SecurityException) { return null; }
        }

        [DataContract]
        internal sealed class HistoryTrack
        {
            [DataMember(Name="name")] public string Title { get; set; }
            [DataMember(Name="artists")] public ArtistEntry[] Artists { get; set; }
            [DataMember(Name="album")] public AlbumEntry Album { get; set; }
        }

        [DataContract]
        internal sealed class ArtistEntry { [DataMember(Name="name")] public string Name { get; set; } }

        [DataContract]
        internal sealed class AlbumEntry
        {
            [DataMember(Name="picUrl")] public string Picture { get; set; }
            [DataMember(Name="cover")] public string Cover { get; set; }
        }

        private static byte[] Utf8(string input) { return Encoding.UTF8.GetBytes(input+"\0"); }

        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2(byte[] path,out IntPtr database,int flags,IntPtr vfs);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern int sqlite3_prepare_v2(IntPtr database,byte[] query,int length,out IntPtr statement,IntPtr tail);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern int sqlite3_step(IntPtr statement);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern IntPtr sqlite3_column_text(IntPtr statement,int column);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern int sqlite3_column_bytes(IntPtr statement,int column);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern int sqlite3_finalize(IntPtr statement);
        [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)]
        private static extern int sqlite3_close(IntPtr database);
    }
}
