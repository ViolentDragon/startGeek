using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Qige
{
    // A click-through surface. Minimized apps retain their last live DWM image.
    internal sealed class DockGenie
    {
        private readonly List<IntPtr> slices=new List<IntPtr>();
        private readonly Stopwatch clock=new Stopwatch();
        private HwndSource host;
        private DockWindowMesh mesh;
        private CancellationTokenSource request;
        private long requestedAt;
        private IntPtr target;
        private Rect surface;
        private TimeSpan? lastFrame;
        private int elapsedAtStart;
        private Rect full,slot;
        private SizePixels sourceSize;
        private DockTransition kind;
        private int duration;
        private bool presented,detached;
        private long? released;

        internal bool Active { get { return host!=null; } }
        internal bool For(IntPtr handle) { return target==handle && Active; }

        internal void Start(IntPtr window,DockTransition transition,Rect bounds,Rect destination,int milliseconds,uint eventTime)
        {
            uint now=unchecked((uint)Environment.TickCount);
            if (!DockWindowAnimations.Timely(eventTime,now) || !DockWindowMesh.CanAnimate(window)) return;
            Stop();
            elapsedAtStart=(int)unchecked(now-eventTime);
            clock.Restart();
            duration=DockSettings.ClampDuration(milliseconds);
            kind=transition;
            target=window;
            try
            {
                if (!SetBounds(bounds,destination)) { Stop(); return; }
                bool live=kind==DockTransition.Minimize;
                CreateHost((int)surface.X,(int)surface.Y,(int)surface.Width,(int)surface.Height,!live);
                if (live)
                {
                    if (!Register(window)) { Stop(); return; }
                    Tick();
                    if (!ShowFrame()) return;
                }
                else if (IsWindowVisible(window) && !IsIconic(window)) PreparePicture();
                CompositionTarget.Rendering+=Render;
            }
            catch (Win32Exception) { Stop(); }
            catch (InvalidOperationException) { Stop(); }
            catch (COMException) { Stop(); }
        }

        private bool ShowFrame()
        {
            const uint showWithoutActivating=0x253;
            if (host==null) return false;
            if (SetWindowPos(host.Handle,new IntPtr(-1),0,0,0,0,showWithoutActivating)) return true;
            Stop();
            return false;
        }

        private async void PreparePicture()
        {
            var dispatcher=host.Dispatcher;
            requestedAt=clock.ElapsedMilliseconds;
            request=new CancellationTokenSource();
            var token=request.Token;
            var image=await DockWindowMesh.ReadFrame(target,full.Size,token).ConfigureAwait(false);
            if (token.IsCancellationRequested || dispatcher.HasShutdownStarted) return;
            try
            {
                await dispatcher.InvokeAsync(new Action(()=>{
                    if (token.IsCancellationRequested) return;
                    if (image==null) UseLiveFrame();
                    else ShowPicture(image);
                }));
            }
            catch (OperationCanceledException) { }
        }

        private void ShowPicture(System.Windows.Media.Imaging.BitmapSource image)
        {
            if (!IsWindowVisible(target) || !DockWindowMesh.CanAnimate(target) ||
                clock.Elapsed.TotalMilliseconds+elapsedAtStart>duration*0.7) { Stop(); return; }
            try
            {
                mesh=new DockWindowMesh(image);
                mesh.Resize(surface,host.CompositionTarget.TransformFromDevice,full,slot,kind==DockTransition.Resize);
                host.RootVisual=mesh.View;
                Tick();
                ShowFrame();
            }
            catch (InvalidOperationException) { Stop(); }
            catch (COMException) { Stop(); }
        }

        // Some GPU-backed windows supply only a blank bitmap. Use the compositor
        // while the source is still live, without waiting for a stalled renderer.
        private void UseLiveFrame()
        {
            if (!IsWindowVisible(target) || !DockWindowMesh.CanAnimate(target) ||
                clock.Elapsed.TotalMilliseconds+elapsedAtStart>duration*0.65) { Stop(); return; }
            CancelRequest();
            StopHost();
            try
            {
                CreateHost((int)surface.X,(int)surface.Y,(int)surface.Width,(int)surface.Height,false);
                if (!Register(target)) { Stop(); return; }
                Tick();
                ShowFrame();
            }
            catch (Win32Exception) { Stop(); }
            catch (InvalidOperationException) { Stop(); }
            catch (COMException) { Stop(); }
        }

        internal void EndPress()
        {
            if (kind!=DockTransition.Close) return;
            if (!presented || mesh==null) { Stop(); return; }
            released=clock.ElapsedMilliseconds;
        }

        internal void WindowGone()
        {
            // Finish only a fold that was already on screen before the close.
            // Never create a replacement animation from HIDE or DESTROY.
            if (kind==DockTransition.Close && presented && mesh!=null) detached=true;
            else Stop();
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
            if (!For(window) || kind==DockTransition.Minimize) return;
            var anchor=slot;
            anchor.Offset(surface.X,surface.Y);
            var previous=surface;
            if (!SetBounds(bounds,anchor) || (surface!=previous &&
                !SetWindowPos(host.Handle,IntPtr.Zero,(int)surface.X,(int)surface.Y,(int)surface.Width,(int)surface.Height,0x214)))
            { Stop(); return; }
            if (mesh!=null) mesh.Resize(surface,host.CompositionTarget.TransformFromDevice,full,slot,kind==DockTransition.Resize);
            else if (request==null && slices.Count==0 && IsWindowVisible(window) && !IsIconic(window)) PreparePicture();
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
            if (mesh!=null) presented=true;
        }

        private void Tick()
        {
            double progress=(elapsedAtStart+clock.Elapsed.TotalMilliseconds)/duration;
            if (progress>=1 || !SystemParameters.ClientAreaAnimation) { Stop(); return; }
            if (released.HasValue && !detached && clock.ElapsedMilliseconds-released.Value>=32)
            {
                if (IsWindowVisible(target)) { Stop(); return; }
                WindowGone();
                if (!Active) return;
            }
            if (slices.Count==0 && mesh==null)
            {
                if (request!=null && clock.ElapsedMilliseconds-requestedAt>Math.Min(80,duration*0.4)) UseLiveFrame();
                return;
            }
            Draw(progress);
        }

        private static double Ease(double t)
        {
            t=Math.Max(0,Math.Min(1,t));
            return t*t*(3-2*t);
        }

        // The near edge narrows first. The far edge then slides into that
        // opening. Evaluate one continuous profile in either monitor direction.
        internal static Rect Frame(Rect window,Rect icon,double phase,double row,bool resize)
        {
            if (phase<=0) return window;
            if (phase>=1) return icon;
            bool below=icon.Top+icon.Height/2>=window.Top+window.Height/2;
            double start=Ease(phase),end=start,bend=start;
            if (!resize)
            {
                double coast=Ease((phase-0.18)/0.82);
                double reach=Ease(phase/0.66);
                double v=below ? row : 1-row;
                double distance=v+(1-v)*coast;
                double neck=Ease((distance-0.09)/0.87);
                bend=Ease(phase*1.9)*Ease(neck);
                double gap=below ? icon.Bottom-window.Bottom : window.Top-icon.Top;
                double travel=coast+(reach-coast)*Math.Max(0,Math.Min(1,1+gap/window.Height));
                start=below ? coast : travel;
                end=below ? travel : coast;
            }
            double y=window.Top+(icon.Top-window.Top)*start;
            double bottom=window.Bottom+(icon.Bottom-window.Bottom)*end;
            return new Rect(window.Left+(icon.Left-window.Left)*bend,y,
                window.Width+(icon.Width-window.Width)*bend,Math.Max(1,bottom-y));
        }

        private void Draw(double progress)
        {
            bool resize=kind==DockTransition.Resize;
            bool inward=kind==DockTransition.Minimize || kind==DockTransition.Close;
            double phase=inward ? progress : 1-progress;
            double opacity=Ease((1-phase)/0.15);
            if (kind!=DockTransition.Minimize)
            {
                // The live HWND remains fully interactive. Crossfade while the
                // moving texture overlaps it rather than flashing a second copy.
                double blend=resize ? 0.58*Math.Sin(Math.PI*progress) : Ease(phase/0.48);
                opacity*=blend*Ease(progress/0.13);
                if (mesh!=null)
                {
                    mesh.Draw(full,slot,phase,resize,opacity);
                    return;
                }
                opacity*=0.67;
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

        private void StopHost()
        {
            foreach (var thumb in slices) DwmUnregisterThumbnail(thumb);
            slices.Clear();
            if (host!=null) { host.Dispose(); host=null; }
            mesh=null;
        }

        private void CancelRequest()
        {
            if (request!=null) { request.Cancel(); request.Dispose(); request=null; }
        }

        internal void Stop()
        {
            CancelRequest();
            released=null;
            presented=detached=false;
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
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    }
}
