using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    // Shared by the strip and the settings preview. No requests until the corresponding item is enabled.
    internal sealed class TopBarFeeds : IDisposable
    {
        private readonly Func<string,CancellationToken,Task<string>> weather;
        private readonly Func<CancellationToken,Task<List<IslandHeadline>>> news;
        private readonly Action changed;
        private CancellationTokenSource weatherRequest,newsRequest;
        private string city;
        private bool showNews;
        private DateTime nextWeather,nextNews,rotateAt;
        private List<IslandHeadline> headlines;
        private int index;

        internal string Forecast { get; private set; }
        internal string Headline { get; private set; }
        internal Uri Link { get { return headlines!=null && headlines.Count>0 ? headlines[index].Link : null; } }

        internal TopBarFeeds(Action changed,Func<string,CancellationToken,Task<string>> weather=null,
            Func<CancellationToken,Task<List<IslandHeadline>>> news=null)
        {
            this.changed=changed;
            this.weather=weather ?? IslandWeather.Current;
            this.news=news ?? IslandNews.Latest;
        }

        internal void Configure(Preferences prefs)
        {
            string target=(prefs.BarItems & TopBarItem.Weather)==0 ? null : (prefs.TopBarCity ?? prefs.IslandCity ?? "").Trim();
            if(city!=target)
            {
                Cancel(ref weatherRequest);
                city=target;
                Forecast=String.IsNullOrEmpty(city) ? "请设置城市" : city+"  查询中…";
                // Allow a city edit (including IME composition) to settle before sending a request.
                nextWeather=DateTime.UtcNow.AddSeconds(1);
            }
            bool enabled=(prefs.BarItems & TopBarItem.News)!=0;
            if(enabled!=showNews)
            {
                Cancel(ref newsRequest);
                showNews=enabled;
                headlines=null;
                Headline="正在获取新闻…";
                nextNews=DateTime.MinValue;
            }
            changed();
        }

        internal void Tick(DateTime now,bool reading)
        {
            if(!String.IsNullOrEmpty(city) && weatherRequest==null && now>=nextWeather) RefreshWeather();
            if(!showNews) return;
            if(newsRequest==null && now>=nextNews) RefreshNews();
            if(!reading && headlines!=null && headlines.Count>1 && now>=rotateAt)
            {
                index=(index+1)%headlines.Count;
                Headline=headlines[index].Title;
                rotateAt=now.AddSeconds(30);
                changed();
            }
        }

        internal async void RefreshWeather()
        {
            if(String.IsNullOrEmpty(city) || weatherRequest!=null) return;
            using(var request=weatherRequest=new CancellationTokenSource())
            {
                try
                {
                    string result=await weather(city,request.Token);
                    if(request.IsCancellationRequested) return;
                    Forecast=result ?? "未找到该城市";
                    nextWeather=DateTime.UtcNow.AddMinutes(15);
                }
                catch(Exception)
                {
                    if(request.IsCancellationRequested) return;
                    Forecast="天气暂不可用";
                    nextWeather=DateTime.UtcNow.AddMinutes(2);
                }
                finally { if(weatherRequest==request) weatherRequest=null; }
                changed();
            }
        }

        internal async void RefreshNews()
        {
            if(!showNews || newsRequest!=null) return;
            using(var request=newsRequest=new CancellationTokenSource())
            {
                try
                {
                    var results=await news(request.Token);
                    if(request.IsCancellationRequested) return;
                    headlines=results;
                    index=0;
                    Headline=headlines.Count==0 ? "暂无新闻" : headlines[0].Title;
                    rotateAt=DateTime.UtcNow.AddSeconds(30);
                    nextNews=DateTime.UtcNow.AddMinutes(10);
                }
                catch(Exception)
                {
                    if(request.IsCancellationRequested) return;
                    if(Link==null) Headline="新闻暂不可用";
                    nextNews=DateTime.UtcNow.AddMinutes(2);
                }
                finally { if(newsRequest==request) newsRequest=null; }
                changed();
            }
        }

        private static void Cancel(ref CancellationTokenSource pending)
        {
            if(pending==null) return;
            pending.Cancel();
            pending=null;
        }

        public void Dispose()
        {
            Cancel(ref weatherRequest);
            Cancel(ref newsRequest);
        }
    }
}
