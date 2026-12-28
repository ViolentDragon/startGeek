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
        private int page,pageSize=6;
        private bool magnify;
        private string visibleKey;
        internal DockRunningGrid Overflow { get; private set; }
        internal Func<bool> CanPreview;
        internal bool GridOpen { get { return Overflow!=null && Overflow.IsOpen; } }
        internal readonly Dictionary<string,Image> Images=new Dictionary<string,Image>(StringComparer.OrdinalIgnoreCase);
        internal double Space { get { return entries.Count==0 ? 0 : Padding+Gap+Pitch*Math.Min(entries.Count,pageSize+1); } }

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
                if(Pages==1) return;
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
            // Keep one full hit target for +N when more than six apps are open.
            int slots=Math.Max(2,(int)((available-Padding-Gap)/Pitch));
            pageSize=Math.Min(6,slots-(next.Count>slots ? 1 : 0));
            entries=next;
            magnify=!settings.DisableMagnification && SystemParameters.ClientAreaAnimation;
            if(Pages>1)
            {
                if(Overflow==null)
                    Overflow=new DockRunningGrid(Button(),app=>Tile(app,true),()=>CanPreview==null || CanPreview());
                Overflow.Update(entries,entries.Count-pageSize,settings);
            }
            else if(Overflow!=null) { Overflow.Close();Overflow=null; }
            Plate.Visibility=entries.Count==0 ? Visibility.Collapsed : Visibility.Visible;
            Plate.Width=Math.Max(0,Space-Gap);
            DesktopDock.StylePlate(Plate,settings.Material,settings.Material==DockMaterial.Glass);
            Render();
        }

        private int Pages { get { return Math.Max(1,(entries.Count+pageSize-1)/pageSize); } }

        internal void Turn(int direction)
        {
            page=(page+Pages+direction)%Pages;
            Render();
            changed();
        }

        private void Render()
        {
            page=Math.Min(page,Pages-1);
            // Keep the count and its position stable on a partial last page.
            int start=Math.Min(page*pageSize,Math.Max(0,entries.Count-pageSize));
            var shown=entries.Skip(start).Take(pageSize).ToList();
            var key=String.Join("\n",shown.Select(x=>x.Target))+"\n"+page+"/"+Pages;
            if(key!=visibleKey)
            {
                // Retain the anchor while its popup is open, even if an app starts or exits.
                var more=Pages>1 ? Overflow.Anchor : null;
                bool keep=more!=null && more.Parent==Row;
                int remove=Row.Children.Count-(keep ? 1 : 0);
                if(remove>0) Row.Children.RemoveRange(0,remove);
                Images.Clear();
                visibleKey=key;
                int index=0;
                foreach(var item in shown) Row.Children.Insert(index++,Tile(item,false));
                if(more!=null && !keep) Row.Children.Add(more);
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

        private DockAppButton Button()
        {
            return new DockAppButton { Width=Pitch,Height=42,Template=template,Cursor=Cursors.Hand,
                VerticalAlignment=VerticalAlignment.Center,Foreground=Brushes.White };
        }

        private static TextBlock Symbol(string glyph,double size)
        {
            return new TextBlock { Text=glyph,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=size,
                Foreground=Brushes.White,Effect=new System.Windows.Media.Effects.DropShadowEffect {
                    ShadowDepth=1,BlurRadius=3,Color=Color.FromRgb(8,19,40),Opacity=0.95 } };
        }

        private DockAppButton Tile(AppEntry item,bool grid)
        {
            var button=Button();
            double side=grid ? 36 : 29;
            var art=new Grid { Width=side,Height=side };
            var placeholder=Symbol("\uE756",22);
            var icon=new Image { Width=side,Height=side,Stretch=Stretch.Uniform,Tag=item };
            button.Icon=icon;
            RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
            art.Children.Add(placeholder);
            art.Children.Add(icon);
            if(grid)
            {
                button.Width=DockRunningGrid.CellWidth;
                button.Height=DockRunningGrid.CellHeight;
                button.Tag=item;
                button.ToolTip=item.Name;
                AutomationProperties.SetName(button,item.Name);
                var content=new StackPanel { Width=button.Width-6 };
                content.Children.Add(art);
                content.Children.Add(new TextBlock { Text=item.Name,TextAlignment=TextAlignment.Center,
                    FontFamily=new FontFamily("Microsoft YaHei UI, Segoe UI"),FontSize=12,
                    Foreground=Brushes.White,TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,7,0,0) });
                button.Content=content;
                // Off-screen rows wait until they scroll into view.
                button.LoadIcon=()=>DesktopDock.LoadIcon(item,icon,placeholder);
            }
            else
            {
                Images[item.Target]=icon;
                DesktopDock.LoadIcon(item,icon,placeholder);
                button.Content=art;
            }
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
            button.Click+=(s,e)=>{
                e.Handled=true;
                if(grid && (Overflow==null || !Overflow.Owns(button))) return;
                if(Overflow!=null) Overflow.Close();
                activate((AppEntry)button.Tag);
            };
            attachPreview(button,item);
            ToolTipService.SetInitialShowDelay(button,grid ? 300 : 160);
            ToolTipService.SetPlacement(button,PlacementMode.Top);
            return button;
        }
    }
}
