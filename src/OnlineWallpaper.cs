using System;
using System.Collections.Generic;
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
        private static readonly HttpClient Client=new HttpClient(new HttpClientHandler {
            SslProtocols=SslProtocols.Tls12, AllowAutoRedirect=false, UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        }) { Timeout=TimeSpan.FromSeconds(12), MaxResponseContentBufferSize=2*1024*1024 };
        private static readonly Regex HaoPage=new Regex(@"href=[""']/homeViewLook/([0-9]{8,24})[""']");
        private static readonly Regex Metadata=new Regex(@"<script\b[^>]*type=[""']application/ld\+json[""'][^>]*>(.*?)</script>",
            RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        private readonly WallpaperRotation rotation;
        private readonly HashSet<string> unsuitable=new HashSet<string>();
        private Size checkedSize;
        private readonly Func<string,CancellationToken,Task<string>> page;
        private readonly Func<string,CancellationToken,Task<byte[]>> download;
        private string pending;

        internal OnlineWallpaper(Func<string,CancellationToken,Task<byte[]>> download,Func<string,CancellationToken,Task<string>> page=null,string rotationFile=null)
        {
            this.download=download;
            this.page=page ?? ReadPage;
            rotation=new WallpaperRotation(rotationFile);
        }

        [DataContract]
        private sealed class Photo
        {
            [DataMember(Name="@type")] public string Type { get;set; }
            [DataMember(Name="width")] public int Width { get;set; }
            [DataMember(Name="height")] public int Height { get;set; }
        }

        // The website's contentUrl is a preview. Only use the page to identify static, large originals.
        internal static Size PhotoSize(string html)
        {
            foreach(Match script in Metadata.Matches(html))
            {
                try
                {
                    using(var stream=new MemoryStream(Encoding.UTF8.GetBytes(script.Groups[1].Value)))
                    {
                        var photo=(Photo)new DataContractJsonSerializer(typeof(Photo)).ReadObject(stream);
                        if(photo!=null && photo.Type=="ImageObject") return new Size(photo.Width,photo.Height);
                    }
                }
                catch(SerializationException) { }
            }
            return Size.Empty;
        }

        private static async Task<string> ReadPage(string url,CancellationToken token)
        {
            using(var response=await Client.GetAsync(url,token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            }
        }

        internal Task<byte[]> Next(CancellationToken token)
        {
            return Next(WallpaperOriginals.RequiredSize(),token);
        }

        internal async Task<byte[]> Next(Size screen,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var html=await page(Home,token);
            var ids=HaoPage.Matches(html).Cast<Match>().Select(m=>m.Groups[1].Value).Distinct().ToList();
            if(checkedSize!=screen) unsuitable.Clear();
            checkedSize=screen;
            unsuitable.IntersectWith(ids);
            foreach(var id in rotation.Candidates(ids.Where(x=>!unsuitable.Contains(x))).Take(5))
            {
                token.ThrowIfCancellationRequested();
                string link=Home+"Look/"+id;
                string detail;
                try { detail=await page(link,token); }
                catch(HttpRequestException) { continue; }
                var size=PhotoSize(detail);
                if(!WallpaperOriginals.Suitable(size.Width,size.Height,screen))
                {
                    // Otherwise five videos or small previews left at the end could block every click.
                    if(!size.IsEmpty || detail.IndexOf("VideoObject",StringComparison.OrdinalIgnoreCase)>=0)
                        unsuitable.Add(id);
                    continue;
                }

                // At most one official download per user click. Never retry a quota or login failure.
                token.ThrowIfCancellationRequested();
                var bytes=await download(link,token);
                token.ThrowIfCancellationRequested();
                if(bytes==null || !await Task.Run(()=>WallpaperOriginals.Fits(bytes,screen,size),token)) return null;
                pending=id;
                return bytes;
            }
            return null;
        }

        internal void Applied()
        {
            rotation.Record(pending);
        }
    }
}
