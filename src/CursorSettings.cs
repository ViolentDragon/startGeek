using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Qige
{
    internal sealed class CursorSettings
    {
        private readonly CursorSchemes system;
        private readonly ListBox list,filter;
        private readonly ScrollViewer scroll;
        private readonly ItemsControl samples;
        private readonly Button apply,restore;
        private readonly TextBlock current,name,author,count,feedback;
        private readonly List<CursorSample> preview=new List<CursorSample>();
        private CursorThemes themes;
        private CursorSample Selected { get { return list.SelectedItem as CursorSample; } }

        internal CursorSettings(Window window,CursorSchemes system=null)
        {
            this.system=system ?? new CursorSchemes();
            list=(ListBox)window.FindName("CursorList");
            filter=(ListBox)window.FindName("CursorFilter");
            scroll=(ScrollViewer)window.FindName("CursorGalleryScroll");
            samples=(ItemsControl)window.FindName("CursorSamples");
            apply=(Button)window.FindName("ApplyCursor");
            restore=(Button)window.FindName("RestoreCursor");
            current=(TextBlock)window.FindName("CursorCurrent");
            name=(TextBlock)window.FindName("CursorName");
            author=(TextBlock)window.FindName("CursorAuthor");
            count=(TextBlock)window.FindName("CursorCount");
            feedback=(TextBlock)window.FindName("CursorFeedback");
            list.SelectionChanged+=(s,e)=>Preview();
            filter.SelectionChanged+=(s,e)=>ShowCategory(Selected);
            apply.Click+=(s,e)=>Change(false);
            restore.Click+=(s,e)=>Change(true);
            window.Closed+=(s,e)=>{
                list.ItemsSource=null;
                ClearPreview();
                if(themes!=null) themes.Dispose();
            };
        }

        internal void Open()
        {
            try
            {
                // Recovery must remain available even if the cursor cache is not writable.
                restore.IsEnabled=system.CanRestore();
                if(themes==null)
                {
                    themes=new CursorThemes(system.Folder);
                    ShowCategory(Refresh());
                }
                else Refresh();
            }
            catch(Exception ex) { Message("无法读取光标主题。"+ex.Message,true); }
        }

        private void ShowCategory(CursorSample preferred)
        {
            if(themes==null || filter.SelectedItem==null) return;
            var category=(string)((ListBoxItem)filter.SelectedItem).Content;
            var items=themes.Gallery.Where(t=>category=="全部" || category==t.Category ||
                (category=="新增" && t.IsNew)).ToList();
            list.ItemsSource=items;
            count.Text=items.Count+" 套主题";
            list.SelectedItem=items.Contains(preferred) ? preferred : items.FirstOrDefault();
            scroll.ScrollToTop();
            if(Selected!=null) list.ScrollIntoView(Selected);
        }

        private CursorSample Refresh()
        {
            var id=system.ActiveId();
            var active=themes==null ? null : themes.Gallery.FirstOrDefault(item=>item.Id==id);
            current.Text="当前使用  ·  "+(active==null ? "系统方案" : active.Label);
            restore.IsEnabled=system.CanRestore();
            apply.IsEnabled=Selected!=null && Selected!=active && preview.Count>0;
            return active;
        }

        private void ClearPreview()
        {
            samples.ItemsSource=null;
            foreach(var sample in preview) sample.Dispose();
            preview.Clear();
        }

        private void Preview()
        {
            ClearPreview();
            var item=Selected;
            if(item==null) return;
            name.Text=item.Label;
            author.Text=item.Credit;
            try
            {
                preview.Add(themes.Sample(item.Id,"Arrow","常规"));
                preview.Add(themes.Sample(item.Id,"Hand","链接"));
                preview.Add(themes.Sample(item.Id,"IBeam","文本"));
                preview.Add(themes.Sample(item.Id,"Wait","忙碌"));
                preview.Add(themes.Sample(item.Id,"SizeAll","移动"));
                preview.Add(themes.Sample(item.Id,"SizeNWSE","缩放"));
                samples.ItemsSource=preview;
                Refresh();
                Message("移入上方区域试用指针。应用后对当前 Windows 用户生效，随时可恢复。");
            }
            catch(Exception ex)
            {
                ClearPreview();
                apply.IsEnabled=false;
                Message("无法预览此主题。"+ex.Message,true);
            }
        }

        private void Change(bool reset)
        {
            try
            {
                if(reset) system.Restore();
                else system.Apply(Selected.Label,themes.Prepare(Selected.Id));
                Refresh();
                Message(reset ? "已恢复使用启格前的 Windows 指针方案。" : "已应用「"+Selected.Label+"」。关闭启格后仍然生效。");
            }
            catch(Exception ex) { Message("未能切换光标。"+ex.Message,true); }
        }

        private void Message(string text,bool error=false)
        {
            if(error) feedback.Foreground=Brushes.Firebrick;
            else feedback.ClearValue(TextBlock.ForegroundProperty);
            feedback.Text=text;
        }
    }
}
