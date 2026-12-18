using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Qige
{
    // One transient, non-activating overlay. DWM supplies live horizontal slices;
    // no window contents are copied into the application or saved to disk.
    internal sealed class DockGenie
    {
        private readonly List<IntPtr> slices=new List<IntPtr>();
        private readonly Stopwatch clock=new Stopwatch();
        private HwndSource host;
        private DrawingVisual outline;
        private IntPtr target;
        private Rect surface;
        private TimeSpan? lastFrame;
        private int elapsedAtStart;
        private static readonly Brush glass=Band(82);
        private readonly Pen rim=new Pen(Band(215),2);
        private Rect full,slot;
        private SizePixels sourceSize;
        private DockTransition kind;
        private int duration;

        // Soft ends blend into the real window and the icon. No hard horizontal
        // stroke should flash across the application's text during launch.
        private static Brush Band(byte alpha)
        {
            var brush=new LinearGradientBrush { StartPoint=new Point(0,0),EndPoint=new Point(0,1) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0,150,205,255),0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha,131,180,255),0.45));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha,199,240,255),0.78));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0,199,240,255),1));
            brush.Freeze();
            return brush;
        }

        internal void Start(IntPtr window,DockTransition transition,Rect bounds,Rect destination,int milliseconds,uint eventTime)
        {
            uint now=unchecked((uint)Environment.TickCount);
            if (!DockWindowAnimations.Timely(eventTime,now)) return;
            Stop();
            elapsedAtStart=(int)unchecked(now-eventTime);
            clock.Restart();
            duration=DockSettings.ClampDuration(milliseconds);
            kind=transition;
            target=window;
            try
            {
                if (!SetBounds(bounds,destination)) { Stop(); return; }
                // Only a minimized window leaves a usable live surface behind.
                // Showing another copy over a newly visible window causes a flash.
                bool live=kind==DockTransition.Minimize;
                CreateHost((int)surface.X,(int)surface.Y,(int)surface.Width,(int)surface.Height,!live);
                if (live)
                {
                    if (!Register(window)) { Stop(); return; }
                }
                else
                {
                    outline=new DrawingVisual();
                    host.RootVisual=outline;
                }
                Tick();
                if (host==null) return;
                const uint showWithoutActivating=0x250;
                if (!SetWindowPos(host.Handle,new IntPtr(-1),0,0,0,0,showWithoutActivating|3))
                { Stop(); return; }
                CompositionTarget.Rendering+=Render;
            }
            catch (Win32Exception) { Stop(); }
            catch (InvalidOperationException) { Stop(); }
            catch (COMException) { Stop(); }
        }

        private bool SetBounds(Rect bounds,Rect destination)
        {
            var area=Rect.Union(bounds,destination);
            if (area.IsEmpty || area.Width>16384 || area.Height>16384 || area.Width*area.Height>34000000) return false;
            double x=Math.Floor(area.X)-2,y=Math.Floor(area.Y)-2;
            surface=new Rect(x,y,Math.Ceiling(area.Right)-x+2,Math.Ceiling(area.Bottom)-y+2);
            bounds.Offset(-x,-y);
            destination.Offset(-x,-y);
            full=bounds;
            slot=destination;
            return true;
        }

        internal void Follow(IntPtr window,Rect bounds)
        {
            if (window!=target || outline==null) return;
            var anchor=slot;
            anchor.Offset(surface.X,surface.Y);
            var previous=surface;
            if (!SetBounds(bounds,anchor) || (surface!=previous &&
                !SetWindowPos(host.Handle,IntPtr.Zero,(int)surface.X,(int)surface.Y,(int)surface.Width,(int)surface.Height,0x214)))
                Stop();
        }

        internal void Stop(IntPtr window) { if (window==target) Stop(); }

        private void CreateHost(int x,int y,int width,int height,bool layered)
        {
            const int popup=unchecked((int)0x80000000), noActivate=0x08000000, tool=0x80, transparent=0x20, topmost=8, noRedirection=0x00200000;
            var p=new HwndSourceParameters("Qige.DockTransition") {
                WindowStyle=popup, ExtendedWindowStyle=noActivate|tool|transparent|topmost|(layered?0:noRedirection),
                UsesPerPixelOpacity=layered, PositionX=x,PositionY=y,Width=width,Height=height
            };
            host=new HwndSource(p);
            host.CompositionTarget.BackgroundColor=Colors.Transparent;
            host.AddHook(PassThrough);
        }

        private static IntPtr PassThrough(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if (message!=0x84) return IntPtr.Zero;
            handled=true;
            return new IntPtr(-1);
        }

        private bool Register(IntPtr source)
        {
            int count=Math.Max(32,Math.Min(96,(int)full.Height/4));
            for (int i=0;i<count;i++)
            {
                IntPtr thumb;
                if (DwmRegisterThumbnail(host.Handle,source,out thumb)!=0) return false;
                slices.Add(thumb);
                if (i!=0) continue;
                if (DwmQueryThumbnailSourceSize(thumb,out sourceSize)!=0 || sourceSize.Width<=0 || sourceSize.Height<=0) return false;
                count=Math.Min(count,sourceSize.Height);
            }
            return true;
        }

        private void Render(object sender,EventArgs args)
        {
            var frame=((RenderingEventArgs)args).RenderingTime;
            if (frame==lastFrame) return;
            lastFrame=frame;
            Tick();
        }

        private void Tick()
        {
            double progress=(elapsedAtStart+clock.Elapsed.TotalMilliseconds)/duration;
            if (progress>=1 || !SystemParameters.ClientAreaAnimation) { Stop(); return; }
            Draw(progress);
        }

        private static double Ease(double t)
        {
            t=Math.Max(0,Math.Min(1,t));
            return t*t*(3-2*t);
        }

        // Rows nearest the Dock bend first. Interpolating the vertical limits
        // separately keeps the rows ordered, even on a monitor above the Dock.
        internal static Rect Frame(Rect window,Rect icon,double phase,double row,bool resize)
        {
            double near=icon.Top>=window.Top ? row : 1-row;
            double bend=resize ? Ease(phase) : Ease((phase-0.39*(1-Ease(near)))/0.61);
            double top=Ease(phase),bottom=top;
            if (!resize)
            {
                double lead=Ease(phase/0.80), follow=Ease((phase-0.20)/0.80);
                top=icon.Top>=window.Top ? follow : lead;
                bottom=icon.Top>=window.Top ? lead : follow;
            }
            double y=window.Top+(icon.Top-window.Top)*top;
            double end=window.Bottom+(icon.Bottom-window.Bottom)*bottom;
            return new Rect(window.Left+(icon.Left-window.Left)*bend,y,
                window.Width+(icon.Width-window.Width)*bend,Math.Max(1,end-y));
        }

        private void Draw(double progress)
        {
            bool resize=kind==DockTransition.Resize;
            bool inward=kind==DockTransition.Minimize || kind==DockTransition.Close;
            double phase=inward?progress:1-progress;
            double opacity=Ease((1-progress)/0.38);
            if (outline!=null)
            {
                DrawOutline(phase,resize,opacity*Ease(progress/0.14));
                return;
            }
            var p=new Thumbnail { Flags=15, Visible=1, Opacity=(byte)(245*opacity) };
            int n=slices.Count;
            for(int i=0;i<n;i++)
            {
                Rect r=Frame(full,slot,phase,(i+0.5)/n,resize);
                int top=(int)Math.Round(r.Y+r.Height*i/n), bottom=(int)Math.Round(r.Y+r.Height*(i+1)/n);
                p.Visible=bottom>top ? 1 : 0;
                p.Destination=new Box((int)Math.Round(r.Left),top,(int)Math.Round(r.Right),Math.Max(top+1,bottom));
                p.Source=new Box(0,sourceSize.Height*i/n,sourceSize.Width,sourceSize.Height*(i+1)/n);
                if (DwmUpdateThumbnailProperties(slices[i],ref p)!=0) { Stop(); return; }
            }
        }

        private void DrawOutline(double phase,bool resize,double opacity)
        {
            using(var dc=outline.RenderOpen())
            {
                dc.PushTransform(new MatrixTransform(host.CompositionTarget.TransformFromDevice));
                dc.PushOpacity(opacity);
                if (resize)
                {
                    dc.DrawRoundedRectangle(glass,rim,Frame(full,slot,phase,0,true),10,10);
                }
                else
                {
                    Rect top=Frame(full,slot,phase,0,false), bottom=Frame(full,slot,phase,1,false);
                    double mid=top.Top+top.Height*0.52;
                    var shape=new StreamGeometry();
                    using(var path=shape.Open())
                    {
                        path.BeginFigure(top.TopLeft,true,true);
                        path.BezierTo(new Point(top.Left,mid),new Point(bottom.Left,mid),bottom.BottomLeft,true,true);
                        path.LineTo(bottom.BottomRight,false,false);
                        path.BezierTo(new Point(bottom.Right,mid),new Point(top.Right,mid),top.TopRight,true,true);
                    }
                    dc.DrawGeometry(glass,rim,shape);
                }
                dc.Pop();
                dc.Pop();
            }
        }

        private void StopHost()
        {
            foreach (var thumb in slices) DwmUnregisterThumbnail(thumb);
            slices.Clear();
            if (host!=null) { host.Dispose(); host=null; }
            outline=null;
        }

        internal void Stop()
        {
            CompositionTarget.Rendering-=Render;
            lastFrame=null;
            clock.Stop();
            target=IntPtr.Zero;
            StopHost();
        }

        [StructLayout(LayoutKind.Sequential)] private struct SizePixels { public int Width,Height; }
        [StructLayout(LayoutKind.Sequential)] private struct Box
        {
            public int Left,Top,Right,Bottom;
            public Box(int l,int t,int r,int b) { Left=l;Top=t;Right=r;Bottom=b; }
        }
        [StructLayout(LayoutKind.Sequential)] private struct Thumbnail
        {
            public int Flags;
            public Box Destination,Source;
            public byte Opacity;
            public int Visible,ClientOnly;
        }
        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest,IntPtr source,out IntPtr thumbnail);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail,out SizePixels size);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail,ref Thumbnail properties);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    }
}
