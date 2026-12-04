using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qige
{
    internal sealed class GroupDialog : Dialog
    {
        public GroupDialog(Window owner, IEnumerable<CategoryItem> groups, string current,
            Func<Dictionary<string, string>, List<string>, bool> save)
            : base(owner, "管理分组", "保存分组", true)
        {
            Window.Width = 510;
            Window.Height = 500;
            Window.MinWidth = 445;
            Window.MinHeight = 420;
            Fields.Children.Add(new TextBlock { Text = "「全部收纳」固定在首位。", Foreground = (Brush)Window.Resources["Muted"] });
            var name = Field("所选分组的名称", "", 40);
            name.Name = "GroupName";
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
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
                if (category.Key == null) continue;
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
                        Status.Text = "请输入分组名称。「全部收纳」和「未分类」为保留名称。";
                        list.SelectedItem = item;
                        name.Focus();
                        return;
                    }
                    string key = unchangedUncategorized ? "" : label;
                    if (!seen.Add(key))
                    {
                        Status.Text = "分组名称重复，请换一个名称。";
                        list.SelectedItem = item;
                        name.Focus();
                        return;
                    }
                    renames.Add(original, key);
                    order.Add(key);
                }
                if (save(renames, order)) Window.DialogResult = true;
            };
        }
    }
}
