using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Qige
{
    internal sealed class IslandHeadline
    {
        public string Title { get; set; }
        public Uri Link { get; set; }
    }

    internal static class IslandNews
    {
        private static readonly Uri Feed = new Uri("https://www.chinanews.com.cn/rss/scroll-news.xml");
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler {
            SslProtocols = SslProtocols.Tls12, AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 2 * 1024 * 1024 };

        internal static async Task<List<IslandHeadline>> Latest(CancellationToken token)
        {
            using (var response = await Client.GetAsync(Feed,token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    return Parse(stream);
            }
        }

        internal static List<IslandHeadline> Parse(Stream stream)
        {
            var document = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(stream,new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2 * 1024 * 1024
            })) document.Load(reader);
            var headlines = new List<IslandHeadline>();
            var links = new HashSet<Uri>();
            foreach (XmlNode item in document.SelectNodes("/rss/channel/item"))
            {
                var title = item["title"];
                var link = item["link"];
                Uri uri;
                if (title == null || String.IsNullOrWhiteSpace(title.InnerText) || link == null ||
                    !Uri.TryCreate(link.InnerText.Trim(),UriKind.Absolute,out uri) ||
                    (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || !links.Add(uri)) continue;
                headlines.Add(new IslandHeadline { Title = title.InnerText.Trim(), Link = uri });
                if (headlines.Count == 4) break;
            }
            return headlines;
        }
    }
}
