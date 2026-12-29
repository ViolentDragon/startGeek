using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Qige
{
    internal sealed partial class TopBarView
    {
        private bool vertical;
        private AppBarEdge edge=AppBarEdge.Top;

        private void SetOrientation(AppBarEdge next)
        {
            if(edge==next) return;
            edge=next;
            bool side=TopBarPlacement.IsSide(next);
            var tip=next==AppBarEdge.Left ? PlacementMode.Right : next==AppBarEdge.Right ? PlacementMode.Left :
                next==AppBarEdge.Bottom ? PlacementMode.Top : PlacementMode.Bottom;
            foreach(var button in new[]{Apps,Weather,News,Date,Time,Cpu,Memory,Input,Network,Volume,Battery,Quick})
            {
                ToolTipService.SetPlacement(button,tip);
                ToolTipService.SetVerticalOffset(button,side ? 0 : next==AppBarEdge.Bottom ? -5 : 5);
                ToolTipService.SetHorizontalOffset(button,side ? (next==AppBarEdge.Left ? 5 : -5) : 0);
            }
            if(vertical==side) return;
            vertical=side;
            Root.Width=side ? TopBarPlacement.RailWidth : double.NaN;
            Root.Height=side ? double.NaN : TopBarPlacement.StripHeight;
            Reminders.Orientation=Clock.Orientation=Performance.Orientation=Status.Orientation=calendarDate.Orientation=
                side ? Orientation.Vertical : Orientation.Horizontal;
            foreach(FrameworkElement item in Root.Children)
            {
                Canvas.SetLeft(item,0);
                Canvas.SetTop(item,0);
            }
            Weather.MaxWidth=News.MaxWidth=Date.MaxWidth=double.PositiveInfinity;
            foreach(var button in new[]{Apps,Weather,News,Date,Time,Cpu,Memory,Input,Network,Volume,Battery,Quick})
            {
                button.Width=Root.Width;
                if(!side) button.ClearValue(FrameworkElement.HeightProperty);
            }
            cpu.TextAlignment=memory.TextAlignment=side ? TextAlignment.Center : TextAlignment.Left;
            day.TextAlignment=TextAlignment.Center;
            if(displayedDate.HasValue) SetDate(displayedDate.Value);
            if(side)
            {
                FeedLabel(forecast,railWeather,Root.Width);
                FeedLabel(headline,railNews,Root.Width);
            }
        }

        private static void FeedLabel(TextBlock full,TextBlock compact,double width)
        {
            full.Visibility=width>=110 ? Visibility.Visible : Visibility.Collapsed;
            compact.Visibility=width>=68 && width<110 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static string Temperature(string weather)
        {
            if(String.IsNullOrEmpty(weather)) return "天气";
            int end=weather.IndexOf('°');
            if(end<1) return "天气";
            int start=weather.LastIndexOf(' ',end)+1;
            return weather.Substring(start,end-start+1);
        }

        // Preserve readable upright controls. The two end groups constrain the
        // clock, so even on short displays the clock cannot cover status buttons.
        private void LayoutRail()
        {
            double height=Root.ActualHeight;
            if(height<=16) return;
            // Leave room for the three-line date, margins and eleven other controls.
            double alerts=Reminders.Visibility==Visibility.Visible ? Reminders.ActualHeight : 0;
            double slot=Math.Max(20,Math.Min(36,Math.Floor((height-72-alerts-Running.Minimum)/11)));
            foreach(var button in new[]{Apps,Weather,News,Time,Cpu,Memory,Input,Network,Volume,Battery,Quick})
                button.Height=slot;
            Date.Height=52;
            double top=8, bottom=height-8;
            foreach(var item in new[]{Apps,Weather,News})
            {
                if(item.Visibility==Visibility.Collapsed) continue;
                Canvas.SetTop(item,top);
                top+=slot;
            }
            foreach(FrameworkElement item in new FrameworkElement[]{Status,Input,Performance})
            {
                if(item.Visibility==Visibility.Collapsed) continue;
                bottom-=item.ActualHeight;
                Canvas.SetTop(item,bottom);
            }
            double clock=Clock.Visibility==Visibility.Visible ? Clock.ActualHeight : 0;
            bool clockBottom=clockPosition==TopBarClockPosition.Right;
            double end=bottom-(clockBottom ? clock : 0);
            double start=alerts>0 ? ReminderStart(end,alerts,top+(clockBottom ? 0 : clock)) : end;
            Canvas.SetLeft(Reminders,(Root.Width-Reminders.ActualWidth)/2);
            Canvas.SetTop(Reminders,start);
            double y=clockBottom ? end : clockPosition==TopBarClockPosition.Left ? top : Math.Min((height-clock)/2,start-clock);
            Canvas.SetTop(Clock,Math.Max(top,y));
            Cover(cover);
        }
    }
}
