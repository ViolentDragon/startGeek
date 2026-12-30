using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Qige
{
    // The Rust window dispatches on the thread that created it. Existing
    // visible WPF windows can also supply a borrowed event source.
    internal sealed class WindowEvents : IDisposable
    {
        private delegate int Dispatch(IntPtr hwnd,int message,IntPtr w,IntPtr l);
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate IntPtr Create(string name,Dispatch dispatch);
        private delegate int Destroy(IntPtr hwnd);
        private delegate int Hotkey(IntPtr hwnd,int id,uint mods,uint key);
        internal delegate int Listen(IntPtr hwnd,int enabled);
        internal delegate IntPtr Devices(IntPtr hwnd,IntPtr registration,ref Guid device);
        internal delegate int Activate(IntPtr hwnd,int action);
        private static readonly Create Open=NativeCore.Bind<Create>("qige_message_window");
        private static readonly Destroy Close=NativeCore.Bind<Destroy>("qige_end_window");
        private static readonly Hotkey Bind=NativeCore.Bind<Hotkey>("qige_register_key");
        internal static readonly Listen Shell=NativeCore.Bind<Listen>("qige_shell_events");
        internal static readonly Devices Device=NativeCore.Bind<Devices>("qige_device_events");
        internal static readonly Activate Widget=NativeCore.Bind<Activate>("qige_widget");
        private static readonly Dispatch Callback=Route;
        [ThreadStatic] private static Dictionary<IntPtr,WindowEvents> windows;
        private readonly HwndSource source;
        private readonly bool borrowed;
        private HwndSourceHook hooks;
        internal IntPtr Handle {get;private set;}
        internal Dispatcher Dispatcher {get;private set;}
        internal bool Native {get{return source==null && Handle!=IntPtr.Zero;}}
        internal bool IsDisposed {get{return Handle==IntPtr.Zero || (source!=null && source.IsDisposed);}}

        internal WindowEvents(string name)
        {
            Dispatcher=Dispatcher.CurrentDispatcher;
            if(Open!=null && Close!=null) Handle=Open(name,Callback);
            if(Handle==IntPtr.Zero)
            {
                source=new HwndSource(new HwndSourceParameters(name){ParentWindow=new IntPtr(-3)});
                Handle=source.Handle;
                return;
            }
            if(windows==null) windows=new Dictionary<IntPtr,WindowEvents>();
            windows.Add(Handle,this);
        }
        private WindowEvents(HwndSource existing)
        {
            borrowed=true;
            source=existing;
            Handle=existing.Handle;
            Dispatcher=existing.Dispatcher;
        }
        public static implicit operator WindowEvents(HwndSource existing)
        {
            return existing==null ? null : new WindowEvents(existing);
        }

        private static int Route(IntPtr handle,int message,IntPtr w,IntPtr l)
        {
            WindowEvents window;
            if(windows==null || !windows.TryGetValue(handle,out window)) return 0;
            try
            {
                var handler=window.hooks;
                bool handled=false;
                if(handler!=null) handler(handle,message,w,l,ref handled);
                return handled ? 1 : 0;
            }
            catch(Exception ex)
            {
                // Never unwind through the Win32 subclass procedure.
                System.Diagnostics.Trace.TraceError(ex.ToString());
                return 0;
            }
        }
        internal void AddHook(HwndSourceHook hook)
        {
            if(source!=null) source.AddHook(hook);
            else hooks+=hook;
        }
        internal void RemoveHook(HwndSourceHook hook)
        {
            if(source!=null) source.RemoveHook(hook);
            else hooks-=hook;
        }
        internal bool Register(int id,uint mods,uint key)
        {
            if(IsDisposed || key==0) return false;
            return Bind!=null ? Bind(Handle,id,mods,key)!=0 : RegisterHotKey(Handle,id,mods|0x4000,key);
        }
        internal void Unregister(int id)
        {
            if(IsDisposed) return;
            if(Bind!=null) Bind(Handle,id,0,0);
            else UnregisterHotKey(Handle,id);
        }
        public void Dispose()
        {
            if(borrowed || Handle==IntPtr.Zero) return;
            Dispatcher.VerifyAccess();
            if(source==null)
            {
                windows.Remove(Handle);
                hooks=null;
                Close(Handle);
            }
            else source.Dispose();
            Handle=IntPtr.Zero;
        }
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd,int id,uint mods,uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd,int id);
    }
}
