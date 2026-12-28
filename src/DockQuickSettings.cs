using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;

namespace Qige
{
    internal sealed class QuickRadio
    {
        internal string Kind;
        internal Func<string> State;
        internal Func<bool,Task<bool>> Switch;

        internal static async Task<QuickRadio[]> Read()
        {
            var type=Type.GetType("Windows.Devices.Radios.Radio, Windows, ContentType=WindowsRuntime",true);
            var radios=(IEnumerable)await WinRtOperation.Call(null,type.GetMethod("GetRadiosAsync"));
            var result=new List<QuickRadio>();
            foreach(object device in radios)
            {
                string kind=type.GetProperty("Kind").GetValue(device).ToString();
                if(kind!="WiFi" && kind!="Bluetooth") continue;
                var state=type.GetProperty("State");
                result.Add(new QuickRadio {
                    Kind=kind,
                    State=()=>state.GetValue(device).ToString(),
                    Switch=async enabled=>{
                        // Windows requires the access request on the UI thread, only on an explicit toggle.
                        var access=await WinRtOperation.Call(null,type.GetMethod("RequestAccessAsync"));
                        if(access.ToString()!="Allowed") return false;
                        var next=Enum.Parse(state.PropertyType,enabled ? "On" : "Off");
                        var changed=await WinRtOperation.Call(device,type.GetMethod("SetStateAsync"),next);
                        return changed.ToString()=="Allowed";
                    }
                });
            }
            return result.ToArray();
        }
    }

    internal sealed class DockQuickSettings
    {
        private readonly Func<Task<QuickRadio[]>> readRadios;
        private readonly Func<int?,bool?,IslandAudioOutput.Volume> audio;
        private readonly DispatcherTimer refresh=new DispatcherTimer { Interval=TimeSpan.FromSeconds(2) };
        private readonly Popup popup;
        private readonly Button anchor,wifi,bluetooth,mute;
        private readonly Slider volume;
        private readonly TextBlock percent,notice;
        private readonly Border card;
        private QuickRadio[] radios;
        private bool updating,muted,dismissing;
        private int session;

