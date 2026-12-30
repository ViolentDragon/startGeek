using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Drawing=System.Drawing;

namespace Qige
{
    internal sealed class MessageReminders : IDisposable
    {
        internal readonly NoticeMonitor Monitor;
        private readonly Func<DesktopDock> dock;
        private readonly Func<TopBarView> bar;
        private readonly Func<Preferences> preferences;
        private readonly Func<IslandNotice,CancellationToken,Task<IslandNoticeOpen>> open;
        private readonly Dictionary<string,MessageHint> pending=new Dictionary<string,MessageHint>();
        private readonly Dictionary<string,DateTimeOffset> acknowledged=new Dictionary<string,DateTimeOffset>();
        private Dictionary<string,DateTimeOffset> taskAlerts;
        private readonly DispatcherTimer pulse=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(500) };
        private readonly StackPanel stack=new StackPanel { HorizontalAlignment=HorizontalAlignment.Right };
        private Window edge;
        private DateTimeOffset since=DateTimeOffset.MaxValue;
        private CancellationTokenSource opening;
        private IntPtr lastWindow;
        private string foregroundApp;

        internal MessageReminders(NoticeMonitor monitor,Func<DesktopDock> dock,Func<TopBarView> bar,Func<Preferences> preferences,
            Func<IslandNotice,CancellationToken,Task<IslandNoticeOpen>> open=null)
        {
            Monitor=monitor;
            this.dock=dock;
            this.bar=bar;
            this.preferences=preferences;
            this.open=open ?? (async (item,token)=>(await IslandNoticeWorker.Run(item,true,token)).Opened);
            monitor.Changed+=Observe;
            pulse.Tick+=(s,e)=>Refresh();
        }

        internal void Configure(WindowEvents source,Preferences settings)
        {
            if(settings.DisableMessageReminders) Reset();
            else if(since==DateTimeOffset.MaxValue) since=DateTimeOffset.UtcNow;
            if(settings.HideIsland && settings.DisableMessageReminders) Monitor.Stop();
            else Monitor.Start(source,!settings.HideIsland);
        }

        internal static string AppName(string name)
        {
            if(String.IsNullOrWhiteSpace(name)) return null;
            name=name.Trim();
            if(NoticeEngine.Sender!=null)
            {
                int app=NoticeEngine.Sender(name,name.Length);
                if(app>=0) return app<NoticeEngine.Names.Length ? NoticeEngine.Names[app] : null;
            }
            if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            {
                int start=Math.Max(name.LastIndexOf('\\'),name.LastIndexOf('/'))+1;
                name=name.Substring(start,name.Length-start-4);
            }
            switch(name.ToUpperInvariant())
            {
                case "微信": case "WEIXIN": case "WECHAT": return "微信";
                case "QQ": case "QQNT": case "腾讯QQ": case "TENCENT QQ": return "QQ";
                case "TIM": return "TIM";
                case "企业微信": case "WXWORK": case "WECOM": case "WECHAT WORK": return "企业微信";
                case "飞书": case "FEISHU": case "LARK": return "飞书";
                case "钉钉": case "DINGTALK": return "钉钉";
                case "MICROSOFT TEAMS": case "MS-TEAMS": case "TEAMS": return "Teams";
                case "TELEGRAM": case "TELEGRAM DESKTOP": return "Telegram";
                case "SLACK": return "Slack";
                case "DISCORD": return "Discord";
                case "WHATSAPP": return "WhatsApp";
                default: return null;
            }
        }

