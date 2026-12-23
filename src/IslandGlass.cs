using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class IslandGlass : IDisposable
    {
        private readonly Window window;
        private readonly Border surface, fill;
        private const double Shoulder = 12;
        private readonly GeometryDrawing outline = new GeometryDrawing();
        private readonly DrawingBrush joinedFill;
        private readonly BlurEffect feather = new BlurEffect { KernelType = KernelType.Box };
        private readonly FrameworkElement edge, frame, header;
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
            fill = (Border)window.FindName("IslandFill");
            fill.Effect = feather;
            joinedFill = new DrawingBrush(outline);
            fill.SizeChanged += (s,e) => UpdateOutline();
            edge = (FrameworkElement)window.FindName("IslandEdge");
            CompactWidth = edge.Width;
            header = (FrameworkElement)window.FindName("IslandHeader");
            tint = (Brush)window.FindResource("IslandTint");
            glass = (Brush)window.FindResource("IslandGlass");
            SetState(false,false,null);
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
            fill.Visibility = surface.Visibility = parked ? Visibility.Collapsed : Visibility.Visible;
            double r=expanded ? (attachment.HasValue ? 28 : 30) : 24;
            surface.CornerRadius=Corners(r);
            surface.Padding=Insets(1,0);
            surface.Margin=HasShoulders ? new Thickness(Shoulder,0,Shoulder,0) : new Thickness(0);
            // A box blur of the tint against transparency gives a linear alpha ramp.
            // Extend it past the attached edge so that edge stays solid all the way to the screen.
            double radius=expanded ? 5 : 3;
            feather.Radius=radius;
            fill.Margin=Insets(radius,-radius);
            fill.CornerRadius=HasShoulders ? new CornerRadius(0) : Corners(r-radius);
            UpdateOutline();
            if (!parked) Schedule();
        }

        private bool HasShoulders
        {
            get { return expanded && (attachment==Dock.Top || attachment==Dock.Bottom); }
        }

        // Paint both shoulders and the body in one pass. A shared tint and one
        // feathered edge avoid a translucent seam where separate paths would meet.
        private void UpdateOutline()
        {
            if (!HasShoulders) return;
            double width=fill.ActualWidth, height=fill.ActualHeight, inset=feather.Radius;
            double r=Math.Max(surface.CornerRadius.BottomLeft,surface.CornerRadius.TopRight)-inset;
            if (width<2*(Shoulder+r) || height<inset+Shoulder+r) return;
            var shoulder=new Size(Shoulder,Shoulder);
            var corner=new Size(r,r);
            var shape=new StreamGeometry();
            using (var path=shape.Open())
            {
                path.BeginFigure(new Point(0,0),true,true);
                path.LineTo(new Point(width,0),false,false);
                path.LineTo(new Point(width,inset),false,false);
                path.ArcTo(new Point(width-Shoulder,inset+Shoulder),shoulder,0,false,SweepDirection.Counterclockwise,false,false);
                path.LineTo(new Point(width-Shoulder,height-r),false,false);
                path.ArcTo(new Point(width-Shoulder-r,height),corner,0,false,SweepDirection.Clockwise,false,false);
                path.LineTo(new Point(Shoulder+r,height),false,false);
                path.ArcTo(new Point(Shoulder,height-r),corner,0,false,SweepDirection.Clockwise,false,false);
                path.LineTo(new Point(Shoulder,inset+Shoulder),false,false);
                path.ArcTo(new Point(0,inset),shoulder,0,false,SweepDirection.Counterclockwise,false,false);
            }
            if (attachment==Dock.Bottom) shape.Transform=new MatrixTransform(1,0,0,-1,0,height);
            shape.Freeze();
            outline.Geometry=shape;
        }

        private void SetFill(Brush brush)
        {
            outline.Brush=brush;
            fill.Background=HasShoulders ? joinedFill : brush;
        }

        private Thickness Insets(double free,double joined)
        {
            return new Thickness(attachment==Dock.Left ? joined : free,attachment==Dock.Top ? joined : free,
                attachment==Dock.Right ? joined : free,attachment==Dock.Bottom ? joined : free);
        }

        private CornerRadius Corners(double r)
        {
            return attachment==Dock.Left ? new CornerRadius(0,r,r,0) :
                attachment==Dock.Right ? new CornerRadius(r,0,0,r) :
                attachment==Dock.Bottom ? new CornerRadius(r,r,0,0) :
                attachment==Dock.Top ? new CornerRadius(0,0,r,r) : new CornerRadius(r);
        }

        private void HideMaterial()
        {
            ClearReveal();
            backdrop.Hide();
            SetFill(tint);
        }

        private void ClearReveal()
        {
            frame.Clip = null;
            surface.Clip = null;
            fill.RenderTransform = Transform.Identity;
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
                if (revealFrom.Height>0 && frame.ActualHeight>revealFrom.Height) Reveal(revealFrom);
                revealFrom = new Size();
                if (frame.Clip == null) UpdateMaterial();
            }));
        }

        private static ScaleTransform RevealScale(ClockGroup clock,Point pivot,Thickness margin)
        {
            var scale = new ScaleTransform(1,1,pivot.X-margin.Left,pivot.Y-margin.Top);
            scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,(AnimationClock)clock.Children[1]);
            scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,(AnimationClock)clock.Children[2]);
            return scale;
        }

        internal ClockGroup Reveal(Size from)
        {
            // Animate the visible outline without resizing the HWND on every frame.
            var bounds = new Rect(frame.RenderSize);
            double x=attachment==Dock.Left ? 0 : attachment==Dock.Right ? 1 : along;
            double y=attachment==Dock.Bottom ? 1 : attachment==Dock.Left || attachment==Dock.Right ? along : 0;
            var start=new Rect(new Point((bounds.Width-from.Width)*x,(bounds.Height-from.Height)*y),from);
            // A rounded mask cuts through the two shoulders until the last frame.
            // For a docked island let the real outline supply every corner. Scale
            // only the tint about the screen anchor, leaving text and icons at 1:1.
            double radius = attachment.HasValue ? 0 : 24;
            var clip = new RectangleGeometry(bounds,radius,radius);
            var duration = new Duration(TimeSpan.FromMilliseconds(205));
            var ease = new CubicEase { EasingMode=EasingMode.EaseOut };
            var motion = new ParallelTimeline();
            motion.Children.Add(new RectAnimation(start,bounds,duration) { EasingFunction=ease });
            if (attachment.HasValue)
            {
                motion.Children.Add(new DoubleAnimation(from.Width/bounds.Width,1,duration) { EasingFunction=ease });
                motion.Children.Add(new DoubleAnimation(from.Height/bounds.Height,1,duration) { EasingFunction=ease });
            }
            var clock = motion.CreateClock();
            clock.Completed += (s,e) =>
            {
                if (disposed || frame.Clip != clip) return;
                ClearReveal();
                Schedule();
            };
            clip.ApplyAnimationClock(RectangleGeometry.RectProperty,(AnimationClock)clock.Children[0]);
            if (attachment.HasValue)
            {
                var pivot = new Point(bounds.Width*x,bounds.Height*y);
                fill.RenderTransform = RevealScale(clock,pivot,fill.Margin);
                // Keep cards inside the moving body, away from the tapered shoulders.
                double corner = Math.Max(surface.CornerRadius.BottomLeft,surface.CornerRadius.TopRight);
                var inset = Insets(feather.Radius,-corner);
                var body = new Rect(inset.Left,inset.Top,surface.ActualWidth-inset.Left-inset.Right,
                    surface.ActualHeight-inset.Top-inset.Bottom);
                surface.Clip = new RectangleGeometry(body,corner,corner,RevealScale(clock,pivot,surface.Margin));
            }
            frame.Clip = clip;
            // Apply the parked size now, before WPF can paint the expanded base values.
            clock.Controller.SeekAlignedToLastTick(TimeSpan.Zero,TimeSeekOrigin.BeginTime);
            return clock;
        }

        private void UpdateMaterial()
        {
            // Keep the native backdrop inside the opaque core, or it will show a hard rim through the fade.
            double inset = feather.Radius*2;
            var trim = Insets(inset,0);
            var origin = surface.PointToScreen(new Point(trim.Left,trim.Top));
            var end = surface.PointToScreen(new Point(surface.ActualWidth-trim.Right,surface.ActualHeight-trim.Bottom));
            var bounds = new Int32Rect((int)Math.Round(origin.X),(int)Math.Round(origin.Y),
                (int)Math.Round(end.X-origin.X),(int)Math.Round(end.Y-origin.Y));
            double rounded=Math.Max(surface.CornerRadius.BottomLeft,surface.CornerRadius.TopRight);
            var radius = (int)Math.Round((rounded-inset) * VisualTreeHelper.GetDpi(surface).DpiScaleX);
            bool active = backdrop.Show(new WindowInteropHelper(window).Handle,bounds,radius,attachment);
            SetFill(active ? glass : tint);
        }

        public void Dispose()
        {
            disposed = true;
            ClearReveal();
            backdrop.Dispose();
        }
    }
}
