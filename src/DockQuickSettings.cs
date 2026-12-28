using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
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
        private readonly Button input;
        private readonly Image inputIcon;
        private readonly Func<DockInputMethod> readInput;
        private readonly DockInputList inputList;
        private readonly Border inputHost,displayGlass,soundGlass;
        private readonly ScaleTransform panelScale=new ScaleTransform();
        private DockInputMethod currentInput;
        private readonly DockPopup behavior;
        private readonly Func<System.Drawing.Point,int?,int?> display;
        private readonly SemaphoreSlim displayAccess=new SemaphoreSlim(1,1);
        private readonly Slider volume,brightness;
        private readonly TextBlock brightnessLabel;
        private int displayRequest;
        private bool syncingDisplay;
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
                dc.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,42,42));
                var track=new SolidColorBrush(Color.FromArgb(245,250,251,253));
                var knob=new SolidColorBrush(Color.FromRgb(52,52,56));
                var edge=new Pen(new SolidColorBrush(Color.FromArgb(65,35,35,45)),0.75);
                dc.DrawRoundedRectangle(track,edge,new Rect(1,5,40,12.5),6.25,6.25);
                dc.DrawEllipse(knob,null,new Point(7.25,11.25),4.6,4.6);
                dc.DrawRoundedRectangle(track,edge,new Rect(1,25,40,12.5),6.25,6.25);
                dc.DrawEllipse(knob,null,new Point(34.75,31.25),4.6,4.6);
            }
            var image=new DrawingImage(drawing);
            image.Freeze();
            return image;
        }

        internal DockQuickSettings(Button anchor,Func<Task<QuickRadio[]>> readRadios=null,
            Func<int?,bool?,IslandAudioOutput.Volume> audio=null,Func<System.Drawing.Point,int?,int?> display=null,
            Action<string> openSettings=null,Func<DockInputMethod> readInput=null,bool openBelow=false,
            Func<DockInputMethod[]> availableInputs=null)
        {
            this.anchor=anchor;
            this.readRadios=readRadios ?? QuickRadio.Read;
            this.audio=audio ?? IslandAudioOutput.MasterVolume;
            this.display=display ?? DockBrightness.Adjust;
            this.readInput=readInput ?? DockInputMethod.Read;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("DockQuickSettings.xaml"))
                card=(Border)XamlReader.Load(stream);
            ((FrameworkElement)card.Child).LayoutTransform=panelScale;
            popup=new Popup { Child=card,PlacementTarget=anchor,StaysOpen=false,AllowsTransparency=true,
                Placement=PlacementMode.Custom,CustomPopupPlacementCallback=(size,target,offset)=>new[]{
                    new CustomPopupPlacement(openBelow ? new Point(target.Width-size.Width,target.Height+6) :
                        new Point((target.Width-size.Width)/2,-size.Height-10*panelScale.ScaleY),PopupPrimaryAxis.Horizontal)
                } };
            wifi=(Button)card.FindName("Wifi");
            bluetooth=(Button)card.FindName("Bluetooth");
            input=(Button)card.FindName("InputSettings");
            inputIcon=(Image)card.FindName("InputIcon");
            inputHost=(Border)card.FindName("InputListHost");
            displayGlass=(Border)card.FindName("DisplayGlass");
            soundGlass=(Border)card.FindName("SoundGlass");
            Action<string> settings=uri=>{
                Close();
                if(openSettings!=null) openSettings(uri);
            };
            inputList=new DockInputList(choice=>{ ShowInput(choice);ExpandInputs(false); },settings,availableInputs);
            inputHost.Child=inputList.Card;
            DockInputList.BindSettings(input,()=>settings(this.readInput().Settings));
            input.Click+=(s,e)=>ExpandInputs(!inputHost.IsVisible);
            card.PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape && inputHost.IsVisible) { e.Handled=true;ExpandInputs(false); }
            };
            mute=(Button)card.FindName("Mute");
            volume=(Slider)card.FindName("Volume");
            percent=(TextBlock)card.FindName("VolumeLabel");
            notice=(TextBlock)card.FindName("Notice");
            brightness=(Slider)card.FindName("Brightness");
            brightnessLabel=(TextBlock)card.FindName("BrightnessLabel");
            behavior=new DockPopup(popup,(Border)card.FindName("WifiGlass"),(Border)card.FindName("BluetoothGlass"),
                (Border)card.FindName("InputGlass"),displayGlass,soundGlass,inputList.Card);
            ConfigureLevels("Display",brightness);
            ConfigureLevels("Sound",volume);
            ((Button)card.FindName("Dim")).Click+=(s,e)=>brightness.Value-=10;
            ((Button)card.FindName("Brighten")).Click+=(s,e)=>brightness.Value+=10;
            ((Button)card.FindName("Louder")).Click+=(s,e)=>Sound((int)volume.Value+10,false);
            brightness.ValueChanged+=(s,e)=>{
                if(!syncingDisplay && IsOpen && brightness.IsEnabled) AdjustBrightness((int)Math.Round(brightness.Value));
            };
            anchor.PreviewMouseDown+=(s,e)=>{
                // Popup capture can dismiss on mouse-down, before the button's mouse-up click.
                if(e.ChangedButton!=MouseButton.Left || (!dismissing && !IsOpen)) return;
                e.Handled=true;
                Close();
            };
            popup.Closed+=(s,e)=>{
                if(IsOpen) return;
                Reset();
                if((Mouse.LeftButton!=MouseButtonState.Pressed && Mouse.RightButton!=MouseButtonState.Pressed) || !anchor.IsVisible ||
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
        internal bool IsAnchor(Button button) { return button==anchor; }
        internal void ObserveOutside(IntPtr active,Point? press) { behavior.ObserveOutside(active,press); }
        internal void Close() { behavior.Close(); }

        internal void SetScale(int dockPercent)
        {
            // Let the Dock's SizeToContent pass finish before WPF repositions the
            // separate popup. Use a gentler slope so small Dock labels stay readable.
            double factor=1+(dockPercent-100)/200.0;
            Action resize=()=>panelScale.ScaleX=panelScale.ScaleY=factor;
            if(IsOpen) card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,resize);
            else resize();
        }

        private void ExpandInputs(bool expand)
        {
            if(expand)
            {
                ShowInput(readInput());
                inputList.Populate(currentInput);
            }
            inputHost.Visibility=expand ? Visibility.Visible : Visibility.Collapsed;
            displayGlass.Visibility=soundGlass.Visibility=expand ? Visibility.Collapsed : Visibility.Visible;
            if(IsOpen) card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(behavior.PositionGlass));
        }

        private void ShowInput(DockInputMethod method)
        {
            currentInput=method;
            inputIcon.Source=currentInput.Icon;
            inputIcon.Visibility=currentInput.Icon==null ? Visibility.Collapsed : Visibility.Visible;
            string label=currentInput.Name+" · 单击切换，右键设置";
            input.ToolTip=label;
            AutomationProperties.SetName(input,label);
        }

        private void ConfigureLevels(string name,Slider slider)
        {
            var header=(Button)card.FindName(name+"Header");
            var controls=(DockPanel)card.FindName(name+"Controls");
            var presets=(UniformGrid)card.FindName(name+"Levels");
            Action<bool> show=expanded=>{
                controls.Visibility=expanded ? Visibility.Collapsed : Visibility.Visible;
                presets.Visibility=expanded ? Visibility.Visible : Visibility.Collapsed;
                header.Tag=expanded ? "Levels" : null;
            };
            header.Click+=(s,e)=>show(!presets.IsVisible);
            slider.IsEnabledChanged+=(s,e)=>{
                header.IsEnabled=slider.IsEnabled;
                if(!slider.IsEnabled) show(false);
            };
            header.IsEnabled=slider.IsEnabled;
            popup.Closed+=(s,e)=>show(false);
            foreach(int level in new[]{25,50,75,100})
            {
                var choice=new Button { Content=level+"%",Margin=new Thickness(2,1,2,1),
                    Background=new SolidColorBrush(Color.FromArgb(36,255,255,255)),FontSize=13 };
                choice.Click+=(s,e)=>{
                    if(slider==volume) Sound(level,false);
                    else slider.Value=level;
                    show(false);
                };
                presets.Children.Add(choice);
            }
        }

        private async void AdjustBrightness(int? requested)
        {
            int opened=session,request=++displayRequest;
            var point=anchor.PointToScreen(new Point(anchor.ActualWidth/2,anchor.ActualHeight/2));
            var screen=new System.Drawing.Point((int)point.X,(int)point.Y);
            brightnessLabel.Text=requested.HasValue ? requested+"%" : "读取中…";
            brightnessLabel.Tag=requested.HasValue ? null : "Notice";
            if(!requested.HasValue) { brightness.IsEnabled=false;brightness.Value=0; }
            int? result=null;
            // Coalesce intermediate drag positions while a monitor command is in flight.
            await displayAccess.WaitAsync();
            try
            {
                if(request!=displayRequest) return;
                result=await Task.Run(()=>display(screen,requested));
            }
            catch(Exception ex) { System.Diagnostics.Trace.TraceWarning(ex.Message); }
            finally { displayAccess.Release(); }
            if(request!=displayRequest || opened!=session || !IsOpen) return;
            syncingDisplay=true;
            try
            {
                brightness.IsEnabled=result.HasValue;
                if(result.HasValue) brightness.Value=result.Value;
                brightnessLabel.Text=result.HasValue ? result+"%" : requested.HasValue ? "调节失败" : "此屏幕不支持亮度调节";
                brightnessLabel.Tag=result.HasValue ? null : "Notice";
            }
            finally { syncingDisplay=false; }
        }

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
            ExpandInputs(false);
            ShowRadio(wifi,"读取中…");
            ShowRadio(bluetooth,"读取中…");
            ShowInput(readInput());
            popup.IsOpen=true;
            AdjustBrightness(null);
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
                percent.Tag=null;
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
                percent.Tag="Notice";
                mute.ToolTip="没有可用的音频输出";
                if(value.HasValue || silent.HasValue) Status("无法调整音量，请检查音频输出。");
            }
            finally { updating=false; }
        }
    }
}
