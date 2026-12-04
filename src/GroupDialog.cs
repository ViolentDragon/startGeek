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
            : base(owner, "管理分组", "保存分组", true)
        {
            Window.Width = 510;
            Window.Height = 500;
            Window.MinWidth = 445;
            Window.MinHeight = 420;
            var name = Field("所选分组的名称", "", 40);
            name.Name = "GroupName";
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            var add = MakeButton("新增分组", "Primary");
            add.Name = "AddGroup";
            actions.Children.Add(add);
            var up = MakeButton("上移", "Outline");
            var down = MakeButton("下移", "Outline");
            up.Name = "MoveGroupUp";
            down.Name = "MoveGroupDown";
            actions.Children.Add(up);
            actions.Children.Add(down);
            Fields.Children.Add(actions);
            Accept.Name = "SaveGroups";

            var items = new ObservableCollection<ListBoxItem>();
            ListBoxItem selected = null;
            foreach (var category in groups)
            {
                var item = new ListBoxItem { Content = category.Name, Tag = category.Key };
                items.Add(item);
                if (String.Equals(category.Key, current, StringComparison.CurrentCultureIgnoreCase)) selected = item;
            }
            var list = new ListBox
            {
                Name = "GroupOrder", ItemsSource = items, Background = (Brush)Window.Resources["Panel"], Foreground = Window.Foreground,
                ItemContainerStyle = (Style)Window.Resources["CategoryContainer"], BorderBrush = (Brush)Window.Resources["Stroke"]
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            AutomationProperties.SetName(list, "分组顺序");
            Body.Children.Add(list);

            Action updateActions = () =>
            {
                int index = list.SelectedIndex;
                up.IsEnabled = index > 0;
                down.IsEnabled = index >= 0 && index < items.Count - 1;
                name.IsEnabled = index >= 0;
                Accept.IsEnabled = items.Count > 0;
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
                var item = new ListBoxItem { Content = label };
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
