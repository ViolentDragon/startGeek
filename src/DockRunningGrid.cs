using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Qige
{
    internal sealed class DockAppButton : Button
    {
        internal Image Icon;
        internal Action LoadIcon;
    }

    // A single Dock destination for all unpinned windows. Only build the
    // individual buttons (and decode their artwork) while the popup is open.
    internal sealed class DockRunningGrid
    {
        private const int Cell=56;
        internal readonly Button Anchor;
        internal readonly Image Artwork;
        internal readonly Border Card;
        private readonly Action<AppEntry> activate;
        private readonly Action<Button,AppEntry> attachPreview;
        private readonly DockGlassEdge edge=new DockGlassEdge { Margin=new Thickness(-1) };
        private readonly ScaleTransform reveal=new ScaleTransform(.56,.56);
        private readonly DockSpring lift=new DockSpring(0);
        private readonly UniformGrid icons=new UniformGrid { Name="RunningIcons" };
        private readonly ScrollViewer list=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Focusable=false,Margin=new Thickness(7,1,7,1) };
        private readonly TextBlock empty=new TextBlock { Text="暂无其他运行中的软件",Foreground=Brushes.White,
            FontSize=13,FontFamily=new FontFamily("Microsoft YaHei UI"),Margin=new Thickness(20,0,20,0),
            VerticalAlignment=VerticalAlignment.Center,Effect=new System.Windows.Media.Effects.DropShadowEffect {
                BlurRadius=4,ShadowDepth=1,Opacity=.9 } };
        private readonly Popup popup;
        private readonly DockPopup behavior;
        private readonly Func<bool> prepareOpen;
        private readonly DispatcherTimer hover=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(200) };
        private readonly DispatcherTimer leave=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(170) };
        private List<AppEntry> apps=new List<AppEntry>();
        private DockWindowPreview preview;
        private bool overPreview;
        private DockMaterial material;
        private bool magnify;
        private double scale=1;
        internal bool IsOpen { get { return popup.IsOpen; } }
        internal double Lift { get { return Math.Max(0,Math.Min(DockPlate.Rise,lift.Value)); } }

        internal static ImageSource Icon()
        {
            var drawing=new DrawingGroup();
            using(var dc=drawing.Open())
            {
                var blue=new LinearGradientBrush(Color.FromRgb(82,164,255),Color.FromRgb(42,77,197),90);
                dc.DrawRoundedRectangle(blue,null,new Rect(0,0,42,42),11,11);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(170,224,247,255)),null,
                    new Rect(7,9,22,17),3.5,3.5);
                dc.DrawRoundedRectangle(Brushes.White,new Pen(blue,2),new Rect(13,15,22,18),4,4);
                dc.DrawLine(new Pen(blue,2),new Point(16,20),new Point(32,20));
            }
            var image=new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        internal DockRunningGrid(Button anchor,Image artwork,Action<AppEntry> activate,Action<Button,AppEntry> attachPreview,
            Func<bool> prepareOpen,Action animate=null)
        {
            Anchor=anchor;
            Artwork=artwork;
            this.activate=activate;
            this.attachPreview=attachPreview;
            this.prepareOpen=prepareOpen;
            list.Content=icons;
            var layers=new Grid { MinHeight=Cell+2 };
            layers.Children.Add(edge);
            layers.Children.Add(list);
            layers.Children.Add(empty);
            Card=new Border { Child=layers,UseLayoutRounding=true,Focusable=true };
            // Popup uses the transformed bounds of its direct child to position
            // the HWND. Keep that child at full size even during a fast reopen.
            popup=new Popup { PlacementTarget=anchor,Child=new Decorator { Child=Card },StaysOpen=true,AllowsTransparency=true,
                PopupAnimation=PopupAnimation.None,Placement=PlacementMode.Custom,
                CustomPopupPlacementCallback=(size,target,offset)=>{
                    // Match the trailing inset of the main Dock. WPF slides
                    // the strip sideways to fit a left-aligned Dock.
                    double factor=target.Width/Math.Max(1,anchor.ActualWidth);
                    double inset=(8+anchor.Margin.Right)*factor;
                    // The magnified button slides back to its rest position on click.
                    double shift=anchor.RenderTransform.Value.OffsetX*factor;
                    // The plate starts 2 DIPs below the button. Leave a 4 DIP gap above the crest.
                    return new[]{new CustomPopupPlacement(new Point(target.Width+inset-shift-size.Width,
                        -size.Height-(DockPlate.Rise+2)*factor),PopupPrimaryAxis.Horizontal)};
                } };
            behavior=new DockPopup(popup,Card);
            if(animate!=null)
            {
                behavior.Dismissed=animate;
                popup.Opened+=(s,e)=>{ AlignReveal();animate(); };
                Card.SizeChanged+=(s,e)=>Card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(AlignReveal));
            }
            // The anchor, strip and preview are separate windows. Allow a short
            // crossing between them without taking mouse capture or polling at idle.
            hover.Tick+=(s,e)=>{
                hover.Stop();
                if(Mouse.LeftButton==MouseButtonState.Released && Mouse.RightButton==MouseButtonState.Released)
                    Open(true);
            };
            leave.Tick+=(s,e)=>{
                var child=behavior.Flyout;
                // A scrollbar drag can go outside the strip until button-up.
                if(IsOpen && (Card.IsMouseCaptureWithin || Anchor.IsMouseCaptureWithin ||
                    (child!=null && child.IsMouseCaptureWithin))) return;
                leave.Stop();
                if(IsOpen && !Anchor.IsMouseOver && !Card.IsMouseOver &&
                    (child==null || !child.IsMouseOver)) Close();
            };
            anchor.MouseEnter+=Enter;
            anchor.MouseLeave+=Leave;
            Card.MouseEnter+=Enter;
            Card.MouseLeave+=Leave;
            anchor.PreviewMouseDown+=(s,e)=>hover.Stop();
            anchor.IsVisibleChanged+=(s,e)=>{ if(!anchor.IsVisible) hover.Stop(); };
            anchor.Unloaded+=(s,e)=>hover.Stop();
            ToolTipService.SetInitialShowDelay(anchor,500);
            list.ScrollChanged+=(s,e)=>{
                if(e.VerticalChange!=0 && preview!=null) preview.Close();
                LoadVisible();
            };
            popup.Closed+=(s,e)=>{
                if(IsOpen) return;
                leave.Stop();
                if(preview!=null) preview.Close();
                icons.Children.Clear();
            };
        }

        private void Enter(object sender,MouseEventArgs e)
        {
            leave.Stop();
            overPreview=sender==behavior.Flyout;
            if(sender==Anchor && !IsOpen) hover.Start();
        }

        private void Leave(object sender,MouseEventArgs e)
        {
            if(sender==Anchor) hover.Stop();
            if(sender==behavior.Flyout) overPreview=false;
            if(IsOpen) leave.Start();
        }

        private void AlignReveal()
        {
            if(!IsOpen || !Anchor.IsVisible || !Card.IsVisible) return;
            // Use untransformed popup coordinates. Windows can slide a wide
            // strip away from the screen edge while it is still opening.
            var root=(Decorator)popup.Child;
            var center=Anchor.PointToScreen(new Point(Anchor.ActualWidth/2-Anchor.RenderTransform.Value.OffsetX,0));
            double x=root.PointFromScreen(center).X/Math.Max(1,root.ActualWidth);
            Card.RenderTransformOrigin=new Point(Math.Max(0,Math.Min(1,x)),1);
        }

        internal bool Step(double seconds)
        {
            double target=IsOpen ? DockPlate.Rise : 0;
            if(seconds<=0) lift.Reset(target);
            bool moving=lift.Advance(target,seconds,32,.84,.02);
            double zoom=.56+.44*Lift/DockPlate.Rise;
            if(reveal.ScaleX!=zoom) reveal.ScaleX=reveal.ScaleY=zoom;
            return moving;
        }

        internal void Update(List<AppEntry> next,DockSettings settings)
        {
            bool changed=!apps.SequenceEqual(next);
            apps=next;
            magnify=!settings.DisableMagnification && SystemParameters.ClientAreaAnimation;
            scale=settings.Scale/100.0;
            AutomationProperties.SetItemStatus(Anchor,apps.Count+" 个未固定的运行软件");
            material=settings.Material;
            if(IsOpen && changed) Render();
        }

        internal void Toggle()
        {
            hover.Stop();
            if(behavior.BeginToggle()) Open(false);
        }

        private void Open(bool fromHover)
        {
            if(IsOpen || !Anchor.IsVisible || !prepareOpen()) return;
            leave.Stop();
            // A hover must leave keyboard focus with the active application.
            Card.Focusable=!fromHover;
            // The acrylic host is a separate HWND and must keep its natural bounds.
            bool motion=behavior.Dismissed!=null && SystemParameters.ClientAreaAnimation && material!=DockMaterial.Glass;
            popup.PopupAnimation=motion ? PopupAnimation.Fade : PopupAnimation.None;
            Card.RenderTransform=motion ? (Transform)reveal : Transform.Identity;
            ((FrameworkElement)Card.Child).LayoutTransform=new ScaleTransform(scale,scale);
            behavior.SetTrayMaterial(material,edge);
            list.ScrollToTop();
            Render();
            popup.IsOpen=true;
        }

        private void Render()
        {
            if(preview!=null) preview.Close();
            var origin=Anchor.PointToScreen(new Point(Anchor.ActualWidth/2,0));
            var area=Forms.Screen.FromPoint(new System.Drawing.Point((int)origin.X,(int)origin.Y)).WorkingArea;
            var dpi=VisualTreeHelper.GetDpi(Anchor);
            int fit=Math.Max(1,Math.Min(9,(int)((area.Width/dpi.DpiScaleX/scale-64)/Cell)));
            int rows=Math.Max(1,(apps.Count+fit-1)/fit);
            int columns=Math.Max(1,(apps.Count+rows-1)/rows);
            int visible=Math.Max(1,Math.Min(4,(int)(((origin.Y-area.Top)/dpi.DpiScaleY/scale-24)/Cell)));
            Card.CornerRadius=new CornerRadius((rows==1 ? 30 : 23)*scale);
            empty.Visibility=apps.Count==0 ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility=apps.Count==0 ? Visibility.Collapsed : Visibility.Visible;
            icons.Columns=columns;
            list.Width=columns*Cell+(rows>visible ? SystemParameters.VerticalScrollBarWidth : 0);
            list.MaxHeight=visible*Cell;
            icons.Children.Clear();
            foreach(var app in apps) icons.Children.Add(Tile(app));
            LoadVisible();
        }

        // Decode only the visible rows and their immediate neighbors.
        private void LoadVisible()
        {
            int first=Math.Max(0,(int)(list.VerticalOffset/Cell)-1)*icons.Columns;
            int end=Math.Min(icons.Children.Count,((int)Math.Ceiling((list.VerticalOffset+list.MaxHeight)/Cell)+1)*icons.Columns);
            for(int i=first;i<end;i++)
            {
                var button=(DockAppButton)icons.Children[i];
                if(button.LoadIcon==null) continue;
                button.LoadIcon();
                button.LoadIcon=null;
            }
        }

        private DockAppButton Tile(AppEntry item)
        {
            var art=new Grid { Width=40,Height=40 };
            var placeholder=new TextBlock { Text="\uE756",FontFamily=new FontFamily("Segoe MDL2 Assets"),
                Foreground=Brushes.White,FontSize=28,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center };
            var icon=new Image { Stretch=Stretch.Uniform,Tag=item };
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            art.Children.Add(placeholder);
            art.Children.Add(icon);
            var button=new DockAppButton { Width=Cell,Height=Cell,Icon=icon,Tag=item,Content=art,
                ToolTip=item.Name,Template=Anchor.Template,Cursor=Cursors.Hand,
                LoadIcon=()=>DesktopDock.LoadIcon(item,icon,placeholder) };
            AutomationProperties.SetName(button,item.Name);
            ToolTipService.SetInitialShowDelay(button,300);
            ToolTipService.SetPlacement(button,PlacementMode.Top);
            if(magnify)
            {
                var zoom=new ScaleTransform();
                art.RenderTransform=zoom;
                art.RenderTransformOrigin=new Point(.5,.5);
                Action<double> scaleTo=value=>{
                    var animation=new DoubleAnimation(value,TimeSpan.FromMilliseconds(130)){
                        EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut } };
                    zoom.BeginAnimation(ScaleTransform.ScaleXProperty,animation);
                    zoom.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
                };
                button.MouseEnter+=(s,e)=>scaleTo(1.2);
                button.MouseLeave+=(s,e)=>scaleTo(1);
            }
            button.Click+=(s,e)=>{
                e.Handled=true;
                if(!Owns(button)) return;
                Close();
                activate(item);
            };
            attachPreview(button,item);
            return button;
        }

        internal bool Owns(Button button) { return IsOpen && button.Parent==icons; }

        internal void SetPreview(DockWindowPreview child)
        {
            if(preview!=null)
            {
                // Refreshing the app list can destroy the preview HWND before MouseLeave.
                if(overPreview && IsOpen) leave.Start();
                overPreview=false;
                preview.Surface.MouseEnter-=Enter;
                preview.Surface.MouseLeave-=Leave;
            }
            preview=child;
            behavior.Flyout=child==null ? null : child.Surface;
            if(child!=null)
            {
                child.Surface.MouseEnter+=Enter;
                child.Surface.MouseLeave+=Leave;
            }
        }

        internal void ObserveOutside(IntPtr active,Point? press) { behavior.ObserveOutside(active,press); }

        internal void Close()
        {
            hover.Stop();
            if(preview!=null) preview.Close();
            leave.Stop();
            behavior.Close();
        }
    }
}
