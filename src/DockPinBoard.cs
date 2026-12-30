using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Qige
{
    // All gestures edit the same draft as the desktop Dock. Nothing here launches a program.
    internal sealed class DockPinBoard
    {
        private readonly DockSettingsEditor editor;
        private readonly Grid board;
        private readonly Border shelf, library, marker, ghost;
        private readonly ListBox pins, results;
        private readonly ScrollViewer page;
        private readonly TextBox search;
        private readonly TextBlock count, empty, hint;
        private List<Row[]> lines=new List<Row[]>();
        private List<Row> apps=new List<Row>();
        private CatalogSearch index;
        private List<Row> displayed;
        private int displayedColumns;
        private Dictionary<string,Row> lookup;
        private List<Row> marked;
        private int columns;
        private Button pressed;
        private Point origin;
        private bool moving, fromShelf, capturing;
        private string target;

        internal DockPinBoard(Window window,DockSettingsEditor editor,ListBox pins)
        {
            this.editor=editor;
            this.pins=pins;
            board=(Grid)window.FindName("DockBoard");
            page=(ScrollViewer)window.FindName("DockPane");
            shelf=(Border)window.FindName("DockShelf");
            library=(Border)window.FindName("DockLibrary");
            marker=(Border)window.FindName("DockMarker");
            ghost=(Border)window.FindName("DockGhost");
            hint=(TextBlock)window.FindName("DockHint");
            results=(ListBox)window.FindName("DockAvailableApps");
            search=(TextBox)window.FindName("DockSearch");
            count=(TextBlock)window.FindName("DockResultCount");
            empty=(TextBlock)window.FindName("DockNoResults");
            columns=SettingsEngine.DockColumns(window.Width,0);
            results.Tag=columns;
            results.SizeChanged+=(s,e)=>{
                if(!e.WidthChanged || e.NewSize.Width<=0) return;
                int next=SettingsEngine.DockColumns(window.Width,e.NewSize.Width);
                if(next==columns) return;
                columns=next;
                results.Tag=columns;
                Filter();
            };
            search.TextChanged+=(s,e)=>Filter();
            ((Button)window.FindName("ClearDockSearch")).Click+=(s,e)=>{search.Clear(); search.Focus();};
            window.PreviewKeyDown+=(s,e)=>{
                if(!board.IsVisible) return;
                if(e.Key==Key.Escape && moving){Cancel(); e.Handled=true;}
                else if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control)
                {
                    board.BringIntoView();
                    search.Focus();
                    search.SelectAll();
                    e.Handled=true;
                }
                else if(search.IsKeyboardFocused && e.Key==Key.Escape && search.Text.Length>0)
                {
                    search.Clear();
                    e.Handled=true;
                }
                else if(search.IsKeyboardFocused && e.Key==Key.Enter && lines.Count>0)
                {
                    editor.Pin(lines[0][0].Entry.Target);
                    search.SelectAll();
                    e.Handled=true;
                }
            };
            pins.PreviewKeyDown+=PinKey;
            pins.PreviewMouseWheel+=(s,e)=>{
                var scroll=pins.Template.FindName("PinScroll",pins) as ScrollViewer;
                if(scroll==null || scroll.ScrollableWidth<=0) return;
                scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset-Math.Sign(e.Delta)*54);
                e.Handled=true;
            };
            results.PreviewMouseWheel+=(s,e)=>{
                var scroll=Ancestor<ScrollViewer>(e.OriginalSource as DependencyObject);
                if(scroll==null || !results.IsAncestorOf(scroll)) return;
                if(e.Delta>0 ? scroll.VerticalOffset>0 : scroll.VerticalOffset<scroll.ScrollableHeight) return;
                page.ScrollToVerticalOffset(page.VerticalOffset-Math.Sign(e.Delta)*64);
                e.Handled=true;
            };
            board.AddHandler(Button.ClickEvent,new RoutedEventHandler(OnClick));
            board.PreviewMouseLeftButtonDown+=(s,e)=>{
                var button=Ancestor<Button>(e.OriginalSource as DependencyObject);
                if(button!=null && (button.Name=="PinApp" || button.Name=="DragPin"))
                    Press(button,e.GetPosition(board));
            };
            board.PreviewMouseMove+=(s,e)=>{
                if(pressed==null || capturing) return;
                if(e.LeftButton!=MouseButtonState.Pressed) {Cancel();return;}
                if(Move(e.GetPosition(board))) e.Handled=true;
            };
            board.PreviewMouseLeftButtonUp+=(s,e)=>{if(Release(e.GetPosition(board))) e.Handled=true;};
            board.LostMouseCapture+=(s,e)=>{if(e.OriginalSource==board) Cancel();};
            board.IsVisibleChanged+=(s,e)=>{if(!board.IsVisible) Cancel();};
            window.Deactivated+=(s,e)=>Cancel();
        }

        private static T Ancestor<T>(DependencyObject node) where T:DependencyObject
        {
            while(node!=null && !(node is T))
                node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            return node as T;
        }

        private void OnClick(object sender,RoutedEventArgs e)
        {
            var button=e.OriginalSource as Button;
            var row=button==null ? null : button.DataContext as Row;
            if(row==null) return;
            if(button.Name=="PinApp")
            {
                if(!row.Saved) editor.Pin(row.Entry.Target);
                else
                {
                    var confirm=new Dialog(Window.GetWindow(board),"从 Dock 移除","移除","\uE77A",destructive:true);
                    confirm.Fields.Children.Add(new TextBlock { Name="UnpinPrompt",
                        Text="是否从 Dock 中移除「"+row.Name+"」？",TextWrapping=TextWrapping.Wrap });
                    confirm.Status.Text="仅取消固定，软件仍保留在软件库中。";
                    confirm.Accept.Click+=(s,args)=>confirm.Window.DialogResult=true;
                    if(confirm.Window.ShowDialog()==true) editor.EditPin(row.Entry.Target,0);
                }
            }
            else if(button.Name=="UnpinApp") editor.EditPin(row.Entry.Target,0);
        }

        private void PinKey(object sender,KeyEventArgs e)
        {
            var button=Ancestor<Button>(e.OriginalSource as DependencyObject);
            var row=button==null ? null : button.DataContext as Row;
            if(row==null) return;
            if(e.Key==Key.Delete) editor.EditPin(row.Entry.Target,0);
            else if((e.Key==Key.Left || e.Key==Key.Right) && Keyboard.Modifiers==ModifierKeys.Control)
                editor.EditPin(row.Entry.Target,e.Key==Key.Left ? -1 : 1);
            else return;
            e.Handled=true;
            pins.UpdateLayout();
            var next=pins.Items.Cast<Row>().FirstOrDefault(item=>item.Entry==row.Entry);
            var container=next==null ? null : pins.ItemContainerGenerator.ContainerFromItem(next) as ListBoxItem;
            if(container!=null) container.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }

        internal void SetLibrary(IEnumerable<AppEntry> entries)
        {
            index=null;
            var collection=entries as ICollection<AppEntry>;
            int count=collection==null ? 0 : collection.Count;
            apps=new List<Row>(count);
            lookup=new Dictionary<string,Row>(count,StringComparer.OrdinalIgnoreCase);
            marked=null;
            foreach(var entry in entries)
            {
                if(String.IsNullOrWhiteSpace(entry.Target) || (!entry.IsShellApp && !DesktopDock.IsDockFile(entry.Target)) ||
                    lookup.ContainsKey(entry.Target)) continue;
                // Keep the input order for equal names without GroupBy's per-app buckets.
                var row=new Row {Entry=entry,SortInitial=apps.Count};
                apps.Add(row);
                lookup.Add(entry.Target,row);
            }
            var names=StringComparer.CurrentCultureIgnoreCase;
            apps.Sort((a,b)=>{
                int order=names.Compare(a.Name,b.Name);
                return order!=0 ? order : a.SortInitial.CompareTo(b.SortInitial);
            });
            Filter();
        }

        // A virtualized list of uniform lines only builds controls for the icons in view.
        private void Filter()
        {
            var query=search.Text.Trim();
            var terms=query.Split((char[])null,StringSplitOptions.RemoveEmptyEntries);
            var matches=terms.Length==0 ? apps : CatalogSearch.Filter(ref index,apps,CatalogSearch.Mode.Dock,query,terms);
            if(matches==null)
            {
                matches=new List<Row>();
                var other=new List<Row>();
                foreach(var row in apps)
                {
                    if(!AppEntry.MatchesTerms(row.SearchText,terms)) continue;
                    if((row.Name ?? "").StartsWith(query,StringComparison.CurrentCultureIgnoreCase)) matches.Add(row);
                    else other.Add(row);
                }
                matches.AddRange(other);
            }
            // Zero matches can mean either an empty library or an unmatched filter.
            if(matches.Count==0)
                empty.Text=apps.Count==0 ? "请先在软件管理中收纳软件" : "没有匹配的软件，试试其他关键词";
            if(columns==displayedColumns && matches.SequenceEqual(displayed))
            {
                if(lines.Count>0) results.ScrollIntoView(lines[0]);
                return;
            }
            bool reset=displayed!=null;
            displayed=matches;
            displayedColumns=columns;
            // Publish the grid in one reset. Per-line mutations invalidate WPF layout
            // hundreds of times for large libraries, even with virtualized containers.
            lines=new List<Row[]>((matches.Count+columns-1)/columns);
            for(int i=0;i<matches.Count;i+=columns)
            {
                var line=new Row[Math.Min(columns,matches.Count-i)];
                matches.CopyTo(i,line,0,line.Length);
                lines.Add(line);
            }
            results.ItemsSource=lines;
            count.Text=matches.Count+" 个";
            empty.Visibility=matches.Count==0 ? Visibility.Visible : Visibility.Collapsed;
            if(reset && lines.Count>0) results.ScrollIntoView(lines[0]);
        }

        internal List<Row> MarkPins(List<string> paths)
        {
            if(marked!=null)
            {
                var saved=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
                foreach(var row in marked) if(!saved.Contains(row.Entry.Target)) row.Saved=false;
            }
            marked=new List<Row>(paths.Count);
            foreach(var path in paths)
            {
                Row row;
                if(!lookup.TryGetValue(path,out row)) continue;
                row.Saved=true;
                marked.Add(row);
            }
            return marked;
        }

        internal void Press(Button button,Point point)
        {
            pressed=button;
            target=((Row)button.DataContext).Entry.Target;
            fromShelf=button.Name=="DragPin";
            origin=point;
        }

        internal bool Move(Point point)
        {
            if(pressed==null) return false;
            if(!moving)
            {
                if(Math.Abs(point.X-origin.X)<SystemParameters.MinimumHorizontalDragDistance &&
                   Math.Abs(point.Y-origin.Y)<SystemParameters.MinimumVerticalDragDistance) return false;
                // Transferring capture cancels the normal Button click on mouse-up.
                // WPF can dispatch a synchronous mouse move while changing capture.
                capturing=true;
                try { board.CaptureMouse(); }
                finally { capturing=false; }
                if(!board.IsMouseCaptured || pressed==null) {Cancel();return false;}
                moving=true;
                if(page.VerticalOffset>0) page.ScrollToTop();
                ghost.DataContext=pressed.DataContext;
                ghost.Visibility=Visibility.Visible;
                pressed.Opacity=0.35;
            }
            Canvas.SetLeft(ghost,point.X+12);
            Canvas.SetTop(ghost,point.Y+10);
            bool over=Contains(shelf,point);
            marker.Visibility=over ? Visibility.Visible : Visibility.Collapsed;
            if(fromShelf && Contains(library,point)) library.BorderBrush=Brushes.Tomato;
            else library.ClearValue(Border.BorderBrushProperty);
            hint.Text=over ? "松开鼠标，放在指示线处" : fromShelf ? "拖回软件库取消固定" : "拖到上方固定";
            if(over) Gap(point,true);
            return true;
        }

        private bool Contains(FrameworkElement element,Point point)
        {
            return new Rect(element.TranslatePoint(new Point(),board),element.RenderSize).Contains(point);
        }

        private int Gap(Point point,bool scroll)
        {
            var viewer=pins.Template.FindName("PinScroll",pins) as ScrollViewer;
            if(scroll && viewer!=null && viewer.ScrollableWidth>0)
            {
                double x=board.TranslatePoint(point,viewer).X;
                if(x<22) viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset-12);
                if(x>viewer.ActualWidth-22) viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset+12);
            }
            int gap=0;
            double edge=shelf.ActualWidth/2;
            for(;gap<pins.Items.Count;gap++)
            {
                var item=(ListBoxItem)pins.ItemContainerGenerator.ContainerFromIndex(gap);
                if(item==null) break;
                double left=item.TranslatePoint(new Point(),board).X;
                double right=item.TranslatePoint(new Point(item.ActualWidth,0),board).X;
                if(point.X<(left+right)/2){edge=left; break;}
                edge=right;
            }
            Canvas.SetLeft(marker,Math.Max(6,Math.Min(edge-2,shelf.ActualWidth-10)));
            Canvas.SetTop(marker,pins.TranslatePoint(new Point(0,pins.ActualHeight/2),board).Y-marker.Height/2);
            return gap;
        }

        internal bool Release(Point point)
        {
            if(!moving){pressed=null;return false;}
            bool insert=Contains(shelf,point);
            bool remove=fromShelf && Contains(library,point);
            int gap=insert ? Gap(point,false) : -1;
            string path=target;
            Cancel();
            if(insert) editor.DropPin(path,gap);
            else if(remove) editor.EditPin(path,0);
            return true;
        }

        private void Cancel()
        {
            if(pressed!=null) pressed.ClearValue(UIElement.OpacityProperty);
            pressed=null;
            if(!moving) return;
            moving=false;
            if(board.IsMouseCaptured) board.ReleaseMouseCapture();
            marker.Visibility=ghost.Visibility=Visibility.Collapsed;
            ghost.DataContext=null;
            library.ClearValue(Border.BorderBrushProperty);
            hint.ClearValue(TextBlock.TextProperty);
        }
    }
}
