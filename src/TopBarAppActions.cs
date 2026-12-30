using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Qige
{
    internal sealed partial class TopBarRunningApps
    {
        internal Action<AppEntry> LaunchNew,RunAsAdmin,Properties;
        internal Action<AppEntry,bool> SetPinned;
        internal Action<List<string>> ReorderPins;
        private IntPtr foreground;
        private Dictionary<string,DateTimeOffset> alerts;
        private readonly Dictionary<string,DateTimeOffset> viewed=new Dictionary<string,DateTimeOffset>(Keys);
        private static readonly Brush activeMark=new SolidColorBrush(Color.FromRgb(84,216,255));
        private static readonly Brush inactiveMark=new SolidColorBrush(Color.FromArgb(215,255,255,255));

        internal void SetAlerts(Dictionary<string,DateTimeOffset> pending)
        {
            if(!Enabled || alerts==pending) return;
            alerts=pending;
            foreach(var tile in sequence) UpdateRunning(tile,tile.App);
            // Rebuild overflow buttons when the list of alert sources changes.
            if(Packed) { visible=-1;layout(); }
        }

        private bool NeedsAttention(string target,bool active)
        {
            DateTimeOffset created,read;
            if(alerts==null || target==null || !alerts.TryGetValue(target,out created)) return false;
            if(active) viewed[target]=created;
            return !viewed.TryGetValue(target,out read) || read<created;
        }

        internal void SetForeground(IntPtr window)
        {
            if(foreground==window) return;
            foreground=window;
            foreach(var tile in sequence) UpdateRunning(tile,tile.App);
            if(Packed && alerts!=null) { visible=-1;layout(); }
        }

        private void UpdateRunning(Tile tile,DockApplication app)
        {
            tile.App=app;
            bool active=app!=null && foreground!=IntPtr.Zero && app.Handles.Contains(foreground);
            bool notify=tile.Hint!=null;
            if(alerts!=null)
            {
                if(app!=null)
                {
                    notify|=NeedsAttention(app.Entry.Target,active);
                    notify|=NeedsAttention(app.ShellTarget,active);
                }
                if(tile.Pin!=null) notify|=NeedsAttention(tile.Pin.DockTarget,active);
            }
            tile.Badge.Visibility=notify ? Visibility.Visible : Visibility.Collapsed;
            var mark=tile.Running;
            mark.Visibility=app==null ? Visibility.Collapsed : Visibility.Visible;
            mark.Width=active ? 16 : 7;
            mark.Background=active ? activeMark : inactiveMark;
            AutomationProperties.SetItemStatus(tile.Button,active ? "当前窗口" :
                app!=null ? "运行中" : tile.Pin!=null ? "Dock 固定软件" : "有新消息");
        }

        private static AppEntry LaunchTarget(Tile tile)
        {
            if(tile.Pin!=null) return tile.Pin;
            var app=tile.App;
            if(app==null) return null;
            return String.IsNullOrEmpty(app.ShellTarget) ? app.Entry : app.Entry.WithTarget(app.ShellTarget);
        }

        private void AttachActions(Tile tile)
        {
            var button=tile.Button;
            bool middle=false;
            button.PreviewMouseDown+=(s,e)=>middle=e.ChangedButton==MouseButton.Middle;
            button.MouseLeave+=(s,e)=>middle=false;
            button.PreviewMouseLeftButtonDown+=(s,e)=>{
                if(split && e.ClickCount!=2 && (Keyboard.Modifiers&(ModifierKeys.Shift|ModifierKeys.Control))==0)
                    e.Handled=true;
            };
            button.Click+=(s,e)=>{e.Handled=true;InvokeIcon(button,Keyboard.Modifiers);};
            button.MouseUp+=(s,e)=>{
                if(e.ChangedButton!=MouseButton.Middle || !middle) return;
                middle=false;
                e.Handled=true;
                InvokeIcon(button,ModifierKeys.Shift);
            };
            // While dragging a document, bring its destination forward without
            // consuming the drop or opening the file on the user's behalf.
            button.AllowDrop=true;
            int? entered=null;
            button.DragLeave+=(s,e)=>entered=null;
            button.DragEnter+=(s,e)=>entered=Environment.TickCount;
            button.DragOver+=(s,e)=>{
                if(!entered.HasValue || unchecked((uint)(Environment.TickCount-entered.Value))<550) return;
                entered=null;
                if(tile.App!=null && tile.App.Handles.Count==1) Cycle(tile);
                else if(tile.App!=null) ShowPreview(button);
            };
        }

        internal void InvokeIcon(Button button,ModifierKeys keys)
        {
            var tile=button.Tag as Tile;
            if(!Enabled || tile==null || button.Parent!=Strip) return;
            if((keys&ModifierKeys.Shift)!=0)
            {
                ClosePreview();
                if((keys&ModifierKeys.Control)!=0)
                {
                    var file=tile.App!=null ? tile.App.Entry : tile.Pin;
                    if(file!=null && RunAsAdmin!=null && Launcher.CanRunAsAdmin(file)) RunAsAdmin(file);
                    return;
                }
                var entry=LaunchTarget(tile);
                if(entry!=null && LaunchNew!=null) LaunchNew(entry);
            }
            else if((keys&ModifierKeys.Control)!=0 && tile.App!=null && tile.App.Handles.Count>0) Cycle(tile);
            else Open(tile);
        }

        private void Cycle(Tile tile)
        {
            ClosePreview();
            var app=tile.App;
            var group=DockWindowPreview.Resolve(app.Entry.Target,app.Handles);
            if(group.Count==0 || SelectWindow==null) return;
            // Z order changes as soon as a window comes forward. Use a stable
            // order so Ctrl+click reaches every window, including the third.
            var current=group.FirstOrDefault(t=>t.TargetWindow==foreground);
            var next=group[0];
            if(current!=null)
            {
                group.Sort((a,b)=>a.TargetWindow.ToInt64().CompareTo(b.TargetWindow.ToInt64()));
                next=group[(group.IndexOf(current)+1)%group.Count];
            }
            SelectWindow(app.Entry.Target,next);
        }

        private static MenuItem ActionItem(string name,string glyph,Action action)
        {
            var item=Command(name,action);
            item.Tag=glyph;
            return item;
        }

        private void FillActions(ItemCollection items,Tile tile,ContextMenu menu)
        {
            var app=tile.App;
            var group=app==null ? new List<IslandNotice>() : DockWindowPreview.Resolve(app.Entry.Target,app.Handles);
            bool windowsOnly=menu!=null && group.Count!=0 && (Keyboard.Modifiers&ModifierKeys.Shift)!=0;
            var entry=LaunchTarget(tile);
            if(!windowsOnly)
            {
                var message=tile.Hint;
                if(message!=null) items.Add(ActionItem("查看新消息","\uE715",message.Open));
                if(entry!=null)
                {
                    if(group.Count<=1)
                        items.Add(ActionItem(app==null ? "打开软件" : "切换到软件","\uE8A7",()=>{
                            if(group.Count==1) IslandNoticeActions.Open(group[0]);
                            else if(app!=null && Activate!=null) Activate(app);
                            else if(OpenPin!=null) OpenPin(entry);
                        }));
                    if(app!=null && LaunchNew!=null) items.Add(ActionItem("打开新窗口","\uE78B",()=>LaunchNew(entry)));
                    var file=app!=null ? app.Entry : entry;
                    if(!file.IsShellApp)
                    {
                        if(RunAsAdmin!=null && Launcher.CanRunAsAdmin(file))
                            items.Add(ActionItem("以管理员身份运行","\uE7EF",()=>RunAsAdmin(file)));
                        if(RevealFile!=null) items.Add(ActionItem("打开文件所在位置","\uE838",()=>RevealFile(file)));
                        if(Properties!=null) items.Add(ActionItem("属性","\uE946",()=>Properties(file)));
                    }
                    if(SetPinned!=null)
                    {
                        var pin=tile.Pin ?? (app==null ? null : pins.FirstOrDefault(p=>app.Matches(p.DockTarget)));
                        items.Add(pin==null ? ActionItem("固定到 Dock","\uE718",()=>SetPinned(entry,true)) :
                            ActionItem("从 Dock 取消固定","\uE77A",()=>SetPinned(pin,false)));
                    }
                }
            }
            if(group.Count!=0)
            {
                if(items.Count!=0) items.Add(new Separator());
                AddWindows(items,group);
            }
            if(!split && !windowsOnly)
            {
                items.Add(new Separator());
                items.Add(Command(vertical ? "移到上端" : "移到左端",()=>Move(tile,false,FirstOther(left,tile))));
                items.Add(Command(vertical ? "移到下端" : "移到右端",()=>Move(tile,true,null)));
            }
            if(menu!=null && !windowsOnly && entry!=null && LaunchNew!=null)
            {
                var recent=app!=null && !String.IsNullOrEmpty(app.ShellTarget) ? app.Entry.WithTarget(app.ShellTarget) : entry;
                TopBarRecent.Populate(menu,recent,group.Count==0 ? IntPtr.Zero : group[0].TargetWindow);
            }
        }

        private static void AddWindows(ItemCollection items,List<IslandNotice> group)
        {
            var first=group[0];
            bool many=group.Count>1;
            if(many)
            {
                var list=new MenuItem {Header="打开的窗口 ("+group.Count+")",Tag="\uE8A7"};
                foreach(var target in group) list.Items.Add(Command(target.Title,()=>IslandNoticeActions.Open(target)));
                items.Add(list);
            }
            Action<TrayCommand> apply=command=>{
                // Snapshot only this application's windows. The tray helper rechecks
                // ownership and modal dialogs before sending each request.
                foreach(var target in group) DockWindows.RunWindowCommand(target,command);
            };
            if(many || DockWindows.IsIconic(first.TargetWindow) || DockWindows.IsZoomed(first.TargetWindow))
                items.Add(ActionItem(many ? "还原所有窗口" : "还原","\uE923",()=>apply(TrayCommand.Restore)));
            if(many || !DockWindows.IsIconic(first.TargetWindow))
                items.Add(ActionItem(many ? "最小化所有窗口" : "最小化","\uE921",()=>apply(TrayCommand.Minimize)));
            if(many || !DockWindows.IsZoomed(first.TargetWindow))
                items.Add(ActionItem(many ? "最大化所有窗口" : "最大化","\uE922",()=>apply(TrayCommand.Maximize)));
            items.Add(CloseOthersItem(group,first));
            items.Add(ActionItem(many ? "关闭所有窗口" : "关闭窗口","\uE8BB",()=>apply(TrayCommand.Close)));
        }
    }
}
