using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace Qige
{
    internal sealed class DockGlassEdge : Image, IDisposable
    {
        internal struct EdgeSample
        {
            internal int Output, Backdrop, TangentBefore, TangentAfter, Near, Far;
            internal byte Light, Reflection, Alpha;
        }

        private Int32Rect plate;
        private int radius, padding, lastFrame;
        internal delegate int PaintPixels([In] EdgeSample[] samples,int count,[In] byte[] screen,int srcSize,
            [In,Out] byte[] pixels,int dstSize,int refract);
        internal static readonly PaintPixels Native=NativeCore.Bind<PaintPixels>("qige_paint");
        internal delegate int BuildLens(int w,int h,int radius,int padding,double scale,[Out] EdgeSample[] samples,int count);
        internal static readonly BuildLens Lens=NativeCore.Bind<BuildLens>("qige_lens");
        [StructLayout(LayoutKind.Sequential)]
        internal struct Dib
        {
            internal IntPtr Dc,Bitmap,Previous,Bits;
            internal int Width,Height;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct CaptureClip { internal int Left,Top,Right,Bottom; }
        internal delegate int CreateDib(ref Dib dib,int w,int h);
        internal delegate void ReleaseDib(ref Dib dib);
        internal delegate int ReadDib(ref Dib dib,ref CaptureClip monitor,int x,int y,int padding);
        private delegate int PaintDib([In] EdgeSample[] samples,int count,IntPtr src,int srcSize,IntPtr dst,int dstSize,int refract);
        internal static readonly CreateDib Create=NativeCore.Bind<CreateDib>("qige_dib_create");
        internal static readonly ReleaseDib Release=NativeCore.Bind<ReleaseDib>("qige_dib_release");
        internal static readonly ReadDib ReadPixels=NativeCore.Bind<ReadDib>("qige_dib_read");
        private static readonly PaintDib PaintPixelsDirect=NativeCore.Bind<PaintDib>("qige_paint");
        private EdgeSample[] samples;
        private Capture capture, pending;
        private byte[] pixels;
        private WriteableBitmap material;
        private double rasterScale;
        private bool raised;
        internal bool Raised
        {
            set { if(raised!=value) { raised=value;InvalidateVisual(); } }
        }

        internal DockGlassEdge()
        {
            Stretch=Stretch.Fill;
            IsHitTestVisible=false;
        }

        protected override Size MeasureOverride(Size availableSize) { return new Size(); }

        protected override void OnRender(DrawingContext drawing)
        {
            var bitmap=Source as BitmapSource;
            if (bitmap == null) return;
            if(raised)
            {
                // Suppress the original rounded reflection under the raised rim.
                double w=ActualWidth,h=ActualHeight;
                double cut=w<DockPlate.Shoulder+h/2 ? 0 : w-DockPlate.Shoulder;
                drawing.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude,
                    new RectangleGeometry(new Rect(RenderSize)),
                    new RectangleGeometry(new Rect(cut,0,w-cut,h/2))));
            }
            DrawReflection(drawing,bitmap);
            if(raised) drawing.Pop();
        }

        private void DrawReflection(DrawingContext drawing,BitmapSource bitmap)
        {
            double naturalWidth=bitmap.Width, width=RenderSize.Width, height=RenderSize.Height;
            double cap=Math.Min(radius*96/bitmap.DpiX,(Math.Min(width,naturalWidth)-1)/2);
            if (cap <= 0 || Math.Abs(width-naturalWidth)<0.5)
            {
                drawing.DrawImage(bitmap,new Rect(0,0,width,height));
                return;
            }
            // Widen the straight portions between the two lens-shaped ends during
            // magnification, keeping the rounded reflections at their source width.
            double stretch=(width-2*cap)/(naturalWidth-2*cap);
            drawing.PushClip(new RectangleGeometry(new Rect(cap,0,width-2*cap,height)));
            drawing.DrawImage(bitmap,new Rect(cap*(1-stretch),0,naturalWidth*stretch,height));
            drawing.Pop();
            drawing.PushClip(new RectangleGeometry(new Rect(0,0,cap,height)));
            drawing.DrawImage(bitmap,new Rect(0,0,naturalWidth,height));
            drawing.Pop();
            drawing.PushClip(new RectangleGeometry(new Rect(width-cap,0,cap,height)));
            drawing.DrawImage(bitmap,new Rect(width-naturalWidth,0,naturalWidth,height));
            drawing.Pop();
        }

        internal void SetPlate(Int32Rect bounds,int cornerRadius,double scale)
        {
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) { Dispose(); return; }
            bool sizeChanged=material == null || plate.Width != bounds.Width || plate.Height != bounds.Height ||
                radius != cornerRadius || rasterScale != scale;
            if (!sizeChanged && plate == bounds) return;
            rasterScale=scale;
            plate=bounds;
            radius=cornerRadius;
            lastFrame=unchecked(Environment.TickCount-175);
            if (!sizeChanged) { Paint(false); return; }

            ReleaseCapture();
            padding=Math.Max(6,(int)Math.Ceiling(13*scale));
            capture=new Capture(plate.Width+padding*2,plate.Height+padding*2);
            pixels=capture.Surface.Bits==IntPtr.Zero ? new byte[plate.Width*plate.Height*4] : null;
            material=new WriteableBitmap(plate.Width,plate.Height,96*scale,96*scale,PixelFormats.Pbgra32,null);
            int count=Lens==null ? -1 : Lens(plate.Width,plate.Height,radius,padding,scale,null,0);
            samples=count>=0 ? new EdgeSample[count] : null;
            if(count<0 || Lens(plate.Width,plate.Height,radius,padding,scale,samples,count)!=count)
                samples=BuildSamples(scale).ToArray();
            Paint(false);
            Source=material;
        }

        internal async void Refresh(IntPtr window)
        {
            if (capture == null || pending != null || unchecked(Environment.TickCount-lastFrame) < 150) return;
            lastFrame=Environment.TickCount;
            // Skip the capture when a foreground window covers the desktop Dock.
            if (WindowFromPoint(new ScreenPoint(plate.X+plate.Width/2,plate.Y+plate.Height/2)) != window) return;

            var screenBounds=System.Windows.Forms.Screen.FromHandle(window).Bounds;
            var bounds=plate;
            int inset=padding;
            var frame=pending=capture;
            try
            {
                // CopyFromScreen may wait for the compositor. Never queue more than
                // one frame or apply a stale result after a move, resize or close.
                bool ready=await Task.Run(()=>frame.Read(screenBounds,bounds,inset));
                if (frame==capture && plate==bounds) Paint(ready);
            }
            finally
            {
                pending=null;
                if (frame!=capture) frame.Dispose();
            }
        }

        private sealed class Capture : IDisposable
        {
            internal readonly int Width, Height;
            internal readonly byte[] Screen;
            internal Dib Surface;
            private readonly Drawing.Bitmap bitmap;
            private readonly Drawing.Graphics graphics;

            internal Capture(int width,int height)
            {
                Width=width; Height=height;
                if(Create!=null && Release!=null && ReadPixels!=null && PaintPixelsDirect!=null &&
                    Create(ref Surface,width,height)!=0) return;
                bitmap=new Drawing.Bitmap(width,height,Imaging.PixelFormat.Format32bppArgb);
                graphics=Drawing.Graphics.FromImage(bitmap);
                Screen=new byte[width*height*4];
            }

            internal bool Read(Drawing.Rectangle monitor,Int32Rect bounds,int inset)
            {
                int x=bounds.X-inset, y=bounds.Y-inset;
                if(Surface.Bits!=IntPtr.Zero)
                {
                    var clip=new CaptureClip { Left=monitor.Left,Top=monitor.Top,Right=monitor.Right,Bottom=monitor.Bottom };
                    return ReadPixels(ref Surface,ref clip,x,y,inset)!=0;
                }
                try
                {
                    graphics.Clear(Drawing.Color.Black);
                    CopyStrip(monitor,x,y,Width,inset,x,y);
                    CopyStrip(monitor,x,bounds.Y,inset,bounds.Height,x,y);
                    CopyStrip(monitor,bounds.X+bounds.Width,bounds.Y,inset,bounds.Height,x,y);
                    CopyStrip(monitor,x,bounds.Y+bounds.Height,Width,inset,x,y);
                    var locked=bitmap.LockBits(new Drawing.Rectangle(0,0,Width,Height),
                        Imaging.ImageLockMode.ReadOnly,Imaging.PixelFormat.Format32bppArgb);
                    try { Marshal.Copy(locked.Scan0,Screen,0,Screen.Length); }
                    finally { bitmap.UnlockBits(locked); }
                    return true;
                }
                catch (Win32Exception) { return false; }
                catch (ExternalException) { return false; }
            }

            private void CopyStrip(Drawing.Rectangle monitor,int left,int top,int width,int height,int originX,int originY)
            {
                var strip=Drawing.Rectangle.Intersect(monitor,new Drawing.Rectangle(left,top,width,height));
                if (strip.Width > 0 && strip.Height > 0)
                    graphics.CopyFromScreen(strip.Left,strip.Top,strip.Left-originX,strip.Top-originY,strip.Size);
            }

            public void Dispose()
            {
                if(Surface.Dc!=IntPtr.Zero) Release(ref Surface);
                if(graphics!=null) graphics.Dispose();
                if(bitmap!=null) bitmap.Dispose();
            }
        }

        private List<EdgeSample> BuildSamples(double scale)
        {
            var result=new List<EdgeSample>();
            int width=plate.Width, height=plate.Height;
            double corner=Math.Min(radius,Math.Min(width,height)/2.0);
            for (int y=0;y<height;y++)
            for (int x=0;x<width;x++)
            {
                double px=x+0.5, py=y+0.5;
                double dx=px-Math.Max(corner,Math.Min(width-corner,px));
                double dy=py-Math.Max(corner,Math.Min(height-corner,py));
                double length=Math.Sqrt(dx*dx+dy*dy);
                if (length <= 0) continue;
                double depth=corner-length;
                double coverage=Math.Min(1,depth+0.5);
                if (coverage <= 0) continue;

                double nx=dx/length, ny=dy/length, cap=Math.Abs(nx);
                double inset=Math.Max(0,depth/scale);
                double bevel=3.8+3.0*cap;
                if (inset >= bevel) continue;

                // Bend the adjacent wallpaper into the bevel along the local outward normal.
                double exterior=Math.Min(RayToSide(px,nx,width),RayToSide(py,ny,height));
                double ray=exterior+(3.5+5.5*inset/bevel)*scale;
                int sourceX=PixelAt(padding+px+ray*nx,capture.Width);
                int sourceY=PixelAt(padding+py+ray*ny,capture.Height);
                double tangentRadius=4*scale, normalRadius=2*scale;
                double ridge=Math.Exp(-Math.Pow((inset-0.65)/0.72,2));
                double glow=Math.Exp(-Math.Pow((inset-1.5)/1.4,2));
                double direction=0.68+0.32*Math.Abs(0.78*nx+0.63*ny);
                double light=Math.Min(1,(0.12+0.78*cap*cap)*ridge*direction+(0.025+0.15*cap)*glow);
                double reflection=(0.18+0.48*cap)*(1-inset/bevel)*Math.Min(1,inset/0.85);
                double reflected=reflection*coverage*(1-light);
                result.Add(new EdgeSample
                {
                    Output=(y*width+x)*4, Backdrop=(sourceY*capture.Width+sourceX)*4,
                    TangentBefore=CaptureIndex(sourceX-tangentRadius*ny,sourceY+tangentRadius*nx),
                    TangentAfter=CaptureIndex(sourceX+tangentRadius*ny,sourceY-tangentRadius*nx),
                    Near=CaptureIndex(sourceX-normalRadius*nx,sourceY-normalRadius*ny),
                    Far=CaptureIndex(sourceX+normalRadius*nx,sourceY+normalRadius*ny),
                    Light=(byte)Math.Round(light*coverage*255), Reflection=(byte)Math.Round(reflected*255),
                    Alpha=(byte)Math.Round((light*coverage+reflected)*255)
                });
            }
            return result;
        }

        private static double RayToSide(double coordinate,double normal,int extent)
        {
            if (normal > 0) return (extent-coordinate)/normal;
            return normal < 0 ? -coordinate/normal : Double.PositiveInfinity;
        }

        private static int PixelAt(double coordinate,int size)
        {
            return Math.Min(size-1,Math.Max(0,(int)Math.Floor(coordinate)));
        }

        private int CaptureIndex(double x,double y)
        {
            return (PixelAt(y,capture.Height)*capture.Width+PixelAt(x,capture.Width))*4;
        }

        private void Paint(bool refract)
        {
            if(capture.Surface.Bits!=IntPtr.Zero)
            {
                if(samples.Length==0) return;
                if(refract && !material.TryLock(new Duration(TimeSpan.Zero))) return;
                if(!refract) material.Lock();
                try
                {
                    int status=PaintPixelsDirect(samples,samples.Length,capture.Surface.Bits,capture.Width*capture.Height*4,
                        material.BackBuffer,material.BackBufferStride*plate.Height,refract?1:0);
                    if(status>0) material.AddDirtyRect(new Int32Rect(0,0,plate.Width,plate.Height));
                }
                finally { material.Unlock(); }
                return;
            }
            if(Native!=null && samples.Length>0)
            {
                var screen=capture.Screen;
                int status=Native(samples,samples.Length,screen,screen.Length,pixels,pixels.Length,refract?1:0);
                if(status>0) material.WritePixels(new Int32Rect(0,0,plate.Width,plate.Height),pixels,plate.Width*4,0);
                if(status>=0) return;
            }
            bool changed=false;
            foreach (var sample in samples)
            {
                byte alpha=refract ? sample.Alpha : sample.Light;
                for (int channel=0;channel<3;channel++)
                {
                    int white=sample.Light*(255-7*channel)/255;
                    int reflected=refract ? SampleColor(sample,channel)*sample.Reflection/255 : 0;
                    byte color=(byte)Math.Min(alpha,white+reflected);
                    changed |= pixels[sample.Output+channel]!=color;
                    pixels[sample.Output+channel]=color;
                }
                changed |= pixels[sample.Output+3]!=alpha;
                pixels[sample.Output+3]=alpha;
            }
            if (changed) material.WritePixels(new Int32Rect(0,0,plate.Width,plate.Height),pixels,plate.Width*4,0);
        }

        private int SampleColor(EdgeSample sample,int channel)
        {
            var screen=capture.Screen;
            return (2*screen[sample.Backdrop+channel]+screen[sample.TangentBefore+channel]+screen[sample.TangentAfter+channel]+
                screen[sample.Near+channel]+screen[sample.Far+channel]+3)/6;
        }

        private void ReleaseCapture()
        {
            if (capture!=null && capture!=pending) capture.Dispose();
            capture=null;
        }

        public void Dispose()
        {
            ReleaseCapture();
            Source=null;
            material=null;
            pixels=null;
            samples=null;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ScreenPoint
        {
            public int X, Y;
            internal ScreenPoint(int x,int y) { X=x; Y=y; }
        }

        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(ScreenPoint point);
    }
}
