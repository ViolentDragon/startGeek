using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Threading;

namespace Qige
{
    [DataContract]
    internal sealed class CalendarEntry
    {
        [DataMember] internal uint Id;
        [DataMember] internal string Title;
        [DataMember] internal int Kind;
        // Store the selected civil day without converting to UTC on save or load.
        [DataMember] internal long DayTicks;
        [DataMember] internal bool Lunar;
        [DataMember] internal bool Annual;
        [DataMember] internal int Advance;
        [DataMember] internal int Minute;
        [DataMember] internal long RemindedFor;
        [DataMember] internal long SentUtc;
        internal static readonly string[] Kinds={"日程","生日","纪念日"};
        internal DateTime Start { get { return new DateTime(DayTicks); } }
        internal string TimeLabel { get { return TimeSpan.FromMinutes(Minute).ToString(@"hh\:mm",CultureInfo.InvariantCulture); } }
        internal string AlertLabel { get { return (Advance==0 ? "当天" : "提前"+Advance+"天")+" "+TimeLabel; } }
        private ChineseAlmanac origin;
        internal bool Matches(ChineseAlmanac day)
        {
            if(day.Date==Start) return true;
            if(!Annual || day.Date<Start) return false;
            if(!Lunar) return day.Date.Month==Start.Month && day.Date.Day==Start.Day;
            if(origin==null || origin.Date!=Start) origin=new ChineseAlmanac(Start);
            return day.Month==origin.Month && day.Day==origin.Day && day.Leap==origin.Leap;
        }

        internal DateTime? NextAlert(DateTime today)
        {
            var day=today.Date.AddDays(Advance);
            if(day<Start) day=Start;
            if(RemindedFor>=day.Ticks) day=new DateTime(RemindedFor).AddDays(1);
            if(!Annual) return day==Start ? (DateTime?)Start.AddDays(-Advance).AddMinutes(Minute) : null;
            var first=new ChineseAlmanac(Start);
            while(ChineseAlmanac.Supports(day))
            {
                var info=new ChineseAlmanac(day);
                if(Matches(info)) return day.AddDays(-Advance).AddMinutes(Minute);
                // Skip ahead to the desired day number or to the next month.
                if(Lunar) day=day.AddDays(info.Day<first.Day ? first.Day-info.Day : Math.Max(1,30-info.Day));
                else if(day.Month==Start.Month && day.Day<Start.Day && Start.Day<=DateTime.DaysInMonth(day.Year,day.Month))
                    day=new DateTime(day.Year,day.Month,Start.Day);
                else day=new DateTime(day.Year,day.Month,1).AddMonths(1);
            }
            return null;
        }

        internal void KeepReminder(CalendarEntry previous)
        {
            if(previous!=null && previous.DayTicks==DayTicks && previous.Minute==Minute &&
                previous.Advance==Advance && previous.Lunar==Lunar)
            {
                RemindedFor=previous.RemindedFor;
                SentUtc=previous.SentUtc;
            }
        }

        internal bool Valid()
        {
            return !String.IsNullOrWhiteSpace(Title) && Title.Length<=60 && Kind>=0 && Kind<Kinds.Length &&
                Minute>=0 && Minute<1440 && Advance>=0 && Advance<=30 && DayTicks>=0 && DayTicks<=DateTime.MaxValue.Ticks &&
                DayTicks%TimeSpan.TicksPerDay==0 && ChineseAlmanac.Supports(Start) &&
                SentUtc>=0 && SentUtc<=DateTime.MaxValue.Ticks && RemindedFor>=0 && RemindedFor<=DateTime.MaxValue.Ticks;
        }
    }

    internal sealed class CalendarSchedules : IDisposable
    {
        private readonly string file;
        private readonly List<CalendarEntry> entries=new List<CalendarEntry>();
        private readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Background);
        private NoticeMonitor monitor;
        private DateTime lastDay;
        private bool dirty,unreadable;
        internal event Action Changed;
        internal IEnumerable<CalendarEntry> On(ChineseAlmanac day)
        {
            return entries.Where(e=>e.Matches(day)).OrderBy(e=>e.Minute-e.Advance*1440);
        }
        internal bool Has(ChineseAlmanac day) { return entries.Any(e=>e.Matches(day)); }

