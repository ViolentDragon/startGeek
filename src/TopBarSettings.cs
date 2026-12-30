using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Qige
{
    internal sealed class TopBarSettings
    {
        private readonly CheckBox show,reserve,running,split;
        private readonly TextBlock splitHint;
        private TopBarAppOrder order;
        private readonly Action changed;
        private readonly Dictionary<CheckBox,TopBarItem> items=new Dictionary<CheckBox,TopBarItem>();
        private readonly ListBox material,clockPosition,edge;
        private static readonly AppBarEdge[] edges={AppBarEdge.Top,AppBarEdge.Bottom,AppBarEdge.Left,AppBarEdge.Right};
        private static readonly TopBarClockPosition[] positions={TopBarClockPosition.Left,TopBarClockPosition.Center,TopBarClockPosition.Right};
        private readonly TextBox city;
        internal readonly ContentControl Preview;

        internal TopBarSettings(Window window,Preferences settings,Action changed)
        {
            this.changed=changed;
            order=settings.TopBarOrder;
            running=(CheckBox)window.FindName("TopBarRunningApps");
            running.IsChecked=settings.TopBarRunningApps;
            split=(CheckBox)window.FindName("TopBarSplitApps");
            split.IsChecked=settings.TopBarRunningApps && settings.TopBarSplitApps;
            splitHint=(TextBlock)window.FindName("SplitAppsHint");
            show=(CheckBox)window.FindName("ShowTopBar");
            reserve=(CheckBox)window.FindName("ReserveTopBarSpace");
            material=(ListBox)window.FindName("TopBarMaterial");
            clockPosition=(ListBox)window.FindName("TopBarClockPosition");
            edge=(ListBox)window.FindName("TopBarPosition");
            edge.ItemsSource=new[]{"顶部","底部","左侧","右侧"};
            city=(TextBox)window.FindName("TopBarCity");
            Preview=(ContentControl)window.FindName("TopBarPreview");
            show.IsChecked=settings.ShowTopBar;
            reserve.IsChecked=!settings.OverlayTopBar;
            city.Text=settings.TopBarCity ?? settings.IslandCity ?? "";
            material.ItemsSource=new[]{"轻白毛玻璃","全透明"};
            material.SelectedIndex=settings.ClearTopBar ? 1 : 0;
            SelectEdge(settings.BarEdge);
            SetEdgeLabels(Array.IndexOf(positions,settings.TopBarClock));
            var grid=(UniformGrid)window.FindName("TopBarItems");
            // Keep a full switch, its gap and the longest caption together on narrow windows.
            grid.SizeChanged+=(s,e)=>{
                if(!e.WidthChanged) return;
                double slot=10+36+10+4.5*window.FontSize+10;
                grid.Columns=e.NewSize.Width>=4*slot ? 4 : e.NewSize.Width>=3*slot ? 3 : 2;
            };
            foreach(CheckBox check in grid.Children)
            {
                var item=(TopBarItem)Enum.Parse(typeof(TopBarItem),(string)check.Tag);
                items.Add(check,item);
                check.IsChecked=(settings.BarItems & item)!=0;
            }
            RoutedEventHandler update=(s,e)=>changed();
            grid.AddHandler(ToggleButton.CheckedEvent,update);
            grid.AddHandler(ToggleButton.UncheckedEvent,update);
            show.Checked+=update;
            show.Unchecked+=update;
            running.Checked+=update;
            // Let the linked switch send the one preview update after both values settle.
            running.Unchecked+=(s,e)=>{
                if(split.IsChecked==true) split.IsChecked=false;
                else changed();
            };
            split.Checked+=(s,e)=>{
                if(running.IsChecked!=true) running.IsChecked=true;
                else changed();
            };
            split.Unchecked+=update;
            reserve.Checked+=update;
            reserve.Unchecked+=update;
            material.SelectionChanged+=(s,e)=>changed();
            edge.SelectionChanged+=(s,e)=>{
                if(edge.SelectedIndex<0) return;
                SetEdgeLabels(clockPosition.SelectedIndex);
                changed();
            };
            clockPosition.SelectionChanged+=(s,e)=>{if(!changingLabels) changed();};
            city.TextChanged+=(s,e)=>changed();
        }

        internal void SelectEdge(AppBarEdge value) { edge.SelectedIndex=Array.IndexOf(edges,value); }

        internal void Reorder(TopBarAppOrder next)
        {
            order=next;
            changed();
        }

        private bool changingLabels;
        private void SetEdgeLabels(int selected)
        {
            changingLabels=true;
            bool vertical=TopBarPlacement.IsSide(edges[edge.SelectedIndex]);
            splitHint.Text=(vertical ? "上方显示未固定的运行软件，下方" : "左侧显示未固定的运行软件，右侧") +
                "与 Dock 固定项同步。双击打开或切换窗口，右键管理软件，分区内可拖动排序。有新消息时图标闪动。";
            clockPosition.ItemsSource=vertical ?
                new[]{"上方","居中","下方"} : new[]{"左侧","居中","右侧"};
            clockPosition.SelectedIndex=selected<0 ? 1 : selected;
            changingLabels=false;
        }

        internal void Read(Preferences draft)
        {
            draft.ShowTopBar=show.IsChecked==true;
            draft.TopBarRunningApps=running.IsChecked==true;
            draft.TopBarSplitApps=split.IsChecked==true;
            draft.TopBarOrder=order;
            if(edge.SelectedIndex>=0) draft.TopBarEdge=edges[edge.SelectedIndex];
            draft.OverlayTopBar=reserve.IsChecked!=true;
            draft.ClearTopBar=material.SelectedIndex==1;
            draft.TopBarClock=clockPosition.SelectedIndex<0 ? TopBarClockPosition.Center : positions[clockPosition.SelectedIndex];
            var enabled=TopBarItem.None;
            foreach(var pair in items)
                if(pair.Key.IsChecked==true) enabled|=pair.Value;
            draft.TopBarItems=enabled;
            draft.TopBarCity=city.Text.Trim();
        }
    }
}
