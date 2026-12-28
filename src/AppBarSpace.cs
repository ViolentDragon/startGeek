using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Qige
{
    internal enum AppBarEdge : uint { Top=1, Bottom=3 }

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

        private const uint Register=0,Remove=1,QueryPosition=2,SetPosition=3,Activate=6,WindowPosChanged=9;
        private const int Callback=0x8000+175,PositionChanged=1,FullscreenApp=2;
        private readonly int taskbarCreated=RegisterWindowMessage("TaskbarCreated");
        private readonly Send shell;
        private readonly AppBarEdge edge;
        private IntPtr owner;
        private Rectangle requested,allocated;

        internal AppBarSpace(AppBarEdge edge,Send shell=null)
        {
            this.edge=edge;
            this.shell=shell ?? SHAppBarMessage;
        }

        private AppBarData Data(IntPtr window)
        {
            return new AppBarData { Size=(uint)Marshal.SizeOf(typeof(AppBarData)),Window=window,Callback=Callback,Edge=(uint)edge };
        }

        internal Rectangle Reserve(IntPtr window,Rectangle screen,int height)
        {
            if(owner!=window) Release();
            if(window==IntPtr.Zero || height<=0 || screen.Height<=height || screen.Width<=0)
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
            if(shell(QueryPosition,ref data)!=UIntPtr.Zero && data.Right>data.Left && data.Bottom-data.Top>height)
            {
                if(edge==AppBarEdge.Bottom) data.Top=data.Bottom-height;
                else data.Bottom=data.Top+height;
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
            if(taskbarCreated!=0 && message==taskbarCreated)
            {
                // A restarted Explorer has lost the registration.
                owner=IntPtr.Zero;
                requested=allocated=Rectangle.Empty;
                return true;
            }
            if(message==0x007E) { requested=Rectangle.Empty; return true; } // WM_DISPLAYCHANGE
            if(owner==IntPtr.Zero) return false;
            if(message==Callback) return parameter==new IntPtr(PositionChanged) ||
                (edge==AppBarEdge.Bottom && parameter==new IntPtr(FullscreenApp));
            if(message==0x0006 || message==0x0047) // WM_ACTIVATE / WM_WINDOWPOSCHANGED
            {
                var data=Data(owner);
                shell(message==0x0006 ? Activate : WindowPosChanged,ref data);
            }
            return false;
        }

        internal void Release()
        {
            if(owner==IntPtr.Zero) return;
            var data=Data(owner);
            owner=IntPtr.Zero;
            requested=allocated=Rectangle.Empty;
            shell(Remove,ref data);
        }
    }
}
