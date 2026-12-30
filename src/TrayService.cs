using System;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;

namespace Qige
{
    // The owner receives only command IDs. The native shell window handles
    // icon lifetime, Explorer restarts, menu input and rendering on its thread.
    internal sealed class TrayService : IDisposable
    {
        internal const int CommandMessage=0x8119;
        private delegate IntPtr Open(IntPtr receiver);
        private delegate void Close(IntPtr window);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int Info(IntPtr window,string title,string text,uint timeout);
        private static readonly Open Create=NativeCore.Bind<Open>("qige_tray_open");
        private static readonly Close Destroy=NativeCore.Bind<Close>("qige_tray_close");
        private static readonly Info Notify=NativeCore.Bind<Info>("qige_tray_info");
        private readonly Action<int> invoke;
        private readonly CompatibilityIcon fallback;
        internal IntPtr Handle {get;private set;}
        internal bool Visible {get;private set;}

        internal TrayService(IntPtr receiver,Action<int> invoke)
        {
            this.invoke=invoke;
            if(Create!=null && Destroy!=null && Notify!=null) Handle=Create(receiver);
            if(Handle==IntPtr.Zero) fallback=new CompatibilityIcon(invoke);
            Visible=true;
        }

        internal void ShowBalloonTip(uint milliseconds,string caption,string text)
        {
            if(!Visible) return;
            if(fallback==null) Notify(Handle,caption,text,milliseconds);
            else fallback.Show(milliseconds,caption,text);
        }

        internal bool Dispatch(IntPtr sender,int command)
        {
            if(!Visible || sender!=Handle || command<1 || command>4) return false;
            invoke(command);
            return true;
        }

        public void Dispose()
        {
            if(!Visible) return;
            Visible=false;
            if(fallback==null) Destroy(Handle);
            else fallback.Dispose();
            Handle=IntPtr.Zero;
        }

        // Do not initialize WinForms or GDI+ on the native startup path.
        private sealed class CompatibilityIcon : IDisposable
        {
            private readonly Forms.NotifyIcon tray=new Forms.NotifyIcon();
            private readonly System.Drawing.Icon image=
                System.Drawing.Icon.ExtractAssociatedIcon(typeof(TrayService).Assembly.Location);
            internal CompatibilityIcon(Action<int> command)
            {
                tray.Icon=image ?? System.Drawing.SystemIcons.Application;
                tray.Text="启格 · 软件收纳";
                var menu=new Forms.ContextMenuStrip();
                menu.Items.Add("打开启格",null,(s,e)=>command(1)).Tag="\uE71D";
                menu.Items.Add("设置",null,(s,e)=>command(2)).Tag="\uE713";
                menu.Items.Add("退出",null,(s,e)=>command(3)).Tag="\uE7E8";
                if(!Forms.SystemInformation.HighContrast) new TrayMenuRenderer(menu);
                tray.ContextMenuStrip=menu;
                tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left) command(4);};
                tray.Visible=true;
            }
            internal void Show(uint timeout,string title,string text)
            {tray.ShowBalloonTip((int)timeout,title,text,Forms.ToolTipIcon.Info);}
            public void Dispose()
            {
                tray.Visible=false;
                var menu=tray.ContextMenuStrip;
                tray.Dispose();
                menu.Dispose();
                if(image!=null) image.Dispose();
            }
        }
    }
}
