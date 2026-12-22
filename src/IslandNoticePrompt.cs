using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class IslandNoticePrompt
    {
        private static readonly TimeSpan HoldTime = TimeSpan.FromSeconds(3.2);
        private static readonly TimeSpan UpdateHoldTime = TimeSpan.FromSeconds(6);
        private static readonly TimeSpan TurnTime = TimeSpan.FromMilliseconds(220);
        private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(24);
        private static readonly TimeSpan ToastMatchWindow = TimeSpan.FromSeconds(6);

        private readonly Grid slot;
        private readonly TextBlock prompt;
        private readonly Button open;
        private readonly TranslateTransform clockOffset = new TranslateTransform();
        private readonly TranslateTransform promptOffset;
        private readonly DispatcherTimer hold = new DispatcherTimer { Interval = HoldTime };
        private readonly Dictionary<ulong,Arrival> toasts = new Dictionary<ulong,Arrival>();
        private readonly Dictionary<string,Arrival> flashes = new Dictionary<string,Arrival>(StringComparer.OrdinalIgnoreCase);
        private DateTimeOffset listeningSince = DateTimeOffset.MaxValue;
        private int page = 1;

        private sealed class Arrival
        {
            public DateTimeOffset Created;
            public int Page;
            public bool MatchedToast;
        }

        public IslandNoticePrompt(Grid slot, TextBlock clock, TextBlock prompt)
        {
            this.slot = slot;
            this.prompt = prompt;
            open = (Button)slot.FindName("OpenIslandPrompt");
            clock.RenderTransform = clockOffset;
            promptOffset = new TranslateTransform(0, slot.Height);
            prompt.RenderTransform = promptOffset;
            hold.Tick += (sender,args) => { hold.Stop(); TurnPage(false, SystemParameters.ClientAreaAnimation); };
            slot.IsVisibleChanged += (sender,args) => { if (!slot.IsVisible) ResetPage(); };
        }

        public void Start() { listeningSince = DateTimeOffset.UtcNow; }

        public void Stop()
        {
            listeningSince = DateTimeOffset.MaxValue;
            toasts.Clear();
            flashes.Clear();
            ResetPage();
        }

        public void Observe(IEnumerable<IslandNotice> notices)
        {
            var cutoff = DateTimeOffset.UtcNow - Freshness;
            if (listeningSince > cutoff) cutoff = listeningSince;
            foreach (var key in toasts.Where(item => item.Value.Created <= cutoff).Select(item => item.Key).ToArray()) toasts.Remove(key);
            foreach (var key in flashes.Where(item => item.Value.Created <= cutoff).Select(item => item.Key).ToArray()) flashes.Remove(key);

            // Reconcile the current page with the live list, including enriched chat rows
            // and Windows toasts that replace a taskbar flash during the animation.
            var active = new HashSet<Arrival>();
            IslandNotice latest = null,update = null;
            foreach (var notice in notices)
            {
                if (notice.Created <= cutoff) continue;
                var arrival = RememberArrival(notice);
                if (arrival.Page != page || arrival.Created != notice.Created || !active.Add(arrival)) continue;
                if (latest == null || notice.Created > latest.Created) latest = notice;
                if(notice.UpdateVersion!=null) update=notice;
            }
            if (latest == null)
            {
                if (hold.IsEnabled) ResetPage();
                return;
            }

            var previous=open.DataContext as IslandNotice;
            var target=update ?? latest;
            open.DataContext = target;
            open.Visibility = target.CanOpen ? Visibility.Visible : Visibility.Collapsed;
            prompt.Text = update!=null ? "叮！有新版本啦" : active.Count == 1 ? "叮……收到新通知啦" :
                "叮……" + (active.Count > 99 ? "99+" : active.Count.ToString()) + " 条新通知";
            if (hold.IsEnabled)
            {
                if(update!=null && (previous==null || previous.NoticeKey!=update.NoticeKey))
                {
                    hold.Stop();hold.Interval=UpdateHoldTime;hold.Start();
                }
                return;
            }
            if(update!=null) hold.Interval=UpdateHoldTime;
            else if(hold.Interval==UpdateHoldTime) hold.Interval=HoldTime;
            hold.Start();
            TurnPage(true, SystemParameters.ClientAreaAnimation);
        }

        private Arrival RememberArrival(IslandNotice notice)
        {
            Arrival known;
            if (notice.TaskbarSourceKey != null)
            {
                // Conversation previews replace the original flash while retaining its source and arrival time.
                if (flashes.TryGetValue(notice.TaskbarSourceKey, out known) && known.Created >= notice.Created) return known;
                return flashes[notice.TaskbarSourceKey] = new Arrival { Created = notice.Created, Page = slot.IsVisible ? page : 0 };
            }

            if (toasts.TryGetValue(notice.NoticeKey, out known) && known.Created >= notice.Created) return known;
            var toast = new Arrival { Created = notice.Created, Page = slot.IsVisible ? page : 0 };
            if(notice.UpdateVersion!=null) return toasts[notice.NoticeKey]=toast;
            Arrival flash;
            if (flashes.TryGetValue(IslandTaskbarNotices.SourceKey(notice.Source), out flash) && !flash.MatchedToast &&
                flash.Created.LocalDateTime.Date == notice.LocalDay &&
                (notice.Created - flash.Created).Duration() <= ToastMatchWindow)
            {
                flash.MatchedToast = true;
                toast.Page = flash.Page;
            }
            return toasts[notice.NoticeKey] = toast;
        }

        private void ResetPage()
        {
            hold.Stop();
            TurnPage(false, false);
        }

        private void TurnPage(bool show, bool animate)
        {
            if (show) prompt.Visibility = Visibility.Visible;
            else
            {
                page++;
                open.Visibility = Visibility.Collapsed;
                open.DataContext = null;
            }
            Move(clockOffset, show ? -slot.Height : 0, animate);
            Move(promptOffset, show ? 0 : slot.Height, animate, show ? null : (EventHandler)((sender,args) =>
            {
                if (hold.IsEnabled) return;
                prompt.Visibility = Visibility.Hidden;
                prompt.Text = "";
            }));
        }

        private static void Move(TranslateTransform layer, double destination, bool animate, EventHandler completed = null)
        {
            double start = layer.Y;
            layer.BeginAnimation(TranslateTransform.YProperty,null);
            layer.Y = destination;
            if (!animate || start == destination)
            {
                if (completed != null) completed(layer,EventArgs.Empty);
                return;
            }
            var movement = new DoubleAnimation(start,destination,TurnTime)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
                FillBehavior = FillBehavior.Stop
            };
            if (completed != null) movement.Completed += completed;
            layer.BeginAnimation(TranslateTransform.YProperty,movement);
        }
    }
}
