using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Imaging = System.Drawing.Imaging;

namespace Qige
{
    internal sealed class IslandMascot : IDisposable
    {
        internal static readonly string[] Names = { "夜影黑猫", "泡泡海绵", "云朵绵羊", "巡星灰狼", "蜜桃小猫", "自定义 GIF" };
        internal const int GifChoice = 5;
        private const int MaxGifBytes = 2 * 1024 * 1024;
        private readonly ContentControl host;
        private readonly DispatcherTimer timer = new DispatcherTimer();
        private int selected = -1, nextFrame, frameCount;
        private string gifData;
        private MemoryStream gifStream;
        private Drawing.Image gif;
        private Image animatedImage;
        private byte[] frameDelays;
        private TranslateTransform floating;
        private ScaleTransform eyes;

        public IslandMascot(ContentControl host)
        {
            this.host = host;
            timer.Tick += (sender,args) =>
            {
                try { DrawGifFrame(); }
                catch (ExternalException) { Apply(0,null); }
                catch (ArgumentException) { Apply(0,null); }
            };
            host.IsVisibleChanged += (sender,args) => Animate();
        }

        public void Apply(int choice,string data)
        {
            choice = Math.Max(0,Math.Min(GifChoice,choice));
            if (choice == selected && data == gifData) return;
            selected = choice;
            gifData = data;
            ReleaseGif();
            StopVectorMotion();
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
            host.Content = MakeMascot(choice == GifChoice ? 0 : choice);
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
            using (var bitmap = new Drawing.Bitmap(40,40,Imaging.PixelFormat.Format32bppArgb))
            using (var graphics = Drawing.Graphics.FromImage(bitmap))
            using (var pixels = new MemoryStream())
            {
                double scale = 40.0 / Math.Max(gif.Width,gif.Height);
                int width = (int)Math.Ceiling(gif.Width * scale), height = (int)Math.Ceiling(gif.Height * scale);
                graphics.Clear(Drawing.Color.Transparent);
                graphics.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(gif,(40-width)/2,(40-height)/2,width,height);
                bitmap.Save(pixels,Imaging.ImageFormat.Png);
                pixels.Position = 0;
                animatedImage.Source = BitmapFrame.Create(pixels,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
            }
            nextFrame = (nextFrame+1) % frameCount;
            int delay = frameDelays != null && frameDelays.Length >= (frame+1)*4 ? BitConverter.ToInt32(frameDelays,frame*4) : 10;
            timer.Interval = TimeSpan.FromMilliseconds(Math.Max(4,Math.Min(200,delay))*10);
        }

        private FrameworkElement MakeMascot(int choice)
        {
            var canvas = new Canvas { Width=32, Height=32 };
            var face = new Canvas { Width=32, Height=32 };
            floating = new TranslateTransform();
            face.RenderTransform = floating;
            canvas.Children.Add(face);
            switch (choice)
            {
                case 1:
                    Shape(face,"M7,5 Q16,2 24,5 Q28,6 27,12 L27,23 Q27,28 22,28 L10,28 Q5,28 5,23 L5,10 Q5,7 7,5 Z","#F3BA58","#FFD885");
                    Oval(face,8,8,4,4,"#D38C45"); Oval(face,22,12,3,4,"#D38C45"); Oval(face,9,22,4,3,"#D38C45");
                    break;
                case 2:
                    Shape(face,"M6,23 C2,22 2,15 6,13 C4,8 10,5 13,6 C16,2 23,5 24,9 C29,9 31,15 27,18 C30,23 24,28 20,26 C16,31 9,28 6,23 Z","#EDEAFF","#B8AAE5");
                    Shape(face,"M8,17 C8,10 24,10 24,17 C24,25 8,25 8,17 Z","#BA9C85",null);
                    break;
                case 3:
                    Shape(face,"M4,13 L5,4 Q6,3 7,4 L13,9 Q17,7 21,9 L27,4 Q28,3 29,5 L28,16 Q29,25 19,29 L13,29 Q5,26 4,22 Z","#778CA8","#A8BDD8");
                    Shape(face,"M8,19 Q16,26 25,19 L22,26 L16,29 L11,26 Z","#CAD4DF",null);
                    break;
                default:
                    bool peach = choice == 4;
                    Shape(face,"M5,22 Q5,28 14,29 Q23,31 27,25 Q30,21 28,16 L27,5 Q27,3 25,4 L20,9 Q16,7 11,9 L6,4 Q4,3 4,6 L5,17 Q4,19 5,22 Z",
                        peach ? "#FFE0CD" : "#313950",peach ? "#F0A988" : "#9EAAD0");
                    Shape(face,"M7,11 L6,6 L10,10 Z M23,10 L26,6 L25,12 Z",peach ? "#ED9BA8" : "#927BA7",null);
                    if (!peach) Shape(face,"M23,24 Q28,23 29,14 Q32,15 31,20 Q31,27 25,28 Z","#596A9C",null);
                    break;
            }
            string eyeColor = choice == 0 ? "#B9F5BD" : "#273143";
            var eyeGroup = new Canvas { Width=32, Height=32 };
            eyes = new ScaleTransform(1,1,16,16);
            eyeGroup.RenderTransform = eyes;
            Oval(eyeGroup,10,14,3.5,5,eyeColor); Oval(eyeGroup,19,14,3.5,5,eyeColor);
            face.Children.Add(eyeGroup);
            Oval(face,14.5,21,3,2.5,choice == 0 ? "#F6B5C8" : "#694A57");
            Oval(face,7.5,20,3,2,"#DC9DAC"); Oval(face,22,20,3,2,"#DC9DAC");
            return new Viewbox { Child=canvas, Stretch=Stretch.Uniform };
        }

        private static void Shape(Canvas parent,string geometry,string color,string outline)
        {
            var shape = new System.Windows.Shapes.Path { Data=Geometry.Parse(geometry), Fill=Brush(color), StrokeLineJoin=PenLineJoin.Round };
            if (outline != null) { shape.Stroke=Brush(outline); shape.StrokeThickness=1; }
            parent.Children.Add(shape);
        }

        private static void Oval(Canvas parent,double x,double y,double width,double height,string color)
        {
            var element = new Ellipse { Width=width, Height=height, Fill=Brush(color) };
            Canvas.SetLeft(element,x); Canvas.SetTop(element,y);
            parent.Children.Add(element);
        }

        private static Brush Brush(string color) { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)); }

