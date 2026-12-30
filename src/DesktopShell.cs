using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Qige
{
    // External apps belong to the interactive desktop. Only Qige's own workers
    // and managed tools should be started directly by the launcher.
    internal static class DesktopShell
    {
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
            WithExplorer(shell => shell.ShellExecute(target, arguments, directory, "", show));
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

        internal static void ShowRunDialog() { WithExplorer(shell=>shell.FileRun()); }
        internal static void ToggleDesktop() { WithExplorer(shell=>shell.ToggleDesktop()); }

        internal static bool OpenRegisteredApp(string id)
        {
            bool found = false;
            WithExplorer(shell =>
            {
                object folder = null, app = null;
                try
                {
                    folder = shell.NameSpace("shell:AppsFolder");
                    if (folder == null) return;
                    app = ((dynamic)folder).ParseName(id);
                    if (app == null) return;
                    ((dynamic)app).InvokeVerb("open");
                    found = true;
                }
                finally { Release(app); Release(folder); }
            });
            return found;
        }

        private static void WithExplorer(Action<dynamic> launch)
        {
            object windows = null, desktop = null, view = null, shell = null;
            try
            {
                // Get the desktop's automation object, even with no folder windows open.
                // A locally created Shell.Application could launch the app under Qige.
                windows = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellWindows));
                object location = 0, root = null;
                int handle;
                desktop = ((dynamic)windows).FindWindowSW(ref location, ref root, DesktopWindow, out handle, NeedDispatch);
                if (desktop != null) view = ((dynamic)desktop).Document;
                if (view != null) shell = ((dynamic)view).Application;
                if (shell == null) throw new InvalidOperationException("Windows 资源管理器暂时不可用，请稍后重试。");
                launch(shell);
            }
            catch (COMException error)
            {
                throw new InvalidOperationException("Windows 资源管理器无法打开此项。", error);
            }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException error)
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
}
