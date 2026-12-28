using System;
using System.Runtime.InteropServices;
using System.Windows.Controls;

namespace Qige
{
    // Explorer owns this preference. Opening the editor or previewing the Dock
    // must never override a change made in Windows Settings.
    internal sealed class WindowsTaskbar
    {
        private const uint GetState=4, SetState=10, AutoHide=1;

        [StructLayout(LayoutKind.Sequential)]
        private struct AppBarData
        {
            internal uint Size;
            internal IntPtr Window;
            internal uint Callback, Edge;
            internal int Left, Top, Right, Bottom;
            internal IntPtr Param;
        }

        [DllImport("shell32.dll")]
        private static extern UIntPtr SHAppBarMessage(uint message,ref AppBarData data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className,string title);

        private static bool? Access(bool? requested)
        {
            var data=new AppBarData { Size=(uint)Marshal.SizeOf(typeof(AppBarData)), Window=FindWindow("Shell_TrayWnd",null) };
            if(data.Window==IntPtr.Zero) return null;
            uint state=SHAppBarMessage(GetState,ref data).ToUInt32();
            bool current=(state & AutoHide)!=0;
            if(!requested.HasValue || requested.Value==current) return current;
            data.Param=new IntPtr((int)(requested.Value ? state|AutoHide : state & ~AutoHide));
            if(SHAppBarMessage(SetState,ref data)==UIntPtr.Zero) return null;
            return (SHAppBarMessage(GetState,ref data).ToUInt32() & AutoHide)!=0;
        }

        private readonly CheckBox toggle;
        private readonly Func<bool?,bool?> access;
        private readonly bool? initial;
        internal bool Changed { get { return initial.HasValue && toggle.IsChecked!=initial; } }

        internal WindowsTaskbar(CheckBox toggle,TextBlock hint,Func<bool?,bool?> access=null)
        {
            this.toggle=toggle;
            this.access=access ?? Access;
            initial=this.access(null);
            toggle.IsChecked=initial==true;
            toggle.IsEnabled=initial.HasValue;
            if(!initial.HasValue) hint.Text="未检测到 Windows 任务栏。请在资源管理器恢复后重新打开设置。";
        }

        internal bool Save(Func<bool> saveLibrary)
        {
            if(!Changed) return saveLibrary();
            bool desired=toggle.IsChecked==true;
            bool? previous=access(null);
            if(previous==desired) return saveLibrary();
            if(!previous.HasValue || access(desired)!=desired)
                throw new InvalidOperationException("无法更改任务栏，请在 Windows 设置中检查任务栏行为。");
            bool saved=false;
            try { saved=saveLibrary(); return saved; }
            finally
            {
                if(!saved && access(previous)!=previous)
                    throw new InvalidOperationException("保存失败，请在 Windows 设置中确认任务栏状态。");
            }
        }
    }
}
