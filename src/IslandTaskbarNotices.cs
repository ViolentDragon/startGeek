using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;

namespace Qige
{
    // Some apps ask the taskbar to flash without submitting a Windows toast.
    internal sealed class IslandTaskbarNotices
    {
        private const int ShellFlash = 0x8006;
        private const int MaxSources = 48;
        private readonly Func<IslandNotice,bool> isRead;
        private readonly Dictionary<string,IslandNotice> latest = new Dictionary<string,IslandNotice>(StringComparer.OrdinalIgnoreCase);
        private WindowEvents listener;
        private int shellMessage;
        private readonly HashSet<IntPtr> resolving = new HashSet<IntPtr>();
        private int generation;
        private uint sequence;

        internal event Action Changed;
        internal event Action<IslandNotice> Received;

        internal IslandTaskbarNotices(Func<IslandNotice,bool> isRead = null)
        {
            this.isRead = isRead;
        }

        internal void Start(Window window)
        {
            Listen(PresentationSource.FromVisual(window) as HwndSource);
        }

        internal void Listen(WindowEvents source)
        {
            if (listener != null || source == null) return;
            shellMessage = DesktopShell.ListenForWindowEvents(source.Handle);
            if (shellMessage == 0) return;
            listener = source;
            listener.AddHook(Receive);
        }

        internal void Stop()
        {
            if (listener == null) return;
            DesktopShell.DeregisterShellHookWindow(listener.Handle);
            listener.RemoveHook(Receive);
            listener = null;
            generation++;
            resolving.Clear();
        }

        private IntPtr Receive(IntPtr handle,int message,IntPtr kind,IntPtr appWindow,ref bool handled)
        {
            if (message == shellMessage && kind.ToInt64() == ShellFlash && appWindow != IntPtr.Zero && resolving.Add(appWindow))
            {
                var received = DateTimeOffset.Now;
                int version = generation;
                listener.Dispatcher.BeginInvoke(new Action(async () => {
                    if (generation != version) return;
                    try
                    {
                        var app = await Task.Run(() => ResolveApp(appWindow));
                        if (generation == version && app != null) Record(app,received);
                    }
                    finally { if (generation == version) resolving.Remove(appWindow); }
                }));
            }
            return IntPtr.Zero;
        }

