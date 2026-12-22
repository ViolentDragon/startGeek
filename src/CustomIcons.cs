using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
namespace Qige
{
    internal static class CustomIcons
    {
        public static string Import(string file, int maximumSide = 96)
        {
            using (var stream = File.OpenRead(file))
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var frame = decoder.Frames.OrderByDescending(x => (long)x.PixelWidth * x.PixelHeight).First();
                double scale = Math.Min(1.0, (double)maximumSide / Math.Max(frame.PixelWidth, frame.PixelHeight));
                BitmapSource bitmap = scale == 1.0 ? (BitmapSource)frame :
                    new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale));
                return Encode(bitmap);
            }
        }

        public static string Encode(BitmapSource bitmap)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var encoded = new MemoryStream())
            {
                encoder.Save(encoded);
                return Convert.ToBase64String(encoded.GetBuffer(),0,(int)encoded.Length);
            }
        }
        public static BitmapSource Read(string png)
        {
            if(String.IsNullOrEmpty(png))return null;
            try { return ReadBytes(Convert.FromBase64String(png)); }
            catch(FormatException){return null;}
        }

        internal static BitmapSource ReadBytes(byte[] bytes)
        {
            try
            {
                using(var stream=new MemoryStream(bytes,false))
                {
                    var image=new BitmapImage();
                    image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();
                    image.Freeze();return image;
                }
            }
            catch(FormatException){return null;}
            catch(NotSupportedException){return null;}
            catch(ArgumentException){return null;}
            catch(IOException){return null;}
        }
    }
}
