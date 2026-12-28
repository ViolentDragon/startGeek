using System;
using System.Collections.Generic;
using System.Globalization;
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
    internal sealed class DockSideItem
    {
        internal string Key,Name;
        internal AppEntry Entry;
        internal SystemTray.Item Tray;

        internal static List<DockSideItem> OpenApps(IEnumerable<DockApplication> running,HashSet<string> fixedPaths)
        {
            var result=new List<DockSideItem>();
            foreach(var app in running)
            {
                if(fixedPaths.Contains(app.Entry.Target) || (app.ShellTarget!=null && fixedPaths.Contains(app.ShellTarget))) continue;
                result.Add(new DockSideItem { Key=app.Entry.Target,Name=app.Entry.Name,Entry=app.Entry });
            }
            return result;
        }

        internal static List<DockSideItem> TrayApps(SystemTray tray,
            List<DockApplication> running,HashSet<string> fixedPaths,IEnumerable<AppEntry> pins)
        {
            var result=new List<DockSideItem>();
            if(tray==null) return result;
            var paths=new HashSet<string>(fixedPaths,StringComparer.OrdinalIgnoreCase);
            var names=new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach(var pin in pins) names.Add(pin.Name);
            foreach(var app in running)
            {
                paths.Add(app.Entry.Target);
                names.Add(app.Entry.Name);
                names.Add(app.Window.TargetProcessName);
            }
            // Explorer may expose both a registered icon and a pathless accessibility provider.
            // Prefer a verified owner, without collapsing different executables with the same title.
            foreach(var item in tray.Pinned.OrderBy(x=>String.IsNullOrEmpty(x.Path))
                .ThenBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase))
            {
                if(item.IsLauncher || (item.Windows.Count!=0 && item.TrayActivate==null) || String.IsNullOrWhiteSpace(item.Name)) continue;
                string title=item.Name.Split('\r','\n')[0].Trim();
                if(title.Length==0 || (item.Owner!=0 && running.Any(app=>app.Window.TargetProcess==item.Owner))) continue;
                if(!String.IsNullOrEmpty(item.Path))
                {
                    if(!paths.Add(item.Path)) continue;
                }
                else if(names.Contains(title) || (item.ProcessName!=null && names.Contains(item.ProcessName))) continue;
                names.Add(title);
                result.Add(new DockSideItem { Key=item.Path ?? "tray:"+title,Name=title,Tray=item });
            }
            return result;
        }
    }

    // The flanking strips have independent slots. They do not enter the pin order, hit testing or drag math.
    internal sealed class DockSide
    {
        private const int Pitch=38, Padding=12, Gap=10;
        internal readonly Border Plate;
        internal readonly StackPanel Row;
        private readonly TranslateTransform shift=new TranslateTransform();
        private readonly ControlTemplate template;
        private readonly Action<Button,DockSideItem> activate;
        private readonly Action changed;
        private readonly bool left;
        private List<DockSideItem> entries=new List<DockSideItem>();
        private int page,capacity=6;
        private bool magnify;
        private string visibleKey;
        internal readonly Dictionary<string,Image> Images=new Dictionary<string,Image>(StringComparer.OrdinalIgnoreCase);
        internal double Space { get { return entries.Count==0 ? 0 : Padding+Gap+Pitch*Math.Min(entries.Count,capacity); } }

        internal DockSide(bool left,ControlTemplate template,Action<Button,DockSideItem> activate,Action changed)
        {
            this.left=left;
            this.template=template;
            this.activate=activate;
            this.changed=changed;
            Row=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Center,
                Name=left ? "DockTrayRow" : "DockOpenRow" };
            Plate=new Border { Child=Row,Height=46,CornerRadius=new CornerRadius(23),VerticalAlignment=VerticalAlignment.Top,
                Margin=new Thickness(0,32,0,0),HorizontalAlignment=left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                Visibility=Visibility.Collapsed,RenderTransform=shift,Name=left ? "DockTraySide" : "DockOpenSide" };
            AutomationProperties.SetName(Plate,left ? "托盘程序" : "未固定的运行软件");
            Plate.PreviewMouseWheel+=(s,e)=>{
                if(entries.Count<=capacity) return;
                Turn(e.Delta<0 ? 1 : -1);
                e.Handled=true;
            };
        }

        internal void Place(double edge,double width)
        {
            if(entries.Count==0) return;
            shift.X=left ? edge-Space : edge+Space-width;
        }

        internal void Set(List<DockSideItem> next,double available,DockSettings settings)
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
            var key=String.Join("\n",shown.Select(x=>x.Key+(x.Tray!=null && x.Tray.Icon==null ? "\t"+x.Name : "")))+"\n"+page+"/"+Pages;
            if(key!=visibleKey)
            {
                Row.Children.Clear();
                Images.Clear();
                visibleKey=key;
                foreach(var item in shown) Row.Children.Add(Tile(item));
                if(Pages>1)
                {
                    var next=Button();
                    next.Name=left ? "MoreTrayApps" : "MoreOpenApps";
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
                if(item.Tray!=null && item.Tray.Icon!=null && button.Content is Image)
                    ((Image)button.Content).Source=item.Tray.Icon;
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

        private Button Tile(DockSideItem item)
        {
            var button=Button();
            FrameworkElement art;
            if(item.Entry!=null)
            {
                var grid=new Grid { Width=29,Height=29 };
                var placeholder=Symbol("\uE756",22);
                var icon=new Image { Width=29,Height=29,Stretch=Stretch.Uniform,Tag=item.Entry };
                RenderOptions.SetBitmapScalingMode(icon,BitmapScalingMode.HighQuality);
                grid.Children.Add(placeholder);
                grid.Children.Add(icon);
                Images[item.Key]=icon;
                DesktopDock.LoadIcon(item.Entry,icon,placeholder);
                art=grid;
            }
            else if(item.Tray.Icon!=null)
            {
                art=new Image { Source=item.Tray.Icon,Width=24,Height=24,Stretch=Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(art,BitmapScalingMode.HighQuality);
            }
            else art=new Border { Width=24,Height=24,Background=Brushes.SlateGray,CornerRadius=new CornerRadius(7),
                Child=new TextBlock { Text=StringInfo.GetNextTextElement(item.Name),FontSize=13,
                    Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center } };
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
            button.Click+=(s,e)=>activate(button,(DockSideItem)button.Tag);
            ToolTipService.SetInitialShowDelay(button,160);
            ToolTipService.SetPlacement(button,PlacementMode.Top);
            return button;
        }
    }
}
