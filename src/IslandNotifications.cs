using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Qige
{
    internal sealed class IslandNotice : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        internal void SetTransferSummary(string text)
        {
            if(Message==text) return;
            Message=text;
            if(PropertyChanged!=null) PropertyChanged(this,new PropertyChangedEventArgs("Summary"));
        }

        public uint Id { get; set; }
        public string AppId { get; set; }
        public string Source { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public DateTimeOffset Created { get; set; }
        internal string TaskbarSourceKey { get; set; }
        internal CalendarEntry Schedule { get; set; }
        internal Version UpdateVersion { get; set; }
        internal UpdateState UpdateState { get; set; }
        public bool IsUpdate { get { return UpdateVersion!=null; } }
        public bool CanDownload { get { return UpdateState==UpdateState.Available || UpdateState==UpdateState.Failed; } }
        public string UpdateAction
        {
            get { return UpdateState==UpdateState.Ready ? "立即安装" : UpdateState==UpdateState.Downloading ? "查看详情" : "立即更新"; }
        }
        internal bool IsQigeMessage
        {
            get { return !IsUpdate && (IsQigeSender(Source) || IsQigeSender(AppId) || IsQigeSender(TargetProcessName)); }
        }
        private static bool IsQigeSender(string name)
        {
            if(String.IsNullOrWhiteSpace(name)) return false;
            name=name.Trim();
            if(NoticeEngine.Sender!=null)
            {
                int sender=NoticeEngine.Sender(name,name.Length);
                if(sender>=0) return sender==12;
            }
            if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            {
                int start=Math.Max(name.LastIndexOf('\\'),name.LastIndexOf('/'))+1;
                name=name.Substring(start,name.Length-start-4);
            }
            return name=="启格" || name=="启格 · 软件收纳" || name.Equals("Qige",StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Qige.Launcher",StringComparison.OrdinalIgnoreCase) || name.Equals("QigeLauncher",StringComparison.OrdinalIgnoreCase);
        }
        internal IntPtr TargetWindow { get; set; }
        internal uint TargetProcess { get; set; }
        internal string TargetProcessName { get; set; }
        internal string TargetExecutable { get; set; }
        internal DateTime TargetProcessStarted { get; set; }
        internal IslandConversation Conversation { get; set; }
        internal List<IslandNotice> ConversationNotices { get; set; }
        private string groupedSourceKey;
        internal ulong NoticeKey { get { return Schedule!=null ? (1UL<<33) | Id : UpdateVersion!=null ? (1UL<<63) | ((ulong)UpdateVersion.Major<<32) |
            ((ulong)UpdateVersion.Minor<<16) | (uint)UpdateVersion.Build : (TaskbarSourceKey == null ? 0UL : 1UL << 32) | Id; } }
        public string SourceKey
        {
            get
            {
                if(UpdateVersion!=null) return "qige:update";
                if(Schedule!=null) return "qige:calendar";
                return groupedSourceKey ?? TaskbarSourceKey ?? (!String.IsNullOrWhiteSpace(AppId)
                    ? "app:" + AppId.ToUpperInvariant() : "name:" + (Source ?? "").ToUpperInvariant());
            }
        }
        public string TimeLabel { get { return Created.LocalDateTime.ToString("HH:mm"); } }
        internal DateTime LocalDay { get { return Created.LocalDateTime.Date; } }
        public Row IconRow { get; internal set; }
        internal string IconTarget
        {
            get
            {
                if (IsUpdate) return null;
                if (!String.IsNullOrEmpty(TargetExecutable)) return TargetExecutable;
                return IslandNoticeActions.IsRegisteredAppId(AppId) ? AppEntry.ShellPrefix + AppId : null;
            }
        }
        public string Initial { get { return String.IsNullOrWhiteSpace(Source) ? "?" : StringInfo.GetNextTextElement(Source); } }
        private bool HasTitle { get { return !String.IsNullOrWhiteSpace(Title) && !String.Equals(Title,Source,StringComparison.OrdinalIgnoreCase); } }
        public string Heading
        {
            get
            {
                if (Conversation != null) return Conversation.Name;
                return HasTitle && !String.IsNullOrWhiteSpace(Message) ? Title : Source;
            }
        }
        public string Summary
        {
            get
            {
                if (IsUpdate) return Message;
                if (Conversation != null) return Source + " · " + Conversation.Count + " 条新消息";
                if (String.IsNullOrWhiteSpace(Message)) return HasTitle ? Title : "";
                return HasTitle ? Source + " · " + Message : Message;
            }
        }
        public bool CanOpen { get { return Schedule!=null || UpdateVersion!=null || TargetWindow != IntPtr.Zero || IslandNoticeActions.IsRegisteredAppId(AppId); } }
        public string OpenLabel { get { return IsUpdate ? "启格更新，"+UpdateAction : Conversation == null ? "打开 " + Source : "打开 " + Source + " 中「" + Conversation.Name + "」的会话"; } }

        internal IslandNotice WithConversation(uint id,IslandConversation conversation,DateTimeOffset arrived)
        {
            var item = (IslandNotice)MemberwiseClone();
            item.Id = id;
            item.Conversation = conversation;
            item.ConversationNotices = null;
            item.Created = arrived;
            item.Message = "";
            return item;
        }

        internal IslandNotice WithToastSource(IslandNotice toast)
        {
            var grouped = (IslandNotice)MemberwiseClone();
            grouped.groupedSourceKey = toast.SourceKey;
            grouped.Source = toast.Source;
            return grouped;
        }
    }

    // Keep read state local to the island. Windows can return the same toast after
    // a restart, while taskbar IDs are allocated only for this running instance.
    internal sealed class IslandNoticeHistory
    {
        private readonly string file;
        private readonly HashSet<string> toasts = new HashSet<string>();
        private readonly HashSet<ulong> alerts = new HashSet<ulong>();
        internal int Revision { get; private set; }

        internal IslandNoticeHistory(string directory)
        {
            if (directory == null) return;
            file = Path.Combine(directory,"island-read.txt");
            try { if (File.Exists(file)) toasts.UnionWith(File.ReadLines(file)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string ToastKey(IslandNotice item)
        {
            return item.NoticeKey.ToString(CultureInfo.InvariantCulture) + "/" +
                item.Created.UtcDateTime.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        internal bool IsRead(IslandNotice item)
        {
            if(item.UpdateVersion!=null) return false;
            return item.TaskbarSourceKey != null ? alerts.Contains(item.NoticeKey) :
                toasts.Count != 0 && toasts.Contains(ToastKey(item));
        }

        internal void RetainToasts(IEnumerable<IslandNotice> snapshot)
        {
            if (toasts.Count != 0) toasts.IntersectWith(snapshot.Select(ToastKey));
        }

        internal void MarkRead(IslandNotice item,IEnumerable<IslandNotice> snapshot)
        {
            Revision++;
            if (item.TaskbarSourceKey != null)
            {
                alerts.IntersectWith(snapshot.Select(entry => entry.NoticeKey));
                alerts.Add(item.NoticeKey);
                return;
            }
            if (!toasts.Add(ToastKey(item)) || file == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllLines(file,toasts);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    // Use the Windows notification listener and its user permission. Reflection keeps the
    // portable .NET Framework build independent of a particular Windows SDK installation.
    internal sealed class IslandNotifications
    {
        private readonly Type listenerType;
        private readonly object listener;

        public IslandNotifications()
        {
            listenerType = Type.GetType("Windows.UI.Notifications.Management.UserNotificationListener, Windows, ContentType=WindowsRuntime");
            if (listenerType != null) listener = listenerType.GetProperty("Current").GetValue(null);
        }

        public string AccessStatus()
        {
            return listener == null ? "Unavailable" : listenerType.GetMethod("GetAccessStatus").Invoke(listener,null).ToString();
        }

        public async Task RequestAccess()
        {
            if (listener != null) await WinRtOperation.Call(listener,listenerType.GetMethod("RequestAccessAsync"));
        }

        public async Task<List<IslandNotice>> Read(bool includeBody=true)
        {
            var method = listenerType.GetMethod("GetNotificationsAsync");
            var kind = Enum.Parse(method.GetParameters()[0].ParameterType,"Toast");
            var records = (IEnumerable)await WinRtOperation.Call(listener,method,kind).ConfigureAwait(false);
            var notices = new List<IslandNotice>();
            var today = DateTime.Today;
            foreach (object record in records)
            {
                var notice = new IslandNotice
                {
                    Id = (uint)Value(record,"Id"),
                    Created = (DateTimeOffset)Value(record,"CreationTime"),
                    Source = "Windows 通知", Title = "", Message = ""
                };
                if (notice.LocalDay != today) continue;
                try
                {
                    var app = Value(record,"AppInfo");
                    notice.AppId = ((string)Value(app,"AppUserModelId") ?? "").Trim();
                    string source = (string)Value(Value(app,"DisplayInfo"),"DisplayName");
                    if (!String.IsNullOrWhiteSpace(source)) notice.Source = source.Trim();
                }
                catch (TargetInvocationException) { } // An app may have been removed while its toast is still present.
                // Skip browser content before extracting text or matching a website to a taskbar sender.
                if (notice.IsQigeMessage || IslandBrowserSource.Matches(notice)) continue;
                if (!includeBody) { notices.Add(notice); continue; }
                try
                {
                    var visual = Value(Value(record,"Notification"),"Visual");
                    var binding = visual == null ? null : visual.GetType().GetMethod("GetBinding").Invoke(visual,new object[]{"ToastGeneric"});
                    if (binding != null)
                    {
                        var elements = (IEnumerable)binding.GetType().GetMethod("GetTextElements").Invoke(binding,null);
                        var lines = elements.Cast<object>().Select(element => (string)Value(element,"Text"))
                            .Where(line => !String.IsNullOrWhiteSpace(line)).Take(4).ToArray();
                        notice.Title = lines.FirstOrDefault() ?? "";
                        string message = String.Join(" ",lines.Skip(1));
                        notice.Message = message.Length <= 280 ? message : message.Substring(0,277) + "…";
                    }
                }
                catch (TargetInvocationException) { }
                notices.Add(notice);
            }
            return notices.OrderByDescending(notice => notice.Created).ToList();
        }

        private static object Value(object value,string property)
        {
            var member = value == null ? null : value.GetType().GetProperty(property);
            return member == null ? null : member.GetValue(value);
        }
    }
}
