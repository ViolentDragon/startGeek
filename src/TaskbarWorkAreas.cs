using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Qige
{
    // Owned by the taskbar guard. Never change Explorer's auto-hide policy or
    // resize individual application windows. Windows handles maximization.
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

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfoW(uint action,uint param,ref Rect area,uint flags);

        internal static void UseMonitorPixels()
        {
            // Only the guard's dedicated thread needs unscaled GetWindowRect coordinates.
            try
            {
                if(SetThreadDpiAwarenessContext(new IntPtr(-4))==IntPtr.Zero)
                    SetThreadDpiAwarenessContext(new IntPtr(-3));
            }
            catch(EntryPointNotFoundException) { } // Older Windows uses the manifest's DPI mode.
        }

        private static bool SetWorkArea(Rectangle area)
        {
            const uint setWorkArea=0x002f,sendChange=0x02;
            var rect=new Rect { Left=area.Left,Top=area.Top,Right=area.Right,Bottom=area.Bottom };
            // Notify already maximized windows. Do not persist anything to the user profile.
            return SystemParametersInfoW(setWorkArea,0,ref rect,sendChange);
        }

        private sealed class Reservation
        {
            internal Rectangle Screen,Before,After;

            // Restore just our edge. Other app bars can change independently while hidden.
            internal Rectangle Restore(Rectangle current)
            {
                return Rectangle.FromLTRB(
                    Before.Left!=After.Left && current.Left==After.Left ? Before.Left : current.Left,
                    Before.Top!=After.Top && current.Top==After.Top ? Before.Top : current.Top,
                    Before.Right!=After.Right && current.Right==After.Right ? Before.Right : current.Right,
                    Before.Bottom!=After.Bottom && current.Bottom==After.Bottom ? Before.Bottom : current.Bottom);
            }
        }

        private readonly Dictionary<IntPtr,Reservation> changed=new Dictionary<IntPtr,Reservation>();
        private readonly Func<Rectangle,bool> write;
        internal TaskbarWorkAreas() : this(SetWorkArea) { }
        internal TaskbarWorkAreas(Func<Rectangle,bool> write) { this.write=write; }

        internal void Refresh(IEnumerable<IntPtr> bars)
        {
            var active=new HashSet<IntPtr>();
            foreach(var window in bars)
            {
                var monitor=MonitorFromWindow(window,0);
                var info=new MonitorInfo { Size=Marshal.SizeOf(typeof(MonitorInfo)) };
                Rect rect;
                if(monitor==IntPtr.Zero || !GetMonitorInfoW(monitor,ref info) || !GetWindowRect(window,out rect)) continue;
                if(active.Add(monitor)) Update(monitor,info.Screen.Bounds,info.Work.Bounds,rect.Bounds);
            }
            foreach(var monitor in new List<IntPtr>(changed.Keys))
                if(!active.Contains(monitor)) Release(monitor);
        }

        internal void Update(IntPtr monitor,Rectangle screen,Rectangle work,Rectangle bar)
        {
            Reservation saved;
            if(changed.TryGetValue(monitor,out saved) && (saved.Screen!=screen || saved.Restore(work)==work))
                changed.Remove(monitor);

            // Require the measured bar to span the work area and meet its edge.
            // A full work area (including a system auto-hidden bar) needs no write.
            if(work==screen || work.Width<=0 || work.Height<=0 || !screen.Contains(work)) return;
            var area=work;
            if(bar.Left<=work.Left && bar.Right>=work.Right)
            {
                if(bar.Top==work.Bottom && bar.Bottom>=screen.Bottom)
                    area=Rectangle.FromLTRB(work.Left,work.Top,work.Right,screen.Bottom);
                else if(bar.Bottom==work.Top && bar.Top<=screen.Top)
                    area=Rectangle.FromLTRB(work.Left,screen.Top,work.Right,work.Bottom);
            }
            else if(bar.Top<=work.Top && bar.Bottom>=work.Bottom)
            {
                if(bar.Left==work.Right && bar.Right>=screen.Right)
                    area=Rectangle.FromLTRB(work.Left,work.Top,screen.Right,work.Bottom);
                else if(bar.Right==work.Left && bar.Left<=screen.Left)
                    area=Rectangle.FromLTRB(screen.Left,work.Top,work.Right,work.Bottom);
            }
            if(area!=work && write(area))
                changed[monitor]=new Reservation { Screen=screen,Before=work,After=area };
        }

        private void Release(IntPtr monitor)
        {
            var info=new MonitorInfo { Size=Marshal.SizeOf(typeof(MonitorInfo)) };
            if(GetMonitorInfoW(monitor,ref info)) Restore(monitor,info.Screen.Bounds,info.Work.Bounds);
            else changed.Remove(monitor); // Disconnected display, never apply its coordinates elsewhere.
        }

        internal void Restore(IntPtr monitor,Rectangle screen,Rectangle work)
        {
            Reservation saved;
            if(!changed.TryGetValue(monitor,out saved)) return;
            changed.Remove(monitor);
            if(saved.Screen!=screen) return;
            var area=saved.Restore(work);
            if(area!=work && area.Width>0 && area.Height>0) write(area);
        }

        public void Dispose()
        {
            foreach(var monitor in new List<IntPtr>(changed.Keys)) Release(monitor);
        }
    }
}