        private static IslandNotice ResolveApp(IntPtr window)
        {
            uint pid;
            GetWindowThreadProcessId(window,out pid);
            if (pid == 0 || pid == GetCurrentProcessId()) return null;
            try
            {
                using(var process = Process.GetProcessById((int)pid))
                {
                    string name = process.ProcessName;
                    var notice = new IslandNotice { Source = DisplayName(name), TargetProcessName = name };
                    try
                    {
                        var module = process.MainModule;
                        if (module != null) notice.TargetExecutable = module.FileName;
                        if (module != null && notice.Source == name)
                        {
                            string product = module.FileVersionInfo.ProductName;
                            if (!String.IsNullOrWhiteSpace(product)) notice.Source = DisplayName(product.Trim());
                        }
                    }
                    catch (Win32Exception) { }
                    catch (System.IO.IOException) { }
                    catch (UnauthorizedAccessException) { }
                    try { notice.TargetProcessStarted = process.StartTime; }
                    catch (Win32Exception) { return notice; }
                    notice.TargetWindow = window;
                    notice.TargetProcess = pid;
                    return notice;
                }
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (Win32Exception) { return null; }
        }

        private static string DisplayName(string source)
        {
            // Normalize common executable names while allowing every other app to supply its own name.
            switch ((source ?? "").ToUpperInvariant())
            {
                case "WEIXIN":
                case "WECHAT": return "微信";
                case "WXWORK":
                case "WECOM":
                case "WECHAT WORK": return "企业微信";
                case "DINGTALK": return "钉钉";
                case "FEISHU": return "飞书";
                case "MS-TEAMS": return "Microsoft Teams";
                case "OLK": return "Outlook";
                default: return source;
            }
        }

        internal static string SourceKey(string source)
        {
            return "taskbar:" + DisplayName(source ?? "").ToUpperInvariant();
        }

        internal void Record(string app,DateTimeOffset received)
        {
            Record(new IslandNotice { Source = DisplayName(app) },received);
        }

        private void Record(IslandNotice alert,DateTimeOffset received)
        {
            if (alert.IsQigeMessage || IslandBrowserSource.Matches(alert)) return;
            string name = alert.Source;
            IslandNotice previous;
            latest.TryGetValue(name,out previous);
            bool sameDay = previous != null && previous.LocalDay == received.LocalDateTime.Date;
            if(previous!=null && (NoticeEngine.Merge!=null ?
                NoticeEngine.Merge(received.UtcDateTime.Ticks,previous.Created.UtcDateTime.Ticks,sameDay ? 1 : 0,0)==0 :
                received<previous.Created || sameDay && received-previous.Created<TimeSpan.FromSeconds(4))) return;
            if (previous == null && latest.Count == MaxSources)
                latest.Remove(latest.OrderBy(pair => pair.Value.Created).First().Key);
            alert.Id = ++sequence;
            alert.Created = received;
            alert.Message = alert.CanOpen ? "有新消息，点击查看" : "有新消息，请在应用中查看";
            alert.TaskbarSourceKey = SourceKey(name);
            if (sameDay && previous.ConversationNotices != null &&
                previous.TargetProcessStarted == alert.TargetProcessStarted && previous.TargetWindow == alert.TargetWindow)
            {
                // An opened chat may have one unread message again on the next flash.
                // Reuse the old row ID only for conversations still awaiting a click.
                alert.ConversationNotices = previous.ConversationNotices.Where(chat => isRead == null || !isRead(chat)).ToList();
            }
            latest[name] = alert;
            var notify = Changed;
            if (notify != null) notify();
            var receivedAlert = Received;
            if (receivedAlert != null) receivedAlert(alert);
        }

        internal void SetConversations(IslandNotice arrival,List<IslandConversation> sessions)
        {
            var alert = latest.Values.FirstOrDefault(item => item.NoticeKey == arrival.NoticeKey);
            if (alert == null || sessions == null) return;
            var old = alert.ConversationNotices ?? new List<IslandNotice>();
            alert.ConversationNotices = sessions.Select(session =>
            {
                var same = old.FirstOrDefault(item => item.Conversation.RowId == session.RowId &&
                    item.Conversation.Name == session.Name && item.Conversation.Count == session.Count);
                return same ?? alert.WithConversation(++sequence,session,arrival.Created);
            }).ToList();
            var notify = Changed;
            if (notify != null) notify();
        }

        internal void RetainDay(DateTime today)
        {
            foreach (var entry in latest.Where(pair => pair.Value.LocalDay != today).ToArray())
                latest.Remove(entry.Key);
        }

        internal List<IslandNotice> Merge(List<IslandNotice> toasts)
        {
            if (latest.Count == 0) return toasts;
            var result = new List<IslandNotice>(toasts);
            var senders=new Dictionary<string,IslandNotice>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in toasts)
            {
                string source=DisplayName(item.Source);
                if(source!=null && !senders.ContainsKey(source)) senders.Add(source,item);
            }
            foreach (var pair in latest.ToArray())
            {
                var alert = pair.Value;
                IslandNotice toast;
                if (senders.TryGetValue(pair.Key,out toast))
                {
                    // Give a real toast from the same app priority when it describes the same arrival.
                    if (NoticeEngine.Merge!=null ? NoticeEngine.Merge(alert.Created.UtcDateTime.Ticks,toast.Created.UtcDateTime.Ticks,0,1)!=0 :
                        alert.Created-toast.Created<=TimeSpan.FromSeconds(6))
                    {
                        latest.Remove(pair.Key);
                        continue;
                    }
                    if (alert.SourceKey == alert.TaskbarSourceKey) latest[pair.Key] = alert = alert.WithToastSource(toast);
                }
                if (alert.ConversationNotices == null || alert.ConversationNotices.Count == 0) result.Add(alert);
                else result.AddRange(alert.ConversationNotices.Select(chat =>
                    alert.SourceKey == alert.TaskbarSourceKey ? chat : chat.WithToastSource(alert)));
            }
            return result.OrderByDescending(item => item.Created).ToList();
        }

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    }
}
