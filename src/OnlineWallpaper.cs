using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace Qige
{
    // Only catalog pages and public, static images. Never load a downloaded
    // Workshop project, web page or video into the wallpaper renderer.
    internal sealed class OnlineWallpaper
    {
        private const int PageLimit=2*1024*1024, ImageLimit=20*1024*1024;
        private static readonly HttpClient Client=new HttpClient(new HttpClientHandler {
            SslProtocols=SslProtocols.Tls12, AllowAutoRedirect=false, UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        }) { Timeout=TimeSpan.FromSeconds(15), MaxResponseContentBufferSize=ImageLimit };
        private static readonly Regex HaoPage=new Regex(@"href=""/homeViewLook/([0-9]{8,24})""");
        private static readonly Regex HaoType=new Regex(@"""@type""\s*:\s*""ImageObject""");
        private static readonly Regex HaoImage=new Regex(@"""contentUrl""\s*:\s*""(https://img\.haowallpaper\.com/pre_cache_file/[0-9_]+file/[0-9]+\.(?:png|jpg|jpeg|webp))""");
        private static readonly Regex SteamCard=new Regex(@"<img\s+class=""apphub_CardContentPreviewImage""[^>]{1,8192}>");
        private static readonly Regex SteamImage=new Regex(@"https://images\.steamusercontent\.com/ugc/[0-9]+/[a-fA-F0-9]+/\?imw=1920(?:&[a-zA-Z0-9%=&_-]*)?");
        private static readonly Regex Size=new Regex(@"width=""(\d{1,5})""\s+height=""(\d{1,5})""");
        private readonly Random random=new Random();
        private string lastUrl;

        internal static IEnumerable<string> SteamImages(string html)
        {
            foreach(Match card in SteamCard.Matches(html))
            {
                var size=Size.Match(card.Value);
                if(!size.Success || !Landscape(int.Parse(size.Groups[1].Value),int.Parse(size.Groups[2].Value))) continue;
                var image=SteamImage.Match(WebUtility.HtmlDecode(card.Value));
                if(image.Success) yield return image.Value;
            }
        }

        internal static string HaoPhoto(string html)
        {
            return HaoType.IsMatch(html) ? HaoImage.Match(html).Groups[1].Value : "";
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

        private static async Task<string> Page(string url,CancellationToken token)
        {
            return Encoding.UTF8.GetString(await Download(url,null,PageLimit,token).ConfigureAwait(false));
        }

        private static bool Landscape(int w,int h) { return h>0 && w>=h*1.3 && w<=h*2.5; }

        internal static byte[] ToJpeg(byte[] data)
        {
            // Inspect the actual decoded dimensions, not a resolution in the title.
            using(var input=new MemoryStream(data,false))
            {
                var decoder=BitmapDecoder.Create(input,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
                var frame=decoder.Frames[0];
                int width=frame.PixelWidth,height=frame.PixelHeight;
                if(width<1024 || height<540 || width>8192 || height>8192 || (long)width*height>36000000 ||
                    !Landscape(width,height) || decoder.Frames.Count!=1) throw new InvalidDataException();
                var encoder=new JpegBitmapEncoder { QualityLevel=94 };
                encoder.Frames.Add(BitmapFrame.Create(new System.Windows.Media.Imaging.FormatConvertedBitmap(
                    frame,System.Windows.Media.PixelFormats.Bgr24,null,0)));
                using(var output=new MemoryStream())
                {
                    encoder.Save(output);
                    return output.ToArray();
                }
            }
        }

        private async Task<byte[]> Fetch(bool steam,CancellationToken token)
        {
            int page;
            lock(random) page=random.Next(1,steam ? 16 : 61);
            string site=steam ? "https://steamcommunity.com/app/431960/screenshots/?browsefilter=toprated&filterLanguage=all&p="+page :
                "https://haowallpaper.com/homeView?page="+page;
            var html=await Page(site,token).ConfigureAwait(false);
            var choices=(steam ? SteamImages(html) : HaoPage.Matches(html).Cast<Match>()
                .Select(m=>"https://haowallpaper.com/homeViewLook/"+m.Groups[1].Value)).Distinct().ToList();
            for(int attempt=0;attempt<4 && choices.Count>0;attempt++)
            {
                token.ThrowIfCancellationRequested();
                int index;
                lock(random) index=random.Next(choices.Count);
                string link=choices[index];
                choices.RemoveAt(index);
                try
                {
                    string url=steam ? link : HaoPhoto(await Page(link,token).ConfigureAwait(false));
                    if(String.IsNullOrEmpty(url) || url==lastUrl) continue;
                    var data=await Download(url,steam ? site : link,ImageLimit,token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    var result=ToJpeg(data);
                    token.ThrowIfCancellationRequested();
                    lastUrl=url;
                    return result;
                }
                catch(InvalidDataException) { }
                catch(NotSupportedException) { }
                catch(FileFormatException) { }
            }
            throw new InvalidDataException("没有合适的横屏图片");
        }

        internal async Task<byte[]> Next(CancellationToken token)
        {
            bool steam;
            lock(random) steam=random.Next(2)==0;
            try { return await Fetch(steam,token).ConfigureAwait(false); }
            catch(Exception e)
            {
                token.ThrowIfCancellationRequested();
                System.Diagnostics.Trace.TraceWarning("壁纸来源不可用，尝试另一个来源 "+e.Message);
            }
            return await Fetch(!steam,token).ConfigureAwait(false);
        }
    }
}
