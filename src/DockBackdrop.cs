using System;
using System.Numerics;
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
        // All backdrops on a WPF UI thread share its WinRT dispatcher and compositor.
        [ThreadStatic] private static object queueController;
        [ThreadStatic] private static dynamic compositor;
        private HwndSource source;
        private dynamic target, sprite, shape;
        private Int32Rect currentBounds;
        private int currentRadius;
        private bool attempted, visible;
        private Dock? attached;

        internal IntPtr Handle { get { return visible ? source.Handle : IntPtr.Zero; } }

        internal bool Show(IntPtr foreground,Int32Rect bounds,int radius,Dock? side=null)
        {
            if (foreground == IntPtr.Zero || bounds.Width <= 0 || bounds.Height <= 0 || !GlassSurface.SupportsAcrylic)
            {
                Hide();
                return false;
            }
            try
            {
                if (!attempted) Create(foreground);
                if (source == null) return false;
                if (currentBounds.Width != bounds.Width || currentBounds.Height != bounds.Height ||
                    currentRadius != radius || side != attached)
                {
                    // Clip the two corners against the joined edge of the screen.
                    shape.Offset = new Vector2(side==Dock.Left ? -radius : 0,side==Dock.Top ? -radius : 0);
                    shape.Size = new Vector2(bounds.Width+(side==Dock.Left || side==Dock.Right ? radius : 0),
                        bounds.Height+(side==Dock.Top || side==Dock.Bottom ? radius : 0));
                    shape.CornerRadius = new Vector2(radius,radius);
                    sprite.Size = new Vector2(bounds.Width,bounds.Height);
                }
            }
            catch (Exception ex)
            {
                if (!(ex is COMException || ex is InvalidCastException || ex is TypeLoadException || ex is NotSupportedException ||
                    ex is EntryPointNotFoundException || ex is DllNotFoundException || ex is System.Reflection.TargetInvocationException ||
                    ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)) throw;
                // Leave the rounded WPF tint in place if host composition isn't available.
                Dispose();
                return false;
            }

            var handle=source.Handle;
            const uint nextWindow=2;
            if (!visible || currentBounds != bounds || currentRadius != radius || side != attached ||
                GetWindow(foreground,nextWindow) != handle)
            {
                if (!SetWindowPos(handle,foreground,bounds.X,bounds.Y,bounds.Width,bounds.Height,NoActivate|ShowWindowFlag))
                { Hide(); return false; }
                currentBounds=bounds;
                currentRadius=radius;
                attached=side;
                visible=true;
            }
            return true;
        }

        private static void EnsureCompositor()
        {
            if (compositor != null) return;
            var dispatcher=Type.GetType("Windows.System.DispatcherQueue, Windows, ContentType=WindowsRuntime",true);
            if (queueController == null && dispatcher.GetMethod("GetForCurrentThread").Invoke(null,null) == null)
            {
                // DQTYPE_THREAD_CURRENT and DQTAT_COM_STA keep the queue on the WPF thread.
                var options=new QueueOptions { Size=Marshal.SizeOf(typeof(QueueOptions)), Thread=2, Apartment=2 };
                Marshal.ThrowExceptionForHR(CreateDispatcherQueueController(options,out queueController));
            }
            compositor=Activator.CreateInstance(Type.GetType("Windows.UI.Composition.Compositor, Windows, ContentType=WindowsRuntime",true));
        }

        private void Create(IntPtr foreground)
        {
            attempted=true;
            EnsureCompositor();
            const int popup=unchecked((int)0x80000000);
            const int extendedStyle=-20, topmost=0x8, toolWindow=0x80, nonActivating=0x08000000, noRedirectionBitmap=0x00200000;
            int windowGroup=GetWindowLong(foreground,extendedStyle) & topmost;
            var parameters=new HwndSourceParameters(String.Empty) { WindowStyle=popup,
                ExtendedWindowStyle=windowGroup|toolWindow|nonActivating|noRedirectionBitmap, Width=1, Height=1 };
            source=new HwndSource(parameters);
            source.AddHook(WindowMessage);
            source.CompositionTarget.BackgroundColor=Colors.Transparent;

            const int useHostBackdropBrush=17;
            int enabled=1;
            Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(source.Handle,useHostBackdropBrush,ref enabled,sizeof(int)));
            object desktop;
            ((ICompositorDesktopInterop)compositor).CreateDesktopWindowTarget(source.Handle,true,out desktop);
            target=desktop;
            sprite=compositor.CreateSpriteVisual();
            shape=compositor.CreateRoundedRectangleGeometry();
            // SetWindowRgn clips the HWND but not the rectangular system accent blur.
            // Clip the sampled desktop itself, in the same pixel space as the WPF surface.
            sprite.Brush=compositor.CreateHostBackdropBrush();
            sprite.Clip=compositor.CreateGeometricClip(shape);
            target.Root=sprite;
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
            if (target != null) ((IDisposable)target).Dispose();
            if (sprite != null) ((IDisposable)sprite).Dispose();
            if (shape != null) ((IDisposable)shape).Dispose();
            target=null;
            sprite=null;
            shape=null;
            if (source != null) { source.Dispose(); source=null; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct QueueOptions { public int Size,Thread,Apartment; }
        [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICompositorDesktopInterop
        {
            void CreateDesktopWindowTarget(IntPtr window,[MarshalAs(UnmanagedType.Bool)] bool topmost,
                [MarshalAs(UnmanagedType.IInspectable)] out object target);
        }
        [DllImport("CoreMessaging.dll")] private static extern int CreateDispatcherQueueController(QueueOptions options,
            [MarshalAs(UnmanagedType.IUnknown)] out object controller);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd,uint command);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] private static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd,int command);
    }
}
