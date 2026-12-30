using System;
using System.Runtime.InteropServices;

namespace Qige
{
    internal static class NoticeEngine
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        internal delegate int Identify(string name,int length);
        internal delegate int Visibility(long created,long since,long cutoff,int flags);
        internal delegate int Arrival(long ticks,long previous,int sameDay,int toast);
        internal delegate int Destination(int flags);
        internal delegate int IsQuiet(IntPtr window);
        internal static readonly Identify Sender=NativeCore.Bind<Identify>("qige_sender");
        internal static readonly Visibility Native=NativeCore.Bind<Visibility>("qige_notice");
        internal static readonly Arrival Merge=NativeCore.Bind<Arrival>("qige_arrival");
        internal static readonly Destination Route=NativeCore.Bind<Destination>("qige_route_hint");
        internal static readonly IsQuiet Quiet=NativeCore.Bind<IsQuiet>("qige_quiet");
        internal static readonly string[] Names={null,"微信","QQ","TIM","企业微信","飞书","钉钉","Teams","Telegram","Slack","Discord","WhatsApp"};

        internal static int Filter(IslandNotice item,DateTime today,long since,Preferences prefs,IslandNoticeHistory history)
        {
            long created=item.Created.UtcDateTime.Ticks;
            if(item.IsUpdate || item.LocalDay!=today || created<since) return 0;
            int flags=item.IsQigeMessage ? 4 : IslandBrowserSource.Matches(item) ? 8 : history.IsRead(item) ? 16 : 0;
            long cutoff=flags==0 ? prefs.IslandNoticeCutoff(item) : 0;
            if(Native!=null) return Native(created,since,cutoff,flags);
            return flags==0 && created>cutoff ? 2 : 1;
        }

        internal static int Display(bool bar,bool running,bool calendar,bool visible,bool folded,bool first)
        {
            if(Route!=null) return Route((bar ? 1 : 0)|(running ? 2 : 0)|(calendar ? 4 : 0)|
                (visible ? 8 : 0)|(folded ? 16 : 0)|(first ? 32 : 0));
            if(bar && running && !calendar) return 1;
            return (folded ? 2 : 0)|(bar && folded ? 4 : visible ? 0 : 8)|(visible && first ? 16 : 0);
        }
    }
}
