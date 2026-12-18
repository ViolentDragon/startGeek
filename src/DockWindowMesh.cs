using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Drawing=System.Drawing;
using Imaging=System.Drawing.Imaging;

namespace Qige
{
    // One texture per transition. The mesh shares both vertices at each seam,
    // so a curved edge does not break into a staircase of rectangular strips.
    internal sealed class DockWindowMesh
    {
        private const int Rows=96;
        private readonly MeshGeometry3D mesh=new MeshGeometry3D();
        internal readonly Viewport3DVisual View=new Viewport3DVisual();
        private readonly OrthographicCamera camera=new OrthographicCamera();

        internal DockWindowMesh(BitmapSource source)
        {
            var uv=new PointCollection();
            var triangles=new Int32Collection();
            for (int row=0;row<=Rows;row++)
            {
                double v=(double)row/Rows;
                uv.Add(new Point(0,v));
                uv.Add(new Point(1,v));
                if (row==0) continue;
                int first=2*(row-1);
                triangles.Add(first); triangles.Add(first+2); triangles.Add(first+1);
                triangles.Add(first+1); triangles.Add(first+2); triangles.Add(first+3);
            }
            uv.Freeze();
            triangles.Freeze();
            mesh.TextureCoordinates=uv;
            mesh.TriangleIndices=triangles;
            var material=new DiffuseMaterial(new ImageBrush(source) { Stretch=Stretch.Fill });
            material.Freeze();
            View.Children.Add(new ModelVisual3D { Content=new AmbientLight(Colors.White) });
            View.Children.Add(new ModelVisual3D { Content=new GeometryModel3D(mesh,material) });
            View.Camera=camera;
        }

