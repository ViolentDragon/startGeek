using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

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
                if(editor==null) editor=Views.Load<ResourceDictionary>("SettingsStyles.xaml");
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
                    popups = Views.Load<ResourceDictionary>("Popups.xaml");
                return popups;
            }
        }

        public static void ApplyMenu(ContextMenu menu)
        {
            if (SystemParameters.HighContrast) return;
            menu.Resources.MergedDictionaries.Add(Styles);
            menu.Style = (Style)Styles[typeof(ContextMenu)];
        }

        // Focus at startup is needed for typing, but it should not load menu
        // styles or create editing commands. Handle pointer/keyboard opening
        // before layout and direct IsOpen assignments on the menu itself.
        internal static void OnFirstMenu(FrameworkElement owner,ContextMenu menu,Action prepare)
        {
            ContextMenuEventHandler opening=null;
            RoutedEventHandler opened=null;
            Action apply=()=>{
                owner.ContextMenuOpening-=opening;
                menu.Opened-=opened;
                ApplyMenu(menu);
                if(prepare!=null) prepare();
            };
            opening=(sender,args)=>apply();
            opened=(sender,args)=>apply();
            owner.ContextMenuOpening+=opening;
            menu.Opened+=opened;
        }

        static PopupUi()
        {
            // Reserve the menu on focus so WPF will not install its default commands.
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
            OnFirstMenu(field,menu,()=>FillEditorMenu(field,menu));
            field.ContextMenu = menu;
        }
        private static void FillEditorMenu(Control field,ContextMenu menu)
        {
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
        }
    }
}
