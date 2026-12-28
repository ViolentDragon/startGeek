using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Media.Imaging;

namespace Qige
{
    // Resolve the live Explorer controls on demand. Never move the user's pointer
    // or send global keys, including when Explorer has rebuilt the taskbar.
    internal sealed class SystemTray
    {
        internal sealed class Item
        {
            internal string Name,ProcessName;
            internal BitmapSource Icon;
            internal bool IsLauncher;
            internal Func<bool> Activate;
        }

        internal readonly List<Item> Pinned=new List<Item>();
        private static readonly Condition TrayButtons=new OrCondition(
            new AndCondition(new PropertyCondition(AutomationElement.AutomationIdProperty,"SystemTrayIcon"),
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button)),
            new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.ChevronIconView"),
            new PropertyCondition(AutomationElement.ClassNameProperty,"SystemTray.NotifyIconView"));
        private static readonly Condition Button=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button);

        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);

        internal static bool IsChevron(string type,string name)
        {
            if(type=="SystemTray.ChevronIconView") return true;
            if(type=="SystemTray.NotifyIconView") return false;
            return name=="显示隐藏的图标" || name=="显示隐藏图标" || name=="显示隐藏的图示" ||
                name=="显示隐藏的图标。" || name=="顯示隱藏的圖示" ||
                String.Equals(name,"Show hidden icons",StringComparison.OrdinalIgnoreCase);
        }

        private static bool Invoke(AutomationElement element)
        {
            object pattern;
            if(element.TryGetCurrentPattern(InvokePattern.Pattern,out pattern))
                ((InvokePattern)pattern).Invoke();
            else return false;
            return true;
        }

        private void ReadButtons(AutomationElement root,bool legacy)
        {
            foreach(AutomationElement element in root.FindAll(TreeScope.Descendants,legacy ? Button : TrayButtons))
            {
                string type=element.Current.ClassName;
                if(type=="SystemTray.OmniButton" || type=="SystemTray.ShowDesktopButton") continue;
                string name=(element.Current.Name ?? "").Trim();
                if(IsChevron(type,name) || (legacy && type=="Button" && element.Current.NativeWindowHandle!=0)) continue;
                if(name.Length>0 && element.Current.IsEnabled)
                    Pinned.Add(new Item { Name=name,Activate=()=>Invoke(element) });
            }
        }

        internal static SystemTray Read()
        {
            var tray=new SystemTray();
            try { tray.Pinned.AddRange(DockWindows.RegisteredIcons()); }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            // Read already-created providers only. Never invoke the chevron or
            // show the Explorer overflow window to populate the panel.
            foreach(var handle in new[]{TaskbarMask.Primary,FindWindowEx(IntPtr.Zero,IntPtr.Zero,"TopLevelWindowForOverflowXamlIsland",null),
                FindWindowEx(IntPtr.Zero,IntPtr.Zero,"NotifyIconOverflowWindow",null)})
            {
                if(handle==IntPtr.Zero) continue;
                try { tray.Merge(ReadFrom(handle)); }
                catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            }
            return tray;
        }

        private static bool SameTitle(string label,string other)
        {
            if(String.IsNullOrWhiteSpace(label) || String.IsNullOrWhiteSpace(other)) return false;
            var first=label.Split('\r','\n')[0].Trim();
            return first.Length>0 && String.Equals(first,other.Split('\r','\n')[0].Trim(),StringComparison.OrdinalIgnoreCase);
        }

        internal void Merge(SystemTray live)
        {
            foreach(var item in live.Pinned)
            {
                var match=Pinned.FirstOrDefault(x=>String.Equals(x.Name,item.Name,StringComparison.OrdinalIgnoreCase));
                if(match==null)
                {
                    var related=Pinned.Where(x=>SameTitle(x.Name,item.Name) || SameTitle(x.ProcessName,item.Name)).Take(2).ToList();
                    if(related.Count==1) match=related[0];
                }
                if(match==null) { Pinned.Add(item);continue; }
                match.Name=item.Name;
                var fallback=match.Activate;
                match.Activate=()=>{
                    try { if(item.Activate()) return true; }
                    catch(ElementNotAvailableException) { }
                    catch(InvalidOperationException) { }
                    return fallback!=null && fallback();
                };
            }
        }

        internal static SystemTray ReadFrom(IntPtr bar)
        {
            var tray=new SystemTray();
            if(bar==IntPtr.Zero) return tray;
            tray.ReadButtons(AutomationElement.FromHandle(bar),false);
            if(tray.Pinned.Count==0)
            {
                var legacy=FindWindowEx(bar,IntPtr.Zero,"TrayNotifyWnd",null);
                if(legacy!=IntPtr.Zero) tray.ReadButtons(AutomationElement.FromHandle(legacy),true);
            }
            return tray;
        }
    }
}
