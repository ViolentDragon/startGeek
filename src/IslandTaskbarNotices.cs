using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Qige
{
    // Some apps ask the taskbar to flash without submitting a Windows toast.
    internal sealed class IslandTaskbarNotices
    {
        private const int ShellFlash = 0x8006;
        private const int MaxSources = 48;
        private readonly Dictionary<string,IslandNotice> latest = new Dictionary<string,IslandNotice>(StringComparer.OrdinalIgnoreCase);
        private HwndSource listener;
        private int shellMessage;
        private uint sequence;

        internal event Action Changed;

        internal void Start(Window window)
        {
            if (listener != null) return;
            int message = RegisterWindowMessage("SHELLHOOK");
            var source = PresentationSource.FromVisual(window) as HwndSource;
            if (message == 0 || source == null || !RegisterShellHookWindow(source.Handle)) return;
            shellMessage = message;
            listener = source;
            listener.AddHook(Receive);
        }

        internal void Stop()
        {
            if (listener == null) return;
            DeregisterShellHookWindow(listener.Handle);
            listener.RemoveHook(Receive);
            listener = null;
        }

        private IntPtr Receive(IntPtr handle,int message,IntPtr kind,IntPtr appWindow,ref bool handled)
        {
            if (message == shellMessage && kind.ToInt64() == ShellFlash && appWindow != IntPtr.Zero)
            {
                string app = ResolveApp(appWindow);
                if (app != null) Record(app,DateTimeOffset.Now);
            }
            return IntPtr.Zero;
        }

        private static string ResolveApp(IntPtr window)
        {
            uint pid;
            GetWindowThreadProcessId(window,out pid);
            if (pid == 0 || pid == GetCurrentProcessId()) return null;
            try
            {
                using(var process = Process.GetProcessById((int)pid))
                {
                    string name = process.ProcessName;
                    string display = DisplayName(name);
                    if (display != name) return display;
                    try
                    {
                        string product = process.MainModule.FileVersionInfo.ProductName;
                        return DisplayName(String.IsNullOrWhiteSpace(product) ? name : product.Trim());
                    }
                    catch (Win32Exception) { return name; }
                }
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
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

        internal void Record(string app,DateTimeOffset received)
        {
            string name = DisplayName(app);
            IslandNotice previous;
            if (latest.TryGetValue(name,out previous) && received >= previous.Created &&
                received - previous.Created < TimeSpan.FromSeconds(4)) return;
            if (previous == null && latest.Count == MaxSources)
                latest.Remove(latest.OrderBy(pair => pair.Value.Created).First().Key);
            latest[name] = new IslandNotice
            {
                Id = ++sequence, Created = received, Source = name, Title = "任务栏提醒", Message = "请打开应用查看。",
                TaskbarSourceKey = "taskbar:" + name.ToUpperInvariant()
            };
            var notify = Changed;
            if (notify != null) notify();
        }

        internal List<IslandNotice> Merge(List<IslandNotice> toasts)
        {
            if (latest.Count == 0) return toasts;
            var result = new List<IslandNotice>(toasts);
            foreach (var pair in latest.ToArray())
            {
                var alert = pair.Value;
                var toast = toasts.FirstOrDefault(item => String.Equals(DisplayName(item.Source),pair.Key,StringComparison.OrdinalIgnoreCase));
                if (toast != null)
                {
                    // Give a real toast from the same app priority when it describes the same arrival.
                    if (toast.Created >= alert.Created.AddSeconds(-6))
                    {
                        latest.Remove(pair.Key);
                        continue;
                    }
                    if (alert.SourceKey == alert.TaskbarSourceKey) latest[pair.Key] = alert = alert.WithToastSource(toast);
                }
                result.Add(alert);
            }
            return result.OrderByDescending(item => item.Created).ToList();
        }

        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")] private static extern bool RegisterShellHookWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool DeregisterShellHookWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
    }
}
