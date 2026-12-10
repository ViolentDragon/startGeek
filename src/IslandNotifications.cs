using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace Qige
{
    internal enum IslandNoticeSource { All, WeChat, Codex }

    internal sealed class IslandNotice
    {
        public uint Id { get; set; }
        public string Source { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public DateTimeOffset Created { get; set; }
        public IslandNoticeSource Channel { get; set; }
        public string TimeLabel { get { return Created.LocalDateTime.ToString("HH:mm"); } }
    }

    // Use the Windows notification listener and its user permission. Reflection keeps the
    // portable .NET Framework build independent of a particular Windows SDK installation.
    internal sealed class IslandNotifications
    {
        private static readonly MethodInfo AsTask = typeof(System.WindowsRuntimeSystemExtensions).GetMethods()
            .Single(method => method.Name == "AsTask" && method.IsGenericMethodDefinition &&
                method.GetGenericArguments().Length == 1 && method.GetParameters().Length == 1 &&
                method.GetParameters()[0].ParameterType.GetGenericTypeDefinition().FullName == "Windows.Foundation.IAsyncOperation`1");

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
            if (listener != null) await CallAsync(listenerType.GetMethod("RequestAccessAsync"),null);
        }

        public async Task<List<IslandNotice>> Read()
        {
            var method = listenerType.GetMethod("GetNotificationsAsync");
            var kind = Enum.Parse(method.GetParameters()[0].ParameterType,"Toast");
            var records = (IEnumerable)await CallAsync(method,new[]{kind}).ConfigureAwait(false);
            var notices = new List<IslandNotice>();
            foreach (object record in records)
            {
                var notice = new IslandNotice
                {
                    Id = (uint)Value(record,"Id"),
                    Created = (DateTimeOffset)Value(record,"CreationTime"),
                    Source = "Windows 通知", Title = "", Message = ""
                };
                try
                {
                    var app = Value(record,"AppInfo");
                    string source = (string)Value(Value(app,"DisplayInfo"),"DisplayName");
                    if (!String.IsNullOrWhiteSpace(source)) notice.Source = source;
                    notice.Channel = IdentifySource(source,(string)Value(app,"AppUserModelId"));
                    if (notice.Channel == IslandNoticeSource.WeChat) notice.Source = "微信";
                    if (notice.Channel == IslandNoticeSource.Codex) notice.Source = "Codex";
                    var visual = Value(Value(record,"Notification"),"Visual");
                    var binding = visual.GetType().GetMethod("GetBinding").Invoke(visual,new object[]{"ToastGeneric"});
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
                catch (TargetInvocationException) { } // An app may have been removed while its toast is still present.
                notices.Add(notice);
            }
            return notices.OrderByDescending(notice => notice.Created).ToList();
        }

        internal static IslandNoticeSource IdentifySource(string name,string appId)
        {
            string id = appId ?? "";
            if (String.Equals(name,"Codex",StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("OpenAI.Codex",StringComparison.OrdinalIgnoreCase)) return IslandNoticeSource.Codex;
            if (String.Equals(name,"微信",StringComparison.Ordinal) || String.Equals(name,"WeChat",StringComparison.OrdinalIgnoreCase) ||
                String.Equals(name,"Weixin",StringComparison.OrdinalIgnoreCase) || id.StartsWith("Tencent.WeChat",StringComparison.OrdinalIgnoreCase) ||
                id.StartsWith("Tencent.Weixin",StringComparison.OrdinalIgnoreCase) || id.EndsWith("\\Weixin.exe",StringComparison.OrdinalIgnoreCase) ||
                id.EndsWith("\\WeChat.exe",StringComparison.OrdinalIgnoreCase)) return IslandNoticeSource.WeChat;
            return IslandNoticeSource.All;
        }

        private async Task<object> CallAsync(MethodInfo method, object[] arguments)
        {
            var operation = method.Invoke(listener,arguments);
            var resultType = method.ReturnType.GetGenericArguments()[0];
            var task = (Task)AsTask.MakeGenericMethod(resultType).Invoke(null,new[]{operation});
            await task.ConfigureAwait(false);
            return task.GetType().GetProperty("Result").GetValue(task);
        }

        private static object Value(object value,string property)
        {
            return value.GetType().GetProperty(property).GetValue(value);
        }
    }
}