        internal static ImageSource Icon()
        {
            var drawing=new DrawingGroup();
            using(var dc=drawing.Open())
            {
                var ink=new SolidColorBrush(Color.FromRgb(14,34,64));
                var background=new LinearGradientBrush(Color.FromRgb(47,76,121),Color.FromRgb(10,22,47),65);
                dc.DrawRoundedRectangle(background,null,new Rect(0,0,42,42),12,12);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(104,137,182)),null,new Rect(6,6,12,30),6,6);
                dc.DrawGeometry(Brushes.White,null,Geometry.Parse("M6,15 H18 V30 A6,6 0 0 1 6,30 Z"));
                dc.DrawGeometry(ink,null,Geometry.Parse("M8.5,25 H11 L14.5,22 V31 L11,28 H8.5 Z"));
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(129,245,208)),null,new Point(28.5,13),7.5,7.5);
                var line=new Pen(ink,1.45){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round};
                dc.DrawGeometry(null,line,Geometry.Parse("M24,11.5 Q28.5,7.8 33,11.5 M26.1,13.7 Q28.5,11.7 30.9,13.7"));
                dc.DrawEllipse(ink,null,new Point(28.5,15.9),1,1);
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(63,143,255)),null,new Point(28.5,29),7.5,7.5);
                dc.DrawGeometry(null,new Pen(Brushes.White,1.45){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},
                    Geometry.Parse("M26,26.5 L31,31.5 L28.5,33.5 V24.5 L31,26.5 L26,31.5"));
            }
            var image=new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        internal DockQuickSettings(Button anchor,Func<Task<QuickRadio[]>> readRadios=null,
            Func<int?,bool?,IslandAudioOutput.Volume> audio=null)
        {
            this.anchor=anchor;
            this.readRadios=readRadios ?? QuickRadio.Read;
            this.audio=audio ?? IslandAudioOutput.MasterVolume;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("DockQuickSettings.xaml"))
                card=(Border)XamlReader.Load(stream);
            popup=new Popup { Child=card,PlacementTarget=anchor,StaysOpen=false,AllowsTransparency=true,
                Placement=PlacementMode.Custom,CustomPopupPlacementCallback=(size,target,offset)=>new[]{
                    new CustomPopupPlacement(new Point((target.Width-size.Width)/2,-size.Height-14),PopupPrimaryAxis.Horizontal)
                } };
            wifi=(Button)card.FindName("Wifi");
            bluetooth=(Button)card.FindName("Bluetooth");
            mute=(Button)card.FindName("Mute");
            volume=(Slider)card.FindName("Volume");
            percent=(TextBlock)card.FindName("VolumeLabel");
            notice=(TextBlock)card.FindName("Notice");
            ((Button)card.FindName("Dismiss")).Click+=(s,e)=>Close();
            card.PreviewKeyDown+=(s,e)=>{ if(e.Key==Key.Escape) { e.Handled=true;Close(); } };
            anchor.Unloaded+=(s,e)=>Close();
            anchor.IsVisibleChanged+=(s,e)=>{ if(!anchor.IsVisible) Close(); };
            anchor.PreviewMouseDown+=(s,e)=>{
                // Popup capture can dismiss on mouse-down, before the button's mouse-up click.
                if(e.ChangedButton!=MouseButton.Left || (!dismissing && !refresh.IsEnabled)) return;
                e.Handled=true;
                Close();
            };
            popup.Closed+=(s,e)=>{
                if(IsOpen) return;
                Reset();
                if(Mouse.LeftButton!=MouseButtonState.Pressed || !anchor.IsVisible ||
                    !new Rect(anchor.RenderSize).Contains(Mouse.GetPosition(anchor))) return;
                dismissing=true;
                anchor.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>dismissing=false));
            };
            wifi.Click+=SwitchRadio;
            bluetooth.Click+=SwitchRadio;
            mute.Click+=(s,e)=>Sound(null,!muted);
            volume.ValueChanged+=(s,e)=>{
                if(!updating && IsOpen && volume.IsEnabled) Sound((int)Math.Round(volume.Value),muted && volume.Value>0 ? (bool?)false : null);
            };
            refresh.Tick+=(s,e)=>{
                if(!volume.IsMouseCaptureWithin) Sound(null,null);
                if(radios!=null) { ShowRadio(wifi);ShowRadio(bluetooth); }
            };
        }

        internal bool IsOpen { get { return popup.IsOpen; } }
        internal void Close() { popup.IsOpen=false; }

        private void Reset()
        {
            session++;
            refresh.Stop();
            radios=null;
            ToolTipService.SetIsEnabled(anchor,true);
        }

        internal async void Toggle()
        {
            if(IsOpen) { Close();return; }
            if(dismissing || !anchor.IsVisible) return;
            int opened=++session;
            var tip=anchor.ToolTip as ToolTip;
            if(tip!=null) tip.IsOpen=false;
            ToolTipService.SetIsEnabled(anchor,false);
            Status(null);
            ShowRadio(wifi,"读取中…");
            ShowRadio(bluetooth,"读取中…");
            popup.IsOpen=true;
            Sound(null,null);
            refresh.Start();
            try
            {
                var found=await readRadios();
                if(opened!=session || !IsOpen) return;
                radios=found;
                ShowRadio(wifi);
                ShowRadio(bluetooth);
            }
            catch(Exception)
            {
                if(opened!=session || !IsOpen) return;
                ShowRadio(wifi,"暂不可用");
                ShowRadio(bluetooth,"暂不可用");
            }
        }

        private void Status(string message)
        {
            notice.Text=message;
            notice.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private QuickRadio Device(Button button)
        {
            string kind=button==wifi ? "WiFi" : "Bluetooth";
            return radios==null ? null : radios.FirstOrDefault(device=>device.Kind==kind);
        }

        private void ShowRadio(Button button,string message=null)
        {
            if(message==null && (string)button.Tag=="Busy") return;
            string state=null;
            if(message==null)
            {
                var device=Device(button);
                try { if(device!=null) state=device.State(); }
                catch(Exception) { state="Unknown"; }
                message=state=="On" ? "已开启" : state=="Off" ? "已关闭" : state==null ? "未检测到" :
                    state=="Disabled" ? "已禁用" : "暂不可用";
            }
            button.IsEnabled=state=="On" || state=="Off";
            button.Tag=state;
            ((TextBlock)card.FindName(button.Name+"State")).Text=message;
            AutomationProperties.SetName(button,(button==wifi ? "Wi-Fi" : "蓝牙")+"，"+message);
        }

        private async void SwitchRadio(object sender,RoutedEventArgs args)
        {
            var button=(Button)sender;
            var device=Device(button);
            if(device==null || !button.IsEnabled) return;
            int opened=session;
            bool enable=(string)button.Tag=="Off";
            Status(null);
            ShowRadio(button,"切换中…");
            button.Tag="Busy";
            try
            {
                if(!await device.Switch(enable) && opened==session) Status("系统未允许切换，请检查设备权限。");
            }
            catch(Exception) { if(opened==session) Status("切换失败，请稍后重试。"); }
            finally
            {
                if(opened==session) { button.Tag=null;ShowRadio(button); }
            }
        }

        private void Sound(int? value,bool? silent)
        {
            updating=true;
            try
            {
                var sound=audio(value,silent);
                volume.IsEnabled=mute.IsEnabled=true;
                volume.Value=sound.Percent;
                muted=sound.Muted;
                percent.Text=sound.Percent+"%";
                string action=muted ? "取消静音" : "静音";
                mute.ToolTip=action;
                AutomationProperties.SetName(mute,action);
                ((FrameworkElement)card.FindName("SoundWaves")).Visibility=muted ? Visibility.Collapsed : Visibility.Visible;
                ((FrameworkElement)card.FindName("Muted")).Visibility=muted ? Visibility.Visible : Visibility.Collapsed;
            }
            catch(Exception)
            {
                volume.IsEnabled=mute.IsEnabled=false;
                percent.Text="无输出";
                mute.ToolTip="没有可用的音频输出";
                if(value.HasValue || silent.HasValue) Status("无法调整音量，请检查音频输出。");
            }
            finally { updating=false; }
        }
    }
}
