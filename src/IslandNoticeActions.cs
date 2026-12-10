using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace Qige
{
    internal sealed class IslandConversation
    {
        private static readonly Regex Unread = new Regex(
            @"^(?<name>[^\r\n]+?)(?:\s+已置顶)?\s+(?:\[(?<badge>[1-9][0-9]{0,4}\+?)\s*条\]|[（(](?<badge>[1-9][0-9]{0,4}\+?)\s*条新消息[）)])",
            RegexOptions.CultureInvariant);
        internal string Name { get; private set; }
        internal string Count { get; private set; }
        internal string RowId { get; private set; }

        internal static IslandConversation FromRow(string label,string rowId)
        {
            var match = Unread.Match(label ?? "");
            if (!match.Success || String.IsNullOrEmpty(rowId)) return null;
            string name = match.Groups["name"].Value.Trim();
            return name.Length == 0 || name.Length > 160 ? null :
                new IslandConversation { Name = name, Count = match.Groups["badge"].Value, RowId = rowId };
        }
    }

    internal enum IslandNoticeOpen { Unavailable, Application, Conversation }

    internal static class IslandNoticeActions
    {
        private const string WeChatRowClass = "mmui::ChatSessionCell";
        private static readonly Regex AppId = new Regex(@"^[A-Za-z0-9_.!\-{}]+$",RegexOptions.CultureInvariant);

        internal static bool IsRegisteredAppId(string id)
        {
            return !String.IsNullOrEmpty(id) && id.Length <= 256 && AppId.IsMatch(id);
        }

        internal static List<IslandConversation> ReadWeChat(IslandNotice notice)
        {
            if (!IsWeChatWindow(notice)) return null;
            try
            {
                return WeChatRows(notice.TargetWindow).Cast<AutomationElement>()
                    .Select(row => IslandConversation.FromRow(row.Current.Name,RowId(row)))
                    .Where(chat => chat != null).GroupBy(chat => chat.RowId).Select(group => group.First())
                    .Take(16).ToList();
            }
            catch (ElementNotAvailableException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (COMException) { return null; }
        }

        internal static IslandNoticeOpen Open(IslandNotice notice)
        {
            if (OwnsWindow(notice))
            {
                ShowWindowAsync(notice.TargetWindow,9);
                SetForegroundWindow(notice.TargetWindow);
                if (notice.Conversation != null && IsWeChatWindow(notice) && OpenWeChatConversation(notice))
                    return IslandNoticeOpen.Conversation;
                return IslandNoticeOpen.Application;
            }
            return OpenRegisteredApp(notice.AppId) ? IslandNoticeOpen.Application : IslandNoticeOpen.Unavailable;
        }

        internal static bool OpenWeChatConversation(IslandNotice notice)
        {
            // Restoring the app can recreate accessibility elements. Open only an unambiguous
            // match in its conversation list, never a text field or an arbitrary screen position.
            for (int attempt = 0; attempt < 4 && OwnsWindow(notice); attempt++)
            {
                try
                {
                    var rows = WeChatRows(notice.TargetWindow).Cast<AutomationElement>();
                    var matches = rows.Where(row =>
                    {
                        var current = IslandConversation.FromRow(row.Current.Name,RowId(row));
                        return current != null && current.Name == notice.Conversation.Name;
                    }).Take(2).ToList();
                    var target = matches.Count == 1 && RowId(matches[0]) == notice.Conversation.RowId ? matches[0] : null;
                    if (target != null)
                    {
                        object pattern;
                        if (target.TryGetCurrentPattern(InvokePattern.Pattern,out pattern))
                        {
                            ((InvokePattern)pattern).Invoke();
                            return true;
                        }
                        if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
                        {
                            ((SelectionItemPattern)pattern).Select();
                            return true;
                        }
                    }
                }
                catch (ElementNotAvailableException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (COMException) { }
                if (attempt < 3) Thread.Sleep(100);
            }
            return false;
        }

        private static AutomationElementCollection WeChatRows(IntPtr hwnd)
        {
            return AutomationElement.FromHandle(hwnd).FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ClassNameProperty,WeChatRowClass));
        }

        private static string RowId(AutomationElement row)
        {
            return String.Join("/",row.GetRuntimeId().Select(part => part.ToString(CultureInfo.InvariantCulture)));
        }

        private static bool IsWeChatWindow(IslandNotice notice)
        {
            return OwnsWindow(notice) && (String.Equals(notice.TargetProcessName,"Weixin",StringComparison.OrdinalIgnoreCase)
                || String.Equals(notice.TargetProcessName,"WeChat",StringComparison.OrdinalIgnoreCase));
        }

        private static bool OwnsWindow(IslandNotice notice)
        {
            if (notice.TargetWindow == IntPtr.Zero || notice.TargetProcess == 0) return false;
            uint actual;
            GetWindowThreadProcessId(notice.TargetWindow,out actual);
            if (actual != notice.TargetProcess) return false;
            try
            {
                using (var process = Process.GetProcessById((int)actual))
                    return process.StartTime == notice.TargetProcessStarted &&
                        String.Equals(process.ProcessName,notice.TargetProcessName,StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception) { return false; }
        }

        private static bool OpenRegisteredApp(string id)
        {
            if (!IsRegisteredAppId(id)) return false;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return false;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic folder = shell.NameSpace("shell:AppsFolder");
                dynamic app = folder == null ? null : folder.ParseName(id);
                if (app == null) return false;
                app.InvokeVerb("open");
                return true;
            }
            catch (COMException) { return false; }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return false; }
        }

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window,int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    }
}
