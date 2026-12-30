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
        private ControlBindings.Letters state;
        public int FilterInitial { get { return state.Selected; } }

        public AlphabetBar(Style style, Action<int> select, bool filter = false)
        {
            Columns = state.Columns = 1;
            Width = 24;
            Margin = new Thickness(4, 0, 0, 0);
            AutomationProperties.SetName(this, filter ? "按软件首字母筛选" : "按软件首字母跳转");
            for (int index = 0; index < letters.Length; index++)
            {
                string label = ((char)('A' + index)).ToString();
                var button = new Button { Style = style, Content = label, FontSize = 11, Padding = new Thickness(0), IsEnabled = false };
                if (filter)
                {
                    button.Foreground = Palette.Colors[index];
                    button.FontWeight = FontWeights.Bold;
                    button.FontSize = 12;
                }
                AutomationProperties.SetName(button, (filter ? "筛选 " : "跳到 ") + label);
                letters[index] = button;
                Children.Add(button);
            }
            AddHandler(Button.ClickEvent, new RoutedEventHandler((sender, args) =>
            {
                var button = args.OriginalSource as Button;
                if (button == null || button.Parent != this || !button.IsEnabled) return;
                int initial = ((string)button.Content)[0] - 'A' + 1;
                int command = ControlBindings.Letter != null
                    ? ControlBindings.Letter(ref state, filter ? 1 : 0, ControlBindings.LetterEvent.Click, (uint)initial, 0)
                    : filter && state.Selected == initial ? 0 : initial;
                if (command >= 0) select(command);
            }));
            SizeChanged += (sender, args) =>
            {
                if (ControlBindings.Letter != null)
                    ControlBindings.Letter(ref state, filter ? 1 : 0, ControlBindings.LetterEvent.Resize, 0, ActualHeight);
                else state.Columns = !filter && ActualHeight < 240 ? 3 : ActualHeight >= 390 ? 1 : 2;
                if (Columns == state.Columns) return;
                Columns = state.Columns;
                Width = 24 * Columns;
            };
        }

        private static class Palette
        {
            internal static readonly Brush[] Colors = Create();
            private static Brush[] Create()
            {
                var fallback = ControlBindings.Letter != null ? null : new int[] {
                    0xE51B58,0xE6223C,0xDF3618,0xCE5000,0xB76700,0x968000,0x638900,
                    0x328E16,0x039044,0x008D61,0x008878,0x008494,0x007EB4,0x0075D5,
                    0x1464ED,0x3151F5,0x5142F0,0x6937E8,0x852BE0,0x9B23D5,0xB11DC6,
                    0xC416B0,0xD21099,0xDC0F83,0xE01470,0xE51863
                };
                var result = new Brush[26];
                var blank = new ControlBindings.Letters();
                for (int i = 0; i < result.Length; i++)
                {
                    int rgb = fallback != null ? fallback[i] :
                        ControlBindings.Letter(ref blank, 1, ControlBindings.LetterEvent.Color, (uint)i, 0);
                    var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
                    brush.Freeze();
                    result[i] = brush;
                }
                return result;
            }
        }

        public void SetFilter(int initial)
        {
            if (initial < 0 || initial > letters.Length || FilterInitial == initial) return;
            if (FilterInitial != 0)
            {
                var previous = letters[FilterInitial - 1];
                previous.Tag = null;
                AutomationProperties.SetItemStatus(previous, "");
            }
            if (ControlBindings.Letter != null)
                ControlBindings.Letter(ref state, 1, ControlBindings.LetterEvent.Selection, (uint)initial, 0);
            else state.Selected = initial;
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
            if (ControlBindings.Letter != null)
                ControlBindings.Letter(ref state, 0, ControlBindings.LetterEvent.Availability, mask, 0);
            else
            {
                state.Dirty = state.Enabled ^ mask;
                state.Enabled = mask;
            }
            for (int i = 0; i < letters.Length && state.Dirty != 0; i++, state.Dirty >>= 1)
                if ((state.Dirty & 1) != 0) letters[i].IsEnabled = (state.Enabled & (1u << i)) != 0;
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