        internal void Observe()
        {
            if(since==DateTimeOffset.MaxValue) return;
            var today=DateTime.Today;
            Monitor.Taskbar.RetainDay(today);
            var prefs=preferences();
            var live=new HashSet<string>();
            Dictionary<string,DateTimeOffset> alerts=null;
            foreach(var item in Monitor.Snapshot())
            {
                if(NoticeEngine.Filter(item,today,since.UtcDateTime.Ticks,prefs,Monitor.History)!=2) continue;
                string app=item.Schedule!=null ? item.Source : AppName(item.TargetProcessName) ?? AppName(item.Source);
                DateTimeOffset through;
                if(app==null)
                {
                    // A taskbar flash can come from any program. Match only a real
                    // executable or an explicit AppsFolder ID, never its caption.
                    string target=item.IconTarget;
                    if(String.IsNullOrEmpty(target)) continue;
                    if(alerts==null) alerts=new Dictionary<string,DateTimeOffset>(TopBarAppOrder.Keys);
                    if(!alerts.TryGetValue(target,out through) || through<item.Created) alerts[target]=item.Created;
                    continue;
                }
                if((acknowledged.TryGetValue(app,out through) && item.Created<=through) || !live.Add(app)) continue;
                MessageHint hint;
                if(!pending.TryGetValue(app,out hint))
                    pending.Add(app,new MessageHint(app,item,Activate));
                else hint.Receive(item);
            }
            taskAlerts=alerts;
            foreach(string name in pending.Keys.Where(k=>!live.Contains(k)).ToList()) Remove(name);
            Refresh();
        }

