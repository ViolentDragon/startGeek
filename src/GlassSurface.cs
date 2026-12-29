using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Qige
{
    internal static class GlassSurface
    {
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
                SetTitleBar(window,false);
                if (SupportsAcrylic && ApplyAcrylic(window))
                    window.Background = new SolidColorBrush(Color.FromArgb(238, 242, 246, 253));
            };
        }

        internal static void ApplySettingsTheme(Window window,bool dark)
        {
            if (new WindowInteropHelper(window).Handle==IntPtr.Zero) return;
            SetTitleBar(window,dark);
            var color=((SolidColorBrush)window.Resources["SettingsBase"]).Color;
            if (SupportsAcrylic && ApplyAcrylic(window)) color.A=242;
            window.Background=new SolidColorBrush(color);
        }

        private static void SetTitleBar(Window window,bool dark)
        {
            var handle = new WindowInteropHelper(window).Handle;
            int enabled = dark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
        }

        private static bool ApplyAcrylic(Window window)
        {
            var handle = new WindowInteropHelper(window).Handle;
            int material = DesktopAcrylic;
            if (DwmSetWindowAttribute(handle, SystemBackdropType, ref material, sizeof(int)) != 0) return false;
            int dark = 0;
            DwmSetWindowAttribute(handle, ImmersiveDarkMode, ref dark, sizeof(int));
            // Extend the system material through the client area underneath WPF's translucent brushes.
            var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            if (DwmExtendFrameIntoClientArea(handle, ref margins) != 0) return false;
            HwndSource.FromHwnd(handle).CompositionTarget.BackgroundColor = Colors.Transparent;
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins { public int Left, Right, Top, Bottom; }
        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
