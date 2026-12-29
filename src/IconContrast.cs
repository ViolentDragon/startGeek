using System;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qige
{
    // Classify on the icon worker. The cache never keeps a recycled tile's bitmap alive.
    internal sealed class IconContrast
    {
        private static readonly ConditionalWeakTable<BitmapSource,IconContrast> cache=
            new ConditionalWeakTable<BitmapSource,IconContrast>();
        private readonly bool empty,light;

        internal static BitmapSource Visible(BitmapSource icon)
        {
            return icon==null || cache.GetValue(icon,Analyse).empty ? null : icon;
        }

        internal static bool NeedsBackdrop(BitmapSource icon)
        {
            return icon!=null && cache.GetValue(icon,Analyse).light;
        }

        private static IconContrast Analyse(BitmapSource source) { return new IconContrast(source); }

        private IconContrast(BitmapSource source)
        {
            double scale=96.0/Math.Max(source.PixelWidth,source.PixelHeight);
            if(scale<1) source=new TransformedBitmap(source,new ScaleTransform(scale,scale));
            if(source.Format!=PixelFormats.Bgra32) source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            int stride=source.PixelWidth*4;
            var pixels=new byte[stride*source.PixelHeight];
            source.CopyPixels(pixels,stride,0);
            int visible=0,contrast=0;
            for(int i=0;i<pixels.Length;i+=4)
            {
                int alpha=pixels[i+3];
                if(alpha<16) continue;
                visible+=alpha;
                // Evaluate the visible mark against white, ignoring transparent padding.
                int luma=(54*pixels[i+2]+183*pixels[i+1]+19*pixels[i])>>8;
                if((255-luma)*alpha>=48*255) contrast+=alpha;
            }
            empty=visible==0;
            light=!empty && contrast*20<visible;
        }
    }
}
