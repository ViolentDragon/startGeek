using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace Qige
{
    internal sealed class DockAppButton : Button
    {
        internal Image Icon;
        internal Action LoadIcon;
    }

    internal sealed class DockRunningGrid
    {
        internal const int CellWidth=84, CellHeight=76;
        internal readonly Button Anchor;
        private readonly Func<AppEntry,DockAppButton> tile;
        private readonly Func<bool> canOpen;
        private readonly TextBlock badge=new TextBlock { FontSize=15,FontWeight=FontWeights.SemiBold,
            FontFamily=new FontFamily("Segoe UI"),Foreground=Brushes.White,
            Effect=new System.Windows.Media.Effects.DropShadowEffect { ShadowDepth=1,BlurRadius=4,Opacity=.95 } };
        private readonly TextBlock total=new TextBlock { Foreground=Brushes.White,Opacity=.78,FontSize=12,
            VerticalAlignment=VerticalAlignment.Center };
        private readonly DockGlassEdge edge=new DockGlassEdge { Margin=new Thickness(-1) };
        private readonly Border backing=new Border { CornerRadius=new CornerRadius(18),Padding=new Thickness(12,14,12,10) };
        private readonly Popup popup;
        private readonly DockPopup behavior;
        private readonly UniformGrid icons=new UniformGrid { Name="RunningIcons" };
        private readonly ScrollViewer list=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        private readonly DispatcherTimer enter=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(120) };
        private readonly DispatcherTimer leave=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(280) };
        private List<AppEntry> apps=new List<AppEntry>();
        private DockWindowPreview preview;
        internal bool IsOpen { get { return popup.IsOpen; } }
        internal readonly Border Card;

        internal DockRunningGrid(Button anchor,Func<AppEntry,DockAppButton> tile,Func<bool> canOpen)
        {
            Anchor=anchor;
            this.tile=tile;
            this.canOpen=canOpen;
            Anchor.Name="MoreOpenApps";
            Anchor.Content=new Viewbox { MaxWidth=32,StretchDirection=StretchDirection.DownOnly,Child=badge };
            var content=new StackPanel();
            var header=new DockPanel { Margin=new Thickness(8,0,8,9) };
            DockPanel.SetDock(total,Dock.Right);
            header.Children.Add(total);
            header.Children.Add(new TextBlock { Text="运行中的软件",FontWeight=FontWeights.SemiBold,
                Foreground=Brushes.White,FontSize=14 });
            content.Children.Add(header);
            content.Children.Add(new Border { Height=1,Background=Brushes.White,Opacity=.16,Margin=new Thickness(6,0,6,6) });
            list.Content=icons;
            content.Children.Add(list);
            backing.Child=content;
            var layers=new Grid();
            layers.Children.Add(edge);
            layers.Children.Add(backing);
            Card=new Border { Child=layers,CornerRadius=new CornerRadius(20),UseLayoutRounding=true };
            TextElement.SetFontFamily(Card,new FontFamily("Microsoft YaHei UI, Segoe UI"));
            popup=new Popup { PlacementTarget=anchor,Child=Card,StaysOpen=true,AllowsTransparency=true,
                PopupAnimation=PopupAnimation.None,Placement=PlacementMode.Custom,
                CustomPopupPlacementCallback=(size,target,offset)=>new[]{
                    new CustomPopupPlacement(new Point((target.Width-size.Width)/2,-size.Height-10),PopupPrimaryAxis.Horizontal)
                } };
            behavior=new DockPopup(popup,Card);
            enter.Tick+=(s,e)=>{ enter.Stop();Open(); };
            leave.Tick+=(s,e)=>{
                leave.Stop();
                if(preview==null && !Card.IsMouseOver && !Anchor.IsMouseOver && !Card.IsMouseCaptureWithin) Close();
            };
            Anchor.MouseEnter+=(s,e)=>{ leave.Stop();if(!IsOpen) enter.Start(); };
            Anchor.MouseLeave+=(s,e)=>{ enter.Stop();if(IsOpen) leave.Start(); };
            Anchor.Unloaded+=(s,e)=>Close();
            Anchor.Click+=(s,e)=>{ e.Handled=true;enter.Stop();if(behavior.BeginToggle()) Open(); };
            Card.MouseEnter+=(s,e)=>leave.Stop();
            Card.MouseLeave+=(s,e)=>leave.Start();
            Card.LostMouseCapture+=(s,e)=>{ if(IsOpen && !Card.IsMouseOver) leave.Start(); };
            list.ScrollChanged+=(s,e)=>{
                if(e.VerticalChange!=0 && preview!=null) preview.Close();
                LoadVisible();
            };
            popup.Closed+=(s,e)=>{
                if(IsOpen) return;
                if(preview!=null) preview.Close();
                leave.Stop();
                icons.Children.Clear();
            };
        }

        internal void Update(List<AppEntry> next,int hidden,DockSettings settings)
        {
            bool changed=apps.Count!=next.Count || !apps.SequenceEqual(next);
            apps=next;
            badge.Text="+"+hidden;
            AutomationProperties.SetName(Anchor,"另有 "+hidden+" 个软件，查看全部 "+apps.Count+" 个未固定的运行软件");
            total.Text=apps.Count+" 个";
            behavior.SetTrayMaterial(settings.Material,edge);
            backing.Background=settings.Material==DockMaterial.Clear
                ? new SolidColorBrush(Color.FromArgb(184,15,26,45)) : null;
            if(IsOpen && changed) Render();
        }

        private void Open()
        {
            if(IsOpen || !Anchor.IsVisible || !canOpen()) return;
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
            int fit=Math.Max(1,(int)((area.Width/dpi.DpiScaleX-64)/CellWidth));
            int columns=Math.Min(fit,Math.Min(6,Math.Max(3,(int)Math.Ceiling(Math.Sqrt(apps.Count)))));
            int rows=(apps.Count+columns-1)/columns;
            int visible=Math.Max(1,Math.Min(5,(int)(((origin.Y-area.Top)/dpi.DpiScaleY-96)/CellHeight)));
            icons.Columns=columns;
            list.Width=columns*CellWidth+(rows>visible ? SystemParameters.VerticalScrollBarWidth : 0);
            list.MaxHeight=visible*CellHeight;
            icons.Children.Clear();
            foreach(var app in apps) icons.Children.Add(tile(app));
            LoadVisible();
        }

        // Only decode icons in or immediately adjacent to the viewport.
        private void LoadVisible()
        {
            int first=Math.Max(0,(int)(list.VerticalOffset/CellHeight)-1)*icons.Columns;
            int end=Math.Min(icons.Children.Count,((int)Math.Ceiling((list.VerticalOffset+list.MaxHeight)/CellHeight)+1)*icons.Columns);
            for(int i=first;i<end;i++)
            {
                var button=(DockAppButton)icons.Children[i];
                if(button.LoadIcon==null) continue;
                button.LoadIcon();
                button.LoadIcon=null;
            }
        }

        internal bool Owns(Button button) { return IsOpen && button.Parent==icons; }

        internal void SetPreview(DockWindowPreview child)
        {
            preview=child;
            behavior.Flyout=child==null ? null : child.Surface;
            leave.Stop();
            if(child==null && IsOpen && !Card.IsMouseOver && !Anchor.IsMouseOver) leave.Start();
        }

        internal void Close()
        {
            enter.Stop();
            leave.Stop();
            if(preview!=null) preview.Close();
            behavior.Close();
        }
    }
}
