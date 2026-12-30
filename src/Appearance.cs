using System;
using System.Globalization;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Qige
{
    [DataContract]
    public sealed class AppearanceSettings
    {
        // Keep the PNG in its compact form while the launcher lives in the tray.
        // The on-disk JSON still uses the original Base64 field.
        private byte[] background;
        internal byte[] WallpaperBytes
        {
            get { return background; }
            set { background=value;decoded=null;unreadableBackground=null; }
        }
        private string unreadableBackground;
        private WeakReference<BitmapSource> decoded;
        [DataMember(EmitDefaultValue=false)]
        public string BackgroundPng
        {
            get { return background == null ? unreadableBackground : Convert.ToBase64String(background); }
            set
            {
                decoded = null;
                background = null;
                unreadableBackground = null;
                if (value == null) return;
                try { background = Convert.FromBase64String(value); }
                catch (FormatException) { unreadableBackground = value; }
            }
        }

        // Keep the last imported picture when switching to a preset.
        [DataMember(EmitDefaultValue=false)] public string WallpaperId { get; set; }
        // Null follows Windows. Explicit false and true select light and dark.
        [DataMember(EmitDefaultValue=false)] public bool? DarkSettings { get; set; }

        internal BitmapSource Wallpaper()
        {
            var preset = DefaultBackdrop.Find(WallpaperId);
            return preset == null ? CustomWallpaper() : preset.Image;
        }

        internal BitmapSource CustomWallpaper()
        {
            if (background == null || background.Length == 0) return null;
            BitmapSource image;
            if (decoded != null && decoded.TryGetTarget(out image)) return image;
            image = CustomIcons.ReadBytes(background);
            if (image != null) decoded = new WeakReference<BitmapSource>(image);
            return image;
        }
        [DataMember(EmitDefaultValue=false)] public string BackgroundColor { get; set; }
        [DataMember(EmitDefaultValue=false)] public string AccentColor { get; set; }
        [DataMember(EmitDefaultValue=false)] public string LabelColor { get; set; }
        [DataMember(EmitDefaultValue=false)] public int LabelSize { get; set; }
        public const int DefaultLabelSize = 14;
        public int LabelFontSize { get { return LabelSize >= 10 && LabelSize <= 20 ? LabelSize : DefaultLabelSize; } }
        internal Color? FixedLabelColor
        {
            get
            {
                var color = ReadColor(LabelColor, Colors.Transparent);
                return color.A == 0 ? (Color?)null : color;
            }
        }
        [DataMember] public int Fit { get; set; }
        [DataMember] public int Opacity { get; set; }
        [DataMember(EmitDefaultValue=false)] public int DesktopTransparency { get; set; }
        public double BackdropOpacity { get { return 1 - Math.Max(0, Math.Min(100, DesktopTransparency)) / 100.0; } }

        public static AppearanceSettings Default() { return new AppearanceSettings { Opacity = 32 }; }
        public AppearanceSettings Copy() { return (AppearanceSettings)MemberwiseClone(); }
        public Color BaseColor { get { return ReadColor(BackgroundColor, Color.FromRgb(223, 235, 250)); } }
        public Color Accent { get { return ReadColor(AccentColor, Color.FromRgb(81, 75, 158)); } }

        public Brush GlassTint()
        {
            var color = BaseColor;
            color.A = SystemParameters.HighContrast ? (byte)255 : (byte)240;
            return new SolidColorBrush(color);
        }

        public Brush ImageBrush(ImageSource image)
        {
            if (image == null) return null;
            return new ImageBrush(image)
            {
                Stretch = Fit == 1 ? Stretch.Uniform : Fit == 2 ? Stretch.Fill : Stretch.UniformToFill,
                Opacity = Math.Max(0, Math.Min(100, Opacity)) / 100.0
            };
        }

        private static Color ReadColor(string value, Color fallback)
        {
            uint rgb;
            if (value == null || value.Length != 7 || value[0] != '#' ||
                !UInt32.TryParse(value.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb)) return fallback;
            return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }
    }

    internal sealed class AppearanceEditor
    {
        private readonly Window window;
        private readonly Func<ImageSource> defaultWallpaper;
        private Border backdrop, imagePreview, accentPreview;
        private ListBox fit, theme;
        private Slider opacity;
        private Slider transparency;
        private ListBox gallery;
        private ListBox labelMode;
        private Slider labelSize;
        private LabelContrast sampleLabels;
        private TextBlock feedback;
        private ImageSource image;
        private bool loading;
        public AppearanceSettings Settings { get; private set; }
        private static readonly bool?[] ThemeChoices = { null, false, true };
        private readonly bool? initialDark;
        private readonly Func<bool> systemDark;
        private bool themeRefreshPending;
        internal bool ThemeChanged { get { return Settings.DarkSettings != initialDark; } }
        internal ImageSource Wallpaper { get { return image ?? (image=Settings.Wallpaper() ?? defaultWallpaper()); } }
        internal event Action Changed;

        public AppearanceEditor(Window window, AppearanceSettings loaded, Func<ImageSource> defaultWallpaper,
            Func<bool> systemDark = null, bool deferControls = false)
        {
            this.window = window;
            this.defaultWallpaper = defaultWallpaper;
            initialDark = loaded == null ? null : loaded.DarkSettings;
            this.systemDark = systemDark ?? SystemUsesDarkApps;
            window.SourceInitialized += (s,e) =>
            {
                var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
                source.AddHook(ThemeMessage);
                ApplyTheme(true);
            };
            if(deferControls)
            {
                Settings=loaded==null ? AppearanceSettings.Default() : loaded.Copy();
                ApplyTheme();
            }
            else BindControls(loaded);
        }

        internal void BindControls(AppearanceSettings loaded)
        {
            if(theme!=null) return;
            backdrop = Find<Border>("BackdropPreview");
            imagePreview = Find<Border>("ImagePreview");
            accentPreview = Find<Border>("AccentPreview");
            fit = Find<ListBox>("BackgroundFit");
            theme = Find<ListBox>("SettingsTheme");
            theme.ItemsSource = new[] { "跟随系统", "浅色", "暗色" };
            theme.SelectionChanged += (sender, args) =>
            {
                if (theme.SelectedIndex < 0) { theme.SelectedIndex = Array.IndexOf(ThemeChoices,Settings.DarkSettings); return; }
                Settings.DarkSettings = ThemeChoices[theme.SelectedIndex];
                ApplyTheme();
            };
            fit.ItemsSource = new[] { "铺满并裁切", "完整显示", "拉伸填充" };
            opacity = Find<Slider>("BackgroundOpacity");
            transparency = Find<Slider>("DesktopTransparency");
            gallery = Find<ListBox>("WallpaperGallery");
            labelMode = Find<ListBox>("LabelMode");
            labelMode.ItemsSource = new[] { "自动", "黑色", "白色" };
            labelSize = Find<Slider>("LabelSize");
            sampleLabels = new LabelContrast(Find<ItemsControl>("SampleIcons"), Find<Grid>("PreviewScene"));
            feedback = Find<TextBlock>("Feedback");
            Load(loaded);
            gallery.IsVisibleChanged += (sender, args) =>
            {
                if(!gallery.IsVisible || gallery.ItemsSource!=null) return;
                PrepareBackdrop();
                Find<ItemsControl>("SampleIcons").ItemsSource = Array.ConvertAll(
                    new[] { 0, 2, 3, 4, 7 }, i => new { BuiltInIcon.All[i].Name, BuiltInIcon.All[i].Image });
                FillGallery();
                imagePreview.Background=Settings.ImageBrush(Wallpaper);
                sampleLabels.Apply(Settings.FixedLabelColor);
            };

            fit.SelectionChanged += (sender, args) => { Settings.Fit = fit.SelectedIndex; Update(); };
            opacity.ValueChanged += (sender, args) => { Settings.Opacity = (int)opacity.Value; Update(); };
            transparency.ValueChanged += (sender, args) => { Settings.DesktopTransparency = (int)transparency.Value; Update(); };
            Find<Button>("PickBackground").Click += (sender, args) => PickImage();
            gallery.SelectionChanged += (sender, args) =>
            {
                if (loading) return;
                var selected = gallery.SelectedItem as WallpaperChoice;
                if (selected == null)
                {
                    if (args.RemovedItems.Count > 0) gallery.SelectedItem = args.RemovedItems[0];
                    return;
                }
                Settings.WallpaperId = selected.Id;
                image = selected.Image;
                feedback.Text = "";
                Update();
            };
            Find<Button>("PickBackgroundColor").Click += (sender, args) => PickColor(true);
            Find<Button>("PickAccentColor").Click += (sender, args) => PickColor(false);
            labelSize.ValueChanged += (s,e) =>
            {
                if (loading) return;
                Settings.LabelSize = (int)e.NewValue == AppearanceSettings.DefaultLabelSize ? 0 : (int)e.NewValue;
                Update();
            };
            labelMode.SelectionChanged += (s,e) =>
            {
                if (loading) return;
                if (labelMode.SelectedIndex < 0) { LoadLabelOptions(); return; }
                Settings.LabelColor = labelMode.SelectedIndex == 1 ? "#000000" : labelMode.SelectedIndex == 2 ? "#FFFFFF" : null;
                Update();
            };
            Find<Button>("PickLabelColor").Click += (s,e) =>
            {
                var color = Dialog.PickColor(window, Settings.FixedLabelColor ?? Colors.Black);
                if (!color.HasValue) return;
                Settings.LabelColor = color.Value.ToString().Remove(1,2);
                LoadLabelOptions();
            };
            Find<Button>("ResetLabels").Click += (s,e) =>
            {
                Settings.LabelColor = null;
                Settings.LabelSize = 0;
                LoadLabelOptions();
            };
            Find<Button>("ResetAppearance").Click += (sender, args) => { feedback.Text = ""; Load(null); };
        }

        internal void PrepareBackdrop()
        {
            if(window.Resources.Contains("ScenicBackdrop")) return;
            // Reuse the launcher wallpaper at its original resolution for the default theme.
            var star=DefaultBackdrop.StarTide;
            var useDefault=Settings.WallpaperId==star.Id ||
                (String.IsNullOrEmpty(Settings.WallpaperId) && Settings.WallpaperBytes==null);
            var brush=new ImageBrush(useDefault ? star.Image : star.SettingsPreview()) { Stretch=Stretch.UniformToFill };
            brush.Freeze();
            window.Resources["ScenicBackdrop"]=brush;
        }

        internal static bool SystemUsesDarkApps()
        {
            if(SettingsEngine.DarkApps!=null) return SettingsEngine.DarkApps()!=0;
            try
            {
                var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1);
                return value is int && (int)value == 0;
            }
            catch (System.IO.IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }

        private IntPtr ThemeMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            const int WM_SETTINGCHANGE = 0x001A, WM_THEMECHANGED = 0x031A;
            if ((message == WM_SETTINGCHANGE || message == WM_THEMECHANGED) &&
                !Settings.DarkSettings.HasValue && !themeRefreshPending)
            {
                themeRefreshPending = true;
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(() =>
                {
                    themeRefreshPending = false;
                    if (window.IsVisible && !Settings.DarkSettings.HasValue) ApplyTheme();
                }));
            }
            return IntPtr.Zero;
        }

        private void ApplyTheme(bool initializing = false)
        {
            bool dark = Settings.DarkSettings ?? systemDark();
            var palette = (ResourceDictionary)window.Resources["DarkSettingsPalette"];
            var layers = window.Resources.MergedDictionaries;
            if (layers.Contains(palette) != dark)
            {
                if (dark) layers.Add(palette);
                else layers.Remove(palette);
            }
            else if (!initializing) return;
            GlassSurface.ApplySettingsTheme(window,dark);
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        private void FillGallery()
        {
            var options = new System.Collections.Generic.List<WallpaperChoice>(DefaultBackdrop.Presets);
            var custom = Settings.CustomWallpaper();
            if (custom != null) options.Add(new WallpaperChoice(custom));
            loading = true;
            try
            {
                gallery.ItemsSource = options;
                gallery.SelectedItem = DefaultBackdrop.Find(Settings.WallpaperId) ??
                    (custom == null ? DefaultBackdrop.StarTide : options[options.Count - 1]);
            }
            finally { loading = false; }
        }

        private void Load(AppearanceSettings settings)
        {
            Settings = settings == null ? AppearanceSettings.Default() : settings.Copy();
            image = null;
            var values=new SettingsEngine.Appearance { Fit=Settings.Fit,Opacity=Settings.Opacity,
                Transparency=Settings.DesktopTransparency,Theme=Settings.DarkSettings.HasValue ? (Settings.DarkSettings.Value ? 1 : 0) : -1 };
            if(SettingsEngine.BindAppearance!=null) SettingsEngine.BindAppearance(ref values);
            else
            {
                values.Fit=Math.Max(0,Math.Min(2,values.Fit));
                values.Opacity=Math.Max(0,Math.Min(100,values.Opacity));
                values.Transparency=Math.Max(0,Math.Min(100,values.Transparency));
                values.Theme=Array.IndexOf(ThemeChoices,Settings.DarkSettings);
            }
            loading=true;
            try
            {
                fit.SelectedIndex=values.Fit;
                theme.SelectedIndex=values.Theme;
                opacity.Value=values.Opacity;
                transparency.Value=values.Transparency;
            }
            finally { loading=false; }
            if (gallery.IsVisible) FillGallery();
            LoadLabelOptions();
        }

        private void LoadLabelOptions()
        {
            loading = true;
            try
            {
                labelSize.Value = Settings.LabelFontSize;
                var color = Settings.FixedLabelColor;
                labelMode.SelectedIndex = !color.HasValue ? 0 : color == Colors.Black ? 1 : color == Colors.White ? 2 : -1;
            }
            finally { loading = false; }
            Update();
        }

        private void PickImage()
        {
            var picker = new OpenFileDialog { Title = "选择面板背景", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp" };
            if (picker.ShowDialog(window) == true) ImportImage(picker.FileName);
        }

        internal void ImportImage(string path)
        {
            try
            {
                var next = Settings.Copy();
                next.WallpaperId = null;
                next.BackgroundPng = CustomIcons.Import(path, 1920);
                if (next.CustomWallpaper() == null) { feedback.Text = "无法读取所选图片。"; return; }
                feedback.Text = "";
                Load(next);
            }
            catch (Exception error) { feedback.Text = "无法读取背景图片。 " + error.Message; }
        }

        private void PickColor(bool background)
        {
            var color = Dialog.PickColor(window, background ? Settings.BaseColor : Settings.Accent);
            if (color == null) return;
            string rgb = color.Value.ToString().Remove(1, 2);
            if (background) Settings.BackgroundColor = rgb;
            else Settings.AccentColor = rgb;
            Update();
        }

        private void Update()
        {
            if (loading) return;
            backdrop.Background = Settings.GlassTint();
            if(gallery.ItemsSource!=null) imagePreview.Background = Settings.ImageBrush(Wallpaper);
            Find<Grid>("PreviewLayers").Opacity = Settings.BackdropOpacity;
            accentPreview.BorderBrush = new SolidColorBrush(Settings.Accent);
            Find<Border>("GlassSwatch").Background = new SolidColorBrush(Settings.BaseColor);
            Find<TextBlock>("GlassHex").Text = "#" + Settings.BaseColor.ToString().Substring(3);
            Find<TextBlock>("AccentHex").Text = "#" + Settings.Accent.ToString().Substring(3);
            bool custom = labelMode.SelectedIndex < 0;
            Find<Border>("LabelSwatch").Background = new SolidColorBrush(Settings.FixedLabelColor ?? Settings.Accent);
            Find<TextBlock>("LabelHex").Text = custom ? Settings.LabelColor : "自选颜色";
            window.Resources["AppLabelSize"] = (double)Settings.LabelFontSize;
            sampleLabels.Apply(Settings.FixedLabelColor);
            if(Changed!=null) Changed();
        }
    }
}
