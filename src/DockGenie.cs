using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    // One transient, non-activating overlay. DWM supplies live horizontal slices;
    // no window contents are copied into the application or saved to disk.
    internal sealed class DockGenie
    {
        private readonly List<IntPtr> slices=new List<IntPtr>();
        private readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Render) { Interval=TimeSpan.FromMilliseconds(15) };
        private readonly Stopwatch clock=new Stopwatch();
        private HwndSource host;
        private DrawingVisual outline;
        private ImageSource icon;
        private Rect full,slot;
        private SizePixels sourceSize;
        private DockTransition kind;
        private int duration;

        internal DockGenie() { timer.Tick+=(s,e)=>Tick(); }

        internal void Start(IntPtr window,DockTransition transition,Rect bounds,Rect destination,ImageSource image,int milliseconds)
        {
            Stop();
            var area=Rect.Union(bounds,destination);
            if (area.IsEmpty || area.Width>16384 || area.Height>16384 || area.Width*area.Height>34000000) return;
            int x=(int)Math.Floor(area.X),y=(int)Math.Floor(area.Y);
            bounds.Offset(-x,-y);
            destination.Offset(-x,-y);
            full=bounds;
            slot=destination;
            kind=transition;
            duration=DockSettings.ClampDuration(milliseconds);
            icon=image;
            try
            {
                int width=(int)Math.Ceiling(area.Right)-x,height=(int)Math.Ceiling(area.Bottom)-y;
                if (kind!=DockTransition.Close)
                {
                    CreateHost(x,y,width,height,false);
                    if (!Register(window)) StopHost();
                }
                if (host==null)
                {
                    // A closed window has no DWM surface. Use its silhouette and Dock icon.
                    CreateHost(x,y,width,height,true);
                    outline=new DrawingVisual();
                    host.RootVisual=outline;
                }
                Draw(0);
                if (host==null) return;
                // The real window is already visible on open/restore. Keep its text
                // above the moving preview, leaving only the trail to the Dock.
                bool behind=kind==DockTransition.Open || kind==DockTransition.Restore;
                const uint showWithoutActivating=0x250;
                if (!SetWindowPos(host.Handle,behind ? window : new IntPtr(-1),x,y,width,height,showWithoutActivating))
                { Stop(); return; }
                clock.Restart();
                timer.Start();
            }
            catch (Win32Exception) { Stop(); }
            catch (InvalidOperationException) { Stop(); }
            catch (COMException) { Stop(); }
        }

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
            int count=kind==DockTransition.Resize ? 1 : Math.Max(32,Math.Min(192,(int)full.Height/2));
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

        private void Tick()
        {
            double progress=clock.Elapsed.TotalMilliseconds/duration;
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
            double opacity=Ease((1-progress)/0.32);
            if (!inward) opacity*=Ease(progress/0.16);
            if (outline!=null) { DrawOutline(phase,resize,opacity); return; }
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
            var shape=new StreamGeometry();
            using(var path=shape.Open())
            {
                for (int i=0;i<=64;i++)
                {
                    bool right=i>32;
                    double row=(right?65-i:i)/32.0;
                    Rect r=Frame(full,slot,phase,row,resize);
                    var point=new Point(right?r.Right:r.Left,r.Top+row*r.Height);
                    if (i==0) path.BeginFigure(point,true,true);
                    else path.LineTo(point,true,true);
                }
                var top=Frame(full,slot,phase,0,resize);
                path.LineTo(top.TopRight,true,true);
            }
            using(var dc=outline.RenderOpen())
            {
                dc.PushTransform(new MatrixTransform(host.CompositionTarget.TransformFromDevice));
                dc.PushOpacity(opacity);
                var brush=new LinearGradientBrush(Color.FromArgb(154,93,112,165),Color.FromArgb(205,31,44,76),90);
                dc.DrawGeometry(brush,new Pen(Brushes.White,1),shape);
                if (icon!=null)
                {
                    Rect r=Frame(full,slot,phase,0.5,resize);
                    double size=Math.Min(76,Math.Min(r.Width,r.Height)*0.6);
                    dc.DrawImage(icon,new Rect(r.X+(r.Width-size)/2,r.Y+(r.Height-size)/2,size,size));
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
            timer.Stop();
            clock.Stop();
            StopHost();
            icon=null;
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
