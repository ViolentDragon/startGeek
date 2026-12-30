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
            internal string Name,ProcessName,Path;
            internal uint Owner;
            internal readonly List<TrayWindow> Windows=new List<TrayWindow>();
            internal Func<bool> ShowMenu;
            internal Func<bool,TrayExitResult> Exit;
            internal BitmapSource Icon;
            internal bool IsLauncher;
            internal Func<bool> Activate;
            internal bool PreferOwnerWake { get { return Owner!=0 && DockWindows.IsV2rayN(ProcessName); } }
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

        internal static bool IsShellControl(string type,string name)
        {
            // Windows also labels the quick settings cluster and both input
            // indicators as SystemTrayIcon. Keep app icons with similar names.
            if(type=="SystemTray.OmniButton" || type=="SystemTray.ShowDesktopButton" ||
                type=="SystemTray.AccentButton" || type=="SystemTray.OmniButtonCenter") return true;
            if(type=="SystemTray.NormalButton" && (name.StartsWith("任务栏输入指示",StringComparison.Ordinal) ||
                name.StartsWith("工作列輸入指示",StringComparison.Ordinal) ||
                name.StartsWith("Taskbar input indicator",StringComparison.OrdinalIgnoreCase))) return true;
            return IsChevron(type,name);
        }

        private static bool Invoke(AutomationElement element)
        {
            object pattern;
            if(element.TryGetCurrentPattern(InvokePattern.Pattern,out pattern))
                ((InvokePattern)pattern).Invoke();
            else return false;
            return true;
        }

        private void ReadButtons(IntPtr bar,AutomationElement root,bool legacy)
        {
            foreach(AutomationElement element in root.FindAll(TreeScope.Descendants,legacy ? Button : TrayButtons))
            {
                string type=element.Current.ClassName;
                string name=(element.Current.Name ?? "").Trim();
                if(IsShellControl(type,name) || (legacy && type=="Button" && element.Current.NativeWindowHandle!=0)) continue;
                if(name.Length>0 && element.Current.IsEnabled)
                {
                    var id=element.GetRuntimeId();
                    Pinned.Add(new Item { Name=name,Activate=()=>Invoke(element),
                        ShowMenu=()=>TrayContextMenu.TryShow(bar,id) });
                }
            }
        }

        internal static SystemTray Read()
        {
            var tray=ReadIcons();
            try { tray.MergeWindows(DockWindows.RunningTrayApps()); }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            return tray;
        }

        internal static SystemTray ReadIcons()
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

        internal void MergeWindows(IEnumerable<Item> apps)
        {
            foreach(var app in apps)
            {
                if(app.Windows.Count==0) continue;
                // A shared host can present unrelated apps under one PID. They
                // arrive separately and must keep their individual identities.
                var match=Pinned.FirstOrDefault(x=>x.Windows.Count==0 && x.Owner!=0 && app.Windows.Any(w=>w.Process==x.Owner)) ??
                    Pinned.FirstOrDefault(x=>x.Windows.Count==0 && app.Path!=null && String.Equals(x.Path,app.Path,StringComparison.OrdinalIgnoreCase));
                if(match==null)
                {
                    var named=Pinned.Where(x=>x.Owner==0 && x.Windows.Count==0 &&
                        (SameTitle(x.Name,app.Name) || SameTitle(x.Name,app.ProcessName))).Take(2).ToList();
                    if(named.Count==1) match=named[0];
                }
                if(match==null)
                {
                    match=app;
                    Pinned.Add(app);
                }
                else
                {
                    match.Windows.AddRange(app.Windows);
                    match.Icon=match.Icon ?? app.Icon;
                    match.Path=match.Path ?? app.Path;
                }
                var fromTray=match==app ? null : match.Activate;
                var first=match.Windows[0];
                match.Activate=()=>{
                    // A cached tile can outlive its window when the app hides to the tray.
                    bool sameOwner=fromTray!=null && first.Process==match.Owner && match.Owner!=0;
                    if(sameOwner && match.PreferOwnerWake && fromTray()) return true;
                    if(first.Run(TrayCommand.Activate)) return true;
                    return sameOwner && !match.PreferOwnerWake && !DockWindows.IsWindowVisible(first.Handle) && fromTray();
                };
            }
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
                match.ShowMenu=item.ShowMenu;
                var fallback=match.Activate;
                match.Activate=()=>{
                    // A shell click can toggle the window or only select the icon.
                    if(match.PreferOwnerWake && fallback!=null && fallback()) return true;
                    try { if(item.Activate()) return true; }
                    catch(ElementNotAvailableException) { }
                    catch(InvalidOperationException) { }
                    return !match.PreferOwnerWake && fallback!=null && fallback();
                };
            }
        }

        internal static SystemTray ReadFrom(IntPtr bar)
        {
            var tray=new SystemTray();
            if(bar==IntPtr.Zero) return tray;
            tray.ReadButtons(bar,AutomationElement.FromHandle(bar),false);
            if(tray.Pinned.Count==0)
            {
                var legacy=FindWindowEx(bar,IntPtr.Zero,"TrayNotifyWnd",null);
                if(legacy!=IntPtr.Zero) tray.ReadButtons(legacy,AutomationElement.FromHandle(legacy),true);
            }
            return tray;
        }
    }
}
