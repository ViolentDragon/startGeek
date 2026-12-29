using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class ScheduleDialog : Dialog
    {
        private readonly CalendarSchedules book;
        private readonly CalendarEntry previous;
        private readonly TextBox title;
        private readonly ComboBox kind,calendar,repeat,year,month,day,advance,hour,minute;
        private readonly TextBlock equivalent,preview;
        private bool changing;
        private List<List<ChineseAlmanac>> months;
        private ChineseAlmanac selected;
        private static readonly CultureInfo Chinese=CultureInfo.GetCultureInfo("zh-CN");
        private bool Lunar { get { return calendar.SelectedIndex==1; } }

        internal static void Open(CalendarSchedules book,DateTime date,CalendarEntry entry)
        {
            // Allow the flyout to close and the notification to be marked read first.
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(()=>{
                new ScheduleDialog(book,date,entry).Window.ShowDialog();
            }));
        }

        internal ScheduleDialog(CalendarSchedules book,DateTime date,CalendarEntry entry)
            : base(null,entry==null ? "添加日程" : "编辑日程","保存","\uE787")
        {
            this.book=book;
            previous=entry;
            title=Field("名称",entry==null ? "" : entry.Title,60);
            Fields.Children[0].SetValue(TextBlock.ForegroundProperty,Window.Resources["SettingsText"]);
            var row=Line("类型与重复");
            kind=Choice(row,"类型",116,CalendarEntry.Kinds,entry==null ? 0 : entry.Kind);
            repeat=Choice(row,"重复",120,new[]{"仅一次","每年重复"},entry!=null && entry.Annual ? 1 : 0);
            kind.SelectionChanged+=(s,e)=>repeat.SelectedIndex=kind.SelectedIndex==0 ? 0 : 1;
            row=Line("日期");
            calendar=Choice(row,"历法",82,new[]{"公历","农历"},entry!=null && entry.Lunar ? 1 : 0);
            year=Choice(row,"年份",98);
            month=Choice(row,"月份",92);
            day=Choice(row,"日期",78);
            equivalent=new TextBlock { Margin=new Thickness(0,6,0,0),FontSize=12,TextWrapping=TextWrapping.Wrap };
            equivalent.SetResourceReference(TextBlock.ForegroundProperty,"SettingsMuted");
            Fields.Children.Add(equivalent);
            selected=new ChineseAlmanac(date);
            calendar.SelectionChanged+=(s,e)=>LoadYears();
            year.SelectionChanged+=(s,e)=>{ if(!changing) LoadMonths(); };
            month.SelectionChanged+=(s,e)=>{ if(!changing) LoadDays(); };
            day.SelectionChanged+=(s,e)=>{ if(!changing) SelectDay(); };
            repeat.SelectionChanged+=(s,e)=>SelectDay();
            LoadYears();

            row=Line("提醒时间");
            var now=DateTime.Now;
            int time=entry!=null ? entry.Minute : date==now.Date ?
                Math.Min(1439,(int)now.TimeOfDay.TotalMinutes+10) : 540;
            advance=Choice(row,"提醒日",144,Enumerable.Range(0,31).Select(i=>i==0 ? "当天" : "提前 "+i+" 天"),entry==null ? 0 : entry.Advance);
            hour=Choice(row,"小时",96,Enumerable.Range(0,24).Select(i=>i.ToString("00")+" 时"),time/60);
            minute=Choice(row,"分钟",96,Enumerable.Range(0,60).Select(i=>i.ToString("00")+" 分"),time%60);
            preview=new TextBlock { Margin=new Thickness(0,6,0,0),FontSize=12,TextWrapping=TextWrapping.Wrap };
            preview.SetResourceReference(TextBlock.ForegroundProperty,"SettingsMuted");
            Fields.Children.Add(preview);
            advance.SelectionChanged+=(s,e)=>Preview();
            hour.SelectionChanged+=(s,e)=>Preview();
            minute.SelectionChanged+=(s,e)=>Preview();
            Preview();
            if(entry!=null)
            {
                var remove=MakeButton("删除","Action");
                remove.Click+=(s,e)=>{
                    var confirm=new Dialog(Window,"删除日程","删除","\uE74D",destructive:true);
                    confirm.Fields.Children.Add(new TextBlock { Text="删除「"+entry.Title+"」及其提醒？",TextWrapping=TextWrapping.Wrap });
                    confirm.Accept.Click+=(o,a)=>confirm.Window.DialogResult=true;
                    if(confirm.Window.ShowDialog()==true) Commit(null);
                };
                Buttons.Children.Insert(0,remove);
            }
            Accept.IsDefault=true;
            Accept.Click+=(s,e)=>{
                if(String.IsNullOrWhiteSpace(title.Text)) { Status.Text="请输入日程名称。";title.Focus();return; }
                Commit(Value());
            };
            Window.ContentRendered+=(s,e)=>title.Focus();
        }

        private CalendarEntry Value()
        {
            var value=new CalendarEntry { Title=title.Text.Trim(),Kind=kind.SelectedIndex,DayTicks=selected.Date.Ticks,
                Lunar=Lunar,Annual=repeat.SelectedIndex==1,Advance=advance.SelectedIndex,Minute=hour.SelectedIndex*60+minute.SelectedIndex };
            value.KeepReminder(previous);
            return value;
        }

        private void Preview()
        {
            if(preview==null) return;
            var now=DateTime.Now;
            var value=Value();
            var next=value.NextAlert(now.Date);
            preview.Text=next.HasValue ? next.Value<=now ? "保存后立即提醒" :
                "下次提醒  "+next.Value.ToString("yyyy年M月d日  dddd  HH:mm",Chinese) :
                value.RemindedFor!=0 ? "已提醒" : value.Annual ? "日历范围内没有下次提醒" : "提醒日期已过，仅保存日程";
        }

        private void Commit(CalendarEntry value)
        {
            try { book.Replace(previous,value); }
            catch(Exception ex) { Status.Text="未能保存日程。"+ex.Message;return; }
            Window.Close();
        }

        private StackPanel Line(string text)
        {
            var label=new TextBlock { Text=text,Margin=new Thickness(0,13,0,6),FontSize=13 };
            label.SetResourceReference(TextBlock.ForegroundProperty,"SettingsText");
            Fields.Children.Add(label);
            var row=new StackPanel { Orientation=Orientation.Horizontal };
            Fields.Children.Add(row);
            return row;
        }

        private static ComboBox Choice(Panel row,string name,int width,IEnumerable<string> values=null,int index=0)
        {
            var box=new ComboBox { Width=width,MaxDropDownHeight=246,Margin=new Thickness(row.Children.Count==0 ? 0 : 6,0,0,0) };
            AutomationProperties.SetName(box,name);
            if(values!=null) { box.ItemsSource=values.ToArray();box.SelectedIndex=index; }
            row.Children.Add(box);
            return box;
        }

        private int FirstYear { get { return ChineseAlmanac.FirstYear-(Lunar ? 1 : 0); } }
        private void LoadYears()
        {
            changing=true;
            year.ItemsSource=Enumerable.Range(FirstYear,ChineseAlmanac.LastYear-FirstYear+1).Select(i=>i+"年").ToArray();
            year.SelectedIndex=(Lunar ? selected.LunarYear : selected.Date.Year)-FirstYear;
            LoadMonths();
        }

        // Use the very same date pairs as the month view, including partial
        // boundary years and the extra month in a leap lunar year.
        private void LoadMonths()
        {
            changing=true;
            int y=year.SelectedIndex+FirstYear;
            var start=new DateTime(Math.Max(ChineseAlmanac.FirstYear,y),1,1);
            var end=new DateTime(y+1,Lunar && y<ChineseAlmanac.LastYear ? 3 : 1,1);
            months=Enumerable.Range(0,(end-start).Days).Select(i=>new ChineseAlmanac(start.AddDays(i)))
                .Where(d=>!Lunar || d.LunarYear==y).GroupBy(d=>Lunar ? d.LunarMonth : d.Date.Month+"月")
                .Select(g=>g.ToList()).ToList();
            month.ItemsSource=months.Select(m=>Lunar ? m[0].LunarMonth : m[0].Date.Month+"月").ToArray();
            int index=months.FindIndex(m=>Lunar ? m[0].Month==selected.Month && m[0].Leap==selected.Leap : m[0].Date.Month==selected.Date.Month);
            if(index<0 && Lunar) index=months.FindIndex(m=>m[0].Month==selected.Month);
            month.SelectedIndex=index<0 ? months.Count-1 : index;
            LoadDays();
        }

        private void LoadDays()
        {
            changing=true;
            var dates=months[month.SelectedIndex];
            day.ItemsSource=dates.Select(d=>Lunar ? d.LunarDay : d.Date.Day+"日").ToArray();
            int index=dates.FindIndex(d=>Lunar ? d.Day==selected.Day : d.Date.Day==selected.Date.Day);
            day.SelectedIndex=index<0 ? dates.Count-1 : index;
            changing=false;
            SelectDay();
        }

        private void SelectDay()
        {
            selected=months[month.SelectedIndex][day.SelectedIndex];
            equivalent.Text=(Lunar ? "公历 "+selected.Date.ToString("yyyy年M月d日",Chinese) :
                "农历 "+selected.LunarYear+"年"+selected.Lunar)+"  "+selected.Date.ToString("dddd",Chinese);
            if(repeat.SelectedIndex==1 && (Lunar ? selected.Leap || selected.Day==30 : selected.Date.Month==2 && selected.Date.Day==29))
                equivalent.Text+="\n仅在有该日期的年份提醒。";
            Preview();
        }
    }
}
