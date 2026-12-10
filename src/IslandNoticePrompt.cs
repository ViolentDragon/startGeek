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
        private static readonly TimeSpan TurnTime = TimeSpan.FromMilliseconds(220);
        private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(24);
        private static readonly TimeSpan ToastMatchWindow = TimeSpan.FromSeconds(6);

        private readonly Grid slot;
        private readonly TextBlock prompt;
        private readonly TranslateTransform clockOffset = new TranslateTransform();
        private readonly TranslateTransform promptOffset;
        private readonly DispatcherTimer hold = new DispatcherTimer { Interval = HoldTime };
        private readonly Dictionary<ulong,DateTimeOffset> toasts = new Dictionary<ulong,DateTimeOffset>();
        private readonly Dictionary<string,Flash> flashes = new Dictionary<string,Flash>(StringComparer.OrdinalIgnoreCase);
        private DateTimeOffset listeningSince = DateTimeOffset.MaxValue;
        private int displayedCount;

        private sealed class Flash
        {
            public DateTimeOffset Created;
            public bool MatchedToast;
        }

        public IslandNoticePrompt(Grid slot, TextBlock clock, TextBlock prompt)
        {
            this.slot = slot;
            this.prompt = prompt;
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
            foreach (var key in toasts.Where(item => item.Value <= cutoff).Select(item => item.Key).ToArray()) toasts.Remove(key);
            foreach (var key in flashes.Where(item => item.Value.Created <= cutoff).Select(item => item.Key).ToArray()) flashes.Remove(key);

            int count = 0;
            foreach (var notice in notices)
            {
                if (notice.Created > cutoff && RememberArrival(notice)) count++;
            }
            if (count == 0 || !slot.IsVisible) return;

            bool inProgress = hold.IsEnabled;
            displayedCount = Math.Min(100, (inProgress ? displayedCount : 0) + count);
            prompt.Text = displayedCount == 1 ? "叮……收到新通知啦" :
                "叮……" + (displayedCount == 100 ? "99+" : displayedCount.ToString()) + " 条新通知";
            if (inProgress) return;
            hold.Start();
            TurnPage(true, SystemParameters.ClientAreaAnimation);
        }

        private bool RememberArrival(IslandNotice notice)
        {
            Flash flash;
            if (notice.TaskbarSourceKey != null)
            {
                // Conversation previews replace the original flash while retaining its source and arrival time.
                if (flashes.TryGetValue(notice.TaskbarSourceKey, out flash) && flash.Created >= notice.Created) return false;
                flashes[notice.TaskbarSourceKey] = new Flash { Created = notice.Created };
                return true;
            }

            DateTimeOffset known;
            if (toasts.TryGetValue(notice.NoticeKey, out known) && known >= notice.Created) return false;
            toasts[notice.NoticeKey] = notice.Created;
            if (!flashes.TryGetValue(IslandTaskbarNotices.SourceKey(notice.Source), out flash) || flash.MatchedToast ||
                (notice.Created - flash.Created).Duration() > ToastMatchWindow) return true;

            flash.MatchedToast = true;
            return false;
        }

        private void ResetPage()
        {
            hold.Stop();
            TurnPage(false, false);
        }

        private void TurnPage(bool show, bool animate)
        {
            if (show) prompt.Visibility = Visibility.Visible;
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
