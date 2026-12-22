using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace Qige
{
    public enum DockMaterial { Glass, Solid, Clear }
    public enum DockAlignment { Center, Left, Right }

    [DataContract]
    public sealed class DockSettings
    {
        [DataMember(EmitDefaultValue=false)] public int Scale { get; set; }
        [DataMember] public DockMaterial Material { get; set; }
        [DataMember(EmitDefaultValue=false)] public DockAlignment Alignment { get; set; }
        [DataMember(EmitDefaultValue=false)] public int BottomOffset { get; set; }
        [DataMember(EmitDefaultValue=false)] public string Monitor { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableMagnification { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool HideRunningApps { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableGenie { get; set; }
        [DataMember(EmitDefaultValue=false)] public int AnimationDuration { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableOpenAnimation { get; set; }
        [DataMember(EmitDefaultValue=false)] public bool DisableCloseAnimation { get; set; }

        internal const int DefaultDuration=400, MinDuration=50, MaxDuration=2000;
        internal static int ClampDuration(int value) { return Math.Max(MinDuration,Math.Min(MaxDuration,value)); }

        public DockSettings() { Material=DockMaterial.Clear; }

        [OnDeserializing]
        private void SetDefaultMaterial(StreamingContext context)
        {
            // Older libraries omitted the former default (glass). A missing material now means transparent.
            Material=DockMaterial.Clear;
        }

        internal DockSettings Normalized()
        {
            return new DockSettings {
                Scale=Scale == 0 ? 100 : Math.Max(65,Math.Min(135,Scale)),
                Material=Enum.IsDefined(typeof(DockMaterial),Material) ? Material : DockMaterial.Clear,
                Alignment=Enum.IsDefined(typeof(DockAlignment),Alignment) ? Alignment : DockAlignment.Center,
                BottomOffset=Math.Max(0,Math.Min(80,BottomOffset)), Monitor=Monitor ?? "",
                DisableMagnification=DisableMagnification, HideRunningApps=HideRunningApps,
                DisableGenie=DisableGenie, AnimationDuration=AnimationDuration==0 ? DefaultDuration : ClampDuration(AnimationDuration),
                DisableOpenAnimation=DisableOpenAnimation, DisableCloseAnimation=DisableCloseAnimation
            };
        }

        internal bool Matches(DockSettings other)
        {
            return Scale == other.Scale && Material == other.Material && Alignment == other.Alignment &&
                BottomOffset == other.BottomOffset && String.Equals(Monitor,other.Monitor,StringComparison.OrdinalIgnoreCase) &&
                DisableMagnification == other.DisableMagnification && HideRunningApps == other.HideRunningApps &&
                DisableGenie == other.DisableGenie && AnimationDuration == other.AnimationDuration &&
                DisableOpenAnimation == other.DisableOpenAnimation && DisableCloseAnimation == other.DisableCloseAnimation;
        }
    }

    internal static class DockItemOrder
    {
        private static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;

        // Replace only visible slots. A closed application keeps its place for the next launch.
        internal static List<string> Merge(IEnumerable<string> saved,IEnumerable<string> visible)
        {
            var pending=new Queue<string>(visible.Distinct(Paths));
            var moving=new HashSet<string>(pending,Paths);
            var result=new List<string>();
            foreach (string path in (saved ?? Enumerable.Empty<string>()).Where(p=>!String.IsNullOrWhiteSpace(p)).Distinct(Paths))
                result.Add(moving.Contains(path) ? pending.Dequeue() : path);
            result.AddRange(pending);
            return result;
        }

        internal static List<string> ReorderPins(List<string> pins,List<string> visible)
        {
            if (pins==null) return null;
            var fixedPaths=new HashSet<string>(pins,Paths);
            return Merge(pins,visible.Where(fixedPaths.Contains));
        }

        internal static List<string> Forget(List<string> order,string target)
        {
            return order==null ? null : order.Where(path=>!Paths.Equals(path,target)).ToList();
        }

        internal static List<AppEntry> Arrange(List<AppEntry> pins,List<AppEntry> running,List<string> saved)
        {
            if (saved.Count==0) return pins.Concat(running).ToList();
            // Older versions saved a mixed order. Only use its relative order
            // for running apps so it cannot split the pinned group.
            var available=running.ToDictionary(entry=>entry.Target,Paths);
            var result=new List<AppEntry>(pins);
            foreach (string path in saved)
            {
                AppEntry app;
                if (available.TryGetValue(path,out app))
                {
                    result.Add(app);
                    available.Remove(path);
                }
            }
            result.AddRange(running.Where(entry=>available.ContainsKey(entry.Target)));
            return result;
        }
    }

    internal sealed class DockSettingsEditor
    {
        private readonly CheckBox show, magnify, running;
        private readonly CheckBox genie, openAnimation, closeAnimation;
        private readonly Slider duration;
        private readonly TextBox durationText;
        private readonly ComboBox material, alignment, monitor, available;
        private readonly Slider scale, offset;
        private readonly ListBox pinned;
        private readonly Button add, remove, up, down;
        private readonly Border previewPlate;
        private readonly Brush previewBorder;
        private readonly StackPanel previewItems;
        private readonly List<string> paths;
        private readonly List<string> original;
        private List<AppEntry> collection;
        private bool loading;

        internal event Action Changed;
        internal event Action AnimationsChanged;

        internal bool Visible { get { return show.IsChecked == true; } }
        internal List<string> Pins { get { return new List<string>(paths); } }
        internal List<string> Order { get; private set; }
        internal bool PinsChanged { get { return !paths.SequenceEqual(original,StringComparer.OrdinalIgnoreCase); } }

        internal DockSettings Settings
        {
            get
            {
                return new DockSettings {
                    Scale=(int)scale.Value, Material=(DockMaterial)material.SelectedIndex,
                    Alignment=(DockAlignment)alignment.SelectedIndex, BottomOffset=(int)offset.Value,
                    Monitor=monitor.SelectedValue as string, DisableMagnification=magnify.IsChecked!=true,
                    HideRunningApps=running.IsChecked!=true, DisableGenie=genie.IsChecked!=true,
                    AnimationDuration=ReadDuration(), DisableOpenAnimation=openAnimation.IsChecked!=true,
                    DisableCloseAnimation=closeAnimation.IsChecked!=true
                }.Normalized();
            }
        }

        internal DockSettingsEditor(Window window,Preferences preferences,IEnumerable<string> initialPins)
        {
            show=(CheckBox)window.FindName("ShowDock");
            magnify=(CheckBox)window.FindName("DockMagnify");
            running=(CheckBox)window.FindName("DockRunning");
            genie=(CheckBox)window.FindName("DockGenie");
            openAnimation=(CheckBox)window.FindName("DockOpenAnimation");
            closeAnimation=(CheckBox)window.FindName("DockCloseAnimation");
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
            material=(ComboBox)window.FindName("DockMaterial");
            alignment=(ComboBox)window.FindName("DockAlignment");
            monitor=(ComboBox)window.FindName("DockMonitor");
            available=(ComboBox)window.FindName("DockAvailableApps");
            scale=(Slider)window.FindName("DockScale");
            offset=(Slider)window.FindName("DockOffset");
            pinned=(ListBox)window.FindName("DockPinnedApps");
            add=(Button)window.FindName("DockAddPin");
            remove=(Button)window.FindName("DockRemovePin");
            up=(Button)window.FindName("DockPinUp");
            down=(Button)window.FindName("DockPinDown");
            previewPlate=(Border)window.FindName("DockPreviewPlate");
            previewBorder=previewPlate.BorderBrush;
            previewItems=(StackPanel)window.FindName("DockPreviewItems");
            paths=ValidPinPaths(initialPins).ToList();
            Order=preferences.DockOrder;
            original=new List<string>(paths);
            material.ItemsSource=new[]{"毛玻璃","实色","透明（玻璃轮廓）"};
            alignment.ItemsSource=new[]{"底部居中","底部靠左","底部靠右"};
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
            LoadStyle(settings);
            LoadAnimations(settings);
            foreach(var check in new[]{ show,magnify,running })
            {
                check.Checked+=(s,e)=>UpdatePreview();
                check.Unchecked+=(s,e)=>UpdatePreview();
            }
            foreach(var combo in new[]{ material,alignment,monitor })
                combo.SelectionChanged+=(s,e)=>UpdatePreview();
            scale.ValueChanged+=(s,e)=>UpdatePreview();
            offset.ValueChanged+=(s,e)=>UpdatePreview();
            foreach(var check in new[]{ genie,openAnimation,closeAnimation })
            {
                check.Checked+=(s,e)=>NotifyAnimations();
                check.Unchecked+=(s,e)=>NotifyAnimations();
            }
            durationText.TextChanged+=(s,e)=>NotifyAnimations();
            ((Button)window.FindName("DockResetStyle")).Click+=(s,e)=>LoadStyle(new DockSettings().Normalized());
            ((Button)window.FindName("ResetAppearance")).Click+=(s,e)=>LoadAnimations(new DockSettings().Normalized());
            available.SelectionChanged+=(s,e)=>UpdateButtons();
            pinned.SelectionChanged+=(s,e)=>UpdateButtons();
            add.Click+=(s,e)=>{
                var entry=available.SelectedItem as AppEntry;
                if(entry==null) return;
                Pin(entry.Target);
            };
            remove.Click+=(s,e)=>{
                var entry=pinned.SelectedItem as AppEntry;
                if(entry==null) return;
                EditPin(entry.Target,0);
            };
            up.Click+=(s,e)=>MovePin(-1);
            down.Click+=(s,e)=>MovePin(1);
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
                running.IsChecked=!settings.HideRunningApps;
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
                closeAnimation.IsChecked=!settings.DisableCloseAnimation;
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
            collection=entries.Where(entry=>entry.IsShellApp || DesktopDock.IsDockFile(entry.Target))
                .OrderBy(entry=>entry.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
            var selected=pinned.SelectedItem as AppEntry;
            UpdateLists(selected==null ? null : selected.Target,false);
        }

        private static IEnumerable<string> ValidPinPaths(IEnumerable<string> pins)
        {
            return pins.Where(path=>!String.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private void MovePin(int direction)
        {
            var entry=pinned.SelectedItem as AppEntry;
            if(entry!=null) EditPin(entry.Target,direction);
        }

        internal void Pin(string target,int index=int.MaxValue)
        {
            if(paths.Contains(target,StringComparer.OrdinalIgnoreCase)) return;
            paths.Insert(Math.Min(index,paths.Count),target);
            UpdateLists(target);
        }

        internal void Reorder(List<string> visible)
        {
            var selected=pinned.SelectedItem as AppEntry;
            var sorted=DockItemOrder.ReorderPins(paths,visible);
            paths.Clear();
            paths.AddRange(sorted);
            Order=DockItemOrder.Merge(Order,visible);
            UpdateLists(selected==null ? null : selected.Target);
        }

        internal void EditPin(string target,int direction)
        {
            var displayed=pinned.Items.Cast<AppEntry>().ToList();
            int index=displayed.FindIndex(entry=>String.Equals(entry.Target,target,StringComparison.OrdinalIgnoreCase));
            if(index<0) return;
            int from=paths.FindIndex(path=>String.Equals(path,target,StringComparison.OrdinalIgnoreCase));
            if(direction==0)
            {
                paths.RemoveAt(from);
                Order=DockItemOrder.Forget(Order,target);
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
            var lookup=collection.ToDictionary(entry=>entry.Target,StringComparer.OrdinalIgnoreCase);
            pinned.ItemsSource=paths.Where(lookup.ContainsKey).Select(path=>lookup[path]).ToList();
            if(target!=null && lookup.ContainsKey(target)) pinned.SelectedItem=lookup[target];
            var fixedPaths=new HashSet<string>(paths,StringComparer.OrdinalIgnoreCase);
            available.ItemsSource=collection.Where(entry=>!fixedPaths.Contains(entry.Target)).ToList();
            available.SelectedIndex=available.Items.Count>0?0:-1;
            UpdateButtons();
            UpdatePreviewItems();
            UpdatePreview(notify);
        }

        private void UpdateButtons()
        {
            add.IsEnabled=available.SelectedIndex>=0;
            remove.IsEnabled=pinned.SelectedIndex>=0;
            up.IsEnabled=pinned.SelectedIndex>0;
            down.IsEnabled=pinned.SelectedIndex>=0 && pinned.SelectedIndex<pinned.Items.Count-1;
        }

        private void UpdatePreview(bool notify=true)
        {
            if(loading) return;
            var settings=Settings;
            previewPlate.Visibility=Visible ? Visibility.Visible : Visibility.Hidden;
            previewPlate.HorizontalAlignment=settings.Alignment==DockAlignment.Left ? HorizontalAlignment.Left :
                settings.Alignment==DockAlignment.Right ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            previewPlate.Margin=new Thickness(10,0,10,8+settings.BottomOffset*0.3);
            previewPlate.Background=DesktopDock.PreviewBrush(settings.Material);
            bool clear=settings.Material==DockMaterial.Clear;
            previewPlate.BorderBrush=clear ? DesktopDock.ClearOutline : previewBorder;
            previewPlate.BorderThickness=new Thickness(clear ? DesktopDock.ClearOutlineWidth : 1);
            previewPlate.CornerRadius=new CornerRadius(clear ? 24 : 12);
            if(previewItems.Children.Count==1 && previewItems.Children[0] is TextBlock)
                ((TextBlock)previewItems.Children[0]).Foreground=settings.Material==DockMaterial.Glass ? Brushes.DarkSlateGray : Brushes.White;
            double factor=settings.Scale/100.0;
            previewItems.LayoutTransform=new ScaleTransform(factor,factor);
            if(notify && Changed!=null) Changed();
        }

        private void UpdatePreviewItems()
        {
            previewItems.Children.Clear();
            var apps=pinned.Items.Cast<AppEntry>().Take(6).ToList();
            if(apps.Count==0)
            {
                previewItems.Children.Add(new TextBlock { Text="暂无固定软件",Height=24,Foreground=Brushes.White,
                    VerticalAlignment=VerticalAlignment.Center });
                return;
            }
            foreach(var entry in apps)
            {
                var row=new Row { Entry=entry };
                var slot=new Grid { Width=24,Height=24,Margin=new Thickness(4,0,4,0) };
                var fallback=new TextBlock { Text="\uE756",FontFamily=new FontFamily("Segoe MDL2 Assets"),
                    FontSize=17,Foreground=new SolidColorBrush(Color.FromRgb(129,139,164)),
                    HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
                fallback.SetBinding(UIElement.VisibilityProperty,new Binding("Placeholder") { Source=row });
                var image=new Image();
                image.SetBinding(Image.SourceProperty,new Binding("Icon") { Source=row });
                slot.Children.Add(fallback);
                slot.Children.Add(image);
                previewItems.Children.Add(slot);
            }
        }

        private sealed class DisplayChoice
        {
            public string Device { get; private set; }
            public string Name { get; private set; }
            internal DisplayChoice(string device,string name) { Device=device; Name=name; }
        }
    }
}
