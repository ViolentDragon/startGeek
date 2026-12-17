using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Qige
{
    internal sealed class DockBackdrop : IDisposable
    {
        private const uint NoActivate = 0x0010, ShowWindowFlag = 0x0040;
        private HwndSource source;
        private Int32Rect currentBounds;
        private int currentRadius;
        private bool attempted, visible;

        internal IntPtr Handle { get { return visible ? source.Handle : IntPtr.Zero; } }

        internal bool Show(IntPtr foreground,Int32Rect bounds,int radius)
        {
            if (foreground == IntPtr.Zero || bounds.Width <= 0 || bounds.Height <= 0) return false;
            if (!GlassSurface.SupportsAcrylic) { Hide(); return false; }
            if (!attempted) Create(foreground);
            if (source == null) return false;

            var handle=source.Handle;
            if (currentBounds.Width != bounds.Width || currentBounds.Height != bounds.Height || currentRadius != radius)
            {
                int diameter=radius*2;
                IntPtr region=CreateRoundRectRgn(0,0,bounds.Width,bounds.Height,diameter,diameter);
                if (region == IntPtr.Zero) { Hide(); return false; }
                if (SetWindowRgn(handle,region,true) == 0)
                {
                    DeleteObject(region);
                    Hide();
                    return false;
                }
            }
            const uint nextWindow=2;
            if (!visible || currentBounds != bounds || currentRadius != radius || GetWindow(foreground,nextWindow) != handle)
            {
                // Keep the material immediately underneath the icon window in the same window group.
                if (!SetWindowPos(handle,foreground,bounds.X,bounds.Y,bounds.Width,bounds.Height,NoActivate|ShowWindowFlag))
                { Hide(); return false; }
                currentBounds=bounds;
                currentRadius=radius;
                visible=true;
            }
            return true;
        }

        private void Create(IntPtr foreground)
        {
            attempted=true;
            const int popup=unchecked((int)0x80000000);
            const int extendedStyle=-20, topmost=0x8, toolWindow=0x80, nonActivating=0x08000000;
            int windowGroup=GetWindowLong(foreground,extendedStyle) & topmost;
            var parameters=new HwndSourceParameters(String.Empty) { WindowStyle=popup,
                ExtendedWindowStyle=windowGroup|toolWindow|nonActivating, Width=1, Height=1 };
            var candidate=new HwndSource(parameters);
            candidate.AddHook(WindowMessage);
            candidate.RootVisual=new Border { Background=Brushes.Transparent };
            candidate.CompositionTarget.BackgroundColor=Colors.Transparent;
            if (TryEnableBlur(candidate.Handle)) source=candidate;
            else candidate.Dispose();
        }

        private static bool TryEnableBlur(IntPtr window)
        {
            // The standard system backdrop turns solid when this tool window stays inactive.
            const int accentPolicyAttribute=19, acrylicBlurBehind=4, modernAcrylicRecipe=2;
            const uint tintAbgr=0x28342A23;
            var policy=new AccentPolicy { State=acrylicBlurBehind, Flags=modernAcrylicRecipe, GradientColor=tintAbgr };
            int size=Marshal.SizeOf(typeof(AccentPolicy));
            var buffer=Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy,buffer,false);
                var data=new CompositionAttribute { Attribute=accentPolicyAttribute, Value=buffer, Size=(UIntPtr)size };
                return SetWindowCompositionAttribute(window,ref data);
            }
            catch (EntryPointNotFoundException) { return false; }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private static IntPtr WindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            const int nonClientHitTest=0x0084;
            if (message != nonClientHitTest) return IntPtr.Zero;
            handled=true;
            return new IntPtr(-1); // HTTRANSPARENT
        }

        internal void Hide()
        {
            if (!visible) return;
            ShowWindow(source.Handle,0);
            visible=false;
        }

        public void Dispose()
        {
            Hide();
            if (source != null) { source.Dispose(); source=null; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy { public int State, Flags; public uint GradientColor; public int Animation; }
        [StructLayout(LayoutKind.Sequential)]
        private struct CompositionAttribute { public int Attribute; public IntPtr Value; public UIntPtr Size; }
        [DllImport("user32.dll")] private static extern bool SetWindowCompositionAttribute(IntPtr hwnd,ref CompositionAttribute data);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left,int top,int right,int bottom,int width,int height);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd,uint command);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd,int command);
    }
}