        private async void Activate(MessageHint hint)
        {
            if(opening!=null || !pending.ContainsValue(hint)) return;
            var item=hint.Notice;
            using(var request=new CancellationTokenSource())
            {
                opening=request;
                try
                {
                    var result=await open(item,request.Token);
                    if(request.IsCancellationRequested || !pending.ContainsValue(hint)) return;
                    if(result==IslandNoticeOpen.Application || result==IslandNoticeOpen.Conversation)
                    {
                        Acknowledge(hint.App,item.Created);
                        Monitor.History.MarkRead(item,Monitor.Snapshot());
                        Monitor.Notify();
                    }
                    else hint.Retry();
                }
                catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message);hint.Retry(); }
                finally { opening=null; }
            }
        }

        private void Acknowledge(string app,DateTimeOffset through)
        {
            // Opening one calendar entry must not dismiss another due at the same minute.
            if(pending[app].Notice.Schedule==null) acknowledged[app]=through;
            if(pending[app].Notice.Created<=through) Remove(app);
        }

        private void Remove(string app)
        {
            pending[app].Hide();
            pending.Remove(app);
        }

        internal void Refresh()
        {
            if(pending.Count==0 && taskAlerts==null)
            {
                var host=bar();
                if(host!=null) host.Running.SetAlerts(null);
                Sleep();
                return;
            }
            var foreground=GetForegroundWindow();
            bool quiet=Quiet(foreground);
            if(!quiet && foreground!=lastWindow)
            {
                lastWindow=foreground;
                uint pid;
                GetWindowThreadProcessId(foreground,out pid);
                foregroundApp=pid==0 ? null : AppName(DockWindows.ProcessImage(pid));
            }
            Render(quiet,quiet ? null : foregroundApp,DateTimeOffset.UtcNow);
        }

        internal void Render(bool quiet,string foreground,DateTimeOffset now)
        {
            if(foreground!=null && pending.ContainsKey(foreground)) Acknowledge(foreground,now);
            var host=bar();
            if(host!=null) host.Running.SetAlerts(quiet ? null : taskAlerts);
            var desktop=dock();
            var day=now.LocalDateTime.Date;
            List<string> expired=null;
            foreach(var hint in pending.Values)
            {
                if(hint.Notice.LocalDay!=day)
                {
                    if(expired==null) expired=new List<string>();
                    expired.Add(hint.App);
                    continue;
                }
                if(quiet) { hint.Hide(); continue; }
                var icon=desktop==null || (host!=null && host.Running.Enabled && hint.Notice.Schedule==null) ?
                    null : desktop.MessageIcon(hint.App,hint.Notice);
                hint.Display(icon,Visible(icon),host,stack,now);
            }
            if(expired!=null) foreach(var name in expired) Remove(name);
            if(stack.Children.Count==0) CloseEdge();
            else ShowEdge();
            if(pending.Count==0 && (taskAlerts==null || host==null || !host.Running.Enabled)) Sleep();
            else if(!pulse.IsEnabled) pulse.Start();
        }

        private static bool Visible(Image image)
        {
            if(image==null || !image.IsVisible || image.ActualWidth<=0) return false;
            var host=PresentationSource.FromVisual(image) as HwndSource;
            if(host==null) return false;
            var screen=image.PointToScreen(new Point(image.ActualWidth/2,image.ActualHeight/2));
            return WindowFromPoint(new Drawing.Point((int)screen.X,(int)screen.Y))==host.Handle;
        }

        internal bool Owns(Window window) { return edge==window; }

        private void ShowEdge()
        {
            if(edge==null)
            {
                edge=new Window { Title="启格消息提醒",Content=stack,WindowStyle=WindowStyle.None,ShowActivated=false,
                    ShowInTaskbar=false,Topmost=true,ResizeMode=ResizeMode.NoResize,SizeToContent=SizeToContent.WidthAndHeight,
                    AllowsTransparency=true,Background=System.Windows.Media.Brushes.Transparent,UseLayoutRounding=true };
                edge.SourceInitialized+=(s,e)=>DockWindows.SetDesktopStyle(new WindowInteropHelper(edge).Handle);
                edge.SizeChanged+=(s,e)=>Position();
                edge.Closing+=(s,e)=>e.Cancel=edge!=null && !edge.Dispatcher.HasShutdownStarted;
                stack.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                Position();
                edge.Show();
            }
            else Position();
        }

        private void Position()
        {
            if(edge==null) return;
            var area=SystemParameters.WorkArea;
            double x=area.Right-stack.DesiredSize.Width,y=Math.Max(area.Top,area.Bottom-area.Height*.16-stack.DesiredSize.Height);
            if(edge.Left!=x) edge.Left=x;
            if(edge.Top!=y) edge.Top=y;
        }

        private void CloseEdge()
        {
            if(edge==null) return;
            var previous=edge;
            edge=null;
            previous.Content=null;
            previous.Close();
        }

        private void Sleep()
        {
            pulse.Stop();
            CloseEdge();
            lastWindow=IntPtr.Zero;
            foregroundApp=null;
        }

        private void Reset()
        {
            since=DateTimeOffset.MaxValue;
            if(opening!=null) opening.Cancel();
            foreach(var hint in pending.Values) hint.Hide();
            pending.Clear();
            taskAlerts=null;
            var host=bar();
            if(host!=null) host.Running.SetAlerts(null);
            acknowledged.Clear();
            Sleep();
        }

        public void Dispose()
        {
            Reset();
            Monitor.Dispose();
        }

        private static bool Quiet(IntPtr window)
        {
            if(NoticeEngine.Quiet!=null)
            {
                int mode=NoticeEngine.Quiet(window);
                if(mode>=0) return mode!=0;
            }
            int state;
            if(SHQueryUserNotificationState(out state)==0 && (state==1 || state==3 || state==4)) return true;
            if(window==IntPtr.Zero || window==GetShellWindow()) return false;
            Drawing.Rectangle client;
            var origin=new Drawing.Point();
            if(!GetClientRect(window,out client) || !ClientToScreen(window,ref origin)) return false;
            var bounds=DesktopDisplay.FromHandle(window).Bounds;
            if(origin.X>bounds.Left || origin.Y>bounds.Top || origin.X+client.Width<bounds.Right ||
                origin.Y+client.Height<bounds.Bottom) return false;
            var type=new System.Text.StringBuilder(64);
            GetClassName(window,type,type.Capacity);
            return type.ToString()!="WorkerW" && type.ToString()!="Progman";
        }

        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Drawing.Point point);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window,out Drawing.Rectangle rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window,ref Drawing.Point point);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,System.Text.StringBuilder text,int count);
    }
}
