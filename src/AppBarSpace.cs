using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Qige
{
    internal enum AppBarEdge : uint { Left=0, Top=1, Right=2, Bottom=3 }

    // Let Explorer share the selected monitor with the taskbar and other appbars.
    // All rectangles here are in physical screen pixels.
    internal sealed class AppBarSpace
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct AppBarData
        {
            internal uint Size;
            internal IntPtr Window;
            internal uint Callback,Edge;
            internal int Left,Top,Right,Bottom;
            internal IntPtr Param;
            internal Rectangle Bounds { get { return Rectangle.FromLTRB(Left,Top,Right,Bottom); } }
        }

        internal delegate UIntPtr Send(uint message,ref AppBarData data);
        [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint message,ref AppBarData data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect
        {
            internal int Left,Top,Right,Bottom;
            internal Rectangle Bounds {get{return Rectangle.FromLTRB(Left,Top,Right,Bottom);}}
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Reservation {internal IntPtr Owner; internal Rect Requested,Allocated;}
        private delegate int Place(ref Reservation state,Send send,IntPtr window,AppBarEdge edge,ref Rect screen,int thickness);
        private delegate int Notify(ref Reservation state,Send send,AppBarEdge edge,int message,IntPtr parameter,int created);
        private static readonly Place Position=NativeCore.Bind<Place>("qige_appbar_reserve");
        private static readonly Notify Event=NativeCore.Bind<Notify>("qige_appbar_event");
        internal static bool Native {get{return Position!=null && Event!=null;}}
        private Reservation reservation;

        private const uint Register=0,Remove=1,QueryPosition=2,SetPosition=3,Activate=6,WindowPosChanged=9;
        private const int Callback=0x8000+175,PositionChanged=1;
        private readonly int taskbarCreated=RegisterWindowMessage("TaskbarCreated");
        private readonly Send shell;
        private AppBarEdge edge;
        private IntPtr owner;
        private Rectangle requested,allocated;

        internal AppBarSpace(AppBarEdge edge,Send shell=null)
        {
            this.edge=edge;
            this.shell=shell;
            if(!Native && shell==null) this.shell=SHAppBarMessage;
        }

        private AppBarData Data(IntPtr window)
        {
            return new AppBarData { Size=(uint)Marshal.SizeOf(typeof(AppBarData)),Window=window,Callback=Callback,Edge=(uint)edge };
        }

        internal void SetEdge(AppBarEdge next)
        {
            if(next==edge) return;
            Release();
            edge=next;
        }

        internal Rectangle Reserve(IntPtr window,Rectangle screen,int thickness)
        {
            if(Native)
            {
                var bounds=new Rect {Left=screen.Left,Top=screen.Top,Right=screen.Right,Bottom=screen.Bottom};
                return Position(ref reservation,shell,window,edge,ref bounds,thickness)!=0 ?
                    reservation.Allocated.Bounds : Rectangle.Empty;
            }
            // Keep managing existing reservations even under a native DLL restriction.
            if(owner!=window) Release();
            bool side=edge==AppBarEdge.Left || edge==AppBarEdge.Right;
            if(window==IntPtr.Zero || thickness<=0 || screen.Width<=0 || screen.Height<=0 ||
                (side ? screen.Width : screen.Height)<=thickness)
            {
                Release();
                return Rectangle.Empty;
            }
            var data=Data(window);
            if(owner==IntPtr.Zero)
            {
                if(shell(Register,ref data)==UIntPtr.Zero) return Rectangle.Empty;
                owner=window;
            }

            // Starting at the work area edge would count our own reservation again.
            data.Left=screen.Left;
            data.Top=screen.Top;
            data.Right=screen.Right;
            data.Bottom=screen.Bottom;
            if(shell(QueryPosition,ref data)!=UIntPtr.Zero && data.Right>data.Left && data.Bottom>data.Top &&
                (side ? data.Right-data.Left : data.Bottom-data.Top)>thickness)
            {
                switch(edge)
                {
                    case AppBarEdge.Left: data.Right=data.Left+thickness; break;
                    case AppBarEdge.Right: data.Left=data.Right-thickness; break;
                    case AppBarEdge.Bottom: data.Top=data.Bottom-thickness; break;
                    default: data.Bottom=data.Top+thickness; break;
                }
                // Setting the position can itself generate another work area notification.
                var next=data.Bounds;
                if(next==requested) return allocated;
                if(shell(SetPosition,ref data)!=UIntPtr.Zero && data.Right>data.Left && data.Bottom>data.Top)
                {
                    requested=next;
                    allocated=data.Bounds;
                    return allocated;
                }
            }
            Release();
            return Rectangle.Empty;
        }

        internal bool OnMessage(int message,IntPtr parameter)
        {
            if(Native) return Event(ref reservation,shell,edge,message,parameter,taskbarCreated)!=0;
            if(taskbarCreated!=0 && message==taskbarCreated)
            {
                // A restarted Explorer has lost the registration.
                owner=IntPtr.Zero;
                requested=allocated=Rectangle.Empty;
                return true;
            }
            if(message==0x007E) { requested=Rectangle.Empty; return true; } // WM_DISPLAYCHANGE
            if(owner==IntPtr.Zero) return false;
            if(message==Callback) return parameter==new IntPtr(PositionChanged);
            if(message==0x0006 || message==0x0047) // WM_ACTIVATE / WM_WINDOWPOSCHANGED
            {
                var data=Data(owner);
                shell(message==0x0006 ? Activate : WindowPosChanged,ref data);
            }
            return false;
        }

        internal void Release()
        {
            if(Native)
            {
                if(reservation.Owner!=IntPtr.Zero) Reserve(IntPtr.Zero,Rectangle.Empty,0);
                return;
            }
            if(owner==IntPtr.Zero) return;
            var data=Data(owner);
            owner=IntPtr.Zero;
            requested=allocated=Rectangle.Empty;
            shell(Remove,ref data);
        }
    }
}
