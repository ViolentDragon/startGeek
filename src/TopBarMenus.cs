using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Qige
{
    internal sealed class TopBarMenus
    {
        internal enum Command { Terminal,AdminTerminal,Run,Desktop,SignOut,Sleep,Shutdown,Restart }
        private readonly Action<string> open;
        private readonly Action<Command> execute;
        private readonly Action<Button> launch;

        internal TopBarMenus(TopBarView bar,Action<string> open,Action<Command> execute=null,Action<Button> launch=null)
        {
            this.open=open;
            this.launch=launch ?? (button=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            this.execute=execute ?? Execute;
            var tasks=SystemFile("Taskmgr.exe");
            bar.Root.ContextMenu=Menu(Item("任务管理器","\uE9D9",tasks),Item("任务栏设置","\uE713","ms-settings:taskbar"));
            // Open on the press, before the transparent strip resumes passing clicks through.
            bar.Root.MouseRightButtonDown+=(s,e)=>{
                if(e.OriginalSource!=bar.Root) return;
                e.Handled=true;
                bar.Root.ContextMenu.PlacementTarget=bar.Root;
                bar.Root.ContextMenu.IsOpen=true;
            };
            bar.Apps.ContextMenu=QuickLinks(tasks);
            bar.Date.ContextMenu=bar.Time.ContextMenu=Menu(Item("调整日期和时间","\uE823","ms-settings:dateandtime"),
                Item("通知设置","\uEA8F","ms-settings:notifications"));
            bar.Cpu.ContextMenu=bar.Memory.ContextMenu=Menu(Item("任务管理器","\uE9D9",tasks),Item("资源监视器","\uE9F9",SystemFile("resmon.exe")));
            bar.Input.CommandBindings.Add(new CommandBinding(ApplicationCommands.Properties,(s,e)=>{
                e.Handled=true;
                open(DockInputMethod.Read().Settings);
            }));
            bar.Input.ContextMenu=Menu(Item("输入法设置","\uE765",()=>ApplicationCommands.Properties.Execute(null,bar.Input)),
                Item("语言和区域","\uE774","ms-settings:regionlanguage"),Item("输入设置","\uE713","ms-settings:typing"));
            bar.Network.ContextMenu=Menu(Item("网络和 Internet 设置","\uE774","ms-settings:network-status"),
                Item("诊断网络问题","\uE90F",()=>Troubleshoot("NetworkAndInternetTroubleshooter")));
            bar.Volume.ContextMenu=Menu(Item("声音设置","\uE767","ms-settings:sound"),
                Item("打开音量合成器","\uE9E9","ms-settings:apps-volume"),
                Item("更多声音设置","\uE7F5",SystemFile("mmsys.cpl")),
                Item("解决声音问题","\uE90F",()=>Troubleshoot("AudioTroubleshooter")));
            bar.Battery.ContextMenu=Menu(Item("电源和电池设置","\uE850","ms-settings:powersleep"),
                Item("电源选项","\uE945",SystemFile("powercfg.cpl")));
            bar.Quick.ContextMenu=Menu(Item("快捷设置","\uE9E9",()=>this.launch(bar.Quick)),
                Item("任务栏设置","\uE713","ms-settings:taskbar"));
            bar.Weather.ContextMenu=FeedMenu(bar.Weather,"打开天气","\uE753");
            bar.News.ContextMenu=FeedMenu(bar.News,"打开新闻","\uE8A5");
        }

        private void Troubleshoot(string category)
        {
            string help=DesktopTopBar.SystemPage(null,"ms-contact-support");
            open(help==null ? "ms-settings:troubleshoot" : help+"//smc-to-emerald/"+category);
        }

        private ContextMenu FeedMenu(Button button,string label,string icon)
        {
            return Menu(Item(label,icon,()=>launch(button)),
                Item("任务栏设置","\uE713","ms-settings:taskbar"));
        }

        private static string SystemFile(string name) { return Path.Combine(Environment.SystemDirectory,name); }

        private static ContextMenu Menu(params Control[] items)
        {
            var menu=new ContextMenu();
            PopupUi.ApplyMenu(menu);
            foreach(var item in items) menu.Items.Add(item);
            return menu;
        }

        private static MenuItem Item(string label,string icon,Action click)
        {
            var item=new MenuItem { Header=label,Tag=icon };
            item.Click+=(s,e)=>{ e.Handled=true; click(); };
            return item;
        }

        private MenuItem Item(string label,string icon,string target)
        {
            return Item(label,icon,()=>open(target));
        }

        private MenuItem Item(string label,string icon,Command command)
        {
            return Item(label,icon,()=>execute(command));
        }

        private ContextMenu QuickLinks(string tasks)
        {
            var power=new MenuItem { Header="关机或注销",Tag="\uE7E8" };
            power.Items.Add(Item("注销","\uE8AC",Command.SignOut));
            power.Items.Add(Item("睡眠","\uE708",Command.Sleep));
            power.Items.Add(Item("关机","\uE7E8",Command.Shutdown));
            power.Items.Add(Item("重启","\uE777",Command.Restart));
            var menu=Menu(
                Item("安装的应用","\uE71D","ms-settings:appsfeatures"),
                Item("电源选项","\uE945","ms-settings:powersleep"),
                Item("事件查看器","\uE9D5",SystemFile("eventvwr.msc")),
                Item("系统","\uE770","ms-settings:about"),
                Item("设备管理器","\uE772",SystemFile("devmgmt.msc")),
                Item("网络连接","\uE774","ms-settings:network-status"),
                Item("磁盘管理","\uEDA2",SystemFile("diskmgmt.msc")),
                Item("计算机管理","\uE7F4",SystemFile("compmgmt.msc")),
                Item("终端","\uE756",Command.Terminal),
                Item("终端（管理员）","\uEA18",Command.AdminTerminal),
                new Separator(),
                Item("任务管理器","\uE9D9",tasks),
                Item("设置","\uE713","ms-settings:"),
                Item("文件资源管理器","\uE8B7",Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")),
                Item("搜索","\uE721",()=>open(DesktopTopBar.SystemPage("search-ms:","ms-search","ms-windows-search"))),
                Item("运行","\uE768",Command.Run),
                new Separator(),power,Item("桌面","\uE7F4",Command.Desktop));
            var charge=System.Windows.Forms.SystemInformation.PowerStatus.BatteryChargeStatus;
            if((charge & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery)==0 && File.Exists(SystemFile("mblctr.exe")))
                menu.Items.Insert(1,Item("移动中心","\uE770",SystemFile("mblctr.exe")));
            // Fit the full Windows shortcut menu when the monitor has enough room.
            menu.MaxHeight=Math.Max(160,SystemParameters.WorkArea.Height-12);
            return menu;
        }

        private static void Execute(Command command)
        {
            try
            {
                switch(command)
                {
                    case Command.Terminal:
                    case Command.AdminTerminal:
                        string terminal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            @"Microsoft\WindowsApps\wt.exe");
                        if(!File.Exists(terminal)) terminal=SystemFile(@"WindowsPowerShell\v1.0\powershell.exe");
                        if(command==Command.Terminal) DesktopShell.Open(terminal);
                        else using(Process.Start(new ProcessStartInfo(terminal){UseShellExecute=true,Verb="runas"})) { }
                        break;
                    case Command.Run: DesktopShell.ShowRunDialog(); break;
                    case Command.Desktop: DesktopShell.ToggleDesktop(); break;
                    case Command.Sleep:
                        if(!System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend,false,false))
                            throw new InvalidOperationException("此设备当前无法进入睡眠。");
                        break;
                    case Command.SignOut:
                    case Command.Shutdown:
                    case Command.Restart:
                        string action=command==Command.SignOut ? "注销" : command==Command.Restart ? "重启" : "关机";
                        if(MessageBox.Show("确认"+action+"？请先保存正在编辑的文件。","启格",MessageBoxButton.OKCancel,
                            MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK)
                            DesktopShell.Open(SystemFile("shutdown.exe"),command==Command.SignOut ? "/l" :
                                command==Command.Restart ? "/r /t 0" : "/s /t 0");
                        break;
                }
            }
            catch(Win32Exception error) { if(error.NativeErrorCode!=1223) ShowError(error); }
            catch(InvalidOperationException error) { ShowError(error); }
        }

        private static void ShowError(Exception error)
        {
            MessageBox.Show(error.Message,"启格桌面顶栏",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
    }
}
