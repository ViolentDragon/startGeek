using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Qige
{
    // Some custom frames exclude the auto-hide activation strip from the client
    // area even though the maximized window already extends to the screen edge.
    internal sealed class TaskbarEdge : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            internal int Left,Top,Right,Bottom;
            internal Rectangle Bounds { get { return Rectangle.FromLTRB(Left,Top,Right,Bottom); } }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            internal int Size;
            internal Rect Screen,Work;
            internal uint Flags;
        }

        [StructLayout(LayoutKind.Sequential,Pack=1)]
        private struct Thumbnail
        {
            internal uint Flags;
            internal Rect Destination,Source;
            internal byte Opacity;
            internal int Visible,ClientOnly;
        }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        private delegate void WinEvent(IntPtr hook,uint id,IntPtr window,int obj,int child,uint thread,uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint first,uint last,IntPtr module,
            WinEvent callback,uint process,uint thread,uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr GetPropW(IntPtr window,string name);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")] private static extern int MapWindowPoints(IntPtr from,IntPtr to,ref Rect rect,uint count);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern int GetWindowLongW(IntPtr window,int index);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr CreateWindowExW(int ex,string cls,string title,
            int style,int x,int y,int width,int height,IntPtr owner,IntPtr menu,IntPtr instance,IntPtr param);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window,uint key,byte opacity,uint flags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out Rect value,int size);
        [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination,IntPtr source,out IntPtr thumbnail);
        [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail,out Size size);
        [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail,ref Thumbnail properties);
        [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);

        private readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(125) };
        private WinEvent foregroundChanged;
        private IntPtr foregroundHook;
        private IntPtr host,thumbnail,source;
        private Rectangle lastClient,lastOuter;
        private int lastGap;
        private const int Topmost=8,ToolWindow=0x80,NoActivate=0x08000000,Popup=unchecked((int)0x80000000);

        internal void Start()
        {
            // Switch the strip with the foreground window. Keep the timer for
            // resizes, Explorer restarts and desktops without event delivery.
            const uint foreground=3,outOfContext=0;
            foregroundChanged=(hook,id,window,obj,child,thread,time)=>{
                if(timer.IsEnabled) Refresh(GetForegroundWindow());
            };
            foregroundHook=SetWinEventHook(foreground,foreground,IntPtr.Zero,foregroundChanged,0,0,outOfContext);
            timer.Tick+=(s,e)=>Refresh(GetForegroundWindow());
            timer.Start();
            Refresh(GetForegroundWindow());
        }

        internal delegate int MeasureGap(Rectangle screen,Rectangle work,Rectangle bar,Rectangle client,int flags);
        internal static readonly MeasureGap Native=NativeCore.Bind<MeasureGap>("qige_gap");
        internal static int Gap(Rectangle screen,Rectangle work,Rectangle bar,Rectangle client,bool maximized,bool borderless)
        {
            if(Native!=null) return Native(screen,work,bar,client,(maximized?1:0)|(borderless?2:0));
            // A transparent taskbar can slide up under the pointer without becoming visible.
            if(work.Bottom!=screen.Bottom || bar.Left>screen.Left || bar.Right<screen.Right ||
                bar.Top<screen.Top+screen.Height/2 || bar.Top>screen.Bottom || bar.Bottom<screen.Bottom) return 0;
            int gap=screen.Bottom-client.Bottom;
            if((gap!=1 && gap!=2) || client.Height<=0) return 0;
            client.Height+=gap;
            return (maximized && client==work) || (borderless && client==screen) ? gap : 0;
        }

        internal static Rectangle SourceRows(Rectangle client,Rectangle outer,Size size,int gap)
        {
            // DWM can include the invisible resize frame, depending on the source window.
            int left=size.Width==outer.Width ? client.Left-outer.Left : 0;
            int bottom=size.Height==outer.Height ? client.Bottom-outer.Top : client.Height;
            if(left<0 || bottom<gap || left+client.Width>size.Width || bottom>size.Height) return Rectangle.Empty;
            return new Rectangle(left,bottom-gap,client.Width,gap);
        }

        internal static Rectangle VisibleClient(Rectangle screen,Rectangle client,Rectangle frame)
        {
            // Some custom frames report a full-height client even though DWM
            // clips the bottom of the surface to the auto-hide activation area.
            int missing=screen.Bottom-frame.Bottom;
            if((missing==1 || missing==2) && frame.Bottom<client.Bottom && frame.Bottom>client.Top &&
                frame.Left<=client.Left && frame.Right>=client.Right && frame.Top<=client.Top)
                client.Height=frame.Bottom-client.Top;
            return client;
        }

        internal void Refresh(IntPtr window,IEnumerable<IntPtr> bars=null)
        {
            IntPtr previous=IntPtr.Zero;
            try
            {
                try { previous=SetThreadDpiAwarenessContext(new IntPtr(-4)); }
                catch(EntryPointNotFoundException) { } // Older Windows uses the manifest DPI mode.
                // A temporary tool (e.g. screen clipping) can take focus without
                // replacing the application surface. Revalidate it before reuse.
                if(source!=IntPtr.Zero && window!=source && (window==IntPtr.Zero ||
                    (GetWindowLongW(window,-20)&(ToolWindow|NoActivate))!=0 ||
                    GetPropW(source,"Lume.MinimizeAnimation.Active.v1")!=IntPtr.Zero) && Update(source,bars)) return;
                if(!Update(window,bars)) Clear();
            }
            finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        private bool Update(IntPtr window,IEnumerable<IntPtr> bars)
        {
            const int child=0x40000000,caption=0x00c00000,thickFrame=0x00040000;
            if(window==IntPtr.Zero || !IsWindowVisible(window) || IsIconic(window)) return false;
            int ex=GetWindowLongW(window,-20),style=GetWindowLongW(window,-16);
            bool maximized=IsZoomed(window),borderless=(style&caption)==0 && ((style&Popup)!=0 || (style&thickFrame)==0);
            if((ex&(ToolWindow|NoActivate))!=0 || (style&child)!=0 || (!maximized && !borderless)) return false;
            var info=new MonitorInfo { Size=Marshal.SizeOf(typeof(MonitorInfo)) };
            Rect outer,client;
            if(!GetMonitorInfoW(MonitorFromWindow(window,0),ref info) || !GetClientRect(window,out client)) return false;
            MapWindowPoints(window,IntPtr.Zero,ref client,2);
            var visible=client.Bounds;
            const int extendedFrameBounds=9;
            Rect frame;
            if(visible.Bottom>=info.Screen.Bottom-1 && visible.Bottom<=info.Screen.Bottom &&
                DwmGetWindowAttribute(window,extendedFrameBounds,out frame,Marshal.SizeOf(typeof(Rect)))==0)
                visible=VisibleClient(info.Screen.Bounds,visible,frame.Bounds);
            int missing=info.Screen.Bottom-visible.Bottom;
            if(missing<1 || missing>2 || !GetWindowRect(window,out outer) || !outer.Bounds.Contains(visible)) return false;
            const int cloaked=14;
            int hidden;
            if(DwmGetWindowAttribute(window,cloaked,out hidden,sizeof(int))==0 && hidden!=0) return false;
            var screen=info.Screen.Bounds;
            var work=info.Work.Bounds;
            IntPtr? registered=null;
            foreach(var bar in bars ?? TaskbarMask.Taskbars(TaskbarMask.Primary))
            {
                Rect strip;
                if(!TaskbarMask.IsTransparent(bar)) continue;
                int gap=GetWindowRect(bar,out strip) ? Gap(screen,work,strip.Bounds,visible,maximized,borderless) : 0;
                if(gap==0)
                {
                    // While Explorer slides the bar offscreen the window rect can
                    // miss the edge. Only trust the registered bar on this monitor.
                    var activation=new Rectangle(screen.Left,visible.Bottom,screen.Width,missing);
                    gap=Gap(screen,work,activation,visible,maximized,borderless);
                    if(gap==0) return false;
                    if(!registered.HasValue) registered=TaskbarAutoHide.BottomBar(screen);
                    if(registered!=bar) continue;
                }
                if(window==source && lastClient==visible && lastOuter==outer.Bounds && lastGap==gap)
                    return EnsureVisible(host);
                Clear();
                return Show(window,visible,outer.Bounds,gap);
            }
            return false;
        }

        internal static bool EnsureVisible(IntPtr host)
        {
            // HWND_TOP can leave a non-activating window behind the foreground
            // application's non-client pixels. Only the missing rows go above it.
            if(IsWindowVisible(host) && (GetWindowLongW(host,-20)&Topmost)!=0) return true;
            const uint noSize=1,noMove=2,noActivate=0x10,showWindow=0x40;
            return SetWindowPos(host,new IntPtr(-1),0,0,0,0,noSize|noMove|noActivate|showWindow);
        }

        // Let DWM mirror just the last rows at 1:1. The strip passes pointer events
        // through and never changes the application's bounds or Explorer's work area.
        private bool Show(IntPtr window,Rectangle client,Rectangle outer,int gap)
        {
            const int layered=0x80000,transparent=0x20,blackRect=4;
            host=CreateWindowExW(ToolWindow|NoActivate|layered|transparent,"STATIC",null,Popup|blackRect,
                client.Left,client.Bottom,client.Width,gap,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            Size size;
            if(host==IntPtr.Zero || !SetLayeredWindowAttributes(host,0,255,2) ||
                DwmRegisterThumbnail(host,window,out thumbnail)!=0 || DwmQueryThumbnailSourceSize(thumbnail,out size)!=0) return false;
            var rows=SourceRows(client,outer,size,gap);
            if(rows.IsEmpty) return false;
            const uint destinationRect=1,sourceRect=2,opacity=4,visible=8;
            var props=new Thumbnail { Flags=destinationRect|sourceRect|opacity|visible,Opacity=255,Visible=1,
                Destination=new Rect { Right=client.Width,Bottom=gap },
                Source=new Rect { Left=rows.Left,Top=rows.Top,Right=rows.Right,Bottom=rows.Bottom } };
            if(DwmUpdateThumbnailProperties(thumbnail,ref props)!=0 || !EnsureVisible(host)) return false;
            source=window;
            lastClient=client;
            lastOuter=outer;
            lastGap=gap;
            return true;
        }

        private void Clear()
        {
            if(thumbnail!=IntPtr.Zero) DwmUnregisterThumbnail(thumbnail);
            if(host!=IntPtr.Zero) DestroyWindow(host);
            source=host=thumbnail=IntPtr.Zero;
        }

        public void Dispose()
        {
            timer.Stop();
            if(foregroundHook!=IntPtr.Zero) UnhookWinEvent(foregroundHook);
            foregroundHook=IntPtr.Zero;
            Clear();
        }
    }
}
