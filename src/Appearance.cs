using System;
using System.Globalization;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Qige
{
    [DataContract]
    public sealed class AppearanceSettings
    {
        [DataMember(EmitDefaultValue=false)] public string BackgroundPng { get; set; }
        [DataMember(EmitDefaultValue=false)] public string BackgroundColor { get; set; }
        [DataMember(EmitDefaultValue=false)] public string AccentColor { get; set; }
        [DataMember] public int Fit { get; set; }
        [DataMember] public int Opacity { get; set; }

        public static AppearanceSettings Default() { return new AppearanceSettings { Opacity = 70 }; }
        public AppearanceSettings Copy() { return (AppearanceSettings)MemberwiseClone(); }
        public Color BaseColor { get { return ReadColor(BackgroundColor, Color.FromRgb(18, 19, 30)); } }
        public Color Accent { get { return ReadColor(AccentColor, Color.FromRgb(161, 178, 255)); } }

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
        private readonly ImageSource terrain;
        private readonly Brush defaultBackground;
        private readonly Border backdrop, imagePreview, accentPreview;
        private readonly ComboBox fit;
        private readonly Slider opacity;
        private readonly Button clear;
        private readonly TextBlock feedback;
        private ImageSource image;
        public AppearanceSettings Settings { get; private set; }

        public AppearanceEditor(Window window, AppearanceSettings loaded, ImageSource terrain, Brush defaultBackground)
        {
            this.window = window;
            this.terrain = terrain;
            this.defaultBackground = defaultBackground;
            backdrop = Find<Border>("BackdropPreview");
            imagePreview = Find<Border>("ImagePreview");
            accentPreview = Find<Border>("AccentPreview");
            fit = Find<ComboBox>("BackgroundFit");
            fit.ItemsSource = new[] { "铺满并裁切", "完整显示", "拉伸填充" };
            opacity = Find<Slider>("BackgroundOpacity");
            clear = Find<Button>("ClearBackground");
            feedback = Find<TextBlock>("Feedback");
            Load(loaded);

            fit.SelectionChanged += (sender, args) => { Settings.Fit = fit.SelectedIndex; Update(); };
            opacity.ValueChanged += (sender, args) => { Settings.Opacity = (int)opacity.Value; Update(); };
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
            image = CustomIcons.Read(Settings.BackgroundPng);
            int fitIndex = Math.Max(0, Math.Min(2, Settings.Fit));
            int imageOpacity = Math.Max(0, Math.Min(100, Settings.Opacity));
            fit.SelectedIndex = fitIndex;
            opacity.Value = imageOpacity;
            Update();
        }

        private void PickImage()
        {
            var picker = new OpenFileDialog { Title = "选择面板背景", Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp" };
            if (picker.ShowDialog(window) != true) return;
            try
            {
                string encoded = CustomIcons.Import(picker.FileName, 1920);
                var bitmap = CustomIcons.Read(encoded);
                if (bitmap == null) { feedback.Text = "无法读取所选图片。"; return; }
                Settings.BackgroundPng = encoded;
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
            bool custom = image != null || Settings.BackgroundColor != null;
            backdrop.Background = custom ? new SolidColorBrush(Settings.BaseColor) : defaultBackground;
            imagePreview.Background = custom ? Settings.ImageBrush(image) : new ImageBrush(terrain) { Stretch = Stretch.UniformToFill };
            accentPreview.BorderBrush = new SolidColorBrush(Settings.Accent);
            clear.IsEnabled = image != null;
            fit.IsEnabled = opacity.IsEnabled = image != null;
        }
    }
}
