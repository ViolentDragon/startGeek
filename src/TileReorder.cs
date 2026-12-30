using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class TileReorder
    {
        private readonly ListBox list;
        private readonly Grid area;
        private readonly Func<bool> enabled;
        private readonly Action<Row, Row, bool> move;
        private readonly Func<int, bool> scroll;
        private readonly DispatcherTimer edgeScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
        private Point start, pointer;
        private Row source;
        private ListBoxItem marker;
        private bool after;
        private LauncherEngine.Tile[] tileBounds;
        private bool layoutChanged=true;
        public bool Dragging { get; private set; }

        public TileReorder(ListBox list, Grid area, Func<bool> enabled, Action<Row, Row, bool> move, Func<int, bool> scroll)
        {
            this.list = list;
            this.area = area;
            this.enabled = enabled;
            this.move = move;
            this.scroll = scroll;
            list.LayoutUpdated+=(s,e)=>layoutChanged=true;
            list.PreviewMouseLeftButtonDown += (s, e) =>
            {
                var tile = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListBoxItem;
                Begin(tile == null ? null : tile.Content as Row, e.GetPosition(list));
            };
            area.PreviewMouseMove += (s, e) =>
            {
                if (e.LeftButton == MouseButtonState.Pressed) Track(e.GetPosition(list));
                else if (!Dragging) source = null;
                if (Dragging) e.Handled = true;
            };
            area.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (Finish(e.GetPosition(list))) e.Handled = true;
            };
            area.LostMouseCapture += (s, e) =>
            {
                if (e.OriginalSource == area && !area.IsMouseCaptured) Cancel();
                else if (!Dragging) source = null;
            };
            list.IsVisibleChanged += (s, e) => { if (!list.IsVisible) Cancel(); };
            edgeScroll.Tick += (s, e) =>
            {
                int direction = EdgeDirection();
                if (direction == 0 || !scroll(direction)) { edgeScroll.Stop(); return; }
                list.UpdateLayout();
                layoutChanged=true;
                MarkTarget();
            };
        }

        internal void Begin(Row row, Point position)
        {
            Cancel();
            if (row == null || !enabled()) return;
            source = row;
            layoutChanged=true;
            start = position;
        }

        private bool CaptureGrid()
        {
            return area.CaptureMouse() && area.IsMouseCaptured;
        }

        internal void Track(Point position, Func<bool> capture = null)
        {
            if (source == null) return;
            if (!Dragging)
            {
                if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                // Taking capture away from the launch button cancels its pending click.
                Dragging = true;
                if (!enabled() || !(capture==null ? CaptureGrid() : capture())) { Cancel(); return; }
                area.Cursor = Cursors.SizeAll;
                area.ForceCursor = true;
            }
            pointer = position;
            MarkTarget();
            if (EdgeDirection() != 0) edgeScroll.Start(); else edgeScroll.Stop();
        }

        private int EdgeDirection()
        {
            if(LauncherEngine.Scroll!=null)
                return LauncherEngine.Scroll(pointer.X,pointer.Y,list.RenderSize.Width,list.RenderSize.Height);
            if (!new Rect(list.RenderSize).Contains(pointer)) return 0;
            if (pointer.Y < 20) return -1;
            return pointer.Y > list.ActualHeight - 20 ? 1 : 0;
        }

        private void MarkTarget()
        {
            ListBoxItem target = null;
            bool insertAfter = false;
            if (new Rect(list.RenderSize).Contains(pointer))
            {
                // Only sample WPF positions when layout changes, not on every pointer move.
                if(LauncherEngine.HitTest!=null && list.Items.Count>0)
                {
                    int n=list.Items.Count;
                    if(tileBounds==null || tileBounds.Length<n) { tileBounds=new LauncherEngine.Tile[n];layoutChanged=true; }
                    if(layoutChanged)
                    {
                        for(int i=0;i<n;i++)
                        {
                            var tile=list.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
                            if(tile==null) {tileBounds[i].Width=-1;continue;}
                            var p=tile.TranslatePoint(new Point(),list);
                            tileBounds[i]=new LauncherEngine.Tile { X=p.X,Y=p.Y,Width=tile.ActualWidth,Height=tile.ActualHeight };
                        }
                        layoutChanged=false;
                    }
                    int side;
                    int index=LauncherEngine.HitTest(tileBounds,n,pointer.X,pointer.Y,out side);
                    if(index>=0) target=list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem;
                    insertAfter=side!=0;
                }
                else for (int i = 0; i < list.Items.Count; i++)
                {
                    var tile = list.ItemContainerGenerator.ContainerFromIndex(i) as ListBoxItem;
                    if (tile == null) continue;
                    var origin = tile.TranslatePoint(new Point(), list);
                    target = tile;
                    insertAfter = true;
                    if (pointer.Y >= origin.Y + tile.ActualHeight) continue;
                    if (pointer.Y < origin.Y || pointer.X < origin.X + tile.ActualWidth * 0.5)
                    { insertAfter = false; break; }
                    if (pointer.X <= origin.X + tile.ActualWidth) break;
                }
            }
            if (target != null && target.Content == source) target = null;
            if (marker == target && after == insertAfter) return;
            if (marker != null) marker.ClearValue(FrameworkElement.TagProperty);
            marker = target;
            after = insertAfter;
            if (marker != null) marker.Tag = after ? "InsertAfter" : "InsertBefore";
        }

        internal bool Finish(Point position)
        {
            bool wasDragging = Dragging;
            if (wasDragging) { pointer = position; MarkTarget(); }
            var from = source;
            var to = marker == null ? null : marker.Content as Row;
            bool insertAfter = after;
            Cancel();
            if (wasDragging && to != null && enabled()) move(from, to, insertAfter);
            return wasDragging;
        }

        public void Cancel()
        {
            source = null;
            edgeScroll.Stop();
            if (marker != null) { marker.ClearValue(FrameworkElement.TagProperty); marker = null; }
            if (!Dragging) return;
            Dragging = false;
            area.ClearValue(FrameworkElement.CursorProperty);
            area.ClearValue(FrameworkElement.ForceCursorProperty);
            if (area.IsMouseCaptured) area.ReleaseMouseCapture();
        }
    }
}
