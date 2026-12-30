using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qige
{
    // Use the desktop motion and artwork at their native size. The settings Viewbox
    // scales the entire sample, including the pointer coordinates, as a unit.
    internal sealed class DockHoverSample
    {
        private const double Pitch=63;
        private readonly Canvas host;
        private readonly DockHover effect=new DockHover();
        private readonly DockIconMotion[] icons=new DockIconMotion[3];
        private DockHoverStyle style;
        private bool enabled,rendering;
        private TimeSpan? last;

        internal DockHoverSample(Canvas host)
        {
            this.host=host;
            effect.Width=host.Width;
            effect.Height=58;
            Canvas.SetTop(effect,25);
            host.Children.Add(effect);
            int i=0;
            foreach(int index in new[]{3,4,8})
            {
                var art=new Image { Width=40,Height=40,Source=BuiltInIcon.All[index].Image };
                var content=new Grid { Width=Pitch,Height=60 };
                content.Children.Add(art);
                var slot=new Button { Content=content,Focusable=false,IsHitTestVisible=false,
                    Background=Brushes.Transparent,BorderThickness=new Thickness(),Padding=new Thickness() };
                icons[i]=new DockIconMotion(slot,content,art,null);
                Canvas.SetLeft(slot,Center(i)-Pitch/2);
                Canvas.SetTop(slot,22);
                host.Children.Add(slot);
                i++;
            }
            host.MouseMove+=(s,e)=>Target(e.GetPosition(host).X);
            host.MouseLeave+=(s,e)=>Target(Center(1));
            host.IsVisibleChanged+=(s,e)=>{ if(!host.IsVisible) Stop(); else Target(Center(1)); };
        }

        private double Center(int i) { return host.Width/2+(i-1)*Pitch; }

        internal void Apply(DockHoverStyle kind,bool active)
        {
            style=kind;
            enabled=active;
            host.Opacity=enabled ? 1 : .55;
            Target(Center(1));
        }

        private void Target(double x)
        {
            x=Math.Max(Center(0),Math.Min(Center(2),x));
            for(int i=0;i<icons.Length;i++)
                DockHover.Target(icons[i],style,enabled ? (Center(i)-x)/Pitch : 3,true,0,0);
            if(!enabled || !host.IsVisible || !SystemParameters.ClientAreaAnimation)
            {
                Stop();
                Step(0);
            }
            else if(!rendering)
            {
                rendering=true;
                CompositionTarget.Rendering+=Frame;
            }
        }

        private void Frame(object sender,EventArgs args)
        {
            var now=((RenderingEventArgs)args).RenderingTime;
            double dt=last.HasValue ? (now-last.Value).TotalSeconds : 1.0/60;
            last=now;
            if(dt>0 && !Step(Math.Min(.05,dt))) Stop();
        }

        private bool Step(double dt)
        {
            bool moving=false;
            double weight=0,sum=0;
            for(int i=0;i<icons.Length;i++)
            {
                var icon=icons[i];
                moving|=icon.Step(dt,dt==0);
                icon.Place(0);
                weight+=icon.Expansion;
                sum+=icon.Expansion*(Center(i)+icon.SlotOffset);
            }
            double strength=DockHover.NeedsArt(style) ? weight/(40*DockHover.Zoom(style)) : 0;
            return effect.Follow(style,weight>0 ? sum/weight : Center(1),strength,host.Width,dt) || moving;
        }

        private void Stop()
        {
            if(!rendering) return;
            CompositionTarget.Rendering-=Frame;
            rendering=false;
            last=null;
        }
    }

    // All styles use the Dock's existing render loop. Art behind the icons
    // never owns a hit target, and it has no clock of its own.
    internal sealed class DockHover : FrameworkElement
    {
        private readonly TranslateTransform position=new TranslateTransform();
        private readonly RotateTransform orbitSpin=new RotateTransform(0,0,26);
        private DockSpring tail=new DockSpring(0);
        internal delegate void Hover(int kind,double distance,int fixedWidth,double scroll,double width,
            double center,double art,out DockIconMotion.Pose target);
        internal static readonly Hover Native=NativeCore.Bind<Hover>("qige_hover");
        private DockHoverStyle style;
        private double stretch;

        internal DockHover()
        {
            IsHitTestVisible=false;
            RenderTransform=position;
            Opacity=0;
        }

        internal static double Influence(DockHoverStyle kind,double distance)
        {
            double reach=kind==DockHoverStyle.Wave ? 2.35 : kind==DockHoverStyle.Fan ? 1.65 : 1.08;
            double t=Math.Abs(distance)/reach;
            return t>=1 ? 0 : .5+.5*Math.Cos(Math.PI*t);
        }

        internal static double Zoom(DockHoverStyle kind)
        {
            switch(kind)
            {
                case DockHoverStyle.Wave: return .52;
                case DockHoverStyle.Fan: return .43;
                case DockHoverStyle.Magnet: return .28;
                case DockHoverStyle.Spring: return .24;
                case DockHoverStyle.Bookmark: return .12;
                case DockHoverStyle.Cards: return .10;
                default: return .16;
            }
        }

        internal static void Target(DockIconMotion icon,DockHoverStyle kind,double distance,
            bool fixedWidth,double scrollX,double viewport)
        {
            if(Math.Abs(distance)>=2.35) { icon.Target(1);return; }
            DockIconMotion.Pose pose;
            double center=fixedWidth && viewport>0 ? icon.SlotCenter : 0;
            if(Native!=null) Native((int)kind,distance,fixedWidth?1:0,scrollX,viewport,center,icon.Artwork.Width,out pose);
            else pose=Managed(kind,distance,fixedWidth,scrollX,viewport,center,icon.Artwork.Width);
            icon.Target(pose.Zoom,pose.X,pose.Y,pose.Angle);
        }

        internal static DockIconMotion.Pose Managed(DockHoverStyle kind,double distance,
            bool fixedWidth,double scrollX,double viewport,double center,double art)
        {
            double weight=Influence(kind,distance);
            if(weight==0) return new DockIconMotion.Pose { Zoom=1 };
            double scale=1+Zoom(kind)*weight;
            double x=fixedWidth ? 10*distance*weight : 0;
            double y=0,angle=0;
            switch(kind)
            {
                case DockHoverStyle.Fan:
                    angle=9*Math.Sin(distance*Math.PI/1.65);
                    break;
                case DockHoverStyle.Magnet:
                    // Adjacent icons approach each other. A full-width Dock has
                    // less room for that pull because its slots cannot widen.
                    x=-(fixedWidth ? 11 : 20)*distance*weight;
                    angle=x*.6;
                    break;
                case DockHoverStyle.Spring: y=-9*weight;break;
                case DockHoverStyle.Bookmark: y=-12*weight;break;
                case DockHoverStyle.Cards: y=-4*weight;break;
            }
            if(fixedWidth && viewport>0)
            {
                double radians=Math.Abs(angle)*Math.PI/180;
                double half=art*scale*(Math.Cos(radians)+Math.Sin(radians))/2;
                double left=scrollX+half-center;
                double right=scrollX+viewport-half-center;
                if(left<=right) x=Math.Max(left,Math.Min(right,x));
            }
            return new DockIconMotion.Pose { Zoom=scale,X=x,Y=y,Angle=angle };
        }

        internal static bool NeedsArt(DockHoverStyle kind)
        {
            return kind!=DockHoverStyle.Wave && kind!=DockHoverStyle.Fan && kind!=DockHoverStyle.Magnet;
        }

        internal bool Follow(DockHoverStyle kind,double x,double strength,double width,double seconds)
        {
            if(strength<.002)
            {
                if(Opacity!=0) Opacity=0;
                return false;
            }
            bool changed=style!=kind;
            style=kind;
            x=Math.Max(32,Math.Min(width-32,x));
            if(Opacity==0 || changed || seconds<=0) tail.Reset(x);
            bool elastic=kind==DockHoverStyle.Ink || kind==DockHoverStyle.Spring;
            bool moving=elastic && tail.Advance(x,seconds,28,.8,.10);
            double delta=elastic ? Math.Max(-42,Math.Min(42,Math.Max(30,Math.Min(width-30,tail.Value))-x)) : 0;
            double next=Math.Min(1,strength);
            if(kind==DockHoverStyle.Orbit)
            {
                // Roll with horizontal travel and come to rest with the pointer.
                if(Opacity==0 || changed || seconds<=0) orbitSpin.Angle=0;
                else orbitSpin.Angle=(orbitSpin.Angle+(x-position.X)*2.2)%360;
            }
            if(position.X!=x) position.X=x;
            if(changed || delta!=stretch || Opacity!=next)
            {
                stretch=delta;
                Opacity=next;
                InvalidateVisual();
            }
            return moving;
        }

        private static Brush Gradient(uint top,uint bottom)
        {
            var brush=new LinearGradientBrush(Tint(top),Tint(bottom),90);
            brush.Freeze();
            return brush;
        }

        private static Color Tint(uint argb)
        {
            return Color.FromArgb((byte)(argb>>24),(byte)(argb>>16),(byte)(argb>>8),(byte)argb);
        }

        private static readonly Brush crystal=Gradient(0x77F7FCFF,0x256AB8E9);
        private static readonly Brush ink=Gradient(0xF01B2037,0xED090E1A);
        private static readonly Brush gold=Gradient(0xFFFFEAAF,0xFFFF995E);
        private static readonly Brush beam=Gradient(0xABFFF1BF,0x00FFC883);
        private static readonly Brush lilac=Gradient(0xFFBDB4FF,0xDF7363D8);
        private static readonly Brush mint=Gradient(0xFFC2FCF1,0xDB42AEAB);
        private static readonly Pen rim=new Pen(Gradient(0xE6FFFFFF,0x559ACCF3),1.2);
        private static readonly Pen orbit=new Pen(Gradient(0xFFA6F9FF,0xE08C93FF),1.7);
        private static readonly Pen thread=new Pen(Brushes.White,1.25);
        private static readonly Geometry ribbon=Geometry.Parse("M-26,55 V-8 Q-26,-18 -16,-18 H16 Q26,-18 26,-8 V55 L0,46 Z");
        private static readonly Geometry cone=Geometry.Parse("M-12,1 H12 L33,57 H-33 Z");

        private static void DrawDrop(DrawingContext dc,double delta)
        {
            if(Math.Abs(delta)<.5)
            {
                dc.DrawEllipse(ink,null,new Point(0,26),29,29);
                return;
            }
            // Keep a round leading edge while the trailing drop stretches and tapers.
            double length=Math.Abs(delta), radius=29-length*.32;
            double neck=length*.54;
            var shape=new StreamGeometry();
            using(var p=shape.Open())
            {
                p.BeginFigure(new Point(0,-3),true,true);
                p.ArcTo(new Point(0,55),new Size(29,29),0,false,SweepDirection.Counterclockwise,true,true);
                p.BezierTo(new Point(neck,55),new Point(neck,26+radius-3),new Point(length,26+radius),true,true);
                p.ArcTo(new Point(length,26-radius),new Size(radius,radius),0,false,SweepDirection.Counterclockwise,true,true);
                p.BezierTo(new Point(neck,26-radius+3),new Point(neck,-3),new Point(0,-3),true,true);
            }
            if(delta<0) dc.PushTransform(new ScaleTransform(-1,1));
            dc.DrawGeometry(ink,null,shape);
            if(delta<0) dc.Pop();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if(Opacity==0) return;
            var center=new Point(0,26);
            double t=Opacity;
            switch(style)
            {
                case DockHoverStyle.Lens:
                    double r=25+6*t;
                    dc.DrawRoundedRectangle(crystal,rim,new Rect(-r,26-r,2*r,2*r),r*.71,r*.71);
                    dc.DrawRoundedRectangle(Brushes.White,null,new Rect(-8,28-r,16,1.6),1,1);
                    break;
                case DockHoverStyle.Ink:
                    DrawDrop(dc,stretch);
                    break;
                case DockHoverStyle.Spotlight:
                    dc.DrawGeometry(beam,null,cone);
                    dc.DrawRoundedRectangle(gold,null,new Rect(-13,-1,26,3),1.5,1.5);
                    break;
                case DockHoverStyle.Spring:
                    var line=new StreamGeometry();
                    double dip=44+3*t-Math.Abs(stretch)*.13;
                    var bead=new Point(stretch*.37,dip);
                    using(var p=line.Open())
                    {
                        p.BeginFigure(new Point(-29,41),false,false);
                        p.BezierTo(new Point(-18,41),new Point(bead.X-9,dip),bead,true,true);
                        p.BezierTo(new Point(bead.X+9,dip),new Point(18,41),new Point(29,41),true,true);
                    }
                    dc.DrawGeometry(null,thread,line);
                    dc.DrawEllipse(gold,null,bead,4,4);
                    break;
                case DockHoverStyle.Bookmark:
                    dc.PushClip(new RectangleGeometry(new Rect(-27,-20,54,76)));
                    dc.PushTransform(new TranslateTransform(0,52*(1-t)));
                    dc.DrawGeometry(lilac,rim,ribbon);
                    dc.DrawRoundedRectangle(Brushes.White,null,new Rect(-7,-13,14,2),1,1);
                    dc.Pop();
                    dc.Pop();
                    break;
                case DockHoverStyle.Orbit:
                    dc.PushTransform(orbitSpin);
                    dc.PushTransform(new RotateTransform(210*(t-1),0,26));
                    dc.DrawEllipse(null,orbit,center,31,31);
                    dc.DrawEllipse(gold,null,new Point(22,4),4.5,4.5);
                    dc.DrawEllipse(Brushes.White,null,new Point(-22,48),3,3);
                    dc.Pop();
                    dc.Pop();
                    break;
                case DockHoverStyle.Cards:
                    for(int side=-1;side<=1;side+=2)
                    {
                        dc.PushTransform(new RotateTransform(16*t*side,0,46));
                        dc.DrawRoundedRectangle(side<0 ? lilac : mint,rim,new Rect(-23,2,46,46),11,11);
                        dc.Pop();
                    }
                    break;
            }
        }
    }
}
