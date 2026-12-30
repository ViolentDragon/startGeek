using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Qige
{
    // A single unread app owns its Dock badge and at most one other visible control.
    internal sealed class MessageHint
    {
        internal readonly string App;
        internal IslandNotice Notice { get; private set; }
        private readonly Action<MessageHint> open;
        private DateTimeOffset? foldAt;
        private TopBarView host;
        private TopBarRunningApps merged;
        private Button indicator;
        private Border card;
        private Image dockImage,smallIcon,largeIcon;
        private Ellipse badge;
        private ImageSource artwork;
        private string iconPath;
        private bool folded,hovered,collapsedByUser,failed;
        private static readonly ControlTemplate Plain=(ControlTemplate)XamlReader.Parse(@"
<ControlTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" TargetType=""Button"">
  <Border Background=""Transparent"" Padding=""{TemplateBinding Padding}""><ContentPresenter VerticalAlignment=""Center""/></Border>
</ControlTemplate>");

        internal MessageHint(string app,IslandNotice notice,Action<MessageHint> open)
        {
            App=app;
            Notice=notice;
            this.open=open;
        }

        internal void Receive(IslandNotice next)
        {
            if(next.Created>Notice.Created) failed=false;
            Notice=next;
        }

        internal void Retry()
        {
            failed=true;
            if(indicator!=null) indicator.ToolTip="未能打开"+App+"，点击重试";
            if(card!=null) UpdateCard();
        }

        internal void Open() { open(this); }

        private void Merge(TopBarRunningApps next)
        {
            if(merged==next) return;
            if(merged!=null) merged.SetMessage(this,false);
            merged=next;
            if(next!=null)
            {
                RemoveCard();
                AttachBar(null);
                AttachBadge(null);
                next.SetMessage(this,true);
            }
        }

        internal void Display(Image icon,bool visible,TopBarView bar,StackPanel stack,DateTimeOffset now)
        {
            bool first=!foldAt.HasValue;
            if(first) foldAt=now.AddSeconds(4);
            int route=NoticeEngine.Display(bar!=null,bar!=null && bar.Running.Enabled,Notice.Schedule!=null,visible,now>=foldAt,first);
            Merge((route&1)!=0 ? bar.Running : null);
            if(merged!=null) return;
            if(dockImage!=icon) AttachBadge(icon);
            if((route&16)!=0 && SystemParameters.ClientAreaAnimation) Bounce();
            folded=(route&2)!=0;
            var next=(route&4)!=0 ? bar : null;
            if(next!=host) AttachBar(next);
            bool showCard=(route&8)!=0;
            if(!showCard) RemoveCard();
            else
            {
                if(card==null) CreateCard(stack);
                UpdateCard();
            }
            if(host==null && !showCard) return;
            if(icon!=null && icon.Source!=null) SetIcon(icon.Source);
            else if(artwork==null && Notice.IconTarget!=null && Notice.IconTarget!=iconPath) LoadIcon(Notice.IconTarget);
        }

        private async void LoadIcon(string target)
        {
            iconPath=target;
            try
            {
                var image=await Discovery.LoadIcon(new AppEntry { Target=target,Name=App },null);
                if(target==iconPath && image!=null) SetIcon(image);
            }
            catch(Exception error) { System.Diagnostics.Trace.TraceWarning(error.Message); }
        }

        private void SetIcon(ImageSource image)
        {
            if(ReferenceEquals(artwork,image)) return;
            artwork=image;
            if(smallIcon!=null) smallIcon.Source=image;
            if(largeIcon!=null) largeIcon.Source=image;
        }

        private static Ellipse Dot(double size)
        {
            return new Ellipse { Fill=new SolidColorBrush(Color.FromRgb(255,54,79)),Stroke=Brushes.White,
                StrokeThickness=1.5,Width=size,Height=size,HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,-2,-2,0),IsHitTestVisible=false };
        }

        private void AttachBadge(Image icon)
        {
            if(badge!=null && badge.Parent is Grid) ((Grid)badge.Parent).Children.Remove(badge);
            badge=null;
            dockImage=icon;
            if(icon==null) return;
            var grid=icon.Parent as Grid;
            if(grid==null) return;
            badge=Dot(icon.Width<32 ? 10 : 12);
            grid.Children.Add(badge);
        }

        private void Bounce()
        {
            if(badge==null || dockImage.RenderTransform!=Transform.Identity) return;
            var lift=new TranslateTransform();
            dockImage.RenderTransform=badge.RenderTransform=lift;
            var jump=new DoubleAnimationUsingKeyFrames { FillBehavior=FillBehavior.Stop };
            double height=dockImage.Width<32 ? 7 : 12;
            double[] y={0,-height,0,-height*.48,0};
            for(int i=0;i<y.Length;i++)
                jump.KeyFrames.Add(new EasingDoubleKeyFrame(y[i],KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(185*i)),
                    new QuadraticEase { EasingMode=i%2==0 ? EasingMode.EaseIn : EasingMode.EaseOut }));
            var image=dockImage;
            jump.Completed+=(s,e)=>{ if(image.RenderTransform==lift) image.ClearValue(UIElement.RenderTransformProperty); };
            lift.BeginAnimation(TranslateTransform.YProperty,jump);
        }

        private Grid Icon(double size,out Image image)
        {
            var grid=new Grid { Width=size,Height=size,VerticalAlignment=VerticalAlignment.Center };
            image=new Image { Source=artwork,Stretch=Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            var fallback=new TextBlock { Text=App.Substring(0,1),Foreground=Brushes.White,FontSize=size*.58,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
            if(Notice.Schedule!=null)
            {
                fallback.Text="\uE787";
                fallback.FontFamily=new FontFamily("Segoe MDL2 Assets");
                fallback.FontSize=size*.8;
            }
            var style=new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Collapsed));
            var missing=new DataTrigger { Binding=new System.Windows.Data.Binding("Source"){Source=image},Value=null };
            missing.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible));
            style.Triggers.Add(missing);
            fallback.Style=style;
            grid.Children.Add(fallback);
            grid.Children.Add(image);
            grid.Children.Add(Dot(size<26 ? 8 : 10));
            return grid;
        }

        private void AttachBar(TopBarView next)
        {
            if(host!=null)
            {
                indicator.BeginAnimation(UIElement.OpacityProperty,null);
                host.Reminders.Children.Remove(indicator);
                host.RefreshReminders();
                indicator=null;
                smallIcon=null;
            }
            host=next;
            if(host==null) return;
            indicator=new Button { Content=Icon(20,out smallIcon),Width=32,Padding=new Thickness(4,0,4,0) };
            AutomationProperties.SetName(indicator,App+"有新消息，点击查看");
            indicator.Click+=(s,e)=>{ e.Handled=true;open(this); };
            host.Reminders.Children.Add(indicator);
            host.RefreshReminders();
            Blink(indicator,true);
        }

        internal static void Blink(UIElement artwork,bool unread)
        {
            if(!unread || !SystemParameters.ClientAreaAnimation)
            {
                artwork.BeginAnimation(UIElement.OpacityProperty,null);
                return;
            }
            var blink=new DoubleAnimation(1,.30,TimeSpan.FromMilliseconds(650)){
                AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut } };
            Timeline.SetDesiredFrameRate(blink,16);
            artwork.BeginAnimation(UIElement.OpacityProperty,blink);
        }

        private StackPanel label;
        private TextBlock summary;
        private Button fold;
        private void CreateCard(StackPanel stack)
        {
            var body=new StackPanel { Orientation=Orientation.Horizontal };
            body.Children.Add(Icon(30,out largeIcon));
            label=new StackPanel { Width=155,Margin=new Thickness(12,0,0,0) };
            label.Children.Add(new TextBlock { Text=App,FontWeight=FontWeights.SemiBold,FontSize=14,Foreground=Brushes.White });
            summary=new TextBlock { FontSize=12,Foreground=new SolidColorBrush(Color.FromRgb(202,219,241)),Margin=new Thickness(0,2,0,0),
                TextTrimming=TextTrimming.CharacterEllipsis };
            label.Children.Add(summary);
            body.Children.Add(label);
            var view=new Button { Template=Plain,Content=body,Padding=new Thickness(10,8,9,8),Cursor=System.Windows.Input.Cursors.Hand };
            view.Click+=(s,e)=>open(this);
            AutomationProperties.SetName(view,App+"有新消息，点击查看");
            fold=new Button { Template=Plain,Content="›",FontSize=20,Foreground=Brushes.White,Padding=new Thickness(8,5,10,5),
                Cursor=System.Windows.Input.Cursors.Hand,ToolTip="收起提醒" };
            AutomationProperties.SetName(fold,"收起提醒");
            fold.Click+=(s,e)=>{ collapsedByUser=true;UpdateCard(); };
            var row=new StackPanel { Orientation=Orientation.Horizontal };
            row.Children.Add(view);
            row.Children.Add(fold);
            card=new Border { Child=row,HorizontalAlignment=HorizontalAlignment.Right,
                CornerRadius=new CornerRadius(14,0,0,14),
                Background=new SolidColorBrush(Color.FromArgb(242,21,37,61)),BorderBrush=new SolidColorBrush(Color.FromArgb(65,255,255,255)),
                BorderThickness=new Thickness(1),Margin=new Thickness(0,4,0,4) };
            card.MouseEnter+=(s,e)=>{ hovered=true;UpdateCard(); };
            card.MouseLeave+=(s,e)=>{ hovered=collapsedByUser=false;UpdateCard(); };
            stack.Children.Add(card);
            if(!SystemParameters.ClientAreaAnimation || folded) return;
            var slide=new TranslateTransform();
            card.RenderTransform=slide;
            slide.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(60,0,TimeSpan.FromMilliseconds(240)){
                EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut },FillBehavior=FillBehavior.Stop });
        }

        private void UpdateCard()
        {
            bool compact=collapsedByUser || (folded && !hovered);
            var visibility=compact ? Visibility.Collapsed : Visibility.Visible;
            if(label.Visibility!=visibility) label.Visibility=fold.Visibility=visibility;
            string text=failed ? "未能打开，点击重试" : Notice.Schedule!=null ? Notice.Title : "有新消息，点击查看";
            if(summary.Text!=text) summary.Text=text;
        }

        private void RemoveCard()
        {
            if(card==null) return;
            ((Panel)card.Parent).Children.Remove(card);
            card=null;
            label=null;
            summary=null;
            largeIcon=null;
            fold=null;
            hovered=collapsedByUser=false;
        }

        internal void Hide()
        {
            Merge(null);
            RemoveCard();
            AttachBar(null);
            AttachBadge(null);
            foldAt=null;
        }
    }
}
