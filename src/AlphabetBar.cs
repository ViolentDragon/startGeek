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

        public AlphabetBar(Style style, Action<int> jump)
        {
            Columns = 1;
            Width = 24;
            Margin = new Thickness(4, 0, 0, 0);
            AutomationProperties.SetName(this, "按软件首字母跳转");
            for (int index = 0; index < letters.Length; index++)
            {
                int initial = index + 1;
                string label = ((char)('A' + index)).ToString();
                var button = new Button { Style = style, Content = label, FontSize = 11, Padding = new Thickness(0), IsEnabled = false };
                AutomationProperties.SetName(button, "跳到 " + label);
                button.Click += (sender, args) => jump(initial);
                letters[index] = button;
                Children.Add(button);
            }
            SizeChanged += (sender, args) =>
            {
                Columns = ActualHeight >= 390 ? 1 : 2;
                Width = 24 * Columns;
            };
        }

        public void SetAvailable(IEnumerable<int> initials)
        {
            var available = new HashSet<int>(initials);
            for (int index = 0; index < letters.Length; index++) letters[index].IsEnabled = available.Contains(index + 1);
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
            if (String.IsNullOrWhiteSpace(name)) return 0;
            char first = name.TrimStart()[0];
            if (first >= '\uFF21' && first <= '\uFF3A') first = (char)(first - '\uFF21' + 'A');
            if (first >= '\uFF41' && first <= '\uFF5A') first = (char)(first - '\uFF41' + 'a');
            if (first >= '\u00C0' && first <= '\u024F') first = first.ToString().Normalize(NormalizationForm.FormD)[0];
            char letter = Char.ToUpperInvariant(first);
            if (letter >= 'A' && letter <= 'Z') return letter - 'A' + 1;
            if (first < '\u4E00' || first > '\u9FFF') return 0;

            var bytes = Chinese.GetBytes(new[] { first });
            if (bytes.Length != 2 || bytes[1] < 0xA1) return 0;
            int code = (bytes[0] << 8) | bytes[1];
            if (code < ChineseBoundaries[0] || code > 0xD7F9) return 0;
            int index = Array.BinarySearch(ChineseBoundaries, code);
            if (index < 0) index = ~index - 1;
            return ChineseLetters[index] - 'A' + 1;
        }

        private static readonly Encoding Chinese = Encoding.GetEncoding(936);
        // The first level of GB2312 is ordered by pinyin.
        private const string ChineseLetters = "ABCDEFGHJKLMNOPQRSTWXYZ";
        private static readonly int[] ChineseBoundaries = {
            0xB0A1, 0xB0C4, 0xB2C0, 0xB4ED, 0xB6E9, 0xB7A1, 0xB8C0, 0xB9FD, 0xBBF6, 0xBFA5, 0xC0AB, 0xC2E7,
            0xC4C2, 0xC5B5, 0xC5BD, 0xC6D9, 0xC8BA, 0xC8F5, 0xCBF9, 0xCDD9, 0xCEF3, 0xD1B8, 0xD4D0
        };
    }
}
