using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class DockBackdrop : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Context { internal IntPtr Compositor,Queue,Module; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Glass { internal IntPtr Window,Target,Visual,Shape; }
        private delegate int Open(ref Context ctx,ref Glass glass,IntPtr foreground);
        private delegate int Place(ref Glass glass,IntPtr foreground,int x,int y,int w,int h,int radius,int side,int changed);
        private delegate void Command(ref Glass glass);
        private delegate void Shutdown(ref Context ctx);
        private static readonly Open Create=NativeCore.Bind<Open>("qige_glass_open");
        private static readonly Place Position=NativeCore.Bind<Place>("qige_glass_place");
        private static readonly Command Conceal=NativeCore.Bind<Command>("qige_glass_hide");
        private static readonly Command Close=NativeCore.Bind<Command>("qige_glass_close");
        private static readonly Shutdown Release=NativeCore.Bind<Shutdown>("qige_glass_shutdown");
        [ThreadStatic] private static Context context;
        [ThreadStatic] private static bool hooked;
        private Glass glass;
        private Int32Rect currentBounds;
        private int currentRadius;
        private bool attempted,visible;
        private Dock? attached;

        internal IntPtr Handle { get { return visible ? glass.Window : IntPtr.Zero; } }

        internal bool Show(IntPtr foreground,Int32Rect bounds,int radius,Dock? side=null)
        {
            if (foreground==IntPtr.Zero || bounds.Width<=0 || bounds.Height<=0 || !GlassSurface.SupportsAcrylic)
            { Hide(); return false; }
            if (!attempted)
            {
                attempted=true;
                if (Create==null || Position==null || Conceal==null || Close==null || Release==null) return false;
                if (!hooked)
                {
                    Dispatcher.CurrentDispatcher.ShutdownFinished+=(s,e)=>{ Release(ref context); hooked=false; };
                    hooked=true;
                }
                if (Create(ref context,ref glass,foreground)==0) return false;
            }
            if (glass.Window==IntPtr.Zero) return false;
            bool resize=currentBounds.Width!=bounds.Width || currentBounds.Height!=bounds.Height ||
                currentRadius!=radius || side!=attached;
            int changed=(resize ? 1 : 0) | (!visible || currentBounds!=bounds ? 2 : 0);
            if (Position(ref glass,foreground,bounds.X,bounds.Y,bounds.Width,bounds.Height,radius,
                side.HasValue ? (int)side.Value : -1,changed)==0)
            { Hide(); return false; }
            currentBounds=bounds;
            currentRadius=radius;
            attached=side;
            visible=true;
            return true;
        }

        internal void Hide()
        {
            if (visible) Conceal(ref glass);
            visible=false;
        }

        public void Dispose()
        {
            if (glass.Window!=IntPtr.Zero) Close(ref glass);
            visible=false;
            currentBounds=Int32Rect.Empty;
        }
    }
}
