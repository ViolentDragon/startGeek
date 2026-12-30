using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    // External apps belong to the interactive desktop. Only Qige's own workers
    // and managed tools should be started directly by the launcher.
    internal static class DesktopShell
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi,CharSet=CharSet.Unicode)]
        private delegate int ShellAction(int command,string target,string arguments,string directory,int show);
        private static readonly ShellAction Shell=NativeCore.Bind<ShellAction>("qige_explorer");
        internal static bool Native {get{return Shell!=null;}}
        private static int Execute(int command,string path="",string arguments="",string directory="",int show=1)
        {
            int result=Shell(command,path ?? "",arguments ?? "",directory ?? "",show);
            if(result<0) throw new InvalidOperationException("Windows 资源管理器无法打开此项。",new COMException(null,result));
            return result;
        }

        private static readonly Guid ShellWindows = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
        private const int DesktopWindow = 8, NeedDispatch = 1;

        internal static int ListenForWindowEvents(IntPtr window)
        {
            if(WindowEvents.Shell!=null) return WindowEvents.Shell(window,1);
            int message=RegisterWindowMessage("SHELLHOOK");
            return message!=0 && RegisterShellHookWindow(window) ? message : 0;
        }

        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] private static extern bool RegisterShellHookWindow(IntPtr window);
        internal static bool DeregisterShellHookWindow(IntPtr window)
        {
            return WindowEvents.Shell!=null ? WindowEvents.Shell(window,0)!=0 : StopShell(window);
        }
        [DllImport("user32.dll",EntryPoint="DeregisterShellHookWindow")] private static extern bool StopShell(IntPtr window);

        internal static void Open(string target, string arguments = "", string directory = "",
            ProcessWindowStyle style = ProcessWindowStyle.Normal)
        {
            // ShellExecute expects SW_* values, not the ProcessWindowStyle enum.
            int show = style == ProcessWindowStyle.Hidden ? 0 : style == ProcessWindowStyle.Minimized ? 2 :
                style == ProcessWindowStyle.Maximized ? 3 : 1;
            if(Shell!=null) Execute(0,target,arguments,directory,show);
            else WithExplorer(shell=>Automation.Call(shell,"ShellExecute",target,arguments,directory,"",show));
        }

        internal static void OpenExplorer(string arguments, ProcessWindowStyle style = ProcessWindowStyle.Normal)
        {
            Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), arguments, style: style);
        }

        // Explorer automation and shortcut resolution can wait on another process
        // or a network path. Keep COM on an STA without tying up the WPF dispatcher.
        internal static Task RunAsync(Action action)
        {
            var completion = new TaskCompletionSource<bool>();
            var worker = new Thread(() =>
            {
                try { action(); completion.SetResult(true); }
                catch (Exception error) { completion.SetException(error); }
            }) { IsBackground = true, Name = "Qige.Shell" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return completion.Task;
        }

        internal static void ShowRunDialog() { if(Shell!=null) Execute(1); else WithExplorer(shell=>Automation.Call(shell,"FileRun")); }
        internal static void ToggleDesktop() { if(Shell!=null) Execute(2); else WithExplorer(shell=>Automation.Call(shell,"ToggleDesktop")); }

        internal static bool OpenRegisteredApp(string id)
        {
            if(Shell!=null) return Execute(3,id)!=0;
            bool found = false;
            WithExplorer(shell =>
            {
                object folder = null, app = null;
                try
                {
                    folder = Automation.Call(shell,"NameSpace","shell:AppsFolder");
                    if (folder == null) return;
                    app = Automation.Call(folder,"ParseName",id);
                    if (app == null) return;
                    Automation.Call(app,"InvokeVerb","open");
                    found = true;
                }
                finally { Release(app); Release(folder); }
            });
            return found;
        }

        private static void WithExplorer(Action<object> launch)
        {
            object windows = null, desktop = null, view = null, shell = null;
            try
            {
                // Get the desktop's automation object, even with no folder windows open.
                // A locally created Shell.Application could launch the app under Qige.
                windows = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellWindows));
                var byRef=new ParameterModifier(5);
                byRef[0]=byRef[1]=byRef[3]=true;
                desktop=windows.GetType().InvokeMember("FindWindowSW",BindingFlags.InvokeMethod,null,windows,
                    new object[]{0,null,DesktopWindow,0,NeedDispatch},new[]{byRef},null,null);
                if(desktop!=null) view=Automation.Get(desktop,"Document");
                if(view!=null) shell=Automation.Get(view,"Application");
                if (shell == null) throw new InvalidOperationException("Windows 资源管理器暂时不可用，请稍后重试。");
                launch(shell);
            }
            catch (COMException error)
            {
                throw new InvalidOperationException("Windows 资源管理器无法打开此项。", error);
            }
            catch (MissingMemberException error)
            {
                throw new InvalidOperationException("Windows 资源管理器暂时不可用，请稍后重试。", error);
            }
            finally
            {
                Release(shell);
                Release(view);
                Release(desktop);
                Release(windows);
            }
        }

        private static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }

    // Only used if this installation cannot load the packaged native core.
    internal static class Automation
    {
        private static object Invoke(object instance,string member,BindingFlags mode,object[] args)
        {
            try {return instance.GetType().InvokeMember(member,mode,null,instance,args);}
            catch(TargetInvocationException error)
            {
                if(error.InnerException!=null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
        }
        internal static object Get(object instance,string property,params object[] args)
        {return Invoke(instance,property,BindingFlags.GetProperty,args);}
        internal static object Call(object instance,string method,params object[] args)
        {return Invoke(instance,method,BindingFlags.InvokeMethod,args);}
        internal static void Set(object instance,string member,object value)
        {Invoke(instance,member,BindingFlags.SetProperty,new[]{value});}
    }
}
