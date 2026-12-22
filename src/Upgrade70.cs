#if QIGE_UPGRADE70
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

[assembly: AssemblyTitle("启格升级助手")]
[assembly: AssemblyProduct("启格升级助手")]
[assembly: AssemblyVersion("3.2.70.0")]

namespace Qige
{
    // This separate executable runs outside the old launcher's update process.
    // Pin the original assets so a newer "latest" release cannot change this upgrade.
    internal static class Upgrade70
    {
        internal static readonly Version Destination=new Version(3,2,70);
        internal const string Digest="92fb394831314bfb987558509ff56e99cd1b69e1e80535e045d368c939ceb8db";

        internal static UpdateRelease Release(Version from)
        {
            var release=AppUpdate.FromMetadata(Destination,34571776,Digest);
            if(!UpdateDelta.Supports(from,Destination)) return release;
            var patch=new UpdateAsset { Download=new Uri(release.Download,UpdateDelta.AssetName(from)) };
            switch(from.Build)
            {
                case 67: patch.Size=1178471; patch.Hash="6b6a71a7642566814856a579bb7e5965aa0d605153f7bf01a903c1de0d1e33dd"; break;
                case 68: patch.Size=1157310; patch.Hash="81a73bf0d48fcfe583e74dc2763c0939212bf90641f6fd88251907966d9c6f18"; break;
                case 69: patch.Size=68163; patch.Hash="c69da0dc4cd8429d4052d78ff0ef05643306c884755ceab418c276ffdfc2ba0f"; break;
                default: return release;
            }
            release.Delta=patch;
            return release;
        }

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
        internal static void Install(string target,string originalHash,string stage,Action<string> launch)
        {
            string package=Path.Combine(stage,"Qige.exe"), backup=Path.Combine(stage,"previous.exe");
            if(Inspect(target)>=Destination || Fingerprint(target)!=originalHash)
                throw new InvalidDataException("原程序已发生变化，请重新选择。");
            AppUpdate.VerifyPackage(package,Destination,Digest);
            bool installed=false;
            try
            {
                AppUpdate.ReplaceWhenUnlocked(package,target,backup);
                installed=true;
                AppUpdate.VerifyPackage(target,Destination,Digest);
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

        internal static Window CreateWindow(string initialPath=null)
        {
            Window window;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Upgrade70.xaml"))
                window=(Window)XamlReader.Load(stream);
            var heading=(TextBlock)window.FindName("Heading");
            var installed=(TextBlock)window.FindName("Installed");
            var location=(TextBlock)window.FindName("Location");
            var status=(TextBlock)window.FindName("Status");
            var progress=(ProgressBar)window.FindName("Progress");
            var choose=(Button)window.FindName("Choose");
            var upgrade=(Button)window.FindName("Upgrade");
            var cancel=(Button)window.FindName("Cancel");
            string target=null;
            Version version=null;
            CancellationTokenSource operation=null;
            bool committing=false;
            Action<string> select=path=>{
                target=null;
                upgrade.IsEnabled=false;
                installed.Text="选择要升级的启格";
                location.Text=path;
                try
                {
                    version=Inspect(path);
                    installed.Text="启格 "+version;
                    if(version>=Destination)
                    {
                        status.Text="当前版本已是 3.2.70 或更新版本，无需升级。";
                        return;
                    }
                    target=path;
                    upgrade.IsEnabled=true;
                    var transfer=UpdateProgress.Initial(Release(version));
                    status.Text="本次下载"+transfer.Kind+" "+transfer.Size+"，校验后自动重启启格。\n请先保存设置。升级会保留原文件名和收纳库。";
                }
                catch(Exception e) { status.Text=e.Message; }
            };
            choose.Click+=(s,e)=>{
                var picker=new OpenFileDialog { Title="选择原来的启格程序", Filter="启格程序 (*.exe)|*.exe" };
                if(picker.ShowDialog(window)==true) select(picker.FileName);
            };
            status.Text="未检测到正在运行的启格，请选择原程序。";
            try
            {
                if(initialPath!=null) select(initialPath);
                else using(var running=Running()) if(running!=null) select(running.MainModule.FileName);
            }
            catch(Win32Exception) {} catch(InvalidOperationException) {}
            window.Closing+=(s,e)=>{
                if(operation==null) return;
                e.Cancel=true;
                if(!committing) operation.Cancel();
            };
            cancel.Click+=(s,e)=>window.Close();
            upgrade.Click+=async (s,e)=>{
                if(target==null || operation!=null) return;
                operation=new CancellationTokenSource();
                var token=operation.Token;
                choose.IsEnabled=upgrade.IsEnabled=false;
                progress.Visibility=Visibility.Visible;
                progress.Value=0;
                string stage=Path.Combine(Path.GetDirectoryName(target),".qige-update-"+Guid.NewGuid().ToString("N"));
                bool success=false;
                try
                {
                    var release=Release(version);
                    status.Text=UpdateProgress.Initial(release).Label;
                    var originalHash=await Task.Run(()=>Fingerprint(target),token);
                    Directory.CreateDirectory(stage);
                    var report=new Progress<UpdateProgress>(value=>{
                        if(operation==null || committing) return;
                        progress.Value=value.Percent;
                        status.Text=value.Label+(value.Percent==100 ? "\n正在校验安装包…" : "");
                    });
                    await AppUpdate.DownloadPackage(release,target,Path.Combine(stage,"Qige.exe"),report,token);
                    token.ThrowIfCancellationRequested();
                    using(var running=Running())
                    {
                        if(running!=null)
                        {
                            if(!String.Equals(running.MainModule.FileName,target,StringComparison.OrdinalIgnoreCase))
                                throw new IOException("正在运行的启格与所选路径不同。请退出其他启格后重试。");
                            // Only close a matching, enabled main panel. Never kill a process or discard a settings dialog.
                            int id;
                            var panel=FindWindowEx(IntPtr.Zero,IntPtr.Zero,null,"启格 · 软件收纳");
                            if(version>=new Version(3,2,67) && GetWindowThreadProcessId(panel,out id)!=0 &&
                                id==running.Id && IsWindowEnabled(panel)) PostMessage(panel,0x0010,IntPtr.Zero,IntPtr.Zero);
                            status.Text="下载已完成。若启格仍在运行，请右键托盘里的启格图标选择「退出」，随后会自动继续。";
                            while(!running.HasExited) await Task.Delay(250,token);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    committing=true;
                    cancel.IsEnabled=false;
                    status.Text="正在原位置安装并启动启格…";
                    await Task.Run(()=>Install(target,originalHash,stage,StartInstalled));
                    success=true;
                    heading.Text="已升级到启格 3.2.70";
                    installed.Text="启格 3.2.70";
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
            using(var single=new Mutex(false,@"Local\Qige.Upgrade.3.2.70",out first))
            {
                if(!first) { MessageBox.Show("升级助手已打开。","启格升级助手"); return 0; }
                return new Application().Run(CreateWindow());
            }
        }
    }
}
#endif
