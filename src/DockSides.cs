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

namespace Qige
{
    // Running apps never participate in pin ordering, hit testing or drag math.
    internal sealed class DockSide
    {
        private const int Pitch=38, Padding=12, Gap=10;
        internal readonly Border Plate;
        internal readonly StackPanel Row;
        private readonly TranslateTransform shift=new TranslateTransform();
        private readonly ControlTemplate template;
        private readonly Action<AppEntry> activate;
        private readonly Action<Button,AppEntry> attachPreview;
        private readonly Action changed;
        private List<AppEntry> entries=new List<AppEntry>();
        private int page,capacity=6;
        private bool magnify;
        private string visibleKey;
        internal readonly Dictionary<string,Image> Images=new Dictionary<string,Image>(StringComparer.OrdinalIgnoreCase);
        internal double Space { get { return entries.Count==0 ? 0 : Padding+Gap+Pitch*Math.Min(entries.Count,capacity); } }

        internal DockSide(ControlTemplate template,Action<AppEntry> activate,Action changed,Action<Button,AppEntry> attachPreview)
        {
            this.template=template;
            this.activate=activate;
            this.attachPreview=attachPreview;
            this.changed=changed;
            Row=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Center,
                Name="DockOpenRow" };
            Plate=new Border { Child=Row,Height=46,CornerRadius=new CornerRadius(23),VerticalAlignment=VerticalAlignment.Top,
                Margin=new Thickness(0,32,0,0),HorizontalAlignment=HorizontalAlignment.Right,
                Visibility=Visibility.Collapsed,RenderTransform=shift,Name="DockOpenSide" };
            AutomationProperties.SetName(Plate,"未固定的运行软件");
            Plate.PreviewMouseWheel+=(s,e)=>{
                if(entries.Count<=capacity) return;
                Turn(e.Delta<0 ? 1 : -1);
                e.Handled=true;
            };
        }

        internal void Place(double edge,double width)
        {
            if(entries.Count==0) return;
            shift.X=edge+Space-width;
        }

        internal void Set(List<AppEntry> next,double available,DockSettings settings)
        {
            capacity=Math.Max(2,Math.Min(7,(int)((available-Padding-Gap)/Pitch)));
            entries=next;
            magnify=!settings.DisableMagnification && SystemParameters.ClientAreaAnimation;
            Plate.Visibility=entries.Count==0 ? Visibility.Collapsed : Visibility.Visible;
            Plate.Width=Math.Max(0,Space-Gap);
            DesktopDock.StylePlate(Plate,settings.Material,settings.Material==DockMaterial.Glass);
            Render();
        }

        private int PageSize { get { return entries.Count<=capacity ? capacity : capacity-1; } }
        private int Pages { get { return Math.Max(1,(entries.Count+PageSize-1)/PageSize); } }

        internal void Turn(int direction)
        {
            page=(page+Pages+direction)%Pages;
            Render();
            changed();
        }

        private void Render()
        {
            page=Math.Min(page,Pages-1);
            var shown=entries.Skip(page*PageSize).Take(PageSize).ToList();
            var key=String.Join("\n",shown.Select(x=>x.Target))+"\n"+page+"/"+Pages;
            if(key!=visibleKey)
            {
                Row.Children.Clear();
                Images.Clear();
                visibleKey=key;
                foreach(var item in shown) Row.Children.Add(Tile(item));
                if(Pages>1)
                {
                    var next=Button();
                    next.Name="MoreOpenApps";
                    next.Content=Symbol("\uE76C",13);
                    string label="下一页  "+(page+1)+" / "+Pages;
                    next.ToolTip=label;
                    AutomationProperties.SetName(next,label);
                    next.Click+=(s,e)=>Turn(1);
                    Row.Children.Add(next);
                }
            }
            for(int i=0;i<shown.Count;i++)
            {
                var button=(Button)Row.Children[i];
                var item=shown[i];
                button.Tag=item;
                button.ToolTip=item.Name;
                AutomationProperties.SetName(button,item.Name);
            }
        }

        private Button Button()
        {
            return new Button { Width=Pitch,Height=42,Template=template,Cursor=Cursors.Hand,
                VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.White };
        }

        private static TextBlock Symbol(string glyph,double size)
        {
            return new TextBlock { Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=size,
                Foreground=Brushes.White,Effect=new System.Windows.Media.Effects.DropShadowEffect {
                    ShadowDepth=1,BlurRadius=3,Color=Color.FromRgb(8,19,40),Opacity=0.95 } };
        }

        private Button Tile(AppEntry item)
        {
            var button=Button();
            var art=new Grid { Width=29,Height=29 };
            var placeholder=Symbol("\uE756",22);
            var icon=new Image { Width=29,Height=29,Stretch=Stretch.Uniform,Tag=item };
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            art.Children.Add(placeholder);
            art.Children.Add(icon);
            Images[item.Target]=icon;
            DesktopDock.LoadIcon(item,icon,placeholder);
            button.Content=art;
            var zoom=new ScaleTransform();
            art.RenderTransform=zoom;
            art.RenderTransformOrigin=new Point(.5,.5);
            Action<double> scale=value=>{
                var animation=new DoubleAnimation(value,TimeSpan.FromMilliseconds(130)){
                    EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut } };
                zoom.BeginAnimation(ScaleTransform.ScaleXProperty,animation);
                zoom.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
            };
            button.MouseEnter+=(s,e)=>{ if(magnify) scale(1.22); };
            button.MouseLeave+=(s,e)=>{ if(zoom.ScaleX!=1) scale(1); };
            button.Click+=(s,e)=>activate((AppEntry)button.Tag);
            attachPreview(button,item);
            ToolTipService.SetInitialShowDelay(button,160);
            ToolTipService.SetPlacement(button,PlacementMode.Top);
            return button;
        }
    }
}
