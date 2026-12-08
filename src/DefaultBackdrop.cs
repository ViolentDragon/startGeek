using System.Reflection;
using System.Windows.Media.Imaging;

namespace Qige
{
    internal static class DefaultBackdrop
    {
        public static BitmapSource Load()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("StarTide.jpg"))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }
    }
}
