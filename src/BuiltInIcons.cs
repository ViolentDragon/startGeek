using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Qige
{
    internal sealed class BuiltInIcon
    {
        public readonly string Name;
        public readonly BitmapSource Image;
        public readonly string Png;

        public static readonly BuiltInIcon[] All = {
            new BuiltInIcon("终端", "#358B9C", "#12546F", "M5.5,7 L11,12 5.5,17 M12.5,17 H18.5"),
            new BuiltInIcon("代码", "#567BDD", "#3845A2", "M8,8 L4.7,12 8,16 M16,8 L19.3,12 16,16 M13.8,6.1 L10.2,17.9"),
            new BuiltInIcon("浏览器", "#208EB2", "#204FB0", "M19.4,12 A7.4,7.4 0 1 1 4.6,12 A7.4,7.4 0 1 1 19.4,12 Z M14.9,8.6 L13.3,13.2 9.1,15.4 10.7,10.8 Z"),
            new BuiltInIcon("文件夹", "#D8933D", "#A5552D", "M4.5,8 Q4.5,6.5 6,6.5 H9.6 L11.6,8.5 H17.8 Q19.5,8.5 19.5,10 V16.1 Q19.5,17.5 18,17.5 H6 Q4.5,17.5 4.5,16 Z M5,10.5 H19"),
            new BuiltInIcon("笔记", "#A878D2", "#69449F", "M8.2,4.8 H16.8 Q18,4.8 18,6 V18 Q18,19.2 16.8,19.2 H8.2 Q7,19.2 7,18 V6 Q7,4.8 8.2,4.8 Z M5.4,8 H8.5 M5.4,12 H8.5 M5.4,16 H8.5 M11,9 H15 M11,12.5 H15"),
            new BuiltInIcon("绘图", "#DB7E76", "#AE456E", "M8.8,14.3 L15.9,6.2 Q17.2,4.7 18.5,5.8 Q19.7,6.9 18.4,8.3 L11.2,16 Z M9.6,15 C7.2,13.2 6,15 5.9,16.7 Q5.8,18 4.9,18.8 C8.8,19.7 11.2,18.1 10.7,16.3"),
            new BuiltInIcon("相机", "#6193AA", "#386276", "M5,8 H8.3 L9.7,6 H14.3 L15.7,8 H19 Q19.7,8 19.7,9 V17 Q19.7,18 18.7,18 H5.3 Q4.3,18 4.3,17 V9 Q4.3,8 5,8 Z M15.2,12.9 A3.2,3.2 0 1 1 8.8,12.9 A3.2,3.2 0 1 1 15.2,12.9 Z"),
            new BuiltInIcon("音乐", "#C96BB0", "#89348A", "M9.5,16.5 V7.5 L17.5,5.6 V14.8 M9.5,9.6 L17.5,7.7 M9.5,16.5 C9.5,19 4.8,20 4.8,17.3 C4.8,15 9.5,14 9.5,16.5 Z M17.5,14.8 C17.5,17.1 13,18.3 13,15.7 C13,13.4 17.5,12.3 17.5,14.8 Z"),
            new BuiltInIcon("视频", "#DD7658", "#B64545", "M6.1,6 H17.9 Q19,6 19,7.2 V16.8 Q19,18 17.9,18 H6.1 Q5,18 5,16.8 V7.2 Q5,6 6.1,6 Z M10.3,9 L15,12 10.3,15 Z"),
            new BuiltInIcon("聊天", "#36A58B", "#21746E", "M18.9,11.5 C18.9,15.5 15.6,17.8 11.9,17.8 Q10.7,17.8 9.4,17.4 L5.7,19 6.5,15.8 C2.4,11.5 5.7,5.5 12.1,5.5 C16.1,5.5 18.9,7.9 18.9,11.5 Z M8.7,11.5 H9 M11.8,11.5 H12.1 M14.9,11.5 H15.2"),
            new BuiltInIcon("游戏", "#827BDE", "#5143A0", "M8.6,7.5 Q6.2,7.4 5.5,10.2 L4.1,15.5 C3.5,18.7 5.9,19.2 8.7,15.5 H15.3 C18.1,19.2 20.5,18.7 19.9,15.5 L18.5,10.2 Q17.8,7.4 15.4,7.5 Z M7.1,11.7 H10.7 M8.9,9.9 V13.5 M14.8,12.1 H15 M16.7,10.3 H16.9"),
            new BuiltInIcon("工具", "#71927D", "#3F625D", "M17.8,5.5 A4.6,4.6 0 0 0 11.9,11.4 L5.5,17.8 Q4.7,18.7 5.7,19.5 Q6.6,20.2 7.5,19.3 L13.8,13 A4.6,4.6 0 0 0 19.1,7.5 L16.2,10.3 13.9,8 Z")
        };

        private BuiltInIcon(string name, string top, string bottom, string path)
        {
            Name = name;
            var tile = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top),
                (Color)ColorConverter.ConvertFromString(bottom), 65);
            var ink = new Pen(Brushes.White, 1.45) { StartLineCap=PenLineCap.Round,
                EndLineCap=PenLineCap.Round, LineJoin=PenLineJoin.Round };
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.PushTransform(new ScaleTransform(4, 4));
                drawing.DrawRoundedRectangle(tile, null, new Rect(0.5, 0.5, 23, 23), 5.4, 5.4);
                drawing.DrawGeometry(null, ink, Geometry.Parse(path));
                drawing.Pop();
            }
            var bitmap = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            Image = bitmap;
            Png = CustomIcons.Encode(bitmap);
        }
    }
}
