using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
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
        private readonly Int32Rect bounds;
        private static byte[] scratch;
        private const int Side=96;
        internal delegate int AnalysePixels([In] byte[] buffer,int length,int width,int height,out Int32Rect rect);
        internal static readonly AnalysePixels Native=NativeCore.Bind<AnalysePixels>("qige_icon");
        private static readonly ConditionalWeakTable<BitmapSource,IconContrast>.CreateValueCallback analyse=Analyse;

        internal static BitmapSource Visible(BitmapSource icon)
        {
            return icon==null || cache.GetValue(icon,analyse).empty ? null : icon;
        }

        internal static bool NeedsBackdrop(BitmapSource icon)
        {
            return icon!=null && cache.GetValue(icon,analyse).light;
        }

        private static IconContrast Analyse(BitmapSource source) { return new IconContrast(source); }

        internal static Int32Rect Bounds(BitmapSource source)
        {
            // Larger artwork needs full resolution for cropping, but not for contrast.
            if(Math.Max(source.PixelWidth,source.PixelHeight)>Side) return new IconContrast(source,false).bounds;
            return cache.GetValue(source,analyse).bounds;
        }

        private IconContrast(BitmapSource source,bool reduce=true)
        {
            double scale=reduce ? (double)Side/Math.Max(source.PixelWidth,source.PixelHeight) : 1;
            if(scale<1) source=new TransformedBitmap(source,new ScaleTransform(scale,scale));
            if(source.Format!=PixelFormats.Bgra32) source=new FormatConvertedBitmap(source,PixelFormats.Bgra32,null,0);
            int w=source.PixelWidth,h=source.PixelHeight,length=checked(w*h*4);
            bool small=length<=Side*Side*4;
            var pixels=small ? Interlocked.Exchange(ref scratch,null) ?? new byte[Side*Side*4] : new byte[length];
            try
            {
                source.CopyPixels(pixels,w*4,0);
                int kind=Native==null ? -1 : Native(pixels,length,w,h,out bounds);
                if(kind<0) kind=Managed(pixels,w,h,out bounds);
                empty=kind==0;
                light=kind==2;
            }
            finally { if(small) Interlocked.CompareExchange(ref scratch,pixels,null); }
        }

        internal static int Managed(byte[] pixels,int w,int h,out Int32Rect bounds)
        {
            int left=w,top=h,right=-1,bottom=-1;
            int visible=0,contrast=0;
            for(int i=0;i<w*h*4;i+=4)
            {
                int alpha=pixels[i+3];
                if(alpha<16) continue;
                int x=(i/4)%w,y=(i/4)/w;
                left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=y;
                visible+=alpha;
                // Evaluate the visible mark against white, ignoring transparent padding.
                int luma=(54*pixels[i+2]+183*pixels[i+1]+19*pixels[i])>>8;
                if((255-luma)*alpha>=48*255) contrast+=alpha;
            }
            bounds=right<left ? Int32Rect.Empty : new Int32Rect(left,top,right-left+1,bottom-top+1);
            return visible==0 ? 0 : contrast*20L<visible ? 2 : 1;
        }
    }
}
