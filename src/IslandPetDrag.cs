using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class IslandPetDrag
    {
        private readonly FrameworkElement bar, details, actions, toggle, mark, bubble, track;
        private readonly Border handle;
        private readonly TextBlock hint, feedback;
        private readonly TranslateTransform offset;
        private readonly ScaleTransform progress;
        private readonly Action changeMode, click;
        private readonly DispatcherTimer hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        private Point start;
        private bool moved, ready;
        private bool wallpaperEnabled;
        private string dragHint;
        internal bool WallpaperEnabled
        {
            set { wallpaperEnabled=value;UpdateHint(); }
        }

        internal bool Pressed { get; private set; }
        internal bool AlwaysVisible { get; private set; }
        internal readonly MenuItem Menu = new MenuItem();

        internal IslandPetDrag(Window window, Action changeMode, Action click)
        {
            this.changeMode = changeMode;
            this.click = click;
            bar = (FrameworkElement)window.FindName("IslandBar");
            details = (FrameworkElement)window.FindName("IslandDetails");
            actions = (FrameworkElement)window.FindName("IslandActions");
            toggle = (FrameworkElement)window.FindName("IslandToggle");
            mark = (FrameworkElement)window.FindName("ManualTuckMark");
            bubble = (FrameworkElement)window.FindName("PetBubble");
            track = (FrameworkElement)window.FindName("PetTrack");
            handle = (Border)window.FindName("PetHandle");
            hint = (TextBlock)window.FindName("PetHint");
            feedback = (TextBlock)window.FindName("PetFeedback");
            offset = (TranslateTransform)handle.RenderTransform;
            progress = (ScaleTransform)((Border)window.FindName("PetProgress")).RenderTransform;
            Menu.Click += (s,e) => changeMode();
            SetAlwaysVisible(false);

            hover.Tick += (s,e) => ShowHint();
            handle.MouseEnter += (s,e) =>
            {
                if (Pressed) return;
                // The island widens around its centre on entry. Keep the old hit
                // area until the pointer leaves so the pet can't dodge the user.
                double extra = Math.Max(0,(details.Width - bar.ActualWidth) / 2);
                handle.Padding = new Thickness(0,0,extra,0);
                hover.Start();
            };
            handle.MouseLeave += (s,e) => { if (!Pressed) Reset(); };
            handle.MouseLeftButtonDown += (s,e) =>
            {
                if (!handle.CaptureMouse()) return;
                Begin(e.GetPosition(bar));
                e.Handled = true;
            };
            handle.MouseMove += (s,e) =>
            {
                if (!Pressed) return;
                if (e.LeftButton == MouseButtonState.Pressed) Move(e.GetPosition(bar));
                else Reset();
            };
            handle.MouseLeftButtonUp += (s,e) =>
            {
                if (!Pressed) return;
                e.Handled = true;
                End(e.GetPosition(bar));
            };
            handle.LostMouseCapture += (s,e) => { if (Pressed) Reset(); };
        }

        internal void SetAlwaysVisible(bool value)
        {
            Reset();
            AlwaysVisible = value;
            // Mirror only the header layout. Its text, artwork and actions stay LTR.
            bar.FlowDirection = value ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
            mark.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            Menu.Header = value ? "贴边隐藏" : "始终显示灵动岛";
            dragHint = value ? "把我拖到右边，我就贴边藏好\n拖回左边，我会一直显示" :
                "把我拖到左边，我会一直显示\n拖回右边，我就贴边藏好";
            UpdateHint();
        }

        private void UpdateHint()
        {
            hint.Text = wallpaperEnabled ? "单击换桌面壁纸\n左拖常驻，右拖贴边" : dragHint;
        }

        internal void Message(string text)
        {
            if(!handle.IsMouseOver || Pressed || !handle.IsVisible) return;
            hint.Text=text;
            ShowHint();
        }

        private void ShowHint()
        {
            hover.Stop();
            if (!handle.IsVisible || Pressed) return;
            bubble.Visibility = Visibility.Visible;
            if (!details.IsVisible) actions.Visibility = Visibility.Hidden;
            // Keep the current notification's lifetime independent of the hint.
            HideClock();
        }

        private void HideClock()
        {
            toggle.Opacity = 0;
            toggle.IsHitTestVisible = false;
        }

        internal void Begin(Point point)
        {
            hover.Stop();
            start = point;
            Pressed = true;
        }

        internal void Move(Point point)
        {
            if (!Pressed) return;
            Vector delta = point - start;
            if (!moved)
            {
                if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                moved = true;
                bubble.Visibility = Visibility.Collapsed;
                HideClock();
                actions.Visibility = Visibility.Hidden;
                track.Visibility = Visibility.Visible;
                handle.Cursor = Cursors.SizeWE;
            }

            // Points are in the stationary bar's coordinates, positive towards
            // the opposite end in both layout directions.
            double travel = Math.Max(1,bar.ActualWidth - handle.Child.RenderSize.Width - handle.Margin.Left - handle.Margin.Right);
            offset.X = Math.Max(0,Math.Min(travel,delta.X));
            progress.ScaleX = offset.X / travel;
            ready = progress.ScaleX >= 0.5;
            feedback.HorizontalAlignment = ready ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            feedback.Text = ready ? (AlwaysVisible ? "松开，贴边隐藏" : "松开，始终显示") :
                (AlwaysVisible ? "向右拖动 →" : "← 向左拖动");
        }

        internal void End(Point point)
        {
            if (!Pressed) return;
            Move(point);
            bool commit = ready, clicked = !moved;
            Reset();
            if (commit) changeMode();
            else if (clicked) click();
        }

        internal void Reset()
        {
            hover.Stop();
            Pressed = moved = ready = false;
            if (handle.IsMouseCaptured) handle.ReleaseMouseCapture();
            handle.Padding = new Thickness();
            handle.Cursor = Cursors.Hand;
            offset.X = 0;
            bubble.Visibility = track.Visibility = Visibility.Collapsed;
            UpdateHint();
            actions.Visibility = Visibility.Visible;
            toggle.Opacity = 1;
            toggle.IsHitTestVisible = true;
        }
    }
}
