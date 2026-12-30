using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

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
            if(Handle==IntPtr.Zero)
            {
                fallback=new CompatibilityIcon(invoke);
                Handle=fallback.Handle;
            }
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

        // Restricted installations still need a way to reopen or exit the app.
        private sealed class CompatibilityIcon : IDisposable
        {
            [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
            private struct Data
            {
                internal int Size;
                internal IntPtr Owner;
                internal uint Id,Flags,Message;
                internal IntPtr Image;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string Tip;
                internal uint State,Mask;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)] internal string Text;
                internal uint Timeout;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] internal string Caption;
                internal uint Kind;
                internal Guid Guid;
                internal IntPtr Balloon;
            }
            private readonly HwndSource window;
            private readonly Action<int> command;
            private readonly int created=RegisterWindowMessageW("TaskbarCreated");
            private readonly DispatcherTimer retry=new DispatcherTimer {Interval=TimeSpan.FromSeconds(5)};
            internal IntPtr Handle {get{return window.Handle;}}
            internal CompatibilityIcon(Action<int> command)
            {
                this.command=command;
                window=new HwndSource(new HwndSourceParameters("Qige.Tray")
                    {WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x80,Width=1,Height=1});
                window.AddHook(Hook);
                retry.Tick+=(s,e)=>Register();
                Register();
            }
            private Data Item()
            {
                return new Data {Size=Marshal.SizeOf(typeof(Data)),Owner=Handle,Id=1};
            }
            private void Register()
            {
                var data=Item();
                data.Flags=7;
                data.Message=0x8012;
                data.Image=LoadIconW(GetModuleHandleW(null),new IntPtr(32512));
                data.Tip="启格 · 软件收纳";
                if(Shell_NotifyIconW(0,ref data) || Shell_NotifyIconW(1,ref data)) retry.Stop();
                else retry.Start();
            }
            private IntPtr Hook(IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled)
            {
                if(created!=0 && message==created) Register();
                if(message==0x8012 && w==new IntPtr(1))
                {
                    int id=0;
                    if(l==new IntPtr(0x202)) id=4;
                    if(l==new IntPtr(0x205)) id=Popup();
                    if(id>0 && id<=4) window.Dispatcher.BeginInvoke(new Action(()=>command(id)));
                    handled=true;
                }
                return IntPtr.Zero;
            }
            private int Popup()
            {
                var menu=CreatePopupMenu();
                if(menu==IntPtr.Zero) return 0;
                try
                {
                    AppendMenuW(menu,0,new UIntPtr(1),"打开启格");
                    AppendMenuW(menu,0,new UIntPtr(2),"设置");
                    AppendMenuW(menu,0,new UIntPtr(3),"退出");
                    var p=DesktopServices.PointerPosition;
                    SetForegroundWindow(Handle);
                    int id=TrackPopupMenuEx(menu,0x182,p.X,p.Y,Handle,IntPtr.Zero);
                    PostMessageW(Handle,0,IntPtr.Zero,IntPtr.Zero);
                    return id;
                }
                finally {DestroyMenu(menu);}
            }
            internal void Show(uint timeout,string title,string text)
            {
                var data=Item();
                data.Flags=16;data.Kind=1;data.Timeout=timeout;data.Caption=title;data.Text=text;
                Shell_NotifyIconW(1,ref data);
            }
            public void Dispose()
            {
                retry.Stop();
                var data=Item();
                Shell_NotifyIconW(2,ref data);
                window.Dispose();
            }
            [DllImport("shell32.dll")] private static extern bool Shell_NotifyIconW(int op,ref Data data);
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern IntPtr GetModuleHandleW(string name);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern int RegisterWindowMessageW(string name);
            [DllImport("user32.dll")] private static extern IntPtr LoadIconW(IntPtr module,IntPtr id);
            [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] private static extern bool AppendMenuW(IntPtr menu,int flags,UIntPtr id,string label);
            [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
            [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window,uint msg,IntPtr w,IntPtr l);
            [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu,int flags,int x,int y,IntPtr window,IntPtr state);
            [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
        }
    }
}
