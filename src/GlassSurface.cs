using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Qige
{
    internal static class GlassSurface
    {
        internal delegate int ConfigureMaterial(IntPtr hwnd,int dark,int acrylic);
        internal static readonly ConfigureMaterial Native=NativeCore.Bind<ConfigureMaterial>("qige_material");
        private const int ImmersiveDarkMode = 20;
        private const int SystemBackdropType = 38;
        private const int DesktopAcrylic = 3;
        internal static bool SupportsAcrylic
        {
            get { return Environment.OSVersion.Version.Build >= 22621 && !SystemParameters.HighContrast; }
        }

        public static void ConfigureDialog(Window window)
        {
            window.SourceInitialized += (sender, args) =>
            {
                if (Apply(window,false))
                    window.Background = new SolidColorBrush(Color.FromArgb(238, 242, 246, 253));
            };
        }

        internal static void ApplySettingsTheme(Window window,bool dark)
        {
            if (new WindowInteropHelper(window).Handle==IntPtr.Zero) return;
            var color=((SolidColorBrush)window.Resources["SettingsBase"]).Color;
            if (Apply(window,dark)) color.A=242;
            window.Background=new SolidColorBrush(color);
        }

        private static bool Apply(Window window,bool dark)
        {
            var handle = new WindowInteropHelper(window).Handle;
            int enabled = dark ? 1 : 0;
            bool acrylic=SupportsAcrylic;
            if(Native!=null)
            {
                if(Native(handle,enabled,acrylic ? 1 : 0)==0) return false;
            }
            else if(!ApplyManaged(handle,enabled,acrylic)) return false;
            HwndSource.FromHwnd(handle).CompositionTarget.BackgroundColor = Colors.Transparent;
            return true;
        }

        private static bool ApplyManaged(IntPtr handle,int enabled,bool acrylic)
        {
            if (DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
            if(!acrylic) return false;
            int material = DesktopAcrylic;
            if (DwmSetWindowAttribute(handle, SystemBackdropType, ref material, sizeof(int)) != 0) return false;
            // Extend the system material through the client area underneath WPF's translucent brushes.
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            return DwmExtendFrameIntoClientArea(handle, ref margins) == 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins { public int Left, Right, Top, Bottom; }
        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
