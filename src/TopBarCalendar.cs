using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Qige
{
    // Pick years and months inside the same popup: an external dropdown would
    // be treated as an outside click by the shared Dock/Top Bar popup handler.
    internal sealed class TopBarCalendar
    {
        private enum Mode { Days, Months, Years }
        private const int First=ChineseAlmanac.FirstYear, Last=ChineseAlmanac.LastYear;
        private static readonly DateTime Minimum=new DateTime(First,1,1), Maximum=new DateTime(Last,12,31);
        private static readonly CultureInfo Chinese=CultureInfo.GetCultureInfo("zh-CN");
        private readonly Border card;
        private readonly StackPanel panel;
        private readonly UniformGrid weekdays,days,choices;
        private readonly Button year,month,back,forward;
        private readonly TextBlock yearText,monthText,state,summary,events;
        private readonly TextBlock[] numbers=new TextBlock[42],labels=new TextBlock[42];
        private readonly ChineseAlmanac[] dates=new ChineseAlmanac[42];
        private readonly Border[] marks=new Border[42];
        private readonly CalendarSchedules schedules;
        private readonly Action close;
        private readonly StackPanel agenda;
        private DateTime today,selected;
        private Mode mode;
        private int browseYear;

        internal TopBarCalendar(Border card,CalendarSchedules schedules=null,Action close=null)
        {
            this.card=card;
            this.schedules=schedules;
            this.close=close;
            agenda=Find<StackPanel>("Agenda");
            var add=Find<Button>("AddSchedule");
            add.IsEnabled=schedules!=null;
            add.Click+=(s,e)=>Edit(null);
            panel=Find<StackPanel>("CalendarPanel");
            weekdays=Find<UniformGrid>("Weekdays");
            days=Find<UniformGrid>("Days");
            choices=Find<UniformGrid>("Choices");
            state=Find<TextBlock>("State");
            summary=Find<TextBlock>("SelectedDate");
            events=Find<TextBlock>("DateEvents");
            yearText=Find<TextBlock>("YearText");
            monthText=Find<TextBlock>("MonthText");
            year=Find<Button>("ChooseYear");
            month=Find<Button>("ChooseMonth");
            back=Find<Button>("Previous");
            forward=Find<Button>("Next");
            back.Click+=(s,e)=>Move(-1);
            forward.Click+=(s,e)=>Move(1);
            year.Click+=(s,e)=>Pick(mode==Mode.Years ? Mode.Days : Mode.Years);
            month.Click+=(s,e)=>Pick(mode==Mode.Months ? Mode.Days : Mode.Months);
            Find<Button>("Today").Click+=(s,e)=>Select(today);

            foreach (char heading in "一二三四五六日")
                weekdays.Children.Add(Label(heading.ToString(),11));
            var style=(Style)card.Resources["CalendarButton"];
            for (int i=0;i<dates.Length;i++)
            {
                int cell=i;
                var lines=new StackPanel();
                lines.Children.Add(numbers[i]=Label("",14));
                lines.Children.Add(labels[i]=Label("",10.5));
                var cellBody=new Grid { Width=34 };
                cellBody.Children.Add(lines);
                cellBody.Children.Add(marks[i]=new Border { Width=5,Height=5,CornerRadius=new CornerRadius(3),
                    HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,3,0,0) });
                var button=new Button { Style=style,Height=41,Content=cellBody };
                button.Click+=(s,e)=>Select(dates[cell].Date);
                days.Children.Add(button);
            }
            days.PreviewKeyDown+=DayKey;
            for (int i=0;i<12;i++)
            {
                int index=i;
                var button=new Button { Style=style,Height=53,Margin=new Thickness(3,0,3,0) };
                button.Click+=(s,e)=>{
                    if (mode==Mode.Years)
                    {
                        browseYear=PageStart+index;
                        mode=Mode.Months;
                        Render();
                    }
                    else Select(new DateTime(browseYear,index+1,Math.Min(selected.Day,DateTime.DaysInMonth(browseYear,index+1))));
                };
                choices.Children.Add(button);
            }
        }

        private T Find<T>(string name) where T:class { return (T)card.FindName(name); }
        private Brush Ink(string key) { return (Brush)card.Resources[key]; }
        private static TextBlock Label(string text,double size)
        {
            return new TextBlock { Text=text,FontSize=size,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center };
        }

        private void Edit(CalendarEntry entry)
        {
            if(close!=null) close();
            ScheduleDialog.Open(schedules,entry==null ? selected : entry.Start,entry);
        }

        internal void Hide()
        {
            if(schedules!=null) schedules.Changed-=Render;
            panel.Visibility=Visibility.Collapsed;
        }

        internal void Show(DateTime now,bool opening)
        {
            bool follow=opening || (selected==today && mode==Mode.Days);
            if(opening && schedules!=null) { schedules.Changed-=Render;schedules.Changed+=Render; }
            today=now.Date;
            panel.Visibility=Visibility.Visible;
            if (follow) Select(today);
            else Render();
        }

        private void Select(DateTime value)
        {
            selected=value<Minimum ? Minimum : value>Maximum ? Maximum : value;
            Pick(Mode.Days);
        }

        private void Pick(Mode next)
        {
            if (mode==Mode.Days || next==Mode.Days) browseYear=selected.Year;
            mode=next;
            Render();
        }

        private int PageStart { get { return First+(browseYear-First)/12*12; } }

        private void Move(int step)
        {
            if (mode==Mode.Days) { Select(selected.AddMonths(step)); return; }
            browseYear=Math.Max(First,Math.Min(Last,browseYear+step*(mode==Mode.Years ? 12 : 1)));
            Render();
        }

        private void DayKey(object sender,KeyEventArgs args)
        {
            switch (args.Key)
            {
                case Key.Left: Select(selected.AddDays(-1)); break;
                case Key.Right: Select(selected.AddDays(1)); break;
                case Key.Up: Select(selected.AddDays(-7)); break;
                case Key.Down: Select(selected.AddDays(7)); break;
                case Key.PageUp: Move(-1); break;
                case Key.PageDown: Move(1); break;
                case Key.Home: Select(today); break;
                default: return;
            }
            args.Handled=true;
            foreach (Button button in days.Children) if (button.IsTabStop) button.Focus();
        }

        private void Render()
        {
            bool pickingYears=mode==Mode.Years, pickingDays=mode==Mode.Days;
            int start=PageStart, end=Math.Min(Last,start+11);
            year.Width=pickingYears ? 152 : 88;
            yearText.Text=pickingYears ? start+" – "+end+"年" : browseYear+"年";
            month.Visibility=pickingYears ? Visibility.Collapsed : Visibility.Visible;
            monthText.Text=selected.Month+"月";
            year.Background=pickingYears ? Ink("DateSurface") : Brushes.Transparent;
            month.Background=mode==Mode.Months ? Ink("DateSurface") : Brushes.Transparent;
            AutomationProperties.SetName(year,"选择年份 "+yearText.Text);
            AutomationProperties.SetName(month,"选择月份 "+monthText.Text);
            AutomationProperties.SetName(back,pickingYears ? "上一组年份" : pickingDays ? "上个月" : "上一年");
            AutomationProperties.SetName(forward,pickingYears ? "下一组年份" : pickingDays ? "下个月" : "下一年");
            back.IsEnabled=pickingYears ? start>First : browseYear>First || (pickingDays && selected.Month>1);
            forward.IsEnabled=pickingYears ? end<Last : browseYear<Last || (pickingDays && selected.Month<12);
            weekdays.Visibility=days.Visibility=pickingDays ? Visibility.Visible : Visibility.Collapsed;
            choices.Visibility=pickingDays ? Visibility.Collapsed : Visibility.Visible;
            if (!pickingDays)
            {
                for (int i=0;i<12;i++)
                {
                    var button=(Button)choices.Children[i];
                    int value=pickingYears ? start+i : i+1;
                    bool active=pickingYears ? value==browseYear : value==selected.Month;
                    button.Visibility=pickingYears && value>Last ? Visibility.Hidden : Visibility.Visible;
                    button.Content=value+(pickingYears ? "年" : "月");
                    button.Background=active ? Brushes.White : Ink("DateSurface");
                    button.Foreground=active ? Ink("SelectedInk") : Brushes.White;
                }
                return;
            }
            RenderDays();
        }

        private void RenderDays()
        {
            var first=new DateTime(selected.Year,selected.Month,1);
            var start=first.AddDays(-(((int)first.DayOfWeek+6)%7));
            for (int i=0;i<dates.Length;i++)
            {
                var date=start.AddDays(i);
                var button=(Button)days.Children[i];
                if (!ChineseAlmanac.Supports(date)) { button.Visibility=Visibility.Hidden; continue; }
                var info=dates[i];
                if (info==null || info.Date!=date) info=dates[i]=new ChineseAlmanac(date);
                bool active=date==selected, current=date==today;
                button.Visibility=Visibility.Visible;
                button.IsTabStop=active;
                button.Opacity=date.Month==selected.Month || current ? 1 : 0.46;
                button.Background=active ? Brushes.White : Brushes.Transparent;
                button.BorderBrush=current && !active ? Ink("Season") : Brushes.Transparent;
                button.Foreground=active ? Ink("SelectedInk") : Brushes.White;
                numbers[i].Text=date.Day.ToString(CultureInfo.InvariantCulture);
                numbers[i].FontWeight=active || current ? FontWeights.Bold : FontWeights.Normal;
                labels[i].Text=info.Caption;
                Brush color=info.Festivals.Length!=0 ? Ink("Festival") : info.Term!=null ? Ink("Season") : Ink("Secondary");
                labels[i].Foreground=active ? Ink("SelectedInk") : color;
                bool booked=schedules!=null && schedules.Has(info);
                marks[i].Visibility=booked ? Visibility.Visible : Visibility.Collapsed;
                marks[i].Background=active ? Ink("SelectedInk") : Ink("Season");
                AutomationProperties.SetName(button,(current ? "今天 " : "")+info.Description+" "+info.Events+(booked ? " 有日程" : ""));
                if (!active) continue;
                state.Text=date.ToString("dddd",Chinese);
                summary.Text=info.Description;
                events.Text=info.Events;
                events.Foreground=color;
                events.Visibility=events.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
                agenda.Children.Clear();
                if(booked) foreach(var entry in schedules.On(info))
                {
                    var line=new DockPanel { Width=254 };
                    var time=Label(entry.AlertLabel,11);
                    time.Foreground=Ink("Season");
                    DockPanel.SetDock(time,Dock.Right);
                    line.Children.Add(time);
                    var name=Label(entry.Title,13);
                    name.HorizontalAlignment=HorizontalAlignment.Stretch;
                    name.TextTrimming=TextTrimming.CharacterEllipsis;
                    name.Margin=new Thickness(0,0,8,0);
                    line.Children.Add(name);
                    var row=new Button { Style=(Style)card.Resources["CalendarButton"],Background=Ink("DateSurface"),
                        Content=line,Height=34,Margin=new Thickness(0,5,0,0) };
                    AutomationProperties.SetName(row,entry.Title+" "+entry.AlertLabel+" 提醒");
                    row.Click+=(s,e)=>Edit(entry);
                    agenda.Children.Add(row);
                }
            }
        }
    }
}
