using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace Qige
{
    internal sealed class IslandMascot : IDisposable
    {
        internal static readonly string[] Names = { "夜影黑猫", "泡泡海绵", "云朵绵羊", "巡星灰狼", "蜜桃小猫", "自定义 GIF", "罗小黑" };
        // Keep the persisted value of older GIF selections.
        internal const int GifChoice = 5;
        internal const int LuoXiaoheiChoice = 6;
        private const int MaxGifBytes = 2 * 1024 * 1024;
        private readonly ContentControl host;
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private int selected = -1, nextFrame, frameCount;
        private string gifData;
        private MemoryStream gifStream;
        private Drawing.Image gif;
        private Drawing.Bitmap frameBuffer;
        private Drawing.Graphics painter;
        private WriteableBitmap gifFrame;
        private Image animatedImage;
        private byte[] frameDelays;
        private readonly Stopwatch motion = new Stopwatch();
        private IslandPet pet;

        public IslandMascot(ContentControl host)
        {
            this.host = host;
            timer.Tick += (sender,args) =>
            {
                if (pet != null) { pet.Pose(motion.Elapsed.TotalSeconds); return; }
                try { DrawGifFrame(); }
                catch (ExternalException) { Apply(0,null); }
                catch (ArgumentException) { Apply(0,null); }
            };
            host.IsVisibleChanged += VisibilityChanged;
        }

        internal static int NormalizeChoice(int choice) { return choice>=0 && choice<Names.Length ? choice : 0; }

        public void Apply(int choice,string data)
        {
            choice = NormalizeChoice(choice);
            if (choice == selected && data == gifData) return;
            selected = choice;
            gifData = data;
            ReleaseGif();
            motion.Reset();
            pet = null;
            if (choice == GifChoice && !String.IsNullOrEmpty(data) && data.Length <= (MaxGifBytes + 2) / 3 * 4)
            {
                try
                {
                    gifStream = new MemoryStream(Convert.FromBase64String(data),false);
                    gif = ReadGif(gifStream);
                    frameCount = gif.GetFrameCount(Imaging.FrameDimension.Time);
                    try { frameDelays = gif.GetPropertyItem(0x5100).Value; }
                    catch (ArgumentException) { frameDelays = null; }
                    nextFrame = 0;
                    animatedImage = new Image { Stretch = Stretch.Uniform };
                    host.Content = animatedImage;
                    DrawGifFrame();
                    Animate();
                    return;
                }
                catch (FormatException) { ReleaseGif(); }
                catch (ArgumentException) { ReleaseGif(); }
                catch (ExternalException) { ReleaseGif(); }
                catch (OutOfMemoryException) { ReleaseGif(); }
            }
            pet = new IslandPet(choice == GifChoice ? 0 : choice);
            host.Content = new Viewbox { Child=pet, Stretch=Stretch.Uniform };
            timer.Interval = TimeSpan.FromMilliseconds(50);
            Animate();
        }

        internal static string ImportGif(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                if (stream.Length == 0 || stream.Length > MaxGifBytes)
                    throw new ArgumentException("请使用不超过 2 MB 的 GIF。");
                byte[] bytes = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int length = stream.Read(bytes,offset,bytes.Length-offset);
                    if (length == 0) throw new EndOfStreamException();
                    offset += length;
                }
                using (var buffer = new MemoryStream(bytes,false))
                using (ReadGif(buffer)) return Convert.ToBase64String(bytes);
            }
        }

        private static Drawing.Image ReadGif(Stream stream)
        {
            var image = Drawing.Image.FromStream(stream,false,true);
            if (image.RawFormat.Guid == Imaging.ImageFormat.Gif.Guid && image.Width <= 512 && image.Height <= 512 &&
                image.GetFrameCount(Imaging.FrameDimension.Time) <= 120) return image;
            image.Dispose();
            throw new ArgumentException("请选择最大 512 × 512 且不超过 120 帧的 GIF。");
        }

        private void DrawGifFrame()
        {
            if (gif == null) return;
            int frame = nextFrame;
            gif.SelectActiveFrame(Imaging.FrameDimension.Time,frame);
            if (frameBuffer == null)
            {
                double scale = Math.Min(1,144.0 / Math.Max(gif.Width,gif.Height));
                int width = (int)Math.Ceiling(gif.Width * scale), height = (int)Math.Ceiling(gif.Height * scale);
                frameBuffer=new Drawing.Bitmap(width,height,Imaging.PixelFormat.Format32bppPArgb);
                painter=Drawing.Graphics.FromImage(frameBuffer);
                painter.InterpolationMode=Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                gifFrame=new WriteableBitmap(width,height,96,96,PixelFormats.Pbgra32,null);
                animatedImage.Source=gifFrame;
            }
            var bounds=new Drawing.Rectangle(0,0,frameBuffer.Width,frameBuffer.Height);
            painter.Clear(Drawing.Color.Transparent);
            painter.DrawImage(gif,bounds);
            var bits=frameBuffer.LockBits(bounds,Imaging.ImageLockMode.ReadOnly,frameBuffer.PixelFormat);
            try
            {
                gifFrame.WritePixels(new Int32Rect(0,0,bits.Width,bits.Height),bits.Scan0,bits.Stride*bits.Height,bits.Stride);
            }
            finally { frameBuffer.UnlockBits(bits); }
            nextFrame = (nextFrame+1) % frameCount;
            int delay = frameDelays != null && frameDelays.Length >= (frame+1)*4 ? BitConverter.ToInt32(frameDelays,frame*4) : 10;
            timer.Interval = TimeSpan.FromMilliseconds(Math.Max(4,Math.Min(200,delay))*10);
        }

        private void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs args) { Animate(); }

        private void Animate()
        {
            if (host.IsVisible && (pet != null || frameCount > 1 && gif != null))
            {
                if (pet != null) motion.Start();
                timer.Start();
            }
            else { timer.Stop(); motion.Stop(); }
        }

        private void ReleaseGif()
        {
            timer.Stop();
            if (painter != null) { painter.Dispose(); painter=null; }
            if (frameBuffer != null) { frameBuffer.Dispose(); frameBuffer=null; }
            if (animatedImage != null) animatedImage.Source=null;
            gifFrame=null;
            if (gif != null) { gif.Dispose(); gif=null; }
            if (gifStream != null) { gifStream.Dispose(); gifStream=null; }
            animatedImage=null;
            frameDelays=null;
        }


        public void Dispose()
        {
            host.IsVisibleChanged -= VisibilityChanged;
            ReleaseGif();
            motion.Reset();
            pet=null;
            host.Content=null;
        }
    }
}
