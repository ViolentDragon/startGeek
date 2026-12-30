using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace Qige
{
    internal static class DesktopServices
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Power
        {
            internal byte Source,Flags,Percent,Saver;
            internal uint Remaining,Full;
            internal bool Present {get{return Flags!=255 && (Flags&128)==0;}}
            internal bool Charging {get{return (Flags&8)!=0;}}
        }

        private delegate int ReadPower(out Power value);
        private delegate int Sleep();
        private delegate int Pointer(out int x,out int y);
        private delegate IntPtr Layout(ushort language);
        private delegate int Choose(IntPtr owner,ref uint value);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Browse(IntPtr owner,string title,[Out] StringBuilder buffer,int n);
        private static readonly ReadPower Battery=NativeCore.Bind<ReadPower>("qige_power_status");
        private static readonly Sleep Suspend=NativeCore.Bind<Sleep>("qige_suspend");
        private static readonly Pointer Position=NativeCore.Bind<Pointer>("qige_pointer");
        private static readonly Layout Keyboard=NativeCore.Bind<Layout>("qige_keyboard_layout");
        private static readonly Choose ColorChooser=NativeCore.Bind<Choose>("qige_color_dialog");
        private static readonly Browse FolderChooser=NativeCore.Bind<Browse>("qige_folder_dialog");
        internal static bool Native {get{return Battery!=null && Suspend!=null && Position!=null &&
            Keyboard!=null && ColorChooser!=null && FolderChooser!=null;}}

        internal static Power PowerStatus
        {
            get
            {
                Power p;
                return (Battery!=null ? Battery(out p) : GetSystemPowerStatus(out p))!=0 ?
                    p : new Power {Flags=255,Percent=255};
            }
        }
        internal static bool RequestSleep()
        {
            return Suspend!=null ? Suspend()!=0 : SetSuspendState(0,0,0)!=0;
        }
        internal static Point PointerPosition
        {
            get
            {
                int x,y;
                if(Position!=null && Position(out x,out y)!=0) return new Point(x,y);
                Point p; GetCursorPos(out p); return p;
            }
        }
        internal static IntPtr KeyboardLayout(ushort language)
        {
            if(Keyboard!=null) return Keyboard(language);
            var list=new IntPtr[256];
            int n=GetKeyboardLayoutList(list.Length,list);
            for(int i=0;i<n;i++) if(unchecked((ushort)list[i].ToInt64())==language) return list[i];
            return IntPtr.Zero;
        }
        internal static bool PickColor(IntPtr owner,ref uint value)
        {
            if(ColorChooser!=null) return ColorChooser(owner,ref value)!=0;
            var colors=Marshal.AllocHGlobal(16*4);
            try
            {
                for(int i=0;i<16;i++) Marshal.WriteInt32(colors,i*4,0xffffff);
                var info=new ChooseInfo {Size=Marshal.SizeOf(typeof(ChooseInfo)),Owner=owner,
                    Color=value,Custom=colors,Flags=3};
                if(!ChooseColorW(ref info)) return false;
                value=info.Color;
                return true;
            }
            finally {Marshal.FreeHGlobal(colors);}
        }
        internal static string PickFolder(IntPtr owner,string title)
        {
            var path=new StringBuilder(260);
            if(FolderChooser!=null)
                return FolderChooser(owner,title,path,path.Capacity)!=0 ? path.ToString() : null;
            var dialog=new BrowseInfo {Owner=owner,Title=title,Flags=0x241};
            var pidl=SHBrowseForFolderW(ref dialog);
            if(pidl==IntPtr.Zero) return null;
            try {return SHGetPathFromIDListW(pidl,path) ? path.ToString() : null;}
            finally {Marshal.FreeCoTaskMem(pidl);}
        }

        // Direct Win32 fallback for installations with native DLL loading restricted.
        [StructLayout(LayoutKind.Sequential)]
        private struct ChooseInfo
        {
            internal int Size;
            internal IntPtr Owner,Instance;
            internal uint Color;
            internal IntPtr Custom;
            internal int Flags;
            internal IntPtr Param,Hook,Template;
        }
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        private struct BrowseInfo
        {
            internal IntPtr Owner,Root,Display;
            internal string Title;
            internal int Flags;
            internal IntPtr Callback,Param;
            internal int Index;
        }
        [DllImport("kernel32.dll")] private static extern int GetSystemPowerStatus(out Power p);
        [DllImport("powrprof.dll")] private static extern byte SetSuspendState(byte h,byte force,byte wake);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point p);
        [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int n,[Out] IntPtr[] items);
        [DllImport("comdlg32.dll")] private static extern bool ChooseColorW(ref ChooseInfo info);
        [DllImport("shell32.dll")] private static extern IntPtr SHBrowseForFolderW(ref BrowseInfo info);
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern bool SHGetPathFromIDListW(IntPtr pidl,StringBuilder buffer);
    }
}
