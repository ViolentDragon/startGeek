using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    internal static class IslandWeather
    {
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { SslProtocols = SslProtocols.Tls12 })
        {
            Timeout = TimeSpan.FromSeconds(8),
            MaxResponseContentBufferSize = 512 * 1024
        };

        internal static async Task<string> Current(string city, CancellationToken cancellation)
        {
            string lookup = "https://geocoding-api.open-meteo.com/v1/search?count=8&language=zh&name=" + Uri.EscapeDataString(city);
            var places = await Read<PlaceResults>(lookup,cancellation).ConfigureAwait(false);
            var location = (places.Results ?? new Place[0]).FirstOrDefault(place => !String.IsNullOrWhiteSpace(place.Name) &&
                Math.Abs(place.Latitude) <= 90 && Math.Abs(place.Longitude) <= 180);
            if (location == null) return null;

            string forecast = String.Format(CultureInfo.InvariantCulture,
                "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,weather_code",
                location.Latitude,location.Longitude);
            var result = await Read<Forecast>(forecast,cancellation).ConfigureAwait(false);
            if (result.Current == null) throw new SerializationException("Missing current weather.");
            string cityLabel = location.Name;
            if (!String.IsNullOrWhiteSpace(location.Region) && location.Region != location.Name)
                cityLabel += " · " + location.Region;
            return String.Format(CultureInfo.CurrentCulture,"{0}  {1:0}°C  {2}",
                cityLabel,result.Current.Temperature,Describe(result.Current.Code));
        }

        private static async Task<T> Read<T>(string url, CancellationToken cancellation)
        {
            using (var response = await Client.GetAsync(url,cancellation).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
        }

        internal static string Describe(int code)
        {
            if (code == 0) return "晴";
            if (code == 1 || code == 2) return "多云";
            if (code == 3) return "阴";
            if (code == 45 || code == 48) return "雾";
            if (code >= 51 && code <= 57) return "毛毛雨";
            if (code >= 61 && code <= 67) return "下雨";
            if (code >= 71 && code <= 77 || code == 85 || code == 86) return "下雪";
            if (code >= 80 && code <= 82) return "阵雨";
            if (code >= 95 && code <= 99) return "雷雨";
            return "天气状况未知";
        }

        [DataContract]
        private sealed class PlaceResults
        {
            [DataMember(Name="results")] public Place[] Results { get; set; }
        }
        [DataContract]
        private sealed class Place
        {
            [DataMember(Name="name")] public string Name { get; set; }
            [DataMember(Name="admin1")] public string Region { get; set; }
            [DataMember(Name="latitude",IsRequired=true)] public double Latitude { get; set; }
            [DataMember(Name="longitude",IsRequired=true)] public double Longitude { get; set; }
        }
        [DataContract]
        private sealed class Forecast
        {
            [DataMember(Name="current")] public CurrentConditions Current { get; set; }
        }
        [DataContract]
        private sealed class CurrentConditions
        {
            [DataMember(Name="temperature_2m",IsRequired=true)] public double Temperature { get; set; }
            [DataMember(Name="weather_code",IsRequired=true)] public int Code { get; set; }
        }
    }
}
