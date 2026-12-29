using System;
using System.Collections.Generic;
using System.Globalization;

namespace Qige
{
    // Civil dates in UTC+8. The lookup is local, including years where a
    // solar term falls on different calendar days on either side of midnight.
    internal sealed partial class ChineseAlmanac
    {
        internal const int FirstYear=1901, LastYear=2100;
        private static readonly string[] Terms={
            "小寒","大寒","立春","雨水","惊蛰","春分","清明","谷雨",
            "立夏","小满","芒种","夏至","小暑","大暑","立秋","处暑",
            "白露","秋分","寒露","霜降","立冬","小雪","大雪","冬至"
        };
        private static readonly string[] Months={
            "正月","二月","三月","四月","五月","六月","七月","八月","九月","十月","十一月","腊月"
        };
        private static readonly string[] Days={
            "初一","初二","初三","初四","初五","初六","初七","初八","初九","初十",
            "十一","十二","十三","十四","十五","十六","十七","十八","十九","二十",
            "廿一","廿二","廿三","廿四","廿五","廿六","廿七","廿八","廿九","三十"
        };
        private static readonly Dictionary<int,string> Traditional=new Dictionary<int,string> {
            {101,"春节"},{115,"元宵节"},{202,"龙抬头"},{303,"上巳节"},{505,"端午节"},
            {707,"七夕节"},{715,"中元节"},{815,"中秋节"},{909,"重阳节"},
            {1001,"寒衣节"},{1015,"下元节"},{1208,"腊八节"},{1223,"北方小年"},{1224,"南方小年"}
        };
        private static readonly Dictionary<int,string> Gregorian=new Dictionary<int,string> {
            {101,"元旦"},{308,"妇女节"},{312,"植树节"},{501,"劳动节"},{504,"青年节"},
            {601,"儿童节"},{701,"建党节"},{801,"建军节"},{910,"教师节"},{1001,"国庆节"}
        };

        private sealed class Year
        {
            internal readonly int FirstMonth,FirstDay,LeapIndex;
            internal readonly string TermDays,Lengths;

            internal Year(string terms,int month,int day,int leap,string lengths)
            {
                TermDays=terms; FirstMonth=month; FirstDay=day; LeapIndex=leap; Lengths=lengths;
            }
            internal static int Pair(string text,int i) { return 10*(text[i*2]-'0')+text[i*2+1]-'0'; }
        }

        internal readonly DateTime Date;
        internal readonly int Month,Day;
        internal readonly bool Leap;
        internal readonly string Term,Festivals,Caption;
        internal int LunarYear { get { return Date.Year-(Date.Month<=2 && Month>=11 ? 1 : 0); } }
        internal string LunarDay { get { return Days[Day-1]; } }
        internal string LunarMonth { get { return (Leap ? "闰" : "")+Months[Month-1]; } }
        internal string Lunar { get { return LunarMonth+Days[Day-1]; } }
        internal string Description { get { return Date.ToString("yyyy年M月d日",CultureInfo.InvariantCulture)+"  农历"+Lunar; } }
        internal string Events { get { return String.IsNullOrEmpty(Term) ? Festivals :
            Festivals.Length==0 ? Term : Festivals+" · "+Term; } }

        internal static bool Supports(DateTime date) { return date.Year>=FirstYear && date.Year<=LastYear; }

        internal ChineseAlmanac(DateTime date)
        {
            Date=date.Date;
            var year=Years[date.Year-FirstYear];
            int term=(date.Month-1)*2+(date.Day>15 ? 1 : 0);
            if (Year.Pair(year.TermDays,term)==date.Day) Term=Terms[term];

            int slot=1;
            Month=year.FirstMonth;
            Day=year.FirstDay+date.DayOfYear-1;
            while (slot*2<=year.Lengths.Length)
            {
                int length=Year.Pair(year.Lengths,slot-1);
                if (Day<=length) break;
                Day-=length;
                slot++;
                if (slot!=year.LeapIndex) Month=Month%12+1;
            }
            Leap=slot==year.LeapIndex;
            string name;
            var events=new List<string>();
            if (!Leap && Traditional.TryGetValue(Month*100+Day,out name)) events.Add(name);
            // The last lunar month can end on either day 29 or day 30.
            if (Month==12 && slot*2<=year.Lengths.Length && slot+1!=year.LeapIndex &&
                Day==Year.Pair(year.Lengths,slot-1)) events.Add("除夕");
            if (date.Month==4 && date.Day+1==Year.Pair(year.TermDays,6)) events.Add("寒食节");
            if (Gregorian.TryGetValue(date.Month*100+date.Day,out name)) events.Add(name);
            if (date.DayOfWeek==DayOfWeek.Sunday)
            {
                if (date.Month==5 && date.Day>=8 && date.Day<=14) events.Add("母亲节");
                if (date.Month==6 && date.Day>=15 && date.Day<=21) events.Add("父亲节");
            }
            Festivals=String.Join(" · ",events);
            Caption=events.Count>0 ? (events[0].EndsWith("小年",StringComparison.Ordinal) ? "小年" : events[0]) :
                Term ?? (Day==1 ? LunarMonth.Replace("十一月","冬月") : LunarDay);
        }
    }
}
