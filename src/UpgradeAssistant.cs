using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Microsoft.Win32;

#if QIGE_UPGRADE_ASSISTANT
[assembly: AssemblyTitle("启格升级助手")]
[assembly: AssemblyProduct("启格升级助手")]
#endif

namespace Qige
{
    internal static class UpgradeAssistant
    {
        private static Window LoadWindow()
        {
            Window window;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("UpgradeAssistant.xaml"))
                window=(Window)XamlReader.Load(stream);
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("QigeLogo.xaml"))
                window.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
            return window;
        }

#if !QIGE_UPGRADE_ASSISTANT
        // The launcher already chose the path and verified the download. The embedded
        // assistant never searches for another instance, asks again or accesses the network.
        internal static Window InstallWindow(string target)
        {
            var window=LoadWindow();
            ((TextBlock)window.FindName("Heading")).Text="正在更新启格";
            ((TextBlock)window.FindName("Installed")).Text="启格 "+AppUpdate.CurrentVersion;
            ((TextBlock)window.FindName("Location")).Text=target;
            ((TextBlock)window.FindName("Status")).Text="准备安装，完成后会自动重启启格。";
            foreach(string name in new[]{"Choose","Cancel","Upgrade"})
                ((Button)window.FindName(name)).Visibility=Visibility.Collapsed;
            var bar=(ProgressBar)window.FindName("Progress");
            bar.Visibility=Visibility.Visible;
            bar.IsIndeterminate=true;
            return window;
        }

        internal static int RunInstall(string[] args,Action<string> reportError=null)
        {
            var window=InstallWindow(args.Length>3 ? args[3] : "");
            var status=(TextBlock)window.FindName("Status");
            int result=1;
            bool running=true;
            window.Closing+=(s,e)=>e.Cancel=running;
            window.Loaded+=async (s,e)=>{
                string error=null;
                var progress=new Progress<string>(step=>{
                    if(running) status.Text=step+"…\n安装完成后会自动重启启格。";
                });
                result=await Task.Run(()=>AppUpdate.Install(args,message=>error=message,progress));
                running=false;
                if(result==0 || reportError!=null)
                {
                    if(error!=null) reportError(error);
                    window.Close();
                    return;
                }
                ((TextBlock)window.FindName("Heading")).Text="更新未完成";
                ((ProgressBar)window.FindName("Progress")).Visibility=Visibility.Collapsed;
                status.Text=error;
                var close=(Button)window.FindName("Upgrade");
                close.Content="关闭";
                close.IsEnabled=true;
                close.Visibility=Visibility.Visible;
                close.Click+=(sender,ev)=>window.Close();
            };
            window.ShowDialog();
            return result;
        }
