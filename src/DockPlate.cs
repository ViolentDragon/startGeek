using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qige
{
    // The running-apps button is the last slot. Raise the plate itself into
    // the existing hover space so the Dock window and the other slots stay put.
    internal sealed class DockPlate : Border
    {
        internal const double Rise=16;
        internal const double Shoulder=90;
        internal double Lift { get; private set; }

        internal void SetLift(double value,DockGlassEdge edge)
        {
            if(Lift==value) return;
            Lift=value;
            edge.Raised=value>0;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if(Lift==0) { base.OnRender(dc);return; }
            double w=ActualWidth,h=ActualHeight,half=BorderThickness.Top/2;
            double r=Math.Min(w,h)/2-half;
            if(r<=0) return;
            double right=w-half,mid=h/2,top=half-Lift;
            bool single=w<Shoulder+mid;
            // With just the entrance visible, both upper corners rise together.
            double leftTop=single ? top : half;
            const double k=.55228475; // quarter-circle cubic tangent
            var shape=new StreamGeometry();
            using(var path=shape.Open())
            if(!VectorOutline.Draw(path,false,w,h,r,half,Lift,Shoulder))
            {
                path.BeginFigure(new Point(half,mid),true,true);
                path.BezierTo(new Point(half,leftTop+(mid-leftTop)*(1-k)),
                    new Point(half+r*(1-k),leftTop),new Point(half+r,leftTop),true,true);
                if(!single)
                {
                    path.LineTo(new Point(w-Shoulder,half),true,true);
                    path.BezierTo(new Point(w-70,half),new Point(w-69,top),new Point(w-50,top),true,true);
                }
                path.LineTo(new Point(right-r,top),true,true);
                path.BezierTo(new Point(right-r*(1-k),top),new Point(right,half+r*(1-k)-.75*Lift),
                    new Point(right,mid),true,true);
                path.ArcTo(new Point(right-r,h-half),new Size(r,r),0,false,SweepDirection.Clockwise,true,true);
                path.LineTo(new Point(half+r,h-half),true,true);
                path.ArcTo(new Point(half,mid),new Size(r,r),0,false,SweepDirection.Clockwise,true,true);
            }
            shape.Freeze();
            var rim=BorderBrush==Brushes.Transparent ? DesktopDock.ClearOutline : BorderBrush;
            dc.DrawGeometry(Background,new Pen(rim,2*half),shape);
            var center=new Point(w-36,top);
            var glow=new RadialGradientBrush(Color.FromArgb(104,106,201,255),Colors.Transparent) {
                MappingMode=BrushMappingMode.Absolute,Center=center,GradientOrigin=center,RadiusX=49,RadiusY=32 };
            var glint=new RadialGradientBrush(Color.FromArgb(240,219,245,255),Colors.Transparent) {
                MappingMode=BrushMappingMode.Absolute,Center=center,GradientOrigin=center,RadiusX=38,RadiusY=21 };
            dc.PushOpacity(Lift/Rise);
            dc.DrawGeometry(glow,new Pen(glint,1.8),shape);
            dc.Pop();
        }
    }
}
