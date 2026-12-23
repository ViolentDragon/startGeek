using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Xml;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Qige
{
    internal static class PopupUi
    {
        [ThreadStatic] private static ResourceDictionary editor;
        [ThreadStatic] private static ResourceDictionary popups;

        // Reuse the settings controls even when the user opens a dialog before opening Settings.
        public static void Apply(Window window, Window owner)
        {
            if (owner != null) window.Resources.MergedDictionaries.Add(owner.Resources);
            if (window.Resources["Action"] == null)
            {
                if (editor == null)
                {
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Settings.xaml"))
                    using (var xml = XmlReader.Create(stream))
                    {
                        if (!xml.ReadToFollowing("ResourceDictionary")) throw new InvalidOperationException("缺少设置样式。");
                        using (var styles = xml.ReadSubtree()) editor = (ResourceDictionary)XamlReader.Load(styles);
                    }
                }
                window.Resources.MergedDictionaries.Add(editor);
            }
            window.Resources.MergedDictionaries.Add(Styles);
            GlassSurface.ConfigureDialog(window);
        }

        private static ResourceDictionary Styles
        {
            get
            {
                if (popups == null)
                    using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Popups.xaml"))
                        popups = (ResourceDictionary)XamlReader.Load(stream);
                return popups;
            }
        }

        public static void ApplyMenu(ContextMenu menu)
        {
            if (SystemParameters.HighContrast) return;
            menu.Resources.MergedDictionaries.Add(Styles);
            menu.Style = (Style)Styles[typeof(ContextMenu)];
        }

        static PopupUi()
        {
            // Build the command list on first focus, before keyboard or pointer invocation.
            var attach = new KeyboardFocusChangedEventHandler(AttachEditorMenu);
            EventManager.RegisterClassHandler(typeof(TextBoxBase), Keyboard.GotKeyboardFocusEvent, attach, true);
            EventManager.RegisterClassHandler(typeof(PasswordBox), Keyboard.GotKeyboardFocusEvent, attach, true);
        }

        private static void AttachEditorMenu(object sender, KeyboardFocusChangedEventArgs args)
        {
            var field = (Control)sender;
            if (SystemParameters.HighContrast || field.ReadLocalValue(FrameworkElement.ContextMenuProperty) != DependencyProperty.UnsetValue ||
                field.ContextMenu != null) return;
            var menu = new ContextMenu();
            ApplyMenu(menu);
            Action<string,string,string,RoutedCommand> add = (title,key,icon,command) =>
                menu.Items.Add(new MenuItem { Header=title, Tag=icon, InputGestureText=key, Command=command, CommandTarget=field });
            if (!(field is PasswordBox))
            {
                add("撤销","Ctrl+Z","\uE7A7",ApplicationCommands.Undo);
                add("重做","Ctrl+Y","\uE7A6",ApplicationCommands.Redo);
                menu.Items.Add(new Separator());
                add("剪切","Ctrl+X","\uE8C6",ApplicationCommands.Cut);
                add("复制","Ctrl+C","\uE8C8",ApplicationCommands.Copy);
            }
            add("粘贴","Ctrl+V","\uE77F",ApplicationCommands.Paste);
            add("全选","Ctrl+A","\uE8B3",ApplicationCommands.SelectAll);
            field.ContextMenu = menu;
        }
    }

    // NotifyIcon owns a WinForms menu. Keep its native keyboard, accessibility and dismissal logic.
    internal sealed class TrayMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        private readonly Drawing.Font glyph;
        private readonly int inset;

        public TrayMenuRenderer(Forms.ContextMenuStrip menu)
        {
            var font = new Drawing.Font("Microsoft YaHei UI", 10.5f);
            glyph = new Drawing.Font("Segoe MDL2 Assets", 11f);
            menu.Disposed += (s,e) => { glyph.Dispose(); font.Dispose(); };
            menu.Font = font;
            menu.ShowImageMargin = false;
            menu.BackColor = Drawing.Color.White;
            menu.ForeColor = Drawing.Color.FromArgb(22,44,73);
            inset = Math.Max(4, font.Height / 4);
            // WinForms calculates a drop-down width from its text alone, ignoring custom-painted icons.
            int width = font.Height * 10;
            menu.MinimumSize = new Drawing.Size(width,0);
            foreach (Forms.ToolStripItem item in menu.Items)
            {
                item.AutoSize=false;
                item.Size=new Drawing.Size(width,font.Height * 2);
            }
            menu.Renderer = this;
        }

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Drawing.Color.White);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs e)
        {
            using (var pen = new Drawing.Pen(Drawing.Color.FromArgb(217,227,240)))
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            using (var fill = new Drawing.SolidBrush(Drawing.Color.FromArgb(234,242,255)))
            using (var shape = new Drawing.Drawing2D.GraphicsPath())
            {
                int d = inset * 3, right = e.Item.Width - d - inset - 1, bottom = e.Item.Height - d - 2;
                shape.AddArc(inset,1,d,d,180,90);
                shape.AddArc(right,1,d,d,270,90);
                shape.AddArc(right,bottom,d,d,0,90);
                shape.AddArc(inset,bottom,d,d,90,90);
                shape.CloseFigure();
                var state = e.Graphics.Save();
                e.Graphics.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.FillPath(fill,shape);
                e.Graphics.Restore(state);
            }
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            var accent = Drawing.Color.FromArgb(29,95,210);
            var icon = new Drawing.Rectangle(inset * 4,0,inset * 5,e.Item.Height);
            var label = new Drawing.Rectangle(icon.Right + inset,0,e.Item.Width - icon.Right - inset,e.Item.Height);
            var flags = Forms.TextFormatFlags.VerticalCenter | Forms.TextFormatFlags.SingleLine | Forms.TextFormatFlags.NoPadding;
            Forms.TextRenderer.DrawText(e.Graphics,(string)e.Item.Tag,glyph,icon,accent,flags);
            Forms.TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,label,e.Item.Selected ? accent : e.Item.ForeColor,flags);
        }
    }
}
