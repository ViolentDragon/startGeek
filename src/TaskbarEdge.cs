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
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);

        private sealed class Adjustment
        {
            internal uint Process,Thread;
            internal Rectangle Original,Target,Work;
            internal IntPtr Bar;
            internal bool Applied;
        }

        private readonly Dictionary<IntPtr,Adjustment> adjusted=new Dictionary<IntPtr,Adjustment>();
        private readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(125) };
        internal delegate bool ReadDisplay(IntPtr window,out Rectangle screen,out Rectangle work);
        private readonly ReadDisplay display;
        private WinEvent windowChanged;
        private IntPtr foregroundHook,locationHook,observed;
        private int ticks;

        internal TaskbarEdge() : this(WindowDisplay) { }
        internal TaskbarEdge(ReadDisplay display) { this.display=display; }

        private static bool WindowDisplay(IntPtr window,out Rectangle screen,out Rectangle work)
        {
            var info=new MonitorInfo { Size=Marshal.SizeOf(typeof(MonitorInfo)) };
            bool valid=GetMonitorInfoW(MonitorFromWindow(window,0),ref info);
            screen=info.Screen.Bounds;
            work=info.Work.Bounds;
            return valid;
        }

        internal void Start()
        {
            const uint foreground=3,outOfContext=0;
            windowChanged=(hook,id,window,obj,child,thread,time)=>{
                if(timer.IsEnabled && (id==foreground || (window==observed && obj==0 && child==0)))
                    CheckForeground();
            };
            foregroundHook=SetWinEventHook(foreground,foreground,IntPtr.Zero,windowChanged,0,0,outOfContext);
            timer.Tick+=(s,e)=>CheckForeground();
            timer.Start();
            CheckForeground();
        }

        private void CheckForeground()
        {
            var window=GetForegroundWindow();
            if(window!=observed)
            {
                // Maximizing the current window doesn't change focus. Listen for
                // its geometry changes without subscribing to every UI thread.
                if(locationHook!=IntPtr.Zero) UnhookWinEvent(locationHook);
                observed=window;
                uint process;
                uint thread=window==IntPtr.Zero ? 0 : GetWindowThreadProcessId(window,out process);
                const uint location=0x800b;
                locationHook=thread==0 ? IntPtr.Zero :
                    SetWinEventHook(location,location,IntPtr.Zero,windowChanged,0,thread,0);
            }
            Refresh(window);
        }

        internal delegate int MeasureGap(Rectangle screen,Rectangle work,Rectangle bar,Rectangle client,int flags);
        internal static readonly MeasureGap Native=NativeCore.Bind<MeasureGap>("qige_gap");

        internal static Rectangle MaximizedBounds(Rectangle screen,Rectangle work,Rectangle bar,
            Rectangle client,Rectangle outer,bool maximized)
        {
            if(!maximized || !outer.Contains(client)) return Rectangle.Empty;
            int gap;
            if(Native!=null) gap=Native(screen,work,bar,client,1);
            else
            {
                if(work.Bottom!=screen.Bottom || bar.Left>screen.Left || bar.Right<screen.Right ||
                    bar.Top<screen.Top+screen.Height/2 || bar.Top>screen.Bottom || bar.Bottom<screen.Bottom)
                    return Rectangle.Empty;
                gap=screen.Bottom-client.Bottom;
                if(client.Height<=0 || client.Left!=work.Left || client.Right!=work.Right || client.Top!=work.Top)
                    return Rectangle.Empty;
            }
            if(gap!=1 && gap!=2) return Rectangle.Empty;
            // Preserve the invisible resize frame. WM_NCCALCSIZE will subtract
            // the auto-hide inset again, leaving real client pixels at the edge.
            outer.Height+=gap;
            return outer;
        }

        private static IntPtr UsePhysicalPixels()
        {
            try { return SetThreadDpiAwarenessContext(new IntPtr(-4)); }
            catch(EntryPointNotFoundException) { return IntPtr.Zero; }
        }

        private static bool Resize(IntPtr window,Rectangle bounds)
        {
            // A size-only request preserves the maximized state and restore position.
            // Skip the default WM_WINDOWPOSCHANGING clamp to the original max size.
            const uint noMove=2,noZOrder=4,noActivate=0x10,noOwnerZOrder=0x200,noSendChanging=0x400,asyncPos=0x4000;
            return SetWindowPos(window,IntPtr.Zero,0,0,bounds.Width,bounds.Height,
                noMove|noZOrder|noActivate|noOwnerZOrder|noSendChanging|asyncPos);
        }

        internal void Refresh(IntPtr window,IEnumerable<IntPtr> bars=null)
        {
            var previous=UsePhysicalPixels();
            try
            {
                if(++ticks%8==0) Reconcile(false);
                if(window==IntPtr.Zero || !IsZoomed(window) || IsIconic(window))
                {
                    adjusted.Remove(window);
                    return;
                }
                const int child=0x40000000,toolWindow=0x80,noActivate=0x08000000,cloaked=14;
                if(!IsWindowVisible(window) || (GetWindowLongW(window,-20)&(toolWindow|noActivate))!=0 ||
                    (GetWindowLongW(window,-16)&child)!=0 ||
                    GetPropW(window,"Lume.MinimizeAnimation.Active.v1")!=IntPtr.Zero) return;
                Rectangle screen,work;
                Rect client,outer;
                if(!display(window,out screen,out work) || work.Bottom!=screen.Bottom ||
                    !GetClientRect(window,out client)) return;
                MapWindowPoints(window,IntPtr.Zero,ref client,2);
                var gap=work.Bottom-client.Bottom;
                Adjustment last;
                if(gap==0 && adjusted.TryGetValue(window,out last) && !last.Applied &&
                    GetWindowRect(window,out outer) && outer.Bounds==last.Target)
                    last.Applied=true;
                if((gap!=1 && gap!=2) || !GetWindowRect(window,out outer)) return;
                int hidden;
                if(DwmGetWindowAttribute(window,cloaked,out hidden,sizeof(int))==0 && hidden!=0) return;

                uint process;
                uint thread=GetWindowThreadProcessId(window,out process);
                if(thread==0) return;
                if(adjusted.TryGetValue(window,out last) && last.Thread==thread && last.Process==process &&
                    last.Work==work && (outer.Bounds==last.Target || (outer.Bounds==last.Original && !last.Applied)))
                    return; // Await an asynchronous resize or leave a fixed-size client alone.

                foreach(var bar in bars ?? TaskbarMask.Taskbars(TaskbarMask.Primary))
                {
                    if(!TaskbarMask.IsTransparent(bar)) continue;
                    Rect strip;
                    if(!GetWindowRect(bar,out strip)) continue;
                    var bottom=strip.Bounds;
                    // Explorer can slide fully offscreen. Check its registration on this monitor.
                    if((bottom.Top>screen.Bottom || bottom.Bottom<screen.Bottom) &&
                        TaskbarAutoHide.BottomBar(screen)==bar)
                        bottom=new Rectangle(screen.Left,screen.Bottom,screen.Width,0);
                    var target=MaximizedBounds(screen,work,bottom,client.Bounds,outer.Bounds,true);
                    if(target.IsEmpty) continue;
                    Rect current;
                    if(!IsZoomed(window) || IsIconic(window) || !GetWindowRect(window,out current) ||
                        current.Bounds!=outer.Bounds) return;
                    var change=new Adjustment { Process=process,Thread=thread,Original=outer.Bounds,
                        Target=target,Work=work,Bar=bar };
                    adjusted[window]=change;
                    if(Resize(window,target))
                        change.Applied=GetWindowRect(window,out current) && current.Bounds==target;
                    return;
                }
            }
            finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        private void Reconcile(bool closing)
        {
            if(adjusted.Count==0) return;
            foreach(var window in new List<IntPtr>(adjusted.Keys))
            {
                var change=adjusted[window];
                uint process;
                Rect outer;
                Rectangle screen,work;
                if(GetWindowThreadProcessId(window,out process)==change.Thread && process==change.Process &&
                    IsZoomed(window) && !IsIconic(window) && GetWindowRect(window,out outer) &&
                    display(window,out screen,out work) && work==change.Work)
                {
                    // Only undo our own exact bounds. Windows handles minimize, restore,
                    // monitor changes and subsequent explicit resizes itself.
                    if(outer.Bounds==change.Target)
                    {
                        change.Applied=true;
                        if(!closing && TaskbarMask.IsTransparent(change.Bar)) continue;
                        Resize(window,change.Original);
                    }
                    else if(!closing && !change.Applied && outer.Bounds==change.Original &&
                        TaskbarMask.IsTransparent(change.Bar)) continue;
                }
                adjusted.Remove(window);
            }
        }

        public void Dispose()
        {
            timer.Stop();
            if(foregroundHook!=IntPtr.Zero) UnhookWinEvent(foregroundHook);
            if(locationHook!=IntPtr.Zero) UnhookWinEvent(locationHook);
            foregroundHook=locationHook=observed=IntPtr.Zero;
            var previous=UsePhysicalPixels();
            try { Reconcile(true); }
            finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }
    }
}
