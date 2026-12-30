using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Qige
{
    internal sealed class AlphabetBar : UniformGrid
    {
        private readonly Button[] letters = new Button[26];
        public int FilterInitial { get; private set; }

        public AlphabetBar(Style style, Action<int> select, bool filter = false)
        {
            Columns = 1;
            Width = 24;
            Margin = new Thickness(4, 0, 0, 0);
            AutomationProperties.SetName(this, filter ? "按软件首字母筛选" : "按软件首字母跳转");
            for (int index = 0; index < letters.Length; index++)
            {
                int initial = index + 1;
                string label = ((char)('A' + index)).ToString();
                var button = new Button { Style = style, Content = label, FontSize = 11, Padding = new Thickness(0), IsEnabled = false };
                if (filter)
                {
                    button.Foreground = FilterColors[index];
                    button.FontWeight = FontWeights.Bold;
                    button.FontSize = 12;
                }
                AutomationProperties.SetName(button, (filter ? "筛选 " : "跳到 ") + label);
                button.Click += (sender, args) => select(initial);
                letters[index] = button;
                Children.Add(button);
            }
            SizeChanged += (sender, args) =>
            {
                // Short management lists need room for 26 letters, including the hover enlargement.
                Columns = !filter && ActualHeight < 240 ? 3 : ActualHeight >= 390 ? 1 : 2;
                Width = 24 * Columns;
            };
        }

        // A fixed color per initial keeps the spectrum stable as letters become unavailable.
        private static readonly Brush[] FilterColors = Array.ConvertAll(new[] {
            "#E51B58", "#E6223C", "#DF3618", "#CE5000", "#B76700", "#968000",
            "#638900", "#328E16", "#039044", "#008D61", "#008878", "#008494",
            "#007EB4", "#0075D5", "#1464ED", "#3151F5", "#5142F0", "#6937E8",
            "#852BE0", "#9B23D5", "#B11DC6", "#C416B0", "#D21099", "#DC0F83",
            "#E01470", "#E51863"
        }, hex => {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return (Brush)brush;
        });

        public void SetFilter(int initial)
        {
            if (FilterInitial == initial) return;
            if (FilterInitial != 0)
            {
                var previous = letters[FilterInitial - 1];
                previous.Tag = null;
                AutomationProperties.SetItemStatus(previous, "");
            }
            FilterInitial = initial;
            if (initial == 0) return;
            var current = letters[initial - 1];
            current.Tag = "Selected";
            AutomationProperties.SetItemStatus(current, "已筛选，再次点击取消");
        }

        public void SetAvailable(IEnumerable<int> initials)
        {
            uint available=0;
            foreach(int initial in initials)
                if(initial>=1 && initial<=26) available|=1u<<(initial-1);
            SetAvailable(available);
        }

        internal void SetAvailable(uint mask)
        {
            for(int i=0;i<letters.Length;i++)
            {
                bool enabled=(mask & (1u<<i))!=0;
                if(!Equals(letters[i].ReadLocalValue(IsEnabledProperty),enabled)) letters[i].IsEnabled=enabled;
            }
        }

        public static void JumpTo(ListBox list, object item)
        {
            list.ScrollIntoView(item);
            var scroll = FindScrollViewer(list);
            if (scroll != null && scroll.CanContentScroll)
                scroll.ScrollToVerticalOffset(list.Items.IndexOf(item));
        }

        private static ScrollViewer FindScrollViewer(DependencyObject element)
        {
            var viewer = element as ScrollViewer;
            if (viewer != null) return viewer;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
            {
                viewer = FindScrollViewer(VisualTreeHelper.GetChild(element, index));
                if (viewer != null) return viewer;
            }
            return null;
        }

        // Returns zero for digits and names outside the Latin and common Chinese initial ranges.
        public static int Initial(string name)
        {
            if (String.IsNullOrEmpty(name)) return 0;
            int at=0;
            while(at<name.Length && Char.IsWhiteSpace(name[at])) at++;
            if(at==name.Length) return 0;
            char first = name[at];
            if (first >= '\uFF21' && first <= '\uFF3A') first = (char)(first - '\uFF21' + 'A');
            if (first >= '\uFF41' && first <= '\uFF5A') first = (char)(first - '\uFF41' + 'a');
            if (first >= '\u00C0' && first <= '\u024F') first = first.ToString().Normalize(NormalizationForm.FormD)[0];
            char letter = Char.ToUpperInvariant(first);
            if (letter >= 'A' && letter <= 'Z') return letter - 'A' + 1;
            if (first < '\u4E00' || first > '\u9FFF') return 0;
            int initial=PanelEngine.Pinyin!=null ? PanelEngine.Pinyin(first) : -1;
            return initial>=0 ? initial : ChineseInitial(first);
        }

        internal static int ChineseInitial(char first)
        {
            var bytes = Encoding.GetEncoding(936).GetBytes(new[] { first });
            if (bytes.Length != 2 || bytes[1] < 0xA1) return 0;
            int code = (bytes[0] << 8) | bytes[1];
            if (code < ChineseBoundaries[0] || code > 0xD7F9) return 0;
            int index = Array.BinarySearch(ChineseBoundaries, code);
            if (index < 0) index = ~index - 1;
            return ChineseLetters[index] - 'A' + 1;
        }

        // The first level of GB2312 is ordered by pinyin.
        private const string ChineseLetters = "ABCDEFGHJKLMNOPQRSTWXYZ";
        private static readonly int[] ChineseBoundaries = {
            0xB0A1, 0xB0C4, 0xB2C0, 0xB4ED, 0xB6E9, 0xB7A1, 0xB8C0, 0xB9FD, 0xBBF6, 0xBFA5, 0xC0AB, 0xC2E7,
            0xC4C2, 0xC5B5, 0xC5BD, 0xC6D9, 0xC8BA, 0xC8F5, 0xCBF9, 0xCDD9, 0xCEF3, 0xD1B8, 0xD4D0
        };
    }
}
