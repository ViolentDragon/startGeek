using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using Microsoft.Win32;

namespace Qige
{
    internal static class IslandBrowserSource
    {
        private static readonly HashSet<string> names = BrowserNames();
        private static readonly string[] appIdPrefixes = {
            "Chrome.", "Google.Chrome.", "Chromium.", "MSEdge.", "Microsoft.MicrosoftEdge_", "Microsoft.MicrosoftEdge.Stable_",
            "FirefoxToast-", "FirefoxPortableToast-", "Mozilla.Firefox_", "Mozilla.Firefox.",
            "Brave.", "BraveBrowser.", "Opera.", "Vivaldi.", "QQBrowser.", "360Chrome.", "360se."
        };

        // Match the sender only. A chat about a browser, or an app using WebView2,
        // should still be able to notify the user.
        internal static bool Matches(IslandNotice notice)
        {
            if (names.Contains(Normalize(notice.TargetProcessName)) || names.Contains(Normalize(notice.Source))) return true;
            string id = notice.AppId;
            if (String.IsNullOrEmpty(id)) return false;
            if (names.Contains(Normalize(id))) return true;
            foreach (var prefix in appIdPrefixes)
                if (id.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static string Normalize(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            value = value.Trim();
            if (value.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            {
                int start = Math.Max(value.LastIndexOf('\\'),value.LastIndexOf('/')) + 1;
                value = value.Substring(start,value.Length - start - 4);
            }
            return value;
        }

        private static HashSet<string> BrowserNames()
        {
            // Also cover portable browsers and toasts remaining after an uninstall.
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
                "chrome", "chrome_proxy", "Google Chrome", "Google.Chrome", "Google Chrome 浏览器", "谷歌浏览器", "Chromium",
                "msedge", "msedge_proxy", "Edge", "Microsoft Edge", "MicrosoftEdge", "Microsoft.MicrosoftEdge", "iexplore", "Internet Explorer",
                "Firefox", "Mozilla Firefox", "Mozilla.Firefox", "Firefox 隐私浏览", "火狐浏览器", "Waterfox", "LibreWolf",
                "Brave", "BraveBrowser", "Brave Browser", "Opera", "Opera GX", "Opera Internet Browser", "Vivaldi", "Arc",
                "QQBrowser", "QQ浏览器", "360se", "360安全浏览器", "360Chrome", "360ChromeX", "360极速浏览器", "360极速浏览器X",
                "SogouExplorer", "搜狗高速浏览器", "搜狗浏览器", "UCBrowser", "UC浏览器", "Maxthon", "傲游浏览器",
                "Quark", "夸克浏览器", "BaiduBrowser", "百度浏览器", "2345Explorer", "2345加速浏览器"
            };
            // Read Windows' browser registrations once, never per notification.
            foreach (var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
            foreach (var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(hive,view))
                    using (var clients = root.OpenSubKey(@"SOFTWARE\Clients\StartMenuInternet"))
                    {
                        if (clients == null) continue;
                        foreach (var key in clients.GetSubKeyNames())
                        using (var browser = clients.OpenSubKey(key))
                        {
                            if (browser == null) continue;
                            if (!String.IsNullOrWhiteSpace(key)) result.Add(Normalize(key));
                            string name = browser.GetValue(null) as string;
                            if (!String.IsNullOrWhiteSpace(name)) result.Add(Normalize(name));
                            using (var capabilities = browser.OpenSubKey("Capabilities"))
                            {
                                if (capabilities == null) continue;
                                name = capabilities.GetValue("ApplicationName") as string;
                                if (!String.IsNullOrWhiteSpace(name)) result.Add(Normalize(name));
                                string icon = capabilities.GetValue("ApplicationIcon") as string;
                                if (String.IsNullOrEmpty(icon)) continue;
                                int end = icon.LastIndexOf(".exe",StringComparison.OrdinalIgnoreCase);
                                if (end > 0) result.Add(Normalize(icon.Substring(0,end+4).TrimStart('"')));
                            }
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SecurityException) { }
            }
            return result;
        }
    }
}
