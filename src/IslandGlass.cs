using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class IslandGlass : IDisposable
    {
        private readonly Window window;
        private readonly Border surface;
        private readonly FrameworkElement edge, shoulders, frame;
        private readonly DockBackdrop backdrop = new DockBackdrop();
        private readonly Brush tint, glass;
        private bool pending, disposed, expanded;
        private double revealFrom;

        internal double CompactWidth { get { return edge.Width; } }

        internal IslandGlass(Window window)
        {
            this.window = window;
            frame = (FrameworkElement)window.FindName("IslandFrame");
            surface = (Border)window.FindName("IslandSurface");
            edge = (FrameworkElement)window.FindName("IslandEdge");
            shoulders = (FrameworkElement)window.FindName("IslandShoulders");
            tint = (Brush)window.FindResource("IslandTint");
            glass = (Brush)window.FindResource("IslandGlass");
            window.LocationChanged += (s,e) => Schedule();
            window.DpiChanged += (s,e) => Schedule();
            surface.SizeChanged += (s,e) => Schedule();
            window.IsVisibleChanged += (s,e) =>
            {
                if (window.IsVisible) Schedule();
                else HideMaterial();
            };
        }

        internal void SetState(bool atEdge,bool showDetails)
        {
            bool parked = atEdge && !showDetails;
            bool attached = atEdge && showDetails;
            revealFrom = showDetails && !expanded && window.IsVisible && SystemParameters.ClientAreaAnimation
                ? window.ActualHeight : 0;
            expanded = showDetails;
            HideMaterial();
            edge.Visibility = parked ? Visibility.Visible : Visibility.Collapsed;
            surface.Visibility = parked ? Visibility.Collapsed : Visibility.Visible;
            shoulders.Visibility = attached ? Visibility.Visible : Visibility.Collapsed;
            surface.CornerRadius = attached ? new CornerRadius(0,0,28,28) : new CornerRadius(expanded ? 30 : 24);
            surface.Margin = attached ? new Thickness(10,0,10,0) : new Thickness(0);
            surface.BorderThickness = attached ? new Thickness(1,0,1,1) : new Thickness(1);
            if (!parked) Schedule();
        }

        private void HideMaterial()
        {
            frame.Clip = null;
            backdrop.Hide();
            surface.Background = tint;
        }

        private void Schedule()
        {
            if (pending || disposed || !surface.IsVisible) return;
            pending = true;
            window.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(() =>
            {
                pending = false;
                if (disposed || !surface.IsVisible) return;
                window.UpdateLayout();
                if (revealFrom > 0 && frame.ActualHeight > revealFrom) Reveal();
                revealFrom = 0;
                if (frame.Clip == null) UpdateMaterial();
            }));
        }

        private void Reveal()
        {
            // Animate the visible outline without resizing the HWND on every frame.
            var bounds = new Rect(frame.RenderSize);
            var start = new Rect((bounds.Width-CompactWidth)/2,0,CompactWidth,revealFrom);
            var clip = new RectangleGeometry(bounds,24,24);
            var motion = new RectAnimation(start,bounds,TimeSpan.FromMilliseconds(205))
            {
                EasingFunction = new CubicEase { EasingMode=EasingMode.EaseOut }
            };
            motion.Completed += (s,e) =>
            {
                if (disposed || frame.Clip != clip) return;
                frame.Clip = null;
                Schedule();
            };
            frame.Clip = clip;
            clip.BeginAnimation(RectangleGeometry.RectProperty,motion);
        }

        private void UpdateMaterial()
        {
            var origin = surface.PointToScreen(new Point());
            var end = surface.PointToScreen(new Point(surface.ActualWidth,surface.ActualHeight));
            var bounds = new Int32Rect((int)Math.Round(origin.X),(int)Math.Round(origin.Y),
                (int)Math.Round(end.X-origin.X),(int)Math.Round(end.Y-origin.Y));
            var radius = (int)Math.Round(surface.CornerRadius.BottomLeft * VisualTreeHelper.GetDpi(surface).DpiScaleX);
            bool active = backdrop.Show(new WindowInteropHelper(window).Handle,bounds,radius,surface.CornerRadius.TopLeft == 0);
            surface.Background = active ? glass : tint;
        }

        public void Dispose()
        {
            disposed = true;
            frame.Clip = null;
            backdrop.Dispose();
        }
    }
}
