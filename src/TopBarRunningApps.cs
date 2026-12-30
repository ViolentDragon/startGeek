using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Qige
{
    // Two edge groups share one icon layer. Window snapshots and unread
    // messages can change independently, including while the user is dragging.
    internal sealed partial class TopBarRunningApps
    {
        private const double Slot=32;
        private const double IconSize=20;
        private static readonly StringComparer Keys=TopBarAppOrder.Keys;
        private readonly Canvas root;
        private readonly Action layout;
        internal readonly Canvas Strip=new Canvas();
        internal double Minimum { get { return Enabled ? Math.Min(tiles.Count,3)*Slot : 0; } }
        internal bool Packed { get; private set; }
        internal Action<TopBarAppOrder> Reorder;
        internal Action<DockApplication> Activate;
        internal Action<AppEntry> OpenPin;
        internal Action<AppEntry> RevealFile;
        internal Action<string,IslandNotice> SelectWindow;
        internal DockWindowPreview Preview { get; private set; }
        private ContextMenu openMenu;
        internal bool Enabled { get; private set; }
        private bool vertical,split;
        private AppBarEdge edge;
        private TopBarAppOrder order,saved;
        private readonly Dictionary<string,MessageHint> unread=new Dictionary<string,MessageHint>(Keys);
        private readonly Dictionary<string,Tile> tiles=new Dictionary<string,Tile>(Keys);
        private List<DockApplication> windows=new List<DockApplication>();
        private List<AppEntry> pins=new List<AppEntry>();
        private List<Tile> left=new List<Tile>(),right=new List<Tile>();
        private List<Tile> sequence=new List<Tile>();
        private int visible=-1,visibleLeft=-1;
        private double leading,trailing;
        private bool pending;
        private Tile pressed;
        private readonly Border marker=new Border { Background=Brushes.White,CornerRadius=new CornerRadius(2),
            IsHitTestVisible=false,Visibility=Visibility.Collapsed };
        private readonly Border ghost=new Border { Width=22,Height=22,Opacity=.85,
            IsHitTestVisible=false,Visibility=Visibility.Collapsed };

        private sealed class Tile
        {
            internal string Key,Name,Target,ShellTarget;
            internal DockApplication App;
            internal AppEntry Pin;
            internal MessageHint Hint;
            internal Button Button;
            internal Image Icon;
            internal Ellipse Badge;
            internal Border Running;
        }

        internal TopBarRunningApps(Canvas root,Action layout)
        {
            this.root=root;
            this.layout=layout;
            Panel.SetZIndex(ghost,9);
            Panel.SetZIndex(marker,10);
        }

        internal void Configure(Preferences prefs,AppBarEdge placement)
        {
            bool enabled=prefs.ShowTopBar && prefs.TopBarRunningApps;
            bool separated=enabled && prefs.TopBarSplitApps;
            if(enabled==Enabled && split==separated && edge==placement && prefs.TopBarOrder==saved) return;
            ClosePreview();
            Cancel();
            split=separated;
            if(!enabled) pins.Clear();
            edge=placement;
            vertical=TopBarPlacement.IsSide(edge);
            saved=prefs.TopBarOrder;
            if(enabled!=Enabled)
            {
                Enabled=enabled;
                if(enabled)
                {
                    Canvas.SetTop(Strip,0);
                    Canvas.SetLeft(Strip,0);
                    root.Children.Add(Strip);
                }
                if(!enabled)
                {
                    root.Children.Remove(Strip);
                    unread.Clear();
                    alerts=null;
                    viewed.Clear();
                    windows=new List<DockApplication>();
                    tiles.Clear();
                    left.Clear();
                    right.Clear();
                    sequence.Clear();
                    Strip.Children.Clear();
                    visible=-1;
                    return;
                }
            }
            if(!enabled) return;
            Refresh();
        }

        internal void SetPins(IList<AppEntry> entries)
        {
            if(!Enabled || pins.SequenceEqual(entries)) return;
            pins=entries.ToList();
            if(!split) return;
            ClosePreview();
            Refresh();
        }

        private DockApplication RunningPin(AppEntry pin)
        {
            string target=pin.DockTarget;
            return windows.FirstOrDefault(app=>app.Matches(target));
        }

        private string PinReminder(AppEntry pin)
        {
            // A chat alert can arrive before the first process snapshot or stay
            // after a window disappears. Never guess from the user-edited name.
            if(unread.Count==0) return null;
            string target=pin.DockTarget;
            foreach(var pair in unread)
                if(Keys.Equals(pair.Value.Notice.IconTarget,target)) return pair.Key;
            var chat=MessageReminders.AppName(target);
            if(chat==null) return null;
            var key="chat:"+chat;
            return windows.Any(app=>Keys.Equals(TopBarAppOrder.Key(app),key)) ? null : key;
        }

        internal void SetWindows(List<DockApplication> apps)
        {
            if(!Enabled || windows==apps) return;
            if(Preview!=null && !Preview.Matches(apps)) ClosePreview();
            bool same=windows.Count==apps.Count;
            if(same)
                for(int i=0;i<apps.Count;i++)
                    if(windows[i].Entry!=apps[i].Entry || windows[i].ShellTarget!=apps[i].ShellTarget)
                    { same=false;break; }
            windows=apps;
            if(!same) Refresh();
            else
            {
                // Foreground order can change without changing a single icon.
                foreach(var app in apps)
                {
                    Tile tile;
                    if(tiles.TryGetValue(TopBarAppOrder.Key(app),out tile)) UpdateRunning(tile,app);
                }
                if(split) foreach(var tile in right) UpdateRunning(tile,RunningPin(tile.Pin));
            }
        }

        internal void SetMessage(MessageHint hint,bool visible)
        {
            if(!Enabled) return;
            string key="chat:"+hint.App;
            MessageHint current;
            unread.TryGetValue(key,out current);
            if(visible)
            {
                if(current==hint) return;
                unread[key]=hint;
            }
            else if(current==hint) unread.Remove(key);
            else return;
            Refresh();
        }

        private void Refresh()
        {
            if(pressed!=null) { pending=true;return; }
            var active=new List<string>();
            var seen=new HashSet<string>(Keys);
            var pinned=new HashSet<string>(Keys);
            var dock=new List<Tile>();
            // Give pins first claim on their running instance and unread badge.
            // Leave the saved manual groups intact for when split mode is off.
            if(split) foreach(var pin in pins)
            {
                string key="pin:"+pin.Target;
                if(!seen.Add(key)) continue;
                var app=RunningPin(pin);
                string owner=app!=null ? TopBarAppOrder.Key(app) : PinReminder(pin);
                Bind(key,app,pin,owner!=null && pinned.Add(owner) ? owner : null);
                dock.Add(tiles[key]);
            }
            foreach(var app in windows)
            {
                var key=TopBarAppOrder.Key(app);
                if(pinned.Contains(key) || !seen.Add(key)) continue;
                active.Add(key);
                Bind(key,app);
            }
            foreach(var key in unread.Keys)
                if(!pinned.Contains(key) && seen.Add(key)) { active.Add(key);Bind(key,null); }
            order=TopBarAppOrder.Resolve(saved,active);
            left=order.Left.Where(seen.Contains).Select(k=>tiles[k]).ToList();
            right=order.Right.Where(seen.Contains).Select(k=>tiles[k]).ToList();
            if(split)
            {
                left.AddRange(right);
                right=dock;
            }
            foreach(var key in tiles.Keys.Where(k=>!seen.Contains(k)).ToList()) tiles.Remove(key);
            sequence=left.Concat(right).ToList();
            visible=-1;
            layout();
        }

        private void Bind(string key,DockApplication app,AppEntry pin=null,string reminderKey=null)
        {
            MessageHint hint;
            unread.TryGetValue(reminderKey ?? key,out hint);
            string name=pin!=null ? pin.Name : key.StartsWith("chat:",StringComparison.Ordinal) ? key.Substring(5) : app.Entry.Name;
            string target=pin!=null ? pin.Target : app!=null ? app.Entry.Target : hint.Notice.IconTarget;
            string shell=pin!=null || app==null ? null : app.ShellTarget;
            Tile tile;
            if(!tiles.TryGetValue(key,out tile) || !Keys.Equals(tile.Target,target) ||
                !Keys.Equals(tile.ShellTarget,shell) || tile.Name!=name)
            {
                var art=new Grid { Width=IconSize,Height=IconSize };
                var text=new TextBlock { Text=String.IsNullOrEmpty(name) ? "?" : name.Substring(0,1),
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
                var icon=new Image { Width=IconSize,Height=IconSize,Stretch=Stretch.Uniform,SnapsToDevicePixels=true };
                RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
                var dot=Badge(art);
                art.Children.Add(text);
                art.Children.Add(icon);
                art.Children.Add(dot);
                var button=new Button { Content=art,Padding=new Thickness(0),ContextMenu=new ContextMenu() };
                tile=new Tile { Key=key,Name=name,Target=target,ShellTarget=shell,Button=button,Icon=icon,Badge=dot };
                tile.Running=new Border { Height=3,Margin=new Thickness(0,0,0,-5),CornerRadius=new CornerRadius(1.5),
                    VerticalAlignment=VerticalAlignment.Bottom,IsHitTestVisible=false };
                art.Children.Add(tile.Running);
                tiles[key]=tile;
                button.Tag=tile;
                button.MouseEnter+=(s,e)=>{ if(Preview!=null && !Preview.IsAnchoredTo(button)) ClosePreview(); };
                button.ToolTipOpening+=(s,e)=>{ if(MenuActive || ShowPreview(button)) e.Handled=true; };
                button.ContextMenu.Opened+=(s,e)=>{ ClosePreview();openMenu=button.ContextMenu; };
                button.ContextMenu.Closed+=(s,e)=>{ if(openMenu==button.ContextMenu) openMenu=null; };
                // Only arm the button on the second mouse press. Leave release,
                // drag cancellation, keyboard and accessibility clicks to WPF.
                AttachActions(tile);
                button.ContextMenuOpening+=(s,e)=>PopulateOptions(tile);
                LoadOriginal(tile,text);
            }
            tile.Pin=pin;
            tile.Hint=hint;
            SizeButton(tile.Button);
            AutomationProperties.SetName(tile.Button,Label(tile));
            UpdateRunning(tile,app);
        }

        internal void ClosePreview()
        {
            if(Preview!=null) Preview.Close();
        }

        private bool MenuActive { get { return (openMenu!=null && openMenu.IsOpen) || Mouse.RightButton==MouseButtonState.Pressed; } }

        internal bool ShowPreview(Button button)
        {
            if(MenuActive) return false;
            if(Preview!=null && Preview.IsAnchoredTo(button)) return true;
            ClosePreview();
            var tile=button.Tag as Tile;
            if(!Enabled || pressed!=null || tile==null || tile.App==null || tile.App.Handles.Count==0 ||
                button.Parent!=Strip || button.ContextMenu.IsOpen || !Strip.IsHitTestVisible) return false;
            string path=tile.App.Entry.Target;
            Preview=DockWindowPreview.Show(button,path,tile.App.Handles,tile.Icon.Source,
                target=>{ if(SelectWindow!=null) SelectWindow(path,target); },()=>Preview=null,Placement);
            if(Preview!=null) Preview.OpenWindowOptions=(group,current)=>{
                var menu=ResetMenu(button);
                menu.Items.Add(CloseOthersItem(group,current));
                menu.PlacementTarget=button;
                menu.IsOpen=true;
            };
            return Preview!=null;
        }

        // Prefer the packaged app's own artwork over a shared host or a panel override.
        private static async void LoadOriginal(Tile tile,TextBlock placeholder)
        {
            foreach(string path in new[]{tile.ShellTarget,tile.Target})
            {
                if(String.IsNullOrWhiteSpace(path)) continue;
                try
                {
                    var source=await Discovery.LoadIcon(new AppEntry { Target=path });
                    if(source==null) continue;
                    tile.Icon.Source=TrimPadding(source);
                    placeholder.Visibility=Visibility.Collapsed;
                    return;
                }
                catch(System.IO.IOException) { }
                catch(UnauthorizedAccessException) { }
                catch(System.ComponentModel.Win32Exception) { }
                catch(System.Runtime.InteropServices.COMException) { }
                catch(ArgumentException) { }
                catch(NotSupportedException) { }
            }
        }

        internal static BitmapSource TrimPadding(BitmapSource source)
        {
            var bounds=IconContrast.Bounds(source);
            if(bounds.IsEmpty || (bounds.Width==source.PixelWidth && bounds.Height==source.PixelHeight)) return source;
            var trimmed=new CroppedBitmap(source,bounds);
            trimmed.Freeze();
            return trimmed;
        }

        private static Ellipse Badge(Grid art)
        {
            var dot=new Ellipse { Width=8,Height=8,Fill=new SolidColorBrush(Color.FromRgb(255,54,79)),
                Stroke=Brushes.White,StrokeThickness=1,HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,-2,-2,0),IsHitTestVisible=false };
            // Keep the dot solid. Hidden overflow items and dismissed reminders
            // must not keep a WPF animation clock running.
            dot.IsVisibleChanged+=(s,e)=>{
                foreach(UIElement child in art.Children)
                    if(child is Image || child is TextBlock) MessageHint.Blink(child,dot.IsVisible);
            };
            return dot;
        }

        private void SizeButton(Button button)
        {
            button.Width=vertical ? TopBarPlacement.RailWidth : Slot;
            button.Height=vertical ? Slot : TopBarPlacement.StripHeight;
            ToolTipService.SetPlacement(button,Placement);
        }

        private PlacementMode Placement
        {
            get { return edge==AppBarEdge.Left ? PlacementMode.Right : edge==AppBarEdge.Right ? PlacementMode.Left :
                edge==AppBarEdge.Bottom ? PlacementMode.Top : PlacementMode.Bottom; }
        }

        private string Label(Tile tile)
        {
            return tile.Name+(tile.Hint==null ? "" : split ? " · 有新消息，双击查看" : " · 有新消息，点击查看");
        }

        private void Open(Tile tile)
        {
            Tile current;
            if(!Enabled || !tiles.TryGetValue(tile.Key,out current) || current!=tile) return;
            if(tile.Hint!=null) tile.Hint.Open();
            else if(tile.App!=null)
            {
                if(tile.App.Handles.Count>1 && ShowPreview(tile.Button)) return;
                if(Activate!=null) Activate(tile.App);
            }
            else if(tile.Pin!=null && OpenPin!=null) OpenPin(tile.Pin);
        }

        private static MenuItem Command(string label,Action action)
        {
            var item=new MenuItem { Header=label };
            item.Click+=(s,e)=>{e.Handled=true;action();};
            return item;
        }

        private static MenuItem CloseOthersItem(IList<IslandNotice> group,IslandNotice current)
        {
            var item=Command("关闭其他全部窗口",()=>DockWindowPreview.CloseOthers(group,current));
            item.Tag="\uE923";
            item.IsEnabled=group.Count>1;
            return item;
        }

        private static ContextMenu ResetMenu(Button button)
        {
            var menu=button.ContextMenu;
            if(menu.Items.Count==0) PopupUi.ApplyMenu(menu);
            menu.Items.Clear();
            return menu;
        }

        private void PopulateOptions(Tile tile)
        {
            ClosePreview();
            var menu=ResetMenu(tile.Button);
            FillActions(menu.Items,tile,menu);
        }

        private static string FirstOther(IEnumerable<Tile> group,Tile tile)
        {
            return group.Where(t=>t!=tile).Select(t=>t.Key).FirstOrDefault();
        }

        private void Move(Tile tile,bool toRight,string before)
        {
            if(!Enabled || !tiles.ContainsKey(tile.Key)) return;
            if(split && tile.Pin!=null)
            {
                if(!toRight || ReorderPins==null) return;
                var next=right.Where(t=>t!=tile).ToList();
                int index=next.FindIndex(t=>t.Key==before);
                next.Insert(index<0 ? next.Count : index,tile);
                if(!right.SequenceEqual(next)) ReorderPins(next.Select(t=>t.Pin.Target).ToList());
                return;
            }
            if(split)
            {
                if(toRight) return;
                // The running side concatenates the two saved manual groups.
                // Insert beside the actual neighbour even if it used to be on the right.
                toRight=before==null ? left.Any(t=>order.Right.Contains(t.Key,Keys)) : order.Right.Contains(before,Keys);
            }
            if(Reorder!=null) Reorder(order.Move(tile.Key,toRight,before));
        }

        internal struct Span
        {
            internal double Start,End;
            internal int Slots { get { return (int)((End-Start)/Slot); } }
        }

        internal delegate int ArrangeStrip([In,Out] Span[] spans,int n,double length,double slot,int left,int right,
            [Out] double[] positions,out Span limits,out int packed);
        internal static readonly ArrangeStrip Native=NativeCore.Bind<ArrangeStrip>("qige_layout");
        private Span[] blocks=new Span[16];
        private double[] positions=new double[16];

        // Both layouts must avoid occupied ranges, including the island.
        private int ReadBlocks(Rect cover)
        {
            int n=0;
            if(blocks.Length<=root.Children.Count) blocks=new Span[root.Children.Count+1];
            foreach(FrameworkElement item in root.Children)
            {
                if(item==Strip || item.Visibility!=Visibility.Visible || item.Opacity==0) continue;
                double start=Offset(item);
                double size=vertical ? item.ActualHeight : item.ActualWidth;
                if(size>0 && !double.IsNaN(start)) blocks[n++]=new Span { Start=start,End=start+size };
            }
            if(!cover.IsEmpty && (vertical ? cover.Right>7 && cover.Left<root.Width-7 :
                cover.Bottom>7 && cover.Top<root.Height-7))
                blocks[n++]=new Span { Start=vertical ? cover.Top : cover.Left,End=vertical ? cover.Bottom : cover.Right };
            return n;
        }

        private List<Span> FreeSpace(int n,double length)
        {
            var gaps=new List<Span>();
            double cursor=8;
            foreach(var block in blocks.Take(n).OrderBy(b=>b.Start))
            {
                double end=Math.Min(length-8,Math.Floor(block.Start));
                if(end-cursor>=Slot) gaps.Add(new Span { Start=cursor,End=end });
                cursor=Math.Max(cursor,Math.Ceiling(block.End));
            }
            if(length-8-cursor>=Slot) gaps.Add(new Span { Start=cursor,End=length-8 });
            return gaps;
        }

        internal void Place(Rect cover)
        {
            if(!Enabled) return;
            if(Strip.Width!=root.ActualWidth) Strip.Width=root.ActualWidth;
            if(Strip.Height!=root.ActualHeight) Strip.Height=root.ActualHeight;
            double length=vertical ? Strip.Height : Strip.Width;
            int n=ReadBlocks(cover),count=-1;
            if(split)
            {
                PlaceSplit(FreeSpace(n,length),length/2);
                return;
            }
            List<Span> gaps=null;
            if(Native!=null)
            {
                if(positions.Length<sequence.Count) positions=new double[sequence.Count];
                Span limits;
                int packed;
                count=Native(blocks,n,length,Slot,left.Count,right.Count,positions,out limits,out packed);
                if(count>0) { leading=limits.Start; trailing=limits.End; Packed=packed!=0; }
            }
            if(count<0)
            {
                gaps=FreeSpace(n,length);
                count=Math.Min(sequence.Count,gaps.Sum(g=>g.Slots));
            }
            if(visible!=count)
            {
                visible=count;
                Strip.Children.Clear();
                int shown=count<sequence.Count ? Math.Max(0,count-1) : count;
                for(int i=0;i<shown;i++) Strip.Children.Add(sequence[i].Button);
                if(count>shown) Strip.Children.Add(More(sequence.Skip(shown).ToList()));
                Strip.Children.Add(ghost);
                Strip.Children.Add(marker);
            }
            if(count==0) return;
            if(gaps==null)
            {
                for(int i=0;i<count;i++) Position((Button)Strip.Children[i],positions[i]);
                return;
            }
            leading=gaps[0].Start;
            trailing=gaps[gaps.Count-1].End;
            double middle=length/2;
            Packed=(left.Count>0 && leading+left.Count*Slot>Math.Min(gaps[0].End,middle)) ||
                (right.Count>0 && trailing-right.Count*Slot<Math.Max(gaps[gaps.Count-1].Start,middle));
            int iSlot=0;
            if(Packed)
            {
                foreach(var gap in gaps)
                    for(int i=0;i<gap.Slots && iSlot<count;i++)
                        Position((Button)Strip.Children[iSlot++],gap.Start+i*Slot);
            }
            else
            {
                for(int i=0;i<left.Count;i++) Position(left[i].Button,leading+i*Slot);
                for(int i=0;i<right.Count;i++) Position(right[i].Button,trailing-(right.Count-i)*Slot);
            }
        }

        private void PlaceSplit(List<Span> gaps,double middle)
        {
            // Reserve space for each side's own overflow button. A central clock or
            // island can divide the strip into several non-contiguous spans.
            int capacity=0,near=0,far=0;
            foreach(var gap in gaps)
            {
                capacity+=gap.Slots;
                near+=(int)(Math.Max(0,Math.Min(middle,gap.End)-gap.Start)/Slot);
                far+=(int)(Math.Max(0,gap.End-Math.Max(middle,gap.Start))/Slot);
            }
            bool combined=capacity==1 && left.Count>0 && right.Count>0;
            if(capacity>0 && !combined)
            {
                if(near==0 && left.Count>0) { near=1;far=Math.Min(far,capacity-1); }
                if(far==0 && right.Count>0) { far=1;near=Math.Min(near,capacity-1); }
            }
            int a=combined ? 0 : Math.Min(near,left.Count);
            int b=combined ? 1 : Math.Min(far,right.Count);
            Packed=a+b<sequence.Count;
            if(visible!=a+b || visibleLeft!=a)
            {
                visible=a+b;
                visibleLeft=a;
                Strip.Children.Clear();
                if(combined) Strip.Children.Add(More(sequence,"更多软件"));
                else
                {
                    AddGroup(left,a,"更多运行软件");
                    AddGroup(right,b,"更多 Dock 软件");
                }
                Strip.Children.Add(ghost);
                Strip.Children.Add(marker);
            }
            int i=0;
            foreach(var gap in gaps)
            {
                int count=Math.Min(a-i,gap.Slots);
                for(int j=0;j<count;j++) Position((Button)Strip.Children[i++],gap.Start+j*Slot);
                if(i==a) break;
            }
            i=a+b;
            for(int k=gaps.Count-1;k>=0 && i>a;k--)
            {
                int count=Math.Min(i-a,gaps[k].Slots);
                for(int j=1;j<=count;j++) Position((Button)Strip.Children[--i],gaps[k].End-j*Slot);
            }
        }

        private void AddGroup(List<Tile> group,int count,string title)
        {
            if(count==0) return;
            int shown=count<group.Count ? count-1 : count;
            for(int i=0;i<shown;i++) Strip.Children.Add(group[i].Button);
            if(shown<count) Strip.Children.Add(More(group.Skip(shown).ToList(),title));
        }

        private double Offset(FrameworkElement element)
        {
            return vertical ? Canvas.GetTop(element) : Canvas.GetLeft(element);
        }

        private void Position(Button button,double offset)
        {
            double x=vertical ? 0 : offset,y=vertical ? offset : 0;
            if(Canvas.GetLeft(button)!=x) Canvas.SetLeft(button,x);
            if(Canvas.GetTop(button)!=y) Canvas.SetTop(button,y);
        }

        private Button More(List<Tile> hidden,string title="更多运行软件")
        {
            var art=new Grid { Width=20,Height=20 };
            art.Children.Add(new TextBlock { Text="•••",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center });
            if(hidden.Any(t=>t.Badge.Visibility==Visibility.Visible)) art.Children.Add(Badge(art));
            var more=new Button { Content=art,Padding=new Thickness(0) };
            SizeButton(more);
            AutomationProperties.SetName(more,title+" · "+hidden.Count);
            more.Click+=(s,e)=>{
                e.Handled=true;
                var menu=new ContextMenu { PlacementTarget=more,Placement=Placement };
                PopupUi.ApplyMenu(menu);
                foreach(var tile in hidden)
                {
                    var image=new Image { Width=16,Height=16,Stretch=Stretch.Uniform };
                    image.SetBinding(Image.SourceProperty,new System.Windows.Data.Binding("Source"){Source=tile.Icon});
                    var row=new MenuItem { Header=Label(tile),Icon=image };
                    row.Items.Add(new MenuItem());
                    row.SubmenuOpened+=(sender,args)=>{
                        if(args.OriginalSource!=row) return;
                        row.Items.Clear();
                        FillActions(row.Items,tile,null);
                    };
                    menu.Items.Add(row);
                }
                menu.IsOpen=true;
            };
            return more;
        }

        internal bool Press(DependencyObject source)
        {
            if(!Enabled) return false;
            ClosePreview();
            while(source is Visual && source!=root)
            {
                var button=source as Button;
                if(button!=null)
                {
                    pressed=button.Tag as Tile;
                    return pressed!=null;
                }
                source=VisualTreeHelper.GetParent(source);
            }
            return false;
        }

        private bool toRight;
        private string before;
        internal bool Track(Point point)
        {
            if(pressed==null) return false;
            pressed.Button.Opacity=.5;
            double pos=vertical ? point.Y : point.X;
            double length=vertical ? root.ActualHeight : root.ActualWidth;
            double cross=vertical ? point.X : point.Y;
            if(pos<0 || pos>length || cross< -12 || cross>(vertical ? root.ActualWidth : root.ActualHeight)+12 ||
                (split && (pressed.Pin!=null)!=(pos>=length/2)))
            {
                ghost.Visibility=marker.Visibility=Visibility.Collapsed;
                return false;
            }
            if(ghost.Background==null) ghost.Background=new VisualBrush((Visual)pressed.Button.Content);
            Canvas.SetLeft(ghost,vertical ? (root.Width-22)/2 : pos-11);
            Canvas.SetTop(ghost,vertical ? pos-11 : 6);
            ghost.Visibility=Visibility.Visible;
            toRight=pos>=length/2;
            double gap=toRight ? trailing : leading;
            before=null;
            for(int i=0;i<visible;i++)
            {
                if(split ? (i>=visibleLeft)!=toRight : !Packed && (i>=left.Count)!=toRight) continue;
                var button=(Button)Strip.Children[i];
                var tile=split ? (toRight ? right[i-visibleLeft] : left[i]) : sequence[i];
                gap=Offset(button);
                if(tile!=pressed && (pos<gap+Slot/2 || button.Tag==null))
                {
                    before=tile.Key;
                    if(!split && Packed) toRight=i>=left.Count && i>0;
                    break;
                }
                gap+=Slot;
            }
            if(!split && Packed && before==null && right.Count>0) toRight=true;
            marker.Width=vertical ? 26 : 3;
            marker.Height=vertical ? 3 : 26;
            Canvas.SetLeft(marker,vertical ? (root.Width-26)/2 : gap-1);
            Canvas.SetTop(marker,vertical ? gap-1 : 4);
            marker.Visibility=Visibility.Visible;
            return true;
        }

        internal void Drop(Point point)
        {
            var item=pressed;
            bool valid=Track(point);
            Cancel();
            if(valid) Move(item,toRight,before);
        }

        internal void Cancel()
        {
            if(pressed!=null) pressed.Button.Opacity=1;
            pressed=null;
            ghost.Background=null;
            ghost.Visibility=marker.Visibility=Visibility.Collapsed;
            if(pending) { pending=false;Refresh(); }
        }
    }
}
