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
        private static readonly HttpClient Client=new HttpClient(new HttpClientHandler {
            SslProtocols=SslProtocols.Tls12, AllowAutoRedirect=false, UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        }) { Timeout=TimeSpan.FromSeconds(12), MaxResponseContentBufferSize=2*1024*1024 };
        private static readonly Regex HaoPage=new Regex(@"href=[""']/homeViewLook/([0-9]{8,24})[""']");
        private static readonly Regex Metadata=new Regex(@"<script\b[^>]*type=[""']application/ld\+json[""'][^>]*>(.*?)</script>",
            RegexOptions.IgnoreCase|RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        private readonly Random random=new Random();
        private readonly Func<string,CancellationToken,Task<string>> page;
        private readonly Func<string,CancellationToken,Task<byte[]>> download;
        private string last;

        internal OnlineWallpaper(Func<string,CancellationToken,Task<byte[]>> download,Func<string,CancellationToken,Task<string>> page=null)
        {
            this.download=download;
            this.page=page ?? ReadPage;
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
            var choices=HaoPage.Matches(html).Cast<Match>().Select(m=>Home+"Look/"+m.Groups[1].Value)
                .Where(url=>url!=last).Distinct().ToList();
            for(int attempt=0;attempt<5 && choices.Count>0;attempt++)
            {
                token.ThrowIfCancellationRequested();
                int index=random.Next(choices.Count);
                string link=choices[index];
                choices.RemoveAt(index);
                Size size;
                try { size=PhotoSize(await page(link,token)); }
                catch(HttpRequestException) { continue; }
                if(!WallpaperOriginals.Suitable(size.Width,size.Height,screen)) continue;

                // At most one official download per user click. Never retry a quota or login failure.
                token.ThrowIfCancellationRequested();
                var bytes=await download(link,token);
                token.ThrowIfCancellationRequested();
                if(bytes==null || !await Task.Run(()=>WallpaperOriginals.Fits(bytes,screen,size),token)) return null;
                last=link;
                return bytes;
            }
            return null;
        }
    }
}
