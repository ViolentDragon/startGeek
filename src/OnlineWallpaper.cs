using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed class OnlineWallpaper
    {
        internal const string Home="https://haowallpaper.com/homeView";
        private const int PageLimit=2*1024*1024;
        private static readonly HttpClient Client=new HttpClient(new HttpClientHandler {
            SslProtocols=SslProtocols.Tls12, AllowAutoRedirect=false, UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        }) { Timeout=TimeSpan.FromSeconds(15), MaxResponseContentBufferSize=WallpaperOriginals.Limit };
        private static readonly Regex HaoPage=new Regex(@"href=""/homeViewLook/([0-9]{8,24})""");
        private static readonly Regex Metadata=new Regex(@"<script\b[^>]*type=[""']application/ld\+json[""'][^>]*>(.*?)</script>",
            RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        private static readonly Regex ImageUrl=new Regex(@"\Ahttps://img\.haowallpaper\.com/(?:[a-zA-Z0-9_-]+/)*[0-9]+\.(?:png|jpg|jpeg|webp)\z");
        private static readonly Regex Preview=new Regex(@"cache|preview|thumb|small|resize",RegexOptions.IgnoreCase);
        private readonly Random random=new Random();
        private readonly string folder;
        private readonly Func<string,string,int,CancellationToken,Task<byte[]>> download;
        private string last;
        private DateTime retryAt;

        internal OnlineWallpaper(string folder,Func<string,string,int,CancellationToken,Task<byte[]>> download=null)
        {
            this.folder=folder;
            this.download=download ?? Download;
        }

        [DataContract]
        internal sealed class Photo
        {
            [DataMember(Name="@type")] public string Type { get;set; }
            [DataMember(Name="contentUrl")] public string Content { get;set; }
            [DataMember(Name="downloadUrl")] public string Download { get;set; }
            [DataMember(Name="width")] public int Width { get;set; }
            [DataMember(Name="height")] public int Height { get;set; }
            internal string Url { get;set; }
        }

        // Read only explicitly published image links. Never turn a preview URL into a guessed original.
        internal static Photo HaoPhoto(string html)
        {
            foreach(Match script in Metadata.Matches(html))
            {
                try
                {
                    using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(script.Groups[1].Value)))
                    {
                        var photo=(Photo)new DataContractJsonSerializer(typeof(Photo)).ReadObject(stream);
                        if(photo==null || photo.Type!="ImageObject") continue;
                        foreach(string url in new[]{photo.Download,photo.Content})
                            if(url!=null && ImageUrl.IsMatch(url) && !Preview.IsMatch(url))
                            {
                                if(url!=photo.Download && (photo.Width<=0 || photo.Height<=0)) continue;
                                photo.Url=url;
                                return photo;
                            }
                    }
                }
                catch(SerializationException) { }
            }
            return null;
        }

        private static async Task<byte[]> Download(string url,string referer,int limit,CancellationToken token)
        {
            using(var request=new HttpRequestMessage(HttpMethod.Get,url))
            {
                request.Headers.UserAgent.ParseAdd("Qige/3.2");
                if(referer!=null) request.Headers.Referrer=new Uri(referer);
                using(var response=await Client.SendAsync(request,token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    if(response.Content.Headers.ContentLength>limit) throw new InvalidDataException();
                    var bytes=await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if(bytes.Length>limit) throw new InvalidDataException();
                    return bytes;
                }
            }
        }

        private async Task<string> Page(string url,CancellationToken token)
        {
            return Encoding.UTF8.GetString(await download(url,null,PageLimit,token).ConfigureAwait(false));
        }

        private int Pick(int count) { lock(random) return random.Next(count); }

        internal Task<byte[]> Next(CancellationToken token)
        {
            return Next(WallpaperOriginals.RequiredSize(),token);
        }

        internal async Task<byte[]> Next(Size screen,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            // Re-read on each change so imports and removals take effect without restarting.
            if(Directory.Exists(folder))
            {
                var photos=Directory.EnumerateFiles(folder).Where(WallpaperOriginals.Picture).ToList();
                bool repeat=photos.Remove(last);
                while(photos.Count>0 || repeat)
                {
                    token.ThrowIfCancellationRequested();
                    string path;
                    if(photos.Count==0) {path=last;repeat=false;}
                    else {int index=Pick(photos.Count);path=photos[index];photos.RemoveAt(index);}
                    try
                    {
                        byte[] bytes=WallpaperOriginals.Read(path);
                        if(!WallpaperOriginals.Fits(bytes,screen)) continue;
                        token.ThrowIfCancellationRequested();
                        last=path;
                        return bytes;
                    }
                    catch(Exception e) { if(!WallpaperOriginals.Unreadable(e)) throw; }
                }
            }
            if(DateTime.UtcNow<retryAt) return null;
            var html=await Page(Home,token).ConfigureAwait(false);
            var choices=HaoPage.Matches(html).Cast<Match>().Select(m=>Home+"Look/"+m.Groups[1].Value).Distinct().ToList();
            for(int attempt=0;attempt<4 && choices.Count>0;attempt++)
            {
                token.ThrowIfCancellationRequested();
                int index=Pick(choices.Count);
                string link=choices[index];
                choices.RemoveAt(index);
                try
                {
                    var photo=HaoPhoto(await Page(link,token).ConfigureAwait(false));
                    if(photo==null || photo.Url==last) continue;
                    if((photo.Width>0 && photo.Width<screen.Width) || (photo.Height>0 && photo.Height<screen.Height)) continue;
                    var bytes=await download(photo.Url,link,WallpaperOriginals.Limit,token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if(!WallpaperOriginals.Fits(bytes,screen,new Size(photo.Width,photo.Height))) continue;
                    last=photo.Url;
                    return bytes;
                }
                catch(Exception e)
                {
                    token.ThrowIfCancellationRequested();
                    if(!(e is HttpRequestException) && !WallpaperOriginals.Unreadable(e)) throw;
                }
            }
            // Most detail pages only advertise a small preview. Do not refetch them on every click.
            retryAt=DateTime.UtcNow.AddMinutes(10);
            return null;
        }
    }
}