        internal CalendarSchedules(string directory)
        {
            file=Path.Combine(directory,"calendar.json");
            timer.Tick+=(s,e)=>Check(DateTimeOffset.Now);
            if(!File.Exists(file)) return;
            try
            {
                using(var stream=File.OpenRead(file))
                {
                    List<CalendarEntry> loaded;
                    if(!ProfileStore.TryRead(stream,out loaded))
                        loaded=(List<CalendarEntry>)new DataContractJsonSerializer(typeof(List<CalendarEntry>)).ReadObject(stream);
                    if(loaded==null || loaded.Any(e=>e==null || !e.Valid() || e.Id==0) ||
                        loaded.Select(e=>e.Id).Distinct().Count()!=loaded.Count) throw new InvalidDataException();
                    entries.AddRange(loaded);
                }
            }
            catch(Exception ex) { unreadable=true; System.Diagnostics.Trace.TraceWarning(ex.Message); }
        }

        private void Save(List<CalendarEntry> next)
        {
            if(unreadable) throw new IOException("无法读取原日程，为保护数据已停止写入。");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string temp=file+".tmp";
            using(var stream=File.Create(temp))
            {
                if(!ProfileStore.TryWrite(stream,next)) new DataContractJsonSerializer(typeof(List<CalendarEntry>)).WriteObject(stream,next);
                stream.Flush(true);
            }
            ProfileStore.Commit(temp,file);
            dirty=false;
        }

        // Commit edits before replacing the live list. A title change must not re-arm an alert.
        internal void Replace(CalendarEntry previous,CalendarEntry value)
        {
            var next=new List<CalendarEntry>(entries);
            if(previous!=null && !next.Remove(previous)) throw new IOException("日程已变更，请重新打开。");
            if(value!=null)
            {
                if(!value.Valid()) throw new ArgumentException("请检查日程名称、日期和时间。");
                value.Id=previous!=null ? previous.Id : (uint)(next.Count==0 ? 1 : next.Max(e=>e.Id)+1);
                value.KeepReminder(previous);
                next.Add(value);
            }
            Save(next);
            entries.Clear();
            entries.AddRange(next);
            if(monitor!=null) Check(DateTimeOffset.Now,true);
            if(Changed!=null) Changed();
        }

        internal void Start(NoticeMonitor source,DateTimeOffset? now=null)
        {
            monitor=source;
            Check(now ?? DateTimeOffset.Now,true);
        }

        // Re-evaluate local wall time on minute boundaries, including the first
        // tick after sleep. Catch up only on the reminder day, never flood on launch.
        internal void Check(DateTimeOffset now,bool refresh=false)
        {
            var local=now.LocalDateTime;
            var today=local.Date;
            if(lastDay!=today) { lastDay=today;refresh=true; }
            Dictionary<int,ChineseAlmanac> targets=null;
            foreach(var entry in entries)
            {
                if(local.TimeOfDay.TotalMinutes<entry.Minute) continue;
                var target=today.AddDays(entry.Advance);
                if(entry.RemindedFor>=target.Ticks || target<entry.Start || (!entry.Annual && entry.Start!=target) ||
                    !ChineseAlmanac.Supports(target)) continue;
                if(targets==null) targets=new Dictionary<int,ChineseAlmanac>();
                ChineseAlmanac info;
                if(!targets.TryGetValue(entry.Advance,out info)) targets[entry.Advance]=info=new ChineseAlmanac(target);
                if(!entry.Matches(info)) continue;
                entry.RemindedFor=target.Ticks;
                entry.SentUtc=now.UtcTicks;
                dirty=refresh=true;
            }
            if(dirty)
            {
                try { Save(entries); }
                catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            }
            if(monitor==null) return;
            if(refresh)
            {
                monitor.Calendar.Clear();
                foreach(var entry in entries)
                {
                    if(entry.SentUtc==0) continue;
                    var sent=new DateTimeOffset(entry.SentUtc,TimeSpan.Zero);
                    if(sent.LocalDateTime.Date!=today) continue;
                    var day=new DateTime(entry.RemindedFor);
                    string when=entry.Advance==0 ? "今天" : entry.Advance==1 ? "明天" : day.ToString("M月d日",CultureInfo.InvariantCulture);
                    monitor.Calendar.Add(new IslandNotice { Id=entry.Id,Schedule=entry,Source="日程提醒",Title=entry.Title,
                        Message=CalendarEntry.Kinds[entry.Kind]+" · "+when+(entry.Lunar ? " 农历"+new ChineseAlmanac(day).Lunar : ""),
                        Created=sent });
                }
                monitor.Notify();
            }
            if(entries.Count==0) { timer.Stop();return; }
            timer.Interval=TimeSpan.FromMilliseconds(60025-local.TimeOfDay.TotalMilliseconds%60000);
            timer.Start();
        }

        public void Dispose() { timer.Stop();monitor=null;Changed=null; }
    }
}
