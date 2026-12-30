using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qige
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct DockSpring
    {
        private double value;
        internal double Value { get { return value; } private set { this.value=value; } }
        private double velocity;

        internal DockSpring(double value) { this.value=value; velocity=0; }

        internal delegate int Integrate(ref DockSpring spring,double target,double dt,double frequency,double damping,double tolerance);
        internal static readonly Integrate Native=NativeCore.Bind<Integrate>("qige_spring");

        internal void Reset(double value) { Value=value; velocity=0; }
        internal bool Settled(double target) { return value==target && velocity==0; }

        internal bool Advance(double target,double seconds,double frequency,double damping,double tolerance)
        {
            if (Value==target && velocity==0) return false;
            if (Native!=null) return Native(ref this,target,seconds,frequency,damping,tolerance)!=0;
            return Managed(target,seconds,frequency,damping,tolerance);
        }

        internal bool Managed(double target,double seconds,double frequency,double damping,double tolerance)
        {
            if (Value==target && velocity==0) return false;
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

    // Mirror just the icon. The green running indicator and pin controls are siblings.
    internal sealed class DockReflection : Border
    {
        private readonly Thickness originalMargin;
        private readonly ScaleTransform stretch=new ScaleTransform();

        private DockReflection(Grid slot,FrameworkElement artwork,TranslateTransform lift)
        {
            Name="IconReflection";
            IsHitTestVisible=false;
            originalMargin=artwork.Margin;
            // Use the existing space inside the tile, keeping the Dock and hit areas unchanged.
            artwork.Margin=new Thickness(originalMargin.Left,originalMargin.Top,originalMargin.Right,originalMargin.Bottom+8);
            Width=artwork.Width;
            VerticalAlignment=VerticalAlignment.Top;
            HorizontalAlignment=HorizontalAlignment.Center;
            double bottom=(slot.Height+artwork.Height+artwork.Margin.Top-artwork.Margin.Bottom)/2;
            Margin=new Thickness(0,Math.Round(bottom)+1,0,0);
            Background=new VisualBrush(artwork) {
                AutoLayoutContent=false, ViewboxUnits=BrushMappingMode.RelativeToBoundingBox,
                Viewbox=new Rect(0,0.45,1,0.55), RelativeTransform=new ScaleTransform(1,-1,0.5,0.5)
            };
            OpacityMask=new LinearGradientBrush(Colors.Black,Colors.Transparent,new Point(0,0),new Point(0,1));
            RenderTransformOrigin=new Point(0.5,0);
            if(lift!=null) RenderTransform=new TransformGroup { Children=new TransformCollection { stretch,lift } };
            Panel.SetZIndex(this,-1);
            slot.Children.Add(this);
        }

        internal static DockReflection Apply(Grid slot,FrameworkElement artwork,DockSettings settings,
            DockReflection current,TranslateTransform lift=null)
        {
            if(!settings.ShowReflection)
            {
                if(current!=null)
                {
                    artwork.Margin=current.originalMargin;
                    slot.Children.Remove(current);
                    current.Background=null;
                }
                return null;
            }
            var reflection=current ?? new DockReflection(slot,artwork,lift);
            reflection.Opacity=settings.ReflectionOpacity/100.0;
            reflection.Height=Math.Round(artwork.Height*settings.ReflectionLength/100.0);
            return reflection;
        }

        internal void SetZoom(double value)
        {
            if(stretch.ScaleX!=value) stretch.ScaleX=value;
        }
    }

    internal sealed class DockIconMotion
    {
        internal readonly Button Button;
        internal readonly FrameworkElement Artwork;
        internal readonly AppEntry Entry;
        internal string Path { get { return Entry.Target; } }
        internal readonly ScaleTransform Scale=new ScaleTransform(1,1);
        private readonly TranslateTransform offset=new TranslateTransform();
        private readonly RotateTransform tilt=new RotateTransform();
        private DockSpring angle=new DockSpring(0);
        private readonly TranslateTransform position=new TranslateTransform();
        private readonly ScaleTransform hitScale=new ScaleTransform();
        private DockSpring zoom=new DockSpring(1), horizontal=new DockSpring(0), lift=new DockSpring(0);
        private readonly Grid content;
        private DockReflection reflection;
        internal struct Pose { internal double Zoom,X,Y,Angle; }
        private Pose target=new Pose { Zoom=1 };
        internal delegate int Integrate(ref DockSpring zoom,ref DockSpring x,ref DockSpring y,ref DockSpring angle,ref Pose target,double dt);
        internal static readonly Integrate Native=NativeCore.Bind<Integrate>("qige_step");

        internal DockIconMotion(Button button,Grid content,FrameworkElement artwork,AppEntry entry)
        {
            Button=button;
            this.content=content;
            Artwork=artwork;
            Entry=entry;
            button.RenderTransform=position;
            // Include the spacing and lifted part of the icon in the button's hit area.
            // Only the plate and actual artwork supply pixels to the layered window.
            content.Children.Insert(0,new Border { Background=Brushes.Transparent,
                RenderTransformOrigin=new Point(0.5,1), RenderTransform=hitScale });
            artwork.RenderTransformOrigin=new Point(0.5,1);
            tilt.CenterY=-artwork.Height/2;
            artwork.RenderTransform=new TransformGroup { Children=new TransformCollection { tilt,Scale,offset } };
        }

        internal void SetReflection(DockSettings settings)
        {
            reflection=DockReflection.Apply(content,Artwork,settings,reflection,offset);
            if(reflection!=null) reflection.SetZoom(Scale.ScaleX);
        }

        internal void Target(double scale,double x=0,double y=0,double degrees=0)
        {
            target=new Pose { Zoom=scale,X=x,Y=y,Angle=degrees };
        }

        internal bool Step(double seconds,bool reducedMotion,double rise=0)
        {
            bool moving=false;
            if (reducedMotion)
            {
                zoom.Reset(target.Zoom);
                horizontal.Reset(target.X);
                lift.Reset(target.Y);
                angle.Reset(target.Angle);
            }
            else if(zoom.Settled(target.Zoom) && horizontal.Settled(target.X) &&
                lift.Settled(target.Y) && angle.Settled(target.Angle))
            {
                // An expanding running-app grid can still move an otherwise stationary anchor.
                if(offset.Y!=lift.Value-rise) offset.Y=lift.Value-rise;
                if(tilt.Angle==angle.Value && Scale.ScaleX==zoom.Value) return false;
            }
            else if(Native!=null) moving=Native(ref zoom,ref horizontal,ref lift,ref angle,ref target,seconds)!=0;
            else
            {
                moving=zoom.Advance(target.Zoom,seconds,38,0.97,0.0005);
                moving|=horizontal.Advance(target.X,seconds,26,0.78,0.05);
                moving|=lift.Advance(target.Y,seconds,35,0.72,0.05);
                moving|=angle.Advance(target.Angle,seconds,35,0.86,0.02);
            }
            if(tilt.Angle!=angle.Value) tilt.Angle=angle.Value;
            if (Scale.ScaleX!=zoom.Value) Scale.ScaleX=Scale.ScaleY=zoom.Value;
            if (reflection!=null) reflection.SetZoom(zoom.Value);
            if (offset.Y!=lift.Value-rise) offset.Y=lift.Value-rise;
            return moving;
        }

        internal void Place(double x)
        {
            double next=horizontal.Value+x;
            if (position.X!=next) position.X=next;
            var tip=Button.ToolTip as ToolTip;
            if (tip != null && tip.IsOpen) UpdateNamePosition(tip);
        }

        internal void SetHitWidth(double width)
        {
            double sx=width/content.Width;
            double sy=(Button.Height+Math.Max(0,Scale.ScaleY-1)*Artwork.Height+Math.Max(0,-offset.Y))/content.Height;
            if (hitScale.ScaleX!=sx) hitScale.ScaleX=sx;
            if (hitScale.ScaleY!=sy) hitScale.ScaleY=sy;
        }

        // The buttons are direct children of DockItems. Their layout offsets do
        // not include the render transform and already account for DPI rounding.
        internal double SlotCenter { get { return VisualTreeHelper.GetOffset(Button).X+Button.ActualWidth/2; } }
        internal double SlotOffset { get { return position.X; } }
        internal double Expansion { get { return Math.Max(0,zoom.Value-1)*Artwork.Width; } }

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
            Place(0);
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