        private void Animate()
        {
            bool running = host.IsVisible && SystemParameters.ClientAreaAnimation;
            if (gif != null)
            {
                if (running && frameCount > 1) timer.Start(); else timer.Stop();
                return;
            }
            if (floating == null || eyes == null) return;
            floating.BeginAnimation(TranslateTransform.YProperty,running
                ? new DoubleAnimation(1,-1,TimeSpan.FromSeconds(1.1)) { AutoReverse=true, RepeatBehavior=RepeatBehavior.Forever } : null);
            if (!running) { eyes.BeginAnimation(ScaleTransform.ScaleYProperty,null); return; }
            var blink = new DoubleAnimationUsingKeyFrames { Duration=TimeSpan.FromSeconds(4), RepeatBehavior=RepeatBehavior.Forever };
            blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.6))));
            blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.15,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.7))));
            blink.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.85))));
            eyes.BeginAnimation(ScaleTransform.ScaleYProperty,blink);
        }

        private void ReleaseGif()
        {
            timer.Stop();
            if (gif != null) { gif.Dispose(); gif=null; }
            if (gifStream != null) { gifStream.Dispose(); gifStream=null; }
        }

        private void StopVectorMotion()
        {
            if (floating != null) floating.BeginAnimation(TranslateTransform.YProperty,null);
            if (eyes != null) eyes.BeginAnimation(ScaleTransform.ScaleYProperty,null);
            floating = null;
            eyes = null;
        }

        public void Dispose()
        {
            ReleaseGif();
            StopVectorMotion();
            host.Content=null;
        }
    }
}
