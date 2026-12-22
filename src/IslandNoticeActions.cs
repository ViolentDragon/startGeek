using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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

        internal IslandConversation(string name,string count,string rowId) { Name=name; Count=count; RowId=rowId; }

        internal static IslandConversation FromRow(string label,string rowId)
        {
            var match = Unread.Match(label ?? "");
            if (!match.Success || String.IsNullOrEmpty(rowId)) return null;
            string name = match.Groups["name"].Value.Trim();
            return name.Length == 0 || name.Length > 160 ? null :
                new IslandConversation(name,match.Groups["badge"].Value,rowId);
        }
    }

    internal enum IslandNoticeOpen { Unavailable, Application, Conversation, TimedOut, ForegroundDenied, TrayRequired }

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
            if (!IsWeChatProcess(notice) || !OwnsWindow(notice) || NeedsWeChatWake(notice.TargetWindow)) return null;
            try
            {
                if (GetForegroundWindow() == notice.TargetWindow || !IsWindowEnabled(notice.TargetWindow)) return null;
                return WeChatRows(notice.TargetWindow)
                    .Select(row => IslandConversation.FromRow(row.Current.Name,RowId(row)))
                    .Where(chat => chat != null).GroupBy(chat => chat.RowId).Select(group => group.First())
                    .Take(16).ToList();
            }
            catch (ElementNotAvailableException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (COMException) { return null; }
        }

        internal static IslandNoticeOpen Open(IslandNotice notice,Action activated = null,
            Func<IslandNotice,IslandNoticeOpen> wakeWeChat = null)
        {
            if (OwnsWindow(notice))
            {
                var window = InputWindow(notice);
                if (window == IntPtr.Zero) return IslandNoticeOpen.Unavailable;
                bool weChat = window == notice.TargetWindow && IsWeChatProcess(notice);
                if (weChat && NeedsWeChatWake(window))
                {
                    // Only the notification worker may wait for a tray activation. The Dock
                    // can still restore a genuinely visible, minimized application window.
                    if (wakeWeChat != null) return wakeWeChat(notice);
                    if (!IsWindowVisible(window) || IsWeChatTrayWindow(window)) return IslandNoticeOpen.Unavailable;
                }
                if (IsIconic(window)) ShowWindowAsync(window,9);
                else if (!IsWindowVisible(window)) ShowWindowAsync(window,5);
                if (GetForegroundWindow() != window && !SetForegroundWindow(window)) return IslandNoticeOpen.ForegroundDenied;
                if (activated != null) activated();
                if (weChat && notice.Conversation != null &&
                    OpenWeChatConversation(notice,() => GetForegroundWindow() == window))
                    return IslandNoticeOpen.Conversation;
                return IslandNoticeOpen.Application;
            }
            return OpenRegisteredApp(notice.AppId) ? IslandNoticeOpen.Application : IslandNoticeOpen.Unavailable;
        }

        // A flash can come from Qt's tray callback HWND. Showing it, or forcing a
        // hidden Qt window visible, bypasses Weixin's own rendering and input setup.
        private static bool IsWeChatTrayWindow(IntPtr window)
        {
            var name = new StringBuilder(128);
            return GetClassName(window,name,name.Capacity) > 0 &&
                name.ToString().EndsWith("WxTrayIconMessageWindowClass",StringComparison.OrdinalIgnoreCase);
        }

        internal static bool NeedsWeChatWake(IntPtr window)
        {
            return !IsWindowVisible(window) || IsIconic(window) || IsWeChatTrayWindow(window);
        }

        internal static IslandNoticeOpen WakeWeChat(IslandNotice notice)
        {
            return RestoreWeChat(notice,()=>RequestWeChatWake(notice),GetForegroundWindow);
        }

        internal static bool RequestWeChatWake(IslandNotice notice)
        {
            if (!IsWeChatProcess(notice)) return false;
            try
            {
                const uint isProtocol = 0x1000, executable = 2;
                var handler = new StringBuilder(1024);
                int length = handler.Capacity;
                if (AssocQueryString(isProtocol,executable,"weixin","open",handler,ref length) != 0) return false;
                using (var process = Process.GetProcessById((int)notice.TargetProcess))
                {
                    var module = process.MainModule;
                    if (process.StartTime != notice.TargetProcessStarted || module == null ||
                        !String.Equals(handler.ToString(),module.FileName,StringComparison.OrdinalIgnoreCase)) return false;
                }
                DesktopShell.Open("weixin://");
                return true;
            }
            catch (Win32Exception) { return false; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        internal static IslandNoticeOpen RestoreWeChat(IslandNotice notice,Func<bool> request,Func<IntPtr> foreground)
        {
            try
            {
                if (!request()) return IslandNoticeOpen.TrayRequired;
                // A successful ShellExecute only means Windows accepted the URI. Confirm
                // the original client owns a responsive foreground window before clearing.
                var timer = Stopwatch.StartNew();
                do
                {
                    var window = foreground();
                    if (WeChatReady(notice,window) && foreground() == window) return IslandNoticeOpen.Application;
                    Thread.Sleep(35);
                } while (timer.ElapsedMilliseconds < 1800);
            }
            catch (Win32Exception) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return IslandNoticeOpen.TrayRequired;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            internal int Size, Flags;
            internal IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            internal int Left, Top, Right, Bottom;
        }

        private static bool WeChatReady(IslandNotice notice,IntPtr window)
        {
            if (window == IntPtr.Zero) return false;
            uint pid;
            var thread = GetWindowThreadProcessId(window,out pid);
            if (thread == 0 || pid != notice.TargetProcess || !IsWindowEnabled(window) || NeedsWeChatWake(window)) return false;
            var input = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            if (!GetGUIThreadInfo(thread,ref input) || input.Active != window || input.Focus == IntPtr.Zero) return false;
            // WM_NULL checks the message loop without injecting input into a chat.
            const uint abortIfHung = 2, errorOnExit = 0x20;
            IntPtr unused;
            return SendMessageTimeout(window,0,IntPtr.Zero,IntPtr.Zero,abortIfHung|errorOnExit,120,out unused) != IntPtr.Zero &&
                OwnsWindow(notice,window);
        }

        internal static IntPtr InputWindow(IslandNotice notice)
        {
            var owner = notice.TargetWindow;
            if (IsWindowEnabled(owner)) return owner;
            // A modal dialog disables its owner. Restoring the owner alone leaves the app unclickable.
            var popup = GetWindow(owner,6); // GW_ENABLEDPOPUP
            uint pid;
            GetWindowThreadProcessId(popup,out pid);
            return popup != owner && pid == notice.TargetProcess && IsWindowVisible(popup) && IsWindowEnabled(popup)
                ? popup : IntPtr.Zero;
        }

        internal static bool OpenWeChatConversation(IslandNotice notice,Func<bool> stillForeground)
        {
            // Restoring the app can recreate accessibility elements. Open only an unambiguous
            // match in its conversation list, never a text field or an arbitrary screen position.
            if (!OwnsWindow(notice) || !IsWindowEnabled(notice.TargetWindow) || !stillForeground()) return false;
            try
            {
                var rows = WeChatRows(notice.TargetWindow);
                var matches = rows.Where(row =>
                {
                    var current = IslandConversation.FromRow(row.Current.Name,RowId(row));
                    return current != null && current.Name == notice.Conversation.Name;
                }).Take(2).ToList();
                var target = matches.Count == 1 && RowId(matches[0]) == notice.Conversation.RowId ? matches[0] : null;
                if (target != null && stillForeground() && IsWindowEnabled(notice.TargetWindow))
                {
                    object pattern;
                    if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern,out pattern))
                    {
                        var selection = (SelectionItemPattern)pattern;
                        if (!selection.Current.IsSelected) selection.Select();
                        return true;
                    }
                    if (target.TryGetCurrentPattern(InvokePattern.Pattern,out pattern))
                    {
                        ((InvokePattern)pattern).Invoke();
                        return true;
                    }
                }
            }
            catch (ElementNotAvailableException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            return false;
        }

        private static IList<AutomationElement> WeChatRows(IntPtr hwnd)
        {
            // Look for the session list near the root, then examine only its direct children.
            // A descendant search can materialize the entire message history in WeChat's UI thread.
            var parents = new Queue<AutomationElement>();
            parents.Enqueue(AutomationElement.FromHandle(hwnd));
            var walker = TreeWalker.RawViewWalker;
            var cache = new CacheRequest();
            cache.Add(AutomationElement.ClassNameProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            int remaining = 180;
            var timer = Stopwatch.StartNew();
            while (parents.Count > 0)
            {
                var rows = new List<AutomationElement>();
                for (var child = walker.GetFirstChild(parents.Dequeue(),cache); child != null; child = walker.GetNextSibling(child,cache))
                {
                    if (--remaining == 0 || timer.ElapsedMilliseconds > 1500) return new List<AutomationElement>();
                    if (child.Cached.ClassName == WeChatRowClass) { rows.Add(child); continue; }
                    var type = child.Cached.ControlType;
                    if (rows.Count == 0 && (type == ControlType.Pane || type == ControlType.Group || type == ControlType.Custom ||
                        type == ControlType.List || type == ControlType.Window || type == ControlType.Tab || type == ControlType.TabItem))
                        parents.Enqueue(child);
                }
                if (rows.Count != 0) return rows;
            }
            return new List<AutomationElement>();
        }

        private static string RowId(AutomationElement row)
        {
            return String.Join("/",row.GetRuntimeId().Select(part => part.ToString(CultureInfo.InvariantCulture)));
        }

        private static bool IsWeChatProcess(IslandNotice notice)
        {
            return String.Equals(notice.TargetProcessName,"Weixin",StringComparison.OrdinalIgnoreCase)
                || String.Equals(notice.TargetProcessName,"WeChat",StringComparison.OrdinalIgnoreCase);
        }

        internal static bool OwnsWindow(IslandNotice notice)
        {
            return OwnsWindow(notice,notice.TargetWindow);
        }

        private static bool OwnsWindow(IslandNotice notice,IntPtr window)
        {
            if (window == IntPtr.Zero || notice.TargetProcess == 0) return false;
            uint actual;
            GetWindowThreadProcessId(window,out actual);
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
            try { return DesktopShell.OpenRegisteredApp(id); }
            catch (InvalidOperationException) { return false; }
        }

        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread,ref GuiThreadInfo input);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int length);
        [DllImport("shlwapi.dll",CharSet=CharSet.Unicode)] private static extern int AssocQueryString(uint flags,uint kind,string scheme,string verb,StringBuilder value,ref int length);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window,uint message,IntPtr wParam,IntPtr lParam,uint flags,uint timeout,out IntPtr result);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window,int command);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr owner,uint command);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    }
}
