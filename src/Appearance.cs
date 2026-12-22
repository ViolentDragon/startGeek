using System;
using System.Globalization;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Qige
{
    [DataContract]
    public sealed class AppearanceSettings
    {
        // Keep the PNG in its compact form while the launcher lives in the tray.
        // The on-disk JSON still uses the original Base64 field.
        private byte[] background;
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

        internal BitmapSource Wallpaper()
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
        private readonly Border backdrop, imagePreview, accentPreview;
        private readonly ListBox fit;
        private readonly Slider opacity;
        private readonly Slider transparency;
        private readonly Button clear;
        private readonly TextBlock feedback;
        private ImageSource image;
        private bool loading;
        public AppearanceSettings Settings { get; private set; }
        internal ImageSource Wallpaper { get { return image ?? defaultWallpaper(); } }
        internal event Action Changed;

        public AppearanceEditor(Window window, AppearanceSettings loaded, Func<ImageSource> defaultWallpaper)
        {
            this.window = window;
            this.defaultWallpaper = defaultWallpaper;
            // A fixed desktop behind the panel makes changes in transparency visible.
            window.Resources["ScenicBackdrop"] = new ImageBrush(defaultWallpaper()) { Stretch = Stretch.UniformToFill };
            Find<ItemsControl>("SampleIcons").ItemsSource = Array.ConvertAll(
                new[] { 0, 2, 3, 4, 7 }, i => new { BuiltInIcon.All[i].Name, BuiltInIcon.All[i].Image });
            backdrop = Find<Border>("BackdropPreview");
            imagePreview = Find<Border>("ImagePreview");
            accentPreview = Find<Border>("AccentPreview");
            fit = Find<ListBox>("BackgroundFit");
            fit.ItemsSource = new[] { "铺满并裁切", "完整显示", "拉伸填充" };
            opacity = Find<Slider>("BackgroundOpacity");
            transparency = Find<Slider>("DesktopTransparency");
            clear = Find<Button>("ClearBackground");
            feedback = Find<TextBlock>("Feedback");
            Load(loaded);

            fit.SelectionChanged += (sender, args) => { Settings.Fit = fit.SelectedIndex; Update(); };
            opacity.ValueChanged += (sender, args) => { Settings.Opacity = (int)opacity.Value; Update(); };
            transparency.ValueChanged += (sender, args) => { Settings.DesktopTransparency = (int)transparency.Value; Update(); };
            Find<Button>("PickBackground").Click += (sender, args) => PickImage();
            clear.Click += (sender, args) =>
            {
                Settings.BackgroundPng = null;
                image = null;
                Update();
            };
            Find<Button>("PickBackgroundColor").Click += (sender, args) => PickColor(true);
            Find<Button>("PickAccentColor").Click += (sender, args) => PickColor(false);
            Find<Button>("ResetAppearance").Click += (sender, args) => { feedback.Text = ""; Load(null); };
        }

        private T Find<T>(string name) where T : class { return (T)window.FindName(name); }

        private void Load(AppearanceSettings settings)
        {
            Settings = settings == null ? AppearanceSettings.Default() : settings.Copy();
            image = Settings.Wallpaper();
            int fitIndex = Math.Max(0, Math.Min(2, Settings.Fit));
            int imageOpacity = Math.Max(0, Math.Min(100, Settings.Opacity));
            loading=true;
            try
            {
                fit.SelectedIndex = fitIndex;
                opacity.Value = imageOpacity;
                transparency.Value = Math.Max(0, Math.Min(100, Settings.DesktopTransparency));
            }
            finally { loading=false; }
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
                next.BackgroundPng = CustomIcons.Import(path, 1920);
                var bitmap = next.Wallpaper();
                if (bitmap == null) { feedback.Text = "无法读取所选图片。"; return; }
                Settings = next;
                image = bitmap;
                feedback.Text = "";
                Update();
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
            imagePreview.Background = Settings.ImageBrush(Wallpaper);
            Find<Grid>("PreviewLayers").Opacity = Settings.BackdropOpacity;
            accentPreview.BorderBrush = new SolidColorBrush(Settings.Accent);
            Find<Border>("GlassSwatch").Background = new SolidColorBrush(Settings.BaseColor);
            Find<TextBlock>("GlassHex").Text = "#" + Settings.BaseColor.ToString().Substring(3);
            Find<TextBlock>("AccentHex").Text = "#" + Settings.Accent.ToString().Substring(3);
            clear.IsEnabled = image != null;
            if(Changed!=null) Changed();
        }
    }
}
