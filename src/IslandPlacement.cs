using System;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace Qige
{
    // A null anchor is the original top-centre position on the primary display.
    [DataContract]
    internal sealed class IslandAnchor
    {
        [DataMember] internal string Monitor { get; private set; }
        [DataMember] internal Dock Side { get; private set; }
        [DataMember] internal double Along { get; private set; }

        internal bool Valid
        {
            get { return Enum.IsDefined(typeof(Dock),Side) && Along>=0 && Along<=1; }
        }

        internal static Dock Nearest(Rect area,Point pointer)
        {
            if(TopBarPlacement.Native!=null) return (Dock)TopBarPlacement.Nearest(area,pointer);
            double x=Math.Min(pointer.X-area.Left,area.Right-pointer.X);
            double y=Math.Min(pointer.Y-area.Top,area.Bottom-pointer.Y);
            if(x<y) return pointer.X-area.Left < area.Width/2 ? Dock.Left : Dock.Right;
            return pointer.Y-area.Top < area.Height/2 ? Dock.Top : Dock.Bottom;
        }

        internal static IslandAnchor Drop(string monitor,Rect area,Point pointer,Rect panel)
        {
            Dock side=Nearest(area,pointer);
            bool vertical=side==Dock.Left || side==Dock.Right;
            double space=vertical ? area.Height-panel.Height : area.Width-panel.Width;
            double offset=vertical ? panel.Top-area.Top : panel.Left-area.Left;
            return new IslandAnchor { Monitor=monitor, Side=side,
                Along=space<=0 ? 0.5 : Math.Max(0,Math.Min(1,offset/space)) };
        }

        // Use the same fraction of remaining space when the capsule changes size.
        // The expanded panel always covers the old hover target, even at a corner.
        internal delegate void Anchor(int edge,double along,double width,double height,out double x,out double y);
        internal static readonly Anchor Native=NativeCore.Bind<Anchor>("qige_anchor");
        internal Point Locate(Rect area,Size size)
        {
            if(Native!=null)
            {
                double x,y;
                Native((int)Side,Along,area.Width-size.Width,area.Height-size.Height,out x,out y);
                return new Point(area.Left+x,area.Top+y);
            }
            double dx=Math.Max(0,area.Width-size.Width), dy=Math.Max(0,area.Height-size.Height);
            return new Point(area.Left+dx*(Side==Dock.Left ? 0 : Side==Dock.Right ? 1 : Along),
                             area.Top+dy*(Side==Dock.Top ? 0 : Side==Dock.Bottom ? 1 : Along));
        }
    }

    internal sealed class IslandPlacement
    {
        private readonly Window window;
        private readonly FrameworkElement pet;
        private readonly Button toggle;
        private readonly Border guide;
        private readonly Action refresh, click;
        private readonly Func<IslandAnchor,bool> save;
        private Point start;
        private Vector grab;
        private bool moving, clockPress;
        private Screen destination;
        internal bool Pressed { get; private set; }
        internal IslandAnchor Anchor { get; private set; }
        internal Screen Display { get; private set; }

        internal IslandPlacement(Window window,Func<IslandAnchor,bool> save,Action refresh,Action click)
        {
            this.window=window;
            this.save=save;
            this.refresh=refresh;
            this.click=click;
            pet=(FrameworkElement)window.FindName("PetHandle");
            toggle=(Button)window.FindName("IslandToggle");
            guide=(Border)window.FindName("IslandSnapGuide");
            Display=Screen.PrimaryScreen;
            window.PreviewMouseLeftButtonDown+=(s,e)=>{
                if(Begin(e.OriginalSource as DependencyObject,Pointer(e))) e.Handled=true;
            };
            window.PreviewMouseMove+=(s,e)=>{
                if(!Pressed) return;
                if(e.LeftButton==MouseButtonState.Pressed) Move(Pointer(e));
                else Cancel();
                e.Handled=true;
            };
            window.PreviewMouseLeftButtonUp+=(s,e)=>{
                if(!Pressed) return;
                e.Handled=true;
                End(Pointer(e));
            };
            window.LostMouseCapture+=(s,e)=>{if(Pressed && !window.IsMouseCaptured) Cancel();};
        }

        internal void Apply(IslandAnchor anchor)
        {
            Anchor=anchor!=null && anchor.Valid ? anchor : null;
            Display=Anchor==null ? Screen.PrimaryScreen :
                Screen.AllScreens.FirstOrDefault(screen=>String.Equals(screen.DeviceName,Anchor.Monitor,
                    StringComparison.OrdinalIgnoreCase)) ?? Screen.PrimaryScreen;
        }

        internal Rect Area(Screen display)
        {
            if(display.Primary) return SystemParameters.WorkArea;
            var bounds=display.WorkingArea;
            var dpi=VisualTreeHelper.GetDpi(window);
            return new Rect(bounds.X/dpi.DpiScaleX,bounds.Y/dpi.DpiScaleY,
                bounds.Width/dpi.DpiScaleX,bounds.Height/dpi.DpiScaleY);
        }

        // Use desktop coordinates throughout. Window-relative deltas feed back into
        // the next mouse event as soon as the window moves.
        private Point Pointer(MouseEventArgs e)
        {
            var pixels=window.PointToScreen(e.GetPosition(window));
            var dpi=VisualTreeHelper.GetDpi(window);
            return new Point(pixels.X/dpi.DpiScaleX,pixels.Y/dpi.DpiScaleY);
        }

        internal bool Begin(DependencyObject source,Point pointer)
        {
            if(Pressed || Mouse.Captured!=null || window.ContextMenu.IsOpen) return false;
            bool clock=false;
            for(;source!=null && source!=window;source=source is Visual ?
                VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
            {
                if(source==toggle) clock=true;
                else if(source==pet || source is ButtonBase || source is TextBoxBase ||
                    source is ScrollBar || source is Thumb || source is System.Windows.Documents.Hyperlink) return false;
            }
            if(source!=window || !window.CaptureMouse()) return false;
            Pressed=true;
            clockPress=clock;
            start=pointer;
            grab=pointer-new Point(window.Left,window.Top);
            return true;
        }

        internal void Move(Point pointer)
        {
            if(!Pressed) return;
            if(!moving && Math.Abs(pointer.X-start.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(pointer.Y-start.Y)<SystemParameters.MinimumVerticalDragDistance) return;
            moving=true;
            var dpi=VisualTreeHelper.GetDpi(window);
            destination=Screen.FromPoint(new System.Drawing.Point((int)Math.Round(pointer.X*dpi.DpiScaleX),
                (int)Math.Round(pointer.Y*dpi.DpiScaleY)));
            Rect area=Area(destination);
            var origin=pointer-grab;
            window.Left=Math.Max(area.Left,Math.Min(origin.X,area.Right-window.ActualWidth));
            window.Top=Math.Max(area.Top,Math.Min(origin.Y,area.Bottom-window.ActualHeight));
            window.Cursor=Cursors.SizeAll;
            Dock side=IslandAnchor.Nearest(area,pointer);
            bool vertical=side==Dock.Left || side==Dock.Right;
            guide.Width=vertical ? 3 : 48;
            guide.Height=vertical ? 36 : 3;
            guide.HorizontalAlignment=side==Dock.Left ? HorizontalAlignment.Left :
                side==Dock.Right ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            guide.VerticalAlignment=side==Dock.Top ? VerticalAlignment.Top :
                side==Dock.Bottom ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            guide.Visibility=Visibility.Visible;
        }

        internal void End(Point pointer)
        {
            if(!Pressed) return;
            Move(pointer);
            if(!moving)
            {
                Release();
                if(clockPress) click();
                return;
            }
            var anchor=IslandAnchor.Drop(destination.DeviceName,Area(destination),pointer,
                new Rect(window.Left,window.Top,window.ActualWidth,window.ActualHeight));
            Release();
            Commit(anchor);
        }

        internal void Restore()
        {
            if(Pressed) Release();
            Commit(null);
        }

        private void Commit(IslandAnchor anchor)
        {
            if(save==null || save(anchor)) Apply(anchor);
            refresh();
        }

        internal void Cancel()
        {
            if(!Pressed) return;
            Release();
            refresh();
        }

        private void Release()
        {
            Pressed=moving=false;
            guide.Visibility=Visibility.Collapsed;
            window.ClearValue(FrameworkElement.CursorProperty);
            if(window.IsMouseCaptured) window.ReleaseMouseCapture();
        }
    }
}
