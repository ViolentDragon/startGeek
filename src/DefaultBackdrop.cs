using System;
using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qige
{
    internal static class DefaultBackdrop
    {
        // Only resolve resource names from this catalog, never arbitrary paths from preferences.
        internal static readonly WallpaperChoice StarTide = new WallpaperChoice("StarTide.jpg", "星潮");
        internal static readonly WallpaperChoice[] Presets = {
            new WallpaperChoice("WallpaperLantern.jpg", "纸灯", AlignmentX.Left),
            new WallpaperChoice("WallpaperRain.png", "听雨", AlignmentX.Right),
            new WallpaperChoice("WallpaperMoon.png", "月门", AlignmentX.Left),
            new WallpaperChoice("WallpaperPlum.png", "疏梅", AlignmentX.Right),
            StarTide,
            new WallpaperChoice("WallpaperAlpine.jpg", "雪境"),
            new WallpaperChoice("WallpaperDusk.jpg", "暮湾"),
            new WallpaperChoice("WallpaperPine.jpg", "松影"),
            new WallpaperChoice("WallpaperOrbit.jpg", "远轨")
        };

        internal static WallpaperChoice Find(string id)
        {
            return Array.Find(Presets, choice => choice.Id == id);
        }

        public static BitmapSource Load() { return StarTide.Image; }
    }

    internal sealed class WallpaperChoice
    {
        public string Id { get; private set; }
        public string Name { get; private set; }
        public AlignmentX Anchor { get; private set; }
        private BitmapSource thumbnail;
        private WeakReference<BitmapSource> decoded;

        internal WallpaperChoice(string id, string name, AlignmentX anchor = AlignmentX.Center)
        {
            Id = id;
            Name = name;
            Anchor = anchor;
        }

        internal WallpaperChoice(BitmapSource custom) : this(null, "我的")
        {
            thumbnail = custom;
        }

        // The gallery is only realized on the Appearance page. Retain small thumbnails,
        // but let full-size images go once the panel and settings no longer use them.
        public BitmapSource Thumbnail { get { return thumbnail ?? (thumbnail = Read(240)); } }
        internal BitmapSource SettingsPreview()
        {
            BitmapSource bitmap;
            return decoded!=null && decoded.TryGetTarget(out bitmap) ? bitmap : Read(640);
        }
        internal BitmapSource Image
        {
            get
            {
                if (Id == null) return thumbnail;
                BitmapSource bitmap;
                if (decoded != null && decoded.TryGetTarget(out bitmap)) return bitmap;
                bool largePhoto = this != DefaultBackdrop.StarTide && Id.EndsWith(".jpg", StringComparison.Ordinal);
                bitmap = Read(largePhoto ? 2560 : 0);
                decoded = new WeakReference<BitmapSource>(bitmap);
                return bitmap;
            }
        }

        private BitmapSource Read(int width)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(Id))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                if (width > 0) image.DecodePixelWidth = width;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }
    }
}
