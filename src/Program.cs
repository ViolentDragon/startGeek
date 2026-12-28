using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: AssemblyTitle("启格 · 软件收纳")]
[assembly: AssemblyProduct("启格")]

namespace Qige
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if(args.Length==1 && args[0]==WindowsTaskbar.Argument) { Environment.ExitCode=WindowsTaskbar.Serve(); return; }
            bool startup=args.Length>0 && args[0]=="--startup";
            try
            {
                if (args.Length>0 && args[0]==AppUpdate.InstallArgument) { Environment.ExitCode=UpgradeAssistant.RunInstall(args); return; }
                if (args.Length == 1 && args[0] == IslandNoticeWorker.Argument) { Environment.ExitCode = IslandNoticeWorker.Serve(); return; }
                bool first;
                using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\Qige.Launcher.Show.15B62A",out first))
                {
                    if(!first) {if(!startup)wake.Set();return;}
                    uint mods=3,key=32;
                    if (startup && args.Length == 3)
                    {
                        uint m,k;
                        if (UInt32.TryParse(args[1],out m) && UInt32.TryParse(args[2],out k) && Preferences.IsValidShortcut(m,k))
                        {
                            mods=m;
                            key=k;
                        }
                    }
                    using(var early=startup?new EarlyHotkey(mods,key):null)
                    {
                    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
                    string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"QigeLauncher");
                    var loginTask=new LoginTask(Assembly.GetExecutingAssembly().Location);
                    using(var launcher=new Launcher(folder,early,loginTask))
                    {
                        launcher.StartIsland();
                        launcher.StartDock();
                        launcher.StartUpdateChecks();
                        AppUpdate.CleanupAfterRestart(args);
                        app.Dispatcher.BeginInvoke(new Action(launcher.RepairLoginTask),DispatcherPriority.ApplicationIdle);
                        var signal=ThreadPool.RegisterWaitForSingleObject(wake,(state,timedOut)=>{
                            if(!app.Dispatcher.HasShutdownStarted)app.Dispatcher.BeginInvoke(new Action(()=>launcher.TogglePanel(true)));
                        },null,Timeout.Infinite,false);
                        try
                        {
                            if(early!=null) early.Activate=()=>launcher.TogglePanel();
                            if(!startup) launcher.Show();
                            else if(early.Queued) launcher.Show();
                            app.Run();
                        }
                        finally {signal.Unregister(null);}
                    }
                    }
                }
            }
            catch(Exception error)
            {
                Environment.ExitCode=1;
                if (!startup)
                    MessageBox.Show(error.GetBaseException().Message,"启格无法启动",MessageBoxButton.OK,MessageBoxImage.Error);
                else
                    System.Diagnostics.Trace.TraceError(error.ToString());
            }
        }
    }
}
