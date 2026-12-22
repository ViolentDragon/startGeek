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
        private readonly FrameworkElement edge, shoulders, frame, header;
        private readonly DockBackdrop backdrop = new DockBackdrop();
        private readonly Brush tint, glass;
        private bool pending, disposed, expanded;
        private Size revealFrom;
        private Dock? attachment;
        private double along;

        internal double CompactWidth { get; private set; }

        internal IslandGlass(Window window)
        {
            this.window = window;
            frame = (FrameworkElement)window.FindName("IslandFrame");
            surface = (Border)window.FindName("IslandSurface");
            edge = (FrameworkElement)window.FindName("IslandEdge");
            CompactWidth = edge.Width;
            header = (FrameworkElement)window.FindName("IslandHeader");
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

        internal void SetState(bool atEdge,bool showDetails,IslandAnchor anchor)
        {
            bool parked = atEdge && !showDetails;
            Dock side=anchor==null ? Dock.Top : anchor.Side;
            bool vertical=side==Dock.Left || side==Dock.Right;
            along=anchor==null ? 0.5 : anchor.Along;
            attachment=!parked && (atEdge || anchor!=null) ? (Dock?)side : null;
            revealFrom = showDetails && !expanded && window.IsVisible && SystemParameters.ClientAreaAnimation
                ? window.RenderSize : new Size();
            expanded = showDetails;
            HideMaterial();
            // Keep the text and controls upright. At the bottom the body opens above the clock.
            DockPanel.SetDock(header,side==Dock.Bottom ? Dock.Bottom : Dock.Top);
            edge.Width=vertical ? 76 : CompactWidth;
            edge.LayoutTransform=vertical ? (Transform)new RotateTransform(side==Dock.Left ? -90 : 90) :
                side==Dock.Bottom ? new ScaleTransform(1,-1) : Transform.Identity;
            edge.Visibility = parked ? Visibility.Visible : Visibility.Collapsed;
            surface.Visibility = parked ? Visibility.Collapsed : Visibility.Visible;
            bool wings=attachment.HasValue && expanded && !vertical;
            shoulders.Visibility = wings ? Visibility.Visible : Visibility.Collapsed;
            shoulders.VerticalAlignment=side==Dock.Bottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            shoulders.RenderTransformOrigin=new Point(0.5,0.5);
            shoulders.RenderTransform=side==Dock.Bottom ? new ScaleTransform(1,-1) : Transform.Identity;
            double r=expanded ? 28 : 24;
            surface.CornerRadius=attachment==Dock.Left ? new CornerRadius(0,r,r,0) :
                attachment==Dock.Right ? new CornerRadius(r,0,0,r) :
                attachment==Dock.Bottom ? new CornerRadius(r,r,0,0) :
                attachment==Dock.Top ? new CornerRadius(0,0,r,r) : new CornerRadius(expanded ? 30 : 24);
            surface.Margin=wings ? new Thickness(10,0,10,0) : new Thickness(0);
            surface.BorderThickness=new Thickness(attachment==Dock.Left ? 0 : 1,attachment==Dock.Top ? 0 : 1,
                attachment==Dock.Right ? 0 : 1,attachment==Dock.Bottom ? 0 : 1);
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
                if (revealFrom.Height>0 && frame.ActualHeight>revealFrom.Height) Reveal();
                revealFrom = new Size();
                if (frame.Clip == null) UpdateMaterial();
            }));
        }

        private void Reveal()
        {
            // Animate the visible outline without resizing the HWND on every frame.
            var bounds = new Rect(frame.RenderSize);
            double dx=bounds.Width-revealFrom.Width, dy=bounds.Height-revealFrom.Height;
            var start=new Rect(new Point(attachment==Dock.Left ? 0 : attachment==Dock.Right ? dx : dx*along,
                attachment==Dock.Bottom ? dy : attachment==Dock.Top || !attachment.HasValue ? 0 : dy*along),revealFrom);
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
            double rounded=Math.Max(surface.CornerRadius.BottomLeft,surface.CornerRadius.TopRight);
            var radius = (int)Math.Round(rounded * VisualTreeHelper.GetDpi(surface).DpiScaleX);
            bool active = backdrop.Show(new WindowInteropHelper(window).Handle,bounds,radius,attachment);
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