        internal void Resize(Rect surface,Matrix fromDevice,Rect window,Rect slot,bool resize)
        {
            View.Viewport=new Rect(new Point(),fromDevice.Transform(new Point(surface.Width,surface.Height)));
            camera.Position=new Point3D(surface.Width/2,-surface.Height/2,10);
            camera.LookDirection=new Vector3D(0,0,-1);
            camera.Width=surface.Width;
            if (resize) return;
            // Fade the travelling texture into the actual frame. The target
            // remains readable where the two surfaces meet.
            bool down=slot.Top+slot.Height/2>=window.Top+window.Height/2;
            double edge=down ? window.Bottom : window.Top;
            double direction=down ? 1 : -1;
            double span=Math.Min(160,window.Height*0.38);
            var mask=new LinearGradientBrush {
                MappingMode=BrushMappingMode.Absolute,
                StartPoint=fromDevice.Transform(new Point(0,edge-direction*span)),
                EndPoint=fromDevice.Transform(new Point(0,edge+direction*span*0.25))
            };
            mask.GradientStops.Add(new GradientStop(Colors.Transparent,0));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(60,255,255,255),0.68));
            mask.GradientStops.Add(new GradientStop(Colors.White,1));
            mask.Freeze();
            View.OpacityMask=mask;
        }

        internal void Draw(Rect window,Rect icon,double phase,bool resize,double opacity)
        {
            var positions=new Point3DCollection(2*(Rows+1));
            for (int row=0;row<=Rows;row++)
            {
                double v=(double)row/Rows;
                Rect band=DockGenie.Frame(window,icon,phase,v,resize);
                double y=-(band.Y+band.Height*v);
                // Keep the top and bottom corners rounded even as the neck narrows.
                double radius=Math.Min(9,Math.Min(band.Width,band.Height)*0.15);
                double d=Math.Max(0,radius-Math.Min(v,1-v)*band.Height);
                double inset=radius-Math.Sqrt(Math.Max(0,radius*radius-d*d));
                positions.Add(new Point3D(band.Left+inset,y,0));
                positions.Add(new Point3D(band.Right-inset,y,0));
            }
            positions.Freeze();
            mesh.Positions=positions;
            View.Opacity=opacity;
        }

        // PrintWindow can wait for the target UI thread. Bound the number of
        // requests and drop work on contention instead of queuing old frames.
        private static readonly SemaphoreSlim slots=new SemaphoreSlim(2,2);

        internal static bool CanAnimate(IntPtr handle)
        {
            uint affinity;
            int cloaked;
            return GetWindowDisplayAffinity(handle,out affinity) && affinity==0 &&
                DwmGetWindowAttribute(handle,14,out cloaked,sizeof(int))==0 && cloaked==0;
        }

        internal static async Task<BitmapSource> ReadFrame(IntPtr handle,Size size,CancellationToken token)
        {
            int width=(int)size.Width,height=(int)size.Height;
            uint pid;
            if (width<1 || height<1 || (long)width*height>9000000 ||
                GetWindowThreadProcessId(handle,out pid)==0 || !slots.Wait(0)) return null;
            try
            {
                // A newly created window can still be painting its first frame.
                for (int attempt=0;attempt<2 && !token.IsCancellationRequested;attempt++)
                {
                    var frame=await Task.Run(()=>Capture(handle,pid,width,height,token)).ConfigureAwait(false);
                    if (frame!=null || token.IsCancellationRequested) return frame;
                    if (attempt==0) await Task.Delay(12).ConfigureAwait(false);
                }
            }
            catch (ExternalException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (OutOfMemoryException) { }
            finally { slots.Release(); }
            return null;
        }

        private static BitmapSource Capture(IntPtr handle,uint pid,int width,int height,CancellationToken token)
        {
            uint owner;
            if (token.IsCancellationRequested || !IsWindowVisible(handle) || IsIconic(handle) ||
                GetWindowThreadProcessId(handle,out owner)==0 || owner!=pid || !CanAnimate(handle)) return null;
            // Only ask this HWND for its own pixels. No desktop readback, files or cache.
            using(var buffer=new Drawing.Bitmap(width,height,Imaging.PixelFormat.Format32bppRgb))
            {
                using(var graphics=Drawing.Graphics.FromImage(buffer))
                {
                    var dc=graphics.GetHdc();
                    try { if (!PrintWindow(handle,dc,2)) return null; }
                    finally { graphics.ReleaseHdc(dc); }
                }
                if (token.IsCancellationRequested || !CanAnimate(handle) || !HasContent(buffer)) return null;
                var data=buffer.LockBits(new Drawing.Rectangle(0,0,width,height),Imaging.ImageLockMode.ReadOnly,buffer.PixelFormat);
                try
                {
                    var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,data.Scan0,data.Stride*height,data.Stride);
                    image.Freeze();
                    return CropFrame(handle,image);
                }
                finally { buffer.UnlockBits(data); }
            }
        }

        private static BitmapSource CropFrame(IntPtr handle,BitmapSource image)
        {
            Edges window,frame;
            if (!GetWindowRect(handle,out window) ||
                DwmGetFrame(handle,9,out frame,Marshal.SizeOf(typeof(Edges)))!=0) return image;
            int x=frame.Left-window.Left,y=frame.Top-window.Top;
            int w=frame.Right-frame.Left,h=frame.Bottom-frame.Top;
            if (x<0 || y<0 || w<=0 || h<=0 || x+w>image.PixelWidth || y+h>image.PixelHeight ||
                (w==image.PixelWidth && h==image.PixelHeight)) return image;
            var cropped=new CroppedBitmap(image,new Int32Rect(x,y,w,h));
            cropped.Freeze();
            return cropped;
        }

        private static bool HasContent(Drawing.Bitmap bitmap)
        {
            var first=bitmap.GetPixel(bitmap.Width/2,bitmap.Height/2);
            for (int y=1;y<12;y++)
                for (int x=1;x<8;x++)
                    if (bitmap.GetPixel(bitmap.Width*x/8,bitmap.Height*y/12)!=first) return true;
            return false;
        }

        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
        [StructLayout(LayoutKind.Sequential)] private struct Edges { internal int Left,Top,Right,Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle,out Edges edges);
        [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")] private static extern int DwmGetFrame(IntPtr handle,int key,out Edges edges,int size);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window,out uint affinity);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    }
}