#else
        // Validate the selected launcher independently of its display name.
        internal static Version Inspect(string file)
        {
            var info=FileVersionInfo.GetVersionInfo(file);
            if(info.ProductName!="启格" || !String.Equals(info.OriginalFilename,"Qige.exe",StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetExtension(file),".exe",StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(file) & FileAttributes.ReparsePoint)!=0 ||
                Path.GetFileName(Path.GetDirectoryName(file)).StartsWith(".qige-update-",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择正在使用的启格程序文件。");
            var assembly=AssemblyName.GetAssemblyName(file);
            if(assembly.Name!="Qige" || assembly.Version!=new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart,0))
                throw new InvalidDataException("无法核对原程序的产品信息。");
            return new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart);
        }

        internal static string Fingerprint(string file)
        {
            using(var stream=File.OpenRead(file))
            using(var hash=SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream));
        }

        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int id);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);

        // The hotkey window exists even when the panel has been released to the tray.
        internal static Process Running()
        {
            foreach(string title in new[]{"Qige.Hotkey","启格 · 软件收纳","启格设置","启格灵动岛","启格 Dock"})
            {
                var handle=FindWindowEx(title=="Qige.Hotkey" ? new IntPtr(-3) : IntPtr.Zero,IntPtr.Zero,null,title);
                int id;
                if(handle==IntPtr.Zero || GetWindowThreadProcessId(handle,out id)==0) continue;
                Process process=null;
                try
                {
                    process=Process.GetProcessById(id);
                    Inspect(process.MainModule.FileName);
                    return process;
                }
                catch(ArgumentException) {}
                catch(InvalidOperationException) {}
                catch(Win32Exception) {}
                catch(IOException) {}
                catch(InvalidDataException) {}
                catch(UnauthorizedAccessException) {}
                catch(BadImageFormatException) {}
                if(process!=null) process.Dispose();
            }
            return null;
        }

        private static void StartInstalled(string path)
        {
            using(var next=Process.Start(new ProcessStartInfo(path)
                { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(path) }))
                if(next==null || next.WaitForExit(1800)) throw new IOException("新版未能正常启动。");
        }

        // All three paths are on the same volume. Never clean a backup if restoration failed.
        internal static void Install(string target,string originalHash,string stage,UpdateRelease release,Action<string> launch)
        {
            string package=Path.Combine(stage,"Qige.exe"), backup=Path.Combine(stage,"previous.exe");
            if(Inspect(target)>=release.Version || Fingerprint(target)!=originalHash)
                throw new InvalidDataException("原程序已发生变化，请重新选择。");
            AppUpdate.VerifyPackage(package,release.Version,release.Hash);
            bool installed=false;
            try
            {
                AppUpdate.ReplaceWhenUnlocked(package,target,backup);
                installed=true;
                AppUpdate.VerifyPackage(target,release.Version,release.Hash);
                launch(target);
            }
            catch(Exception error)
            {
                if(!File.Exists(backup)) throw;
                try
                {
                    if(installed && File.Exists(target)) AppUpdate.ReplaceWhenUnlocked(backup,target,package);
                    else File.Move(backup,target);
                }
                catch(Exception rollback)
                {
                    throw new IOException("未能自动还原，请保留旧版备份。\n"+backup+"\n"+rollback.Message);
                }
                throw new IOException(error.Message+" 已恢复旧版。");
            }
        }

        internal static Window CreateWindow(string initialPath=null,Func<CancellationToken,Version,Task<UpdateRelease>> check=null,
            Func<Process> findRunning=null,Action<string> launch=null)
        {
            var window=LoadWindow();
            var heading=(TextBlock)window.FindName("Heading");
            var installed=(TextBlock)window.FindName("Installed");
            var location=(TextBlock)window.FindName("Location");
            var status=(TextBlock)window.FindName("Status");
            var progress=(ProgressBar)window.FindName("Progress");
            var choose=(Button)window.FindName("Choose");
            var changes=(Expander)window.FindName("ChangesPanel");
            var changeText=(TextBlock)window.FindName("ChangeText");
            var upgrade=(Button)window.FindName("Upgrade");
            var cancel=(Button)window.FindName("Cancel");
            string target=null;
            Version version=null;
            UpdateRelease release=null;
            if(check==null) check=AppUpdate.Check;
            if(findRunning==null) findRunning=Running;
            if(launch==null) launch=StartInstalled;
            CancellationTokenSource operation=null;
            bool committing=false;
            Func<string,Task> select=async path=>{
                target=null;
                changes.IsExpanded=false;
                changes.Visibility=Visibility.Collapsed;
                release=null;
                upgrade.IsEnabled=false;
                upgrade.Content="立即更新";
                heading.Text="更新到最新版";
                installed.Text="选择要升级的启格";
                location.Text=path;
                try
                {
                    version=Inspect(path);
                    installed.Text="启格 "+version;
                    target=path;
                    operation=new CancellationTokenSource();
                    choose.IsEnabled=false;
                    status.Text="正在检查最新正式版…";
                    release=await check(operation.Token,version);
                    operation.Token.ThrowIfCancellationRequested();
                    changeText.Text=release.Changes ?? "";
                    if(changeText.Text.Length>0) changes.Visibility=Visibility.Visible;
                    if(version>=release.Version)
                    {
                        heading.Text="无需更新";
                        status.Text="最新正式版为 "+release.Version+"，当前程序无需更新。";
                        return;
                    }
                    heading.Text="更新到启格 "+release.Version;
                    upgrade.IsEnabled=true;
                    var transfer=UpdateProgress.Initial(release);
                    status.Text="本次下载"+transfer.Kind+" "+transfer.Size+"，校验后自动重启启格。\n请先保存设置。升级会保留原文件名和收纳库。";
                }
                catch(Exception e)
                {
                    release=null;
                    status.Text=e is OperationCanceledException ? "版本检查已取消或超时。" : e.Message;
                    if(target!=null) { upgrade.Content="重新检查"; upgrade.IsEnabled=true; }
                }
                finally
                {
                    choose.IsEnabled=true;
                    if(operation!=null) { operation.Dispose(); operation=null; }
                }
            };
            choose.Click+=async (s,e)=>{
                var picker=new OpenFileDialog { Title="选择原来的启格程序", Filter="启格程序 (*.exe)|*.exe" };
                if(picker.ShowDialog(window)==true) await select(picker.FileName);
            };
            status.Text="未检测到正在运行的启格，请选择原程序。";
            window.Loaded+=async (s,e)=>{
                try
                {
                    if(initialPath==null)
                        using(var running=findRunning()) if(running!=null) initialPath=running.MainModule.FileName;
                    if(initialPath!=null) await select(initialPath);
                }
                catch(Win32Exception) {} catch(InvalidOperationException) {}
            };
            window.Closing+=(s,e)=>{
                if(operation==null) return;
                e.Cancel=true;
                if(!committing) operation.Cancel();
            };
            cancel.Click+=(s,e)=>window.Close();
            upgrade.Click+=async (s,e)=>{
                if(target==null || operation!=null) return;
                if(release==null) { await select(target); return; }
                operation=new CancellationTokenSource();
                var token=operation.Token;
                choose.IsEnabled=upgrade.IsEnabled=false;
                progress.Visibility=Visibility.Visible;
                progress.Value=0;
                string stage=Path.Combine(Path.GetDirectoryName(target),".qige-update-"+Guid.NewGuid().ToString("N"));
                bool success=false;
                try
                {
                    status.Text=UpdateProgress.Initial(release).Label;
                    if(Inspect(target)!=version) throw new IOException("原版本已变化，请重新选择程序。");
                    var originalHash=await Task.Run(()=>Fingerprint(target),token);
                    Directory.CreateDirectory(stage);
                    var report=new Progress<UpdateProgress>(value=>{
                        if(operation==null || operation.Token!=token || committing) return;
                        progress.Value=value.Percent;
                        status.Text=value.Label+(value.Percent==100 ? "\n正在校验安装包…" : "");
                    });
                    await AppUpdate.DownloadPackage(release,target,Path.Combine(stage,"Qige.exe"),report,token);
                    token.ThrowIfCancellationRequested();
                    using(var running=findRunning())
                    {
                        if(running!=null)
                        {
                            if(!String.Equals(running.MainModule.FileName,target,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("正在运行的启格与所选路径不同。请退出其他启格后重试。");
                            // Only close a matching, enabled main panel. Never kill a process or discard a settings dialog.
                            int id;
                            var panel=FindWindowEx(IntPtr.Zero,IntPtr.Zero,null,"启格 · 软件收纳");
                            if(GetWindowThreadProcessId(panel,out id)!=0 &&
                                id==running.Id && IsWindowEnabled(panel)) PostMessage(panel,0x0010,IntPtr.Zero,IntPtr.Zero);
                            status.Text="下载已完成。若启格仍在运行，请右键托盘里的启格图标选择「退出」，随后会自动继续。";
                            while(!running.HasExited) await Task.Delay(250,token);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    committing=true;
                    cancel.IsEnabled=false;
                    status.Text="正在原位置安装并启动启格…";
                    await Task.Run(()=>Install(target,originalHash,stage,release,launch));
                    success=true;
                    heading.Text="已更新到启格 "+release.Version;
                    installed.Text="启格 "+release.Version;
                    status.Text="新版启格已启动。下次可在「设置 → 关于」中直接更新。";
                    upgrade.Visibility=choose.Visibility=Visibility.Collapsed;
                    cancel.Content="完成";
                }
                catch(OperationCanceledException) { status.Text="升级已取消。"; }
                catch(UnauthorizedAccessException) { status.Text="请确认你有权限修改上方的程序文件和所在文件夹。"; }
                catch(Exception error) { status.Text=error.Message; }
                finally
                {
                    if(success || !File.Exists(Path.Combine(stage,"previous.exe"))) AppUpdate.CleanStage(stage);
                    progress.Visibility=Visibility.Collapsed;
                    committing=false;
                    cancel.IsEnabled=true;
                    choose.IsEnabled=upgrade.IsEnabled=!success;
                    operation.Dispose();
                    operation=null;
                }
            };
            return window;
        }

        [STAThread]
        public static int Main()
        {
            bool first;
            using(var single=new Mutex(false,@"Local\Qige.UpgradeAssistant",out first))
            {
                if(!first)
                {
                    var notice=LoadWindow();
                    ((TextBlock)notice.FindName("Heading")).Text="升级助手已打开";
                    ((FrameworkElement)notice.FindName("Package")).Visibility=Visibility.Collapsed;
                    ((TextBlock)notice.FindName("Status")).Text="请在已打开的窗口中继续更新。";
                    ((Button)notice.FindName("Upgrade")).Visibility=Visibility.Collapsed;
                    var close=(Button)notice.FindName("Cancel");
                    close.Content="知道了";
                    close.IsDefault=close.IsCancel=true;
                    close.Click+=(s,e)=>notice.Close();
                    notice.ShowDialog();
                    return 0;
                }
                return new Application().Run(CreateWindow());
            }
        }
#endif
    }
}
