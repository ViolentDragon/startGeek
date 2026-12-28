using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace Qige
{
    // The same list is hosted inline in quick settings and below the top bar.
    internal sealed class DockInputList
    {
        internal readonly Border Card;
        private readonly StackPanel rows;
        private readonly TextBlock hint;
        private readonly Action<DockInputMethod> selected;
        private readonly Action<string> settings;
        private readonly Func<DockInputMethod[]> available;
        private int generation;

        internal DockInputList(Action<DockInputMethod> selected,Action<string> settings,Func<DockInputMethod[]> available=null)
        {
            this.selected=selected;
            this.settings=settings;
            this.available=available ?? DockInputMethod.ListEnabled;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("DockInputList.xaml"))
                Card=(Border)XamlReader.Load(stream);
            rows=(StackPanel)Card.FindName("Choices");
            hint=(TextBlock)Card.FindName("Hint");
            Card.IsVisibleChanged+=(s,e)=>{ if(!Card.IsVisible) generation++; };
        }

        internal static void BindSettings(Button button,Action showSettings)
        {
            button.CommandBindings.Add(new CommandBinding(ApplicationCommands.Properties,(s,e)=>{
                e.Handled=true;
                showSettings();
            }));
            button.MouseRightButtonUp+=(s,e)=>{
                e.Handled=true;
                ApplicationCommands.Properties.Execute(null,button);
            };
            button.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Apps && !(e.Key==Key.F10 && Keyboard.Modifiers==ModifierKeys.Shift)) return;
                e.Handled=true;
                ApplicationCommands.Properties.Execute(null,button);
            };
        }

        internal void Populate(DockInputMethod active)
        {
            generation++;
            rows.Children.Clear();
            rows.IsEnabled=true;
            hint.Text="右键打开设置";
            ((ScrollViewer)Card.FindName("Scroller")).ScrollToTop();
            try
            {
                foreach(var choice in available().OrderByDescending(active.Matches))
                {
                    bool current=active.Matches(choice);
                    string caption=choice.Name+" · "+choice.Language;
                    var button=new Button { DataContext=choice,Tag=current ? "Current" : null,ToolTip=caption };
                    AutomationProperties.SetName(button,caption+(current ? "，当前输入法" : ""));
                    button.Click+=(s,e)=>Choose(choice,current);
                    BindSettings(button,()=>settings(choice.Settings));
                    rows.Children.Add(button);
                }
            }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            if(rows.Children.Count==0)
                rows.Children.Add(new TextBlock { Text="未能读取输入法，请重新展开",FontSize=13,
                    HorizontalAlignment=HorizontalAlignment.Center,Margin=new Thickness(0,22,0,0) });
        }

        private async void Choose(DockInputMethod choice,bool current)
        {
            if(!rows.IsEnabled || !Card.IsVisible) return;
            if(current) { selected(choice);return; }
            int request=generation;
            rows.IsEnabled=false;
            hint.Text="切换中…";
            bool changed=false;
            try { changed=choice.Switch!=null && await choice.Switch(); }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
            if(request!=generation || !Card.IsVisible) return;
            rows.IsEnabled=true;
            if(changed) selected(choice);
            else hint.Text="切换未生效，请重试";
        }
    }
}
