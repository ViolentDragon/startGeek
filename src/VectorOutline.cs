using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace Qige
{
    internal static class VectorOutline
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Segment
        {
            internal double X,Y,A,B,C,D;
            internal int Verb,Pad;
        }

        internal delegate int Trace(int island,double width,double height,double radius,double inset,
            double lift,double shoulder,[Out] Segment[] output,int capacity);
        internal static readonly Trace Native=NativeCore.Bind<Trace>("qige_outline");
        [ThreadStatic] private static Segment[] buffer;

        internal static bool Draw(StreamGeometryContext path,bool island,double width,double height,
            double radius,double inset,double lift,double shoulder)
        {
            if(Native==null) return false;
            var data=buffer ?? (buffer=new Segment[9]);
            int count=Native(island ? 1 : 0,width,height,radius,inset,lift,shoulder,data,data.Length);
            if(count<2 || count>data.Length) return false;
            path.BeginFigure(new Point(data[0].X,data[0].Y),true,true);
            for(int i=1;i<count;i++)
            {
                var v=data[i];
                var p=new Point(v.X,v.Y);
                if(v.Verb==0) path.LineTo(p,!island,!island);
                else if(v.Verb==2) path.BezierTo(new Point(v.A,v.B),new Point(v.C,v.D),p,true,true);
                else path.ArcTo(p,new Size(v.A,v.A),0,false,
                    v.Verb==1 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,!island,!island);
            }
            return true;
        }
    }
}
