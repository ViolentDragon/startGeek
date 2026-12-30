using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    internal static class TopBarPlacement
    {
        internal const double StripHeight=34, RailWidth=84;
        internal delegate int Edge(double left,double top,double right,double bottom);
        internal static readonly Edge Native=NativeCore.Bind<Edge>("qige_edge");

        internal static bool IsSide(AppBarEdge edge)
        {
            return edge==AppBarEdge.Left || edge==AppBarEdge.Right;
        }

        internal static Rect Bounds(Rect area,AppBarEdge edge)
        {
            if(IsSide(edge))
            {
                double width=Math.Min(RailWidth,area.Width);
                return new Rect(edge==AppBarEdge.Left ? area.Left : area.Right-width,area.Top,width,area.Height);
            }
            double height=Math.Min(StripHeight,area.Height);
            return new Rect(area.Left,edge==AppBarEdge.Top ? area.Top : area.Bottom-height,area.Width,height);
        }

        internal static AppBarEdge Nearest(Rect screen,Point p)
        {
            if(Native!=null) return (AppBarEdge)Native(p.X-screen.Left,p.Y-screen.Top,screen.Right-p.X,screen.Bottom-p.Y);
            double x=Math.Min(p.X-screen.Left,screen.Right-p.X);
            double y=Math.Min(p.Y-screen.Top,screen.Bottom-p.Y);
            if(x<y) return p.X-screen.Left<screen.Right-p.X ? AppBarEdge.Left : AppBarEdge.Right;
            return p.Y-screen.Top<screen.Bottom-p.Y ? AppBarEdge.Top : AppBarEdge.Bottom;
        }

        internal static bool Moved(Point start,Point p)
        {
            return Math.Abs(p.X-start.X)>=SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(p.Y-start.Y)>=SystemParameters.MinimumVerticalDragDistance;
        }

        internal static AppBarEdge? Drop(Rect screen,Point start,Point end)
        {
            if(!screen.Contains(end) || !Moved(start,end)) return null;
            return Nearest(screen,end);
        }
    }

    // The desktop strip does not activate on click. Track the pointer only during
    // a press, including when another foreground window stops delivering mouse moves.
    internal sealed class TopBarDrag
    {
        private readonly Window window;
        private readonly TopBarRunningApps apps;
        private bool movingIcon;
        private readonly Action<AppBarEdge> move;
        private readonly DispatcherTimer poll=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(16) };
        private readonly Popup guide;
        private readonly TextBlock caption=new TextBlock { Foreground=Brushes.White,FontSize=13,FontWeight=FontWeights.SemiBold };
        private Point start;
        private AppBarEdge? target;
        private bool dragging;

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

        internal TopBarDrag(Window host,Action<AppBarEdge> move,TopBarRunningApps apps=null)
        {
            window=host;
            this.apps=apps;
            this.move=move;
            guide=new Popup { PlacementTarget=window,Placement=PlacementMode.Relative,IsHitTestVisible=false,
                AllowsTransparency=true,StaysOpen=true,Child=new Border {
                    Background=new SolidColorBrush(Color.FromArgb(243,26,45,73)), CornerRadius=new CornerRadius(12),
                    Padding=new Thickness(16,9,16,9),Child=caption } };
            window.PreviewMouseLeftButtonDown+=(s,e)=>{
                Cancel();
                movingIcon=apps!=null && apps.Press(e.OriginalSource as DependencyObject);
                start=Pointer();
                poll.Start();
            };
            window.PreviewMouseMove+=(s,e)=>{ if(poll.IsEnabled && e.LeftButton==MouseButtonState.Pressed) Track(); };
            window.PreviewMouseLeftButtonUp+=(s,e)=>{
                if(!poll.IsEnabled) return;
                if(Finish()) e.Handled=true;
            };
            window.PreviewMouseRightButtonDown+=(s,e)=>{ if(dragging) e.Handled=true; Cancel(); };
            window.IsVisibleChanged+=(s,e)=>{if(!window.IsVisible) Cancel();};
            poll.Tick+=(s,e)=>{
                if(GetAsyncKeyState(0x1B)<0) Cancel();
                else if(GetAsyncKeyState(SystemParameters.SwapButtons ? 2 : 1)>=0) Finish();
                else Track();
            };
        }

        private Point Pointer()
        {
            var p=System.Windows.Forms.Control.MousePosition;
            return window.PointFromScreen(new Point(p.X,p.Y))+new Vector(window.Left,window.Top);
        }

        private AppBarEdge? Target(Point p)
        {
            var screen=new Rect(0,0,SystemParameters.PrimaryScreenWidth,SystemParameters.PrimaryScreenHeight);
            return TopBarPlacement.Drop(screen,start,p);
        }

        private void Track()
        {
            Point p=Pointer();
            if(!dragging)
            {
                if(!TopBarPlacement.Moved(start,p)) return;
                dragging=true;
                // Take capture away from a pressed button so dropping never opens it.
                window.CaptureMouse();
                window.Cursor=movingIcon ? Cursors.Hand : Cursors.SizeAll;
            }
            if(movingIcon)
            {
                apps.Track(p-new Vector(window.Left,window.Top));
                return;
            }
            var next=Target(p);
            if(next==target) return;
            target=next;
            if(!next.HasValue) { guide.IsOpen=false; return; }
            var edge=next.Value;
            caption.Text="松开停靠到"+(edge==AppBarEdge.Left ? "左侧" : edge==AppBarEdge.Right ? "右侧" :
                edge==AppBarEdge.Top ? "顶部" : "底部");
            guide.Child.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            var size=guide.Child.DesiredSize;
            var area=SystemParameters.WorkArea;
            double x=edge==AppBarEdge.Left ? area.Left+12 : edge==AppBarEdge.Right ? area.Right-size.Width-12 :
                area.Left+(area.Width-size.Width)/2;
            double y=edge==AppBarEdge.Top ? area.Top+12 : edge==AppBarEdge.Bottom ? area.Bottom-size.Height-12 :
                area.Top+(area.Height-size.Height)/2;
            guide.HorizontalOffset=x-window.Left;
            guide.VerticalOffset=y-window.Top;
            guide.IsOpen=true;
        }

        private bool Finish()
        {
            // A short flick can end between two polling ticks.
            Point point=Pointer();
            if(movingIcon)
            {
                bool moved=dragging || TopBarPlacement.Moved(start,point);
                if(moved)
                {
                    if(window.IsMouseCaptureWithin) Mouse.Capture(null);
                    apps.Drop(point-new Vector(window.Left,window.Top));
                }
                Cancel();
                return moved;
            }
            var edge=Target(point);
            bool handled=dragging || edge.HasValue;
            if(!dragging && handled && window.IsMouseCaptureWithin) Mouse.Capture(null);
            Cancel();
            if(edge.HasValue) move(edge.Value);
            return handled;
        }

        internal void Cancel()
        {
            poll.Stop();
            if(movingIcon) apps.Cancel();
            movingIcon=false;
            target=null;
            guide.IsOpen=false;
            if(!dragging) return;
            dragging=false;
            window.Cursor=null;
            if(window.IsMouseCaptured) window.ReleaseMouseCapture();
        }
    }
}
