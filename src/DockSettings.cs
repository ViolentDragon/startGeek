using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Qige
{
    public enum DockMaterial { Glass, Solid, Clear }
    public enum DockAlignment { Center, Left, Right }
    public enum DockHoverStyle { Wave, Fan, Lens, Magnet, Ink, Spotlight, Spring, Bookmark, Orbit, Cards }

    [DataContract]
    public sealed class DockSettings
    {
        [DataMember(EmitDefaultValue=false)] public int Scale { get; set; }
        [DataMember] public DockMaterial Material { get; set; }
        [DataMember(EmitDefaultValue=false)] public DockAlignment Alignment { get; set; }
        [DataMember(EmitDefaultValue=false)] public int BottomOffset { get; set; }
        [DataMember(EmitDefaultValue=false)] public string Monitor { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableMagnification { get; set; }
        [DataMember(EmitDefaultValue=false)] public DockHoverStyle HoverStyle { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool ShowReflection { get; set; }
        [DataMember(EmitDefaultValue=false)] public int ReflectionOpacity { get; set; }
        [DataMember(EmitDefaultValue=false)] public int ReflectionLength { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool HideQuickSettings { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool HideSystemTray { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool HideOpenApps { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableGenie { get; set; }
        [DataMember(EmitDefaultValue=false)] public int AnimationDuration { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableOpenAnimation { get; set; }

        internal const int DefaultDuration=400, MinDuration=50, MaxDuration=2000;
        internal const int DefaultReflectionOpacity=50, DefaultReflectionLength=24;
        internal const int MinReflectionOpacity=10, MaxReflectionOpacity=80;
        internal const int MinReflectionLength=10, MaxReflectionLength=30;
        internal static int ClampDuration(int value) { return Math.Max(MinDuration,Math.Min(MaxDuration,value)); }

        public DockSettings() { Material=DockMaterial.Clear; }

        internal DockSettings Normalized()
        {
            if(SettingsEngine.NormalizeDock!=null)
            {
                var state=new SettingsEngine.Dock { Scale=Scale,Material=(int)Material,Alignment=(int)Alignment,
                    Offset=BottomOffset,Opacity=ReflectionOpacity,Length=ReflectionLength,Hover=(int)HoverStyle,Duration=AnimationDuration };
                SettingsEngine.NormalizeDock(ref state);
                var result=(DockSettings)MemberwiseClone();
                result.Monitor=Monitor ?? "";
                result.Scale=state.Scale;
                result.Material=(DockMaterial)state.Material;
                result.Alignment=(DockAlignment)state.Alignment;
                result.BottomOffset=state.Offset;
                result.ReflectionOpacity=state.Opacity;
                result.ReflectionLength=state.Length;
                result.HoverStyle=(DockHoverStyle)state.Hover;
                result.AnimationDuration=state.Duration;
                return result;
            }
            return new DockSettings {
                Scale=Scale == 0 ? 100 : Math.Max(65,Math.Min(135,Scale)),
                Material=Enum.IsDefined(typeof(DockMaterial),Material) ? Material : DockMaterial.Clear,
                Alignment=Enum.IsDefined(typeof(DockAlignment),Alignment) ? Alignment : DockAlignment.Center,
                BottomOffset=Math.Max(0,Math.Min(80,BottomOffset)), Monitor=Monitor ?? "",
                ShowReflection=ShowReflection,
                ReflectionOpacity=ReflectionOpacity==0 ? DefaultReflectionOpacity :
                    Math.Max(MinReflectionOpacity,Math.Min(MaxReflectionOpacity,ReflectionOpacity)),
                ReflectionLength=ReflectionLength==0 ? DefaultReflectionLength :
                    Math.Max(MinReflectionLength,Math.Min(MaxReflectionLength,ReflectionLength)),
                HoverStyle=Enum.IsDefined(typeof(DockHoverStyle),HoverStyle) ? HoverStyle : DockHoverStyle.Wave,
                DisableMagnification=DisableMagnification, HideQuickSettings=HideQuickSettings, HideSystemTray=HideSystemTray,
                HideOpenApps=HideOpenApps,
                DisableGenie=DisableGenie, AnimationDuration=AnimationDuration==0 ? DefaultDuration : ClampDuration(AnimationDuration),
                DisableOpenAnimation=DisableOpenAnimation
            };
        }

        internal bool Matches(DockSettings other)
        {
            return Scale == other.Scale && Material == other.Material && Alignment == other.Alignment &&
                BottomOffset == other.BottomOffset && HoverStyle==other.HoverStyle &&
                ShowReflection == other.ShowReflection && ReflectionOpacity == other.ReflectionOpacity &&
                ReflectionLength == other.ReflectionLength &&
                String.Equals(Monitor,other.Monitor,StringComparison.OrdinalIgnoreCase) &&
                DisableMagnification == other.DisableMagnification && HideQuickSettings == other.HideQuickSettings &&
                HideSystemTray == other.HideSystemTray && HideOpenApps == other.HideOpenApps &&
                DisableGenie == other.DisableGenie && AnimationDuration == other.AnimationDuration &&
                DisableOpenAnimation == other.DisableOpenAnimation;
        }
    }

    internal static class DockItemOrder
    {
        private static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;

        // Reorder the displayed pins without moving temporarily unavailable entries.
        internal static List<string> ReorderPins(List<string> pins,List<string> visible)
        {
            if (pins==null) return null;
            var fixedPaths=new HashSet<string>(pins,Paths);
            var pending=new Queue<string>(visible.Where(fixedPaths.Contains).Distinct(Paths));
            var moving=new HashSet<string>(pending,Paths);
            var result=new List<string>(pins.Count);
            foreach (string path in pins)
            {
                if(String.IsNullOrWhiteSpace(path) || !fixedPaths.Remove(path)) continue;
                result.Add(moving.Contains(path) ? pending.Dequeue() : path);
            }
            return result;
        }
    }

    internal sealed class DockSettingsEditor
    {
        private readonly CheckBox show, magnify, quickSettings, systemTray, openApps;
        private readonly CheckBox genie, openAnimation;
        private readonly Slider duration;
        private readonly TextBox durationText;
        private readonly ComboBox monitor,hoverStyle;
        private DockHoverSample hoverSample;
        private readonly ListBox material, alignment;
        private readonly Slider scale, offset;
        private readonly CheckBox reflection;
        private readonly Slider reflectionOpacity, reflectionLength;
        private readonly HashSet<Grid> previewIcons=new HashSet<Grid>();
        private readonly ListBox pinned;
        private readonly DockPinBoard board;
        private readonly Border previewPlate;
        private readonly StackPanel previewControls;
        private readonly Viewbox trayPreview;
        private readonly Image quickPreview,openAppsPreview;
        private readonly Brush previewBorder;
        private readonly TextBlock empty;
        private readonly List<string> paths;
        private readonly List<string> original;
        private bool loading;

        internal event Action Changed;
        internal event Action AnimationsChanged;

        internal bool Visible { get { return show.IsChecked == true; } }
        internal List<string> Pins { get { return new List<string>(paths); } }
        internal bool PinsChanged { get { return !paths.SequenceEqual(original,StringComparer.OrdinalIgnoreCase); } }

        internal DockSettings Settings
        {
            get
            {
                return new DockSettings {
                    Scale=(int)scale.Value, Material=(DockMaterial)material.SelectedIndex,
                    Alignment=(DockAlignment)alignment.SelectedIndex, BottomOffset=(int)offset.Value,
                    Monitor=monitor.SelectedValue as string, DisableMagnification=magnify.IsChecked!=true,
                    HoverStyle=(DockHoverStyle)hoverStyle.SelectedIndex,
                    ShowReflection=reflection.IsChecked==true, ReflectionOpacity=(int)reflectionOpacity.Value,
                    ReflectionLength=(int)reflectionLength.Value,
                    HideQuickSettings=quickSettings.IsChecked!=true,
                    HideSystemTray=systemTray.IsChecked!=true,
                    HideOpenApps=openApps.IsChecked!=true,
                    DisableGenie=genie.IsChecked!=true,
                    AnimationDuration=ReadDuration(), DisableOpenAnimation=openAnimation.IsChecked!=true
                }.Normalized();
            }
        }

        internal DockSettingsEditor(Window window,Preferences preferences,IEnumerable<string> initialPins,bool deferPreview=false)
        {
            show=(CheckBox)window.FindName("ShowDock");
            quickSettings=(CheckBox)window.FindName("ShowQuickSettings");
            systemTray=(CheckBox)window.FindName("ShowSystemTray");
            openApps=(CheckBox)window.FindName("DockOpenApps");
            magnify=(CheckBox)window.FindName("DockMagnify");
            hoverStyle=(ComboBox)window.FindName("DockHoverStyle");
            hoverStyle.ItemsSource=new[]{"平滑波浪","扇形展开","磨砂透镜","磁吸跟随","墨滴相连",
                "聚光追踪","弹线落点","抽屉书签","星环环绕","层叠卡片"};
            reflection=(CheckBox)window.FindName("DockReflection");
            reflectionOpacity=(Slider)window.FindName("DockReflectionOpacity");
            reflectionLength=(Slider)window.FindName("DockReflectionLength");
            reflectionOpacity.Maximum=DockSettings.MaxReflectionOpacity;
            reflectionOpacity.Minimum=DockSettings.MinReflectionOpacity;
            reflectionLength.Maximum=DockSettings.MaxReflectionLength;
            reflectionLength.Minimum=DockSettings.MinReflectionLength;
            genie=(CheckBox)window.FindName("DockGenie");
            openAnimation=(CheckBox)window.FindName("DockOpenAnimation");
            duration=(Slider)window.FindName("DockAnimationDuration");
            durationText=(TextBox)window.FindName("DockDurationText");
            duration.Minimum=DockSettings.MinDuration;
            duration.Maximum=DockSettings.MaxDuration;
            duration.ValueChanged+=(s,e)=>durationText.Text=((int)duration.Value).ToString();
            durationText.LostKeyboardFocus+=(s,e)=>SetDuration(ReadDuration());
            durationText.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=System.Windows.Input.Key.Enter) return;
                SetDuration(ReadDuration());
                durationText.SelectAll();
                e.Handled=true;
            };
            material=(ListBox)window.FindName("DockMaterial");
            alignment=(ListBox)window.FindName("DockAlignment");
            monitor=(ComboBox)window.FindName("DockMonitor");
            scale=(Slider)window.FindName("DockScale");
            offset=(Slider)window.FindName("DockOffset");
            pinned=(ListBox)window.FindName("DockPinnedApps");
            board=new DockPinBoard(window,this,pinned);
            previewPlate=(Border)window.FindName("DockPreviewPlate");
            previewBorder=previewPlate.BorderBrush;
            previewControls=(StackPanel)window.FindName("DockPreviewControls");
            trayPreview=(Viewbox)window.FindName("DockTrayPreview");
            quickPreview=(Image)window.FindName("DockQuickPreview");
            openAppsPreview=(Image)window.FindName("DockOpenAppsPreview");
            empty=(TextBlock)window.FindName("DockEmpty");
            if(!deferPreview) PreparePreview(window);
            paths=ValidPinPaths(initialPins).ToList();
            original=new List<string>(paths);
            material.ItemsSource=new[]{"毛玻璃","实色","透明"};
            alignment.ItemsSource=new[]{"居中","靠左","靠右"};
            var displays=Forms.Screen.AllScreens;
            var choices=new List<DisplayChoice> { new DisplayChoice("", "主显示器") };
            for(int i=0;i<displays.Length;i++)
                if(!displays[i].Primary)
                    choices.Add(new DisplayChoice(displays[i].DeviceName,"显示器 "+(i+1)+" · "+displays[i].Bounds.Width+" × "+displays[i].Bounds.Height));
            var settings=(preferences.Dock ?? new DockSettings()).Normalized();
            if(!choices.Any(choice=>choice.Device==settings.Monitor) && !String.IsNullOrEmpty(settings.Monitor))
                choices.Add(new DisplayChoice(settings.Monitor,"已选显示器（未连接）"));
            monitor.ItemsSource=choices;
            show.IsChecked=!preferences.HideDock;
            quickSettings.IsChecked=!settings.HideQuickSettings;
            systemTray.IsChecked=!settings.HideSystemTray;
            openApps.IsChecked=!settings.HideOpenApps;
            LoadStyle(settings);
            LoadAnimations(settings);
            foreach(var check in new[]{ show,magnify,quickSettings,systemTray,openApps,reflection })
            {
                check.Checked+=(s,e)=>UpdatePreview();
                check.Unchecked+=(s,e)=>UpdatePreview();
            }
            foreach(var combo in new System.Windows.Controls.Primitives.Selector[]{ material,alignment,monitor,hoverStyle })
                combo.SelectionChanged+=(s,e)=>UpdatePreview();
            scale.ValueChanged+=(s,e)=>UpdatePreview();
            offset.ValueChanged+=(s,e)=>UpdatePreview();
            reflectionOpacity.ValueChanged+=(s,e)=>UpdatePreview();
            reflectionLength.ValueChanged+=(s,e)=>UpdatePreview();
            reflection.Checked+=(s,e)=>{
                if(loading || !reflection.IsVisible) return;
                var options=(Grid)window.FindName("DockReflectionOptions");
                options.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(()=>{ if(options.IsVisible) options.BringIntoView(); }));
            };
            foreach(var check in new[]{ genie,openAnimation })
            {
                check.Checked+=(s,e)=>NotifyAnimations();
                check.Unchecked+=(s,e)=>NotifyAnimations();
            }
            durationText.TextChanged+=(s,e)=>NotifyAnimations();
            ((Button)window.FindName("DockResetStyle")).Click+=(s,e)=>LoadStyle(new DockSettings().Normalized());
            ((Button)window.FindName("ResetAppearance")).Click+=(s,e)=>LoadAnimations(new DockSettings().Normalized());
        }

        private int ReadDuration()
        {
            int value;
            return Int32.TryParse(durationText.Text,out value) ? DockSettings.ClampDuration(value) : (int)duration.Value;
        }

        private void SetDuration(int value)
        {
            duration.Value=value;
            durationText.Text=value.ToString();
        }

        private void LoadStyle(DockSettings settings)
        {
            loading=true;
            try
            {
                scale.Value=settings.Scale;
                offset.Value=settings.BottomOffset;
                material.SelectedIndex=(int)settings.Material;
                alignment.SelectedIndex=(int)settings.Alignment;
                monitor.SelectedValue=settings.Monitor;
                magnify.IsChecked=!settings.DisableMagnification;
                hoverStyle.SelectedIndex=(int)settings.HoverStyle;
                reflection.IsChecked=settings.ShowReflection;
                reflectionOpacity.Value=settings.ReflectionOpacity;
                reflectionLength.Value=settings.ReflectionLength;
            }
            finally { loading=false; }
            UpdatePreview();
        }

        // Window effects live on Appearance but keep their original storage for existing installations.
        private void LoadAnimations(DockSettings settings)
        {
            loading=true;
            try
            {
                genie.IsChecked=!settings.DisableGenie;
                SetDuration(settings.AnimationDuration);
                openAnimation.IsChecked=!settings.DisableOpenAnimation;
            }
            finally { loading=false; }
            NotifyAnimations();
        }

        private void NotifyAnimations()
        {
            if(!loading && AnimationsChanged!=null) AnimationsChanged();
        }

        internal void RefreshEntries(IEnumerable<AppEntry> entries,IEnumerable<string> currentPins)
        {
            if (!PinsChanged)
            {
                paths.Clear();
                paths.AddRange(ValidPinPaths(currentPins));
                original.Clear();
                original.AddRange(paths);
            }
            var collection=entries.Where(entry=>!String.IsNullOrWhiteSpace(entry.Target) &&
                    (entry.IsShellApp || DesktopDock.IsDockFile(entry.Target)))
                .GroupBy(entry=>entry.Target,StringComparer.OrdinalIgnoreCase).Select(group=>group.First())
                .OrderBy(entry=>entry.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
            board.SetLibrary(collection);
            UpdateLists(null,false);
        }

        private static IEnumerable<string> ValidPinPaths(IEnumerable<string> pins)
        {
            return pins.Where(path=>!String.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        // Convert the gap under the pointer to a pin index, preserving hidden entries.
        internal void DropPin(string target,int gap)
        {
            var visible=pinned.Items.Cast<Row>().Select(row=>row.Entry.Target).ToList();
            if(gap<0 || gap>visible.Count) return;
            int from=visible.FindIndex(path=>StringComparer.OrdinalIgnoreCase.Equals(path,target));
            if(from<0)
            {
                Pin(target,gap==visible.Count ? paths.Count :
                    paths.FindIndex(path=>StringComparer.OrdinalIgnoreCase.Equals(path,visible[gap])));
                return;
            }
            if(gap>from) gap--;
            if(gap==from) return;
            visible.RemoveAt(from);
            visible.Insert(gap,target);
            var sorted=DockItemOrder.ReorderPins(paths,visible);
            paths.Clear();
            paths.AddRange(sorted);
            UpdateLists(target);
        }

        internal void Pin(string target,int index=int.MaxValue)
        {
            if(paths.Contains(target,StringComparer.OrdinalIgnoreCase)) return;
            paths.Insert(Math.Min(index,paths.Count),target);
            UpdateLists(target);
        }

        internal void Reorder(List<string> visible)
        {
            var sorted=DockItemOrder.ReorderPins(paths,visible);
            paths.Clear();
            paths.AddRange(sorted);
            UpdateLists(null);
        }

        internal void EditPin(string target,int direction)
        {
            var displayed=pinned.Items.Cast<Row>().Select(row=>row.Entry).ToList();
            int index=displayed.FindIndex(entry=>String.Equals(entry.Target,target,StringComparison.OrdinalIgnoreCase));
            if(index<0) return;
            int from=paths.FindIndex(path=>String.Equals(path,target,StringComparison.OrdinalIgnoreCase));
            if(direction==0)
            {
                paths.RemoveAt(from);
                UpdateLists(null);
                return;
            }
            int next=index+direction;
            if(next<0 || next>=displayed.Count) return;
            int to=paths.FindIndex(path=>String.Equals(path,displayed[next].Target,StringComparison.OrdinalIgnoreCase));
            paths.RemoveAt(from);
            paths.Insert(to,target);
            UpdateLists(target);
        }

        private void UpdateLists(string target,bool notify=true)
        {
            var rows=board.MarkPins(paths);
            pinned.ItemsSource=rows;
            empty.Visibility=rows.Count==0 ? Visibility.Visible : Visibility.Collapsed;
            var selected=rows.FirstOrDefault(row=>StringComparer.OrdinalIgnoreCase.Equals(row.Entry.Target,target));
            if(selected!=null) pinned.ScrollIntoView(selected);
            UpdatePreview(notify);
        }

        // Keep the draft live for external edits even before the Dock page is visited.
        // LoadStyle / RefreshEntries call UpdatePreview after populating the controls.
        internal void PreparePreview(Window window)
        {
            if(hoverSample!=null) return;
            hoverSample=new DockHoverSample((Canvas)window.FindName("DockHoverSample"));
            trayPreview.Child=DesktopDock.TrayArtwork();
            quickPreview.Source=DockQuickSettings.Icon();
            openAppsPreview.Source=DockRunningGrid.Icon();
            PrepareReflections((StackPanel)window.FindName("DockReflectionSample"));
        }

        private void PrepareReflections(StackPanel sample)
        {
            // Pinned items are created and recycled by the list's data template.
            var style=new Style(typeof(Grid));
            style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent,new RoutedEventHandler((s,e)=>{
                var slot=(Grid)s;
                previewIcons.Add(slot);
                ReflectPreview(slot,Settings);
            })));
            style.Setters.Add(new EventSetter(FrameworkElement.UnloadedEvent,new RoutedEventHandler((s,e)=>previewIcons.Remove((Grid)s))));
            pinned.Resources["DockPreviewIcon"]=style;

            foreach(int index in new[]{3,4,8})
                sample.Children.Add(new Image { Width=32,Height=32,Source=BuiltInIcon.All[index].Image });
            foreach(var strip in new[]{previewControls,sample})
            {
                foreach(var icon in strip.Children.Cast<FrameworkElement>().ToList())
                {
                    strip.Children.Remove(icon);
                    icon.Margin=new Thickness();
                    var slot=new Grid { Width=strip==sample ? 40 : 54,Height=strip==sample ? 48 : 54 };
                    slot.SetBinding(UIElement.VisibilityProperty,new System.Windows.Data.Binding("Visibility"){ Source=icon });
                    slot.Children.Add(icon);
                    strip.Children.Add(slot);
                    previewIcons.Add(slot);
                }
            }
        }

        private static void ReflectPreview(Grid slot,DockSettings settings)
        {
            DockReflection.Apply(slot,(FrameworkElement)slot.Children[0],settings,slot.Children.OfType<DockReflection>().FirstOrDefault());
        }

        private void UpdatePreview(bool notify=true)
        {
            if(loading) return;
            if(hoverSample==null)
            {
                if(notify && Changed!=null) Changed();
                return;
            }
            var settings=Settings;
            hoverSample.Apply(settings.HoverStyle,!settings.DisableMagnification);
            previewPlate.Opacity=Visible ? 1 : 0.72;
            previewPlate.HorizontalAlignment=settings.Alignment==DockAlignment.Left ? HorizontalAlignment.Left :
                settings.Alignment==DockAlignment.Right ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            previewPlate.Margin=new Thickness(10,0,10,8+settings.BottomOffset*0.3);
            previewPlate.Background=DesktopDock.PreviewBrush(settings.Material);
            bool clear=settings.Material==DockMaterial.Clear;
            previewPlate.BorderBrush=clear ? DesktopDock.ClearOutline : previewBorder;
            previewPlate.BorderThickness=new Thickness(clear ? DesktopDock.ClearOutlineWidth : 1);
            previewPlate.CornerRadius=new CornerRadius(clear ? 24 : 12);
            empty.Foreground=settings.Material==DockMaterial.Glass ? Brushes.DarkSlateGray : Brushes.White;
            double factor=settings.Scale/100.0;
            trayPreview.Visibility=settings.HideSystemTray ? Visibility.Collapsed : Visibility.Visible;
            quickPreview.Visibility=settings.HideQuickSettings ? Visibility.Collapsed : Visibility.Visible;
            openAppsPreview.Visibility=settings.HideOpenApps ? Visibility.Collapsed : Visibility.Visible;
            pinned.LayoutTransform=previewControls.LayoutTransform=new ScaleTransform(factor,factor);
            foreach(var slot in previewIcons) ReflectPreview(slot,settings);
            if(notify && Changed!=null) Changed();
        }

        private sealed class DisplayChoice
        {
            public string Device { get; private set; }
            public string Name { get; private set; }
            internal DisplayChoice(string device,string name) { Device=device; Name=name; }
        }
    }
}
