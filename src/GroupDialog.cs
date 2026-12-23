using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qige
{
    internal sealed class GroupDialog : Dialog
    {
        public GroupDialog(Window owner, IEnumerable<CategoryItem> groups, string current,
            Func<Dictionary<string, string>, List<string>, string, bool> save)
            : base(owner, "管理分组", "保存分组", "\uE8B7", true)
        {
            Window.Width = 544;
            Window.Height = 520;
            Window.MinWidth = 488;
            Window.MinHeight = 432;
            var name = Field("所选分组的名称", "", 40);
            name.Name = "GroupName";
            var actions = new DockPanel { LastChildFill=false, Margin = new Thickness(0,12,0,12) };
            var add = MakeButton("新增分组", "Action");
            add.Tag = "\uE710";
            add.Foreground = (Brush)Window.Resources["SettingsAccent"];
            add.Margin = new Thickness(0);
            add.Name = "AddGroup";
            actions.Children.Add(add);
            var up = MakeButton("上移", "Action");
            var down = MakeButton("下移", "Action");
            up.Name = "MoveGroupUp";
            down.Name = "MoveGroupDown";
            actions.Children.Add(up);
            actions.Children.Add(down);
            var remove = MakeButton("删除分组", "Action");
            remove.Name = "DeleteGroup";
            DockPanel.SetDock(remove,Dock.Right);
            remove.Foreground = BrushFrom("#B33448");
            remove.ToolTip = "保存后，组内软件会移到「未分类」。";
            actions.Children.Add(remove);
            Fields.Children.Add(actions);
            Accept.Name = "SaveGroups";

            var row = (DataTemplate)Window.Resources["GroupRow"];
            var items = new ObservableCollection<ListBoxItem>();
            ListBoxItem selected = null;
            var originalGroups = groups.ToList();
            foreach (var category in originalGroups)
            {
                var item = new ListBoxItem { Content = category.Name, Tag = category.Key, ContentTemplate=row };
                items.Add(item);
                if (String.Equals(category.Key, current, StringComparison.CurrentCultureIgnoreCase)) selected = item;
            }
            var list = new ListBox { Name = "GroupOrder", ItemsSource = items };
            AutomationProperties.SetName(list, "分组顺序");
            var empty = new TextBlock { Text="还没有分组，点击「新增分组」开始整理" };
            AddList(list,empty);

            Action updateActions = () =>
            {
                empty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                int index = list.SelectedIndex;
                up.IsEnabled = index > 0;
                down.IsEnabled = index >= 0 && index < items.Count - 1;
                remove.IsEnabled = index >= 0 && (string)items[index].Tag != "";
                name.IsEnabled = index >= 0;
                Accept.IsEnabled = items.Count > 0 || originalGroups.Count > 0;
            };
            list.SelectionChanged += (sender, args) =>
            {
                var item = list.SelectedItem as ListBoxItem;
                name.Text = item == null ? "" : (string)item.Content;
                updateActions();
            };
            name.TextChanged += (sender, args) =>
            {
                var item = list.SelectedItem as ListBoxItem;
                if (item != null) item.Content = name.Text;
                Status.Text = "";
            };
            add.Click += (sender, args) =>
            {
                var names = new HashSet<string>(items.Select(i => ((string)i.Content).Trim()), StringComparer.CurrentCultureIgnoreCase);
                string label = "新分组";
                for (int suffix = 2; names.Contains(label); suffix++) label = "新分组 " + suffix;
                var item = new ListBoxItem { Content = label, ContentTemplate=row };
                items.Add(item);
                list.SelectedItem = item;
                list.ScrollIntoView(item);
                name.Focus();
                name.SelectAll();
            };
            Action<int> move = direction =>
            {
                int index = list.SelectedIndex;
                var item = items[index];
                items.Move(index, index + direction);
                list.SelectedItem = item;
                list.ScrollIntoView(item);
                updateActions();
            };
            up.Click += (sender, args) => move(-1);
            down.Click += (sender, args) => move(1);
            remove.Click += (sender, args) =>
            {
                int index = list.SelectedIndex;
                var item = list.SelectedItem as ListBoxItem;
                if (item == null || (string)item.Tag == "") return;
                var original = originalGroups.FirstOrDefault(category => category.Key == (string)item.Tag);
                items.RemoveAt(index);
                list.SelectedIndex = Math.Min(index, items.Count - 1);
                updateActions();
                if (original != null)
                    Status.Text = original.Count == 0 ? "保存后将删除空分组「" + original.Name + "」。" :
                        "保存后，「" + original.Name + "」中的 " + original.Count + " 个软件将移到「未分类」。";
            };
            if (items.Count > 0) list.SelectedItem = selected ?? items[0];
            updateActions();

            Accept.Click += (sender, args) =>
            {
                var renames = new Dictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
                var order = new List<string>();
                var seen = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
                foreach (var item in items)
                {
                    string original = (string)item.Tag;
                    string label = ((string)item.Content).Trim();
                    bool unchangedUncategorized = original == "" && label == "未分类";
                    if (label == "" || label == "全部收纳" || (label == "未分类" && !unchangedUncategorized && original != label))
                    {
                        list.SelectedItem = item;
                        Status.Text = "请输入分组名称。「全部收纳」和「未分类」为保留名称。";
                        name.Focus();
                        return;
                    }
                    string key = unchangedUncategorized ? "" : label;
                    if (!seen.Add(key))
                    {
                        list.SelectedItem = item;
                        Status.Text = "分组名称重复，请换一个名称。";
                        name.Focus();
                        return;
                    }
                    if (original != null) renames.Add(original, key);
                    order.Add(key);
                }
                var active = list.SelectedItem as ListBoxItem;
                string created = active != null && active.Tag == null ? ((string)active.Content).Trim() : null;
                if (save(renames, order, created)) Window.DialogResult = true;
            };
        }
    }
}
