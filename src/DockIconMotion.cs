using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qige
{
    internal sealed class DockSpring
    {
        internal double Value { get; private set; }
        private double velocity;

        internal DockSpring(double value) { Value=value; }

        internal void Reset(double value) { Value=value; velocity=0; }

        internal bool Advance(double target,double seconds,double frequency,double damping,double tolerance)
        {
            if (seconds <= 0) return Math.Abs(Value-target)>tolerance || Math.Abs(velocity)>tolerance*frequency;

            // Closed-form damped oscillator. Retargeting preserves its momentum and
            // integration remains consistent on displays with different refresh rates.
            double decay=frequency*damping, oscillation=frequency*Math.Sqrt(1-damping*damping);
            double displacement=Value-target, phase=oscillation*seconds;
            double sine=Math.Sin(phase), cosine=Math.Cos(phase), fade=Math.Exp(-decay*seconds);
            double oldVelocity=velocity;
            Value=target+fade*(displacement*cosine+(oldVelocity+decay*displacement)*sine/oscillation);
            velocity=fade*(oldVelocity*cosine-(decay*oldVelocity+frequency*frequency*displacement)*sine/oscillation);
            if (Math.Abs(Value-target)>tolerance || Math.Abs(velocity)>tolerance*frequency) return true;
            Reset(target);
            return false;
        }
    }

    internal sealed class DockIconMotion
    {
        internal readonly Button Button;
        internal readonly FrameworkElement Artwork;
        internal readonly string Path;
        internal readonly ScaleTransform Scale=new ScaleTransform(1,1);
        private readonly TranslateTransform offset=new TranslateTransform();
        private readonly TranslateTransform position=new TranslateTransform();
        private readonly DockSpring zoom=new DockSpring(1), horizontal=new DockSpring(0), lift=new DockSpring(0);
        private double targetZoom=1, targetX, targetY, layoutX;

        internal DockIconMotion(Button button,FrameworkElement artwork,string path)
        {
            Button=button;
            Artwork=artwork;
            Path=path;
            button.RenderTransform=position;
            artwork.RenderTransformOrigin=new Point(0.5,1);
            artwork.RenderTransform=new TransformGroup { Children=new TransformCollection { Scale,offset } };
        }

        internal static double Magnification(double distanceInSlots)
        {
            double distance=Math.Min(1,Math.Abs(distanceInSlots)/2.8);
            double falloff=1-distance*distance;
            return 1+0.5*falloff*falloff;
        }

        internal void Target(double scale,double x=0,double y=0)
        {
            targetZoom=scale;
            targetX=x;
            targetY=y;
        }

        internal bool Step(double seconds,bool reducedMotion)
        {
            bool moving=false;
            if (reducedMotion)
            {
                zoom.Reset(targetZoom);
                horizontal.Reset(targetX);
                lift.Reset(targetY);
            }
            else
            {
                moving=zoom.Advance(targetZoom,seconds,24,0.68,0.001);
                moving|=horizontal.Advance(targetX,seconds,26,0.78,0.05);
                moving|=lift.Advance(targetY,seconds,26,0.78,0.05);
            }
            Scale.ScaleX=Scale.ScaleY=zoom.Value;
            position.X=horizontal.Value+layoutX;
            offset.Y=lift.Value;
            var tip=Button.ToolTip as ToolTip;
            if (tip != null && tip.IsOpen) UpdateNamePosition(tip);
            return moving;
        }

        internal void Place(double x)
        {
            layoutX=x;
            position.X=horizontal.Value+layoutX;
            var tip=Button.ToolTip as ToolTip;
            if (tip != null && tip.IsOpen) UpdateNamePosition(tip);
        }

        internal void FollowPointer(double displacement)
        {
            // Keep the grabbed icon under the cursor even when a frame or a scroll step is skipped.
            horizontal.Reset(displacement);
            Target(1.12,displacement,-6);
            Place(0);
        }

        internal void ResumeFrom(double x,double scale)
        {
            horizontal.Reset(x);
            zoom.Reset(scale);
            Target(1);
            Step(0,false);
        }

        internal void UpdateNamePosition(ToolTip tip)
        {
            if (!Button.IsLoaded || !Artwork.IsLoaded) return;
            var target=tip.PlacementTarget as FrameworkElement;
            if (target != null) tip.PlacementRectangle=Artwork.TransformToAncestor(target).TransformBounds(new Rect(Artwork.RenderSize));
        }

        internal double VisualCenter(FrameworkElement area) { return Button.TranslatePoint(new Point(Button.ActualWidth/2,0),area).X; }
        internal double RestCenter(FrameworkElement area) { return VisualCenter(area)-position.X; }
    }
}
