using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Qige
{
    // The managed guard and crash recovery use the same monitor records as the
    // native guard. Set the work area before the next maximize, never resize apps.
    internal sealed class TaskbarWorkAreas : IDisposable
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

        private delegate bool VisitWindow(IntPtr window,IntPtr monitor);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref Rect rect,uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action,uint param,ref Rect area,uint flags);
        [DllImport("user32.dll")] private static extern bool EnumWindows(VisitWindow callback,IntPtr data);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr window,uint id,
            IntPtr w,IntPtr l,uint flags,uint milliseconds,IntPtr result);

        private const uint SetWorkArea=0x2f;
        private static bool Write(Rectangle area)
        {
            var rect=new Rect {Left=area.Left,Top=area.Top,Right=area.Right,Bottom=area.Bottom};
            var monitor=MonitorFromRect(ref rect,0);
            // Do not persist the change or broadcast it back to Explorer and appbars.
            if(monitor==IntPtr.Zero || !SystemParametersInfoW(SetWorkArea,0,ref rect,0)) return false;
            EnumWindows((window,screen)=>{
                if(IsWindowVisible(window) && IsZoomed(window) && !IsIconic(window) &&
                    MonitorFromWindow(window,0)==screen)
                    SendMessageTimeoutW(window,0x1a,new IntPtr(SetWorkArea),IntPtr.Zero,2,20,IntPtr.Zero);
                return true;
            },monitor);
            return true;
        }

        private sealed class Applied
        {
            internal IntPtr Window;
            internal Rectangle Screen,Work,Bar;
        }

        private readonly Dictionary<IntPtr,Applied> applied=new Dictionary<IntPtr,Applied>();
        private readonly TaskbarState saved;
        private readonly Func<Rectangle,bool> write;

        internal TaskbarWorkAreas(TaskbarState state,Func<Rectangle,bool> write=null)
        {
            saved=state;
            this.write=write ?? Write;
        }

        private static int ReservedEdge(Rectangle screen,Rectangle work,Rectangle bar)
        {
            if(bar.Width<=0 || bar.Height<=0 || work.Width<=0 || work.Height<=0 ||
                !screen.Contains(work) || work==screen) return -1;
            if(bar.Left<=work.Left && bar.Right>=work.Right)
            {
                if(bar.Top==work.Bottom && bar.Bottom>=screen.Bottom && work.Bottom<screen.Bottom) return 3;
                if(bar.Bottom==work.Top && bar.Top<=screen.Top && work.Top>screen.Top) return 1;
            }
            if(bar.Top<=work.Top && bar.Bottom>=work.Bottom)
            {
                if(bar.Left==work.Right && bar.Right>=screen.Right && work.Right<screen.Right) return 2;
                if(bar.Right==work.Left && bar.Left<=screen.Left && work.Left>screen.Left) return 0;
            }
            return -1;
        }

        private static int Boundary(Rectangle bounds,int edge)
        {
            return edge==0 ? bounds.Left : edge==1 ? bounds.Top : edge==2 ? bounds.Right : bounds.Bottom;
        }

        private static Rectangle WithBoundary(Rectangle bounds,int edge,int value)
        {
            return Rectangle.FromLTRB(edge==0 ? value : bounds.Left,edge==1 ? value : bounds.Top,
                edge==2 ? value : bounds.Right,edge==3 ? value : bounds.Bottom);
        }

        internal void Update(IntPtr monitor,Rectangle screen,Rectangle work,Rectangle bar,IntPtr window=default(IntPtr))
        {
            int edge=ReservedEdge(screen,work,bar);
            if(edge<0 || monitor==IntPtr.Zero) return;
            // A shell notification can echo the original reservation. Never fight
            // Explorer on each refresh. A new bar or changed top inset is distinct.
            Applied last;
            if(applied.TryGetValue(monitor,out last) && last.Window==window && last.Screen==screen &&
                last.Work==work && last.Bar==bar) return;
            long handle=monitor.ToInt64();
            var entry=new TaskbarState.Reservation {Handle=handle,Left=screen.Left,Top=screen.Top,
                Right=screen.Right,Bottom=screen.Bottom,Edge=edge,Before=Boundary(work,edge)};
            saved.WorkAreas.RemoveAll(item=>item.Handle==handle);
            saved.WorkAreas.Add(entry);
            saved.Save();
            applied[monitor]=new Applied {Window=window,Screen=screen,Work=work,Bar=bar};
            if(!write(WithBoundary(work,edge,Boundary(screen,edge))))
            {
                saved.WorkAreas.Remove(entry);
                saved.Save();
            }
        }

        internal void Restore(IntPtr monitor,Rectangle screen,Rectangle work)
        {
            applied.Remove(monitor);
            var item=saved.WorkAreas.Find(value=>value.Handle==monitor.ToInt64());
            if(item==null) return;
            if(screen==Rectangle.FromLTRB(item.Left,item.Top,item.Right,item.Bottom) && screen.Contains(work) &&
                Boundary(work,item.Edge)==Boundary(screen,item.Edge))
            {
                var area=WithBoundary(work,item.Edge,item.Before);
                if(area!=work && area.Width>0 && area.Height>0 && screen.Contains(area) && !write(area)) return;
            }
            saved.WorkAreas.Remove(item);
            saved.Save();
        }

        internal void Refresh(IEnumerable<IntPtr> bars)
        {
            IntPtr previous=IntPtr.Zero;
            try
            {
                try { previous=SetThreadDpiAwarenessContext(new IntPtr(-4)); }
                catch(EntryPointNotFoundException) { }
                var active=new HashSet<IntPtr>();
                var info=new MonitorInfo {Size=Marshal.SizeOf(typeof(MonitorInfo))};
                foreach(var window in bars)
                {
                    var monitor=MonitorFromWindow(window,0);
                    Rect bar;
                    if(monitor==IntPtr.Zero || !TaskbarMask.IsTransparent(window) ||
                        !GetMonitorInfoW(monitor,ref info) || !GetWindowRect(window,out bar)) continue;
                    if(active.Add(monitor)) Update(monitor,info.Screen.Bounds,info.Work.Bounds,bar.Bounds,window);
                }
                foreach(var item in saved.WorkAreas.ToArray())
                {
                    var monitor=new IntPtr(item.Handle);
                    if(active.Contains(monitor)) continue;
                    if(GetMonitorInfoW(monitor,ref info)) Restore(monitor,info.Screen.Bounds,info.Work.Bounds);
                    else Restore(monitor,Rectangle.Empty,Rectangle.Empty);
                }
            }
            finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
        }

        public void Dispose() { Refresh(new IntPtr[0]); }
    }
}
