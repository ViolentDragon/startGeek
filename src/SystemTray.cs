using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace Qige
{
    // Resolve the live Explorer controls on demand. Never move the user's pointer
    // or send global keys, including when Explorer has rebuilt the taskbar.
    internal sealed class SystemTray
    {
        internal sealed class Item
        {
            internal string Name;
            internal Func<bool> Activate;
        }

        internal readonly List<Item> Pinned=new List<Item>();
        internal Func<bool> Expand;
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
            else if(element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out pattern))
            {
                var expand=(ExpandCollapsePattern)pattern;
                if(expand.Current.ExpandCollapseState==ExpandCollapseState.Expanded) expand.Collapse();
                else expand.Expand();
            }
            else if(element.TryGetCurrentPattern(TogglePattern.Pattern,out pattern))
                ((TogglePattern)pattern).Toggle();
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
                if(IsChevron(type,name) || (legacy && type=="Button" && element.Current.NativeWindowHandle!=0))
                    Expand=()=>Invoke(element);
                else if(name.Length>0)
                    Pinned.Add(new Item { Name=name,Activate=()=>Invoke(element) });
            }
        }

        internal static SystemTray Read()
        {
            return ReadFrom(TaskbarMask.Primary);
        }

        internal static SystemTray ReadFrom(IntPtr bar)
        {
            var tray=new SystemTray();
            if(bar==IntPtr.Zero) return tray;
            tray.ReadButtons(AutomationElement.FromHandle(bar),false);
            if(tray.Expand==null && tray.Pinned.Count==0)
            {
                var legacy=FindWindowEx(bar,IntPtr.Zero,"TrayNotifyWnd",null);
                if(legacy!=IntPtr.Zero) tray.ReadButtons(AutomationElement.FromHandle(legacy),true);
            }
            return tray;
        }
    }
}
