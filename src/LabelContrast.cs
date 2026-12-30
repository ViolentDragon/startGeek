using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace Qige
{
    // A label's position belongs to the current page, not to the saved app.
    internal sealed class LabelContrast
    {
        private readonly ItemsControl items;
        private readonly Grid backdrop;
        private readonly Window panel;
        private readonly DispatcherTimer afterPaint;
        private Brush fixedBrush;
        private bool pending;
        private bool sampling;
        private int glassRevision;
        private int[] pixels;
        private int width, height;

        internal LabelContrast(ItemsControl items, Grid backdrop, Window panel = null)
        {
            this.items = items;
            this.backdrop = backdrop;
            this.panel = panel;
            items.Loaded += (s,e) => Schedule();
            items.IsVisibleChanged += (s,e) => Schedule();
            items.SizeChanged += (s,e) => Schedule();
            items.ItemContainerGenerator.ItemsChanged += (s,e) => Schedule();
            backdrop.SizeChanged += (s,e) => { pixels = null; Schedule(); };
            if (panel == null) return;

            // Coalesce moves and wait for the transparent window to be painted.
            afterPaint = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
            afterPaint.Tick += (s,e) => { afterPaint.Stop(); if (CanSampleGlass) ReadGlass(); };
            panel.Activated += (s,e) => QueueGlass();
            panel.ContentRendered += (s,e) => QueueGlass();
            panel.IsEnabledChanged += (s,e) => QueueGlass();
            panel.LocationChanged += (s,e) => QueueGlass();
            panel.Closed += (s,e) => afterPaint.Stop();
        }

        internal void Apply(Color? color)
        {
            fixedBrush = color.HasValue ? new SolidColorBrush(color.Value) : null;
            pixels = null;
            Schedule();
        }

        private void Schedule()
        {
            if (pending || !items.IsVisible) return;
            pending = true;
            items.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                pending = false;
                if (!items.IsVisible || items.Items.Count == 0 || backdrop.ActualWidth < 1 || backdrop.ActualHeight < 1) return;
                if (fixedBrush == null && pixels == null) ReadBackdrop();
                foreach (var label in Labels())
                    label.Foreground = fixedBrush ?? At(label);
                QueueGlass();
            }));
        }

        private IEnumerable<TextBlock> Labels()
        {
            for (int i = 0; i < items.Items.Count; i++)
            {
                var container = items.ItemContainerGenerator.ContainerFromIndex(i);
                var tile = container as ListBoxItem;
                var preview = container as ContentPresenter;
                var label = tile != null && tile.Template != null ? tile.Template.FindName("AppName", tile) as TextBlock :
                    preview != null && preview.ContentTemplate != null ? preview.ContentTemplate.FindName("AppName", preview) as TextBlock : null;
                if (label != null && label.IsVisible && label.ActualWidth > 0 && label.ActualHeight > 0) yield return label;
            }
        }

        // Render just the background layers at 1/6 scale. WPF applies the exact wallpaper
        // fit, crop, transparent pixels, tint and glass gradient. Searches reuse the map.
        private void ReadBackdrop()
        {
            width = (int)Math.Ceiling(backdrop.ActualWidth / 6);
            height = (int)Math.Ceiling(backdrop.ActualHeight / 6);
            var map = new RenderTargetBitmap(width, height, 16, 16, PixelFormats.Pbgra32);
            map.Render(backdrop);
            pixels = new int[width * height];
            map.CopyPixels(pixels, width * 4, 0);
        }

        internal delegate int PickInk([In] int[] source,int count,int width,int x0,int y0,int x1,int y1,[In] double[] linear);
        internal static readonly PickInk Native=NativeCore.Bind<PickInk>("qige_ink");
        private Brush At(TextBlock label)
        {
            var p = label.TranslatePoint(new Point(), backdrop);
            int x0 = Math.Max(0,(int)(p.X / 6)), x1 = Math.Min(width,(int)Math.Ceiling((p.X + label.ActualWidth) / 6));
            int y0 = Math.Max(0,(int)(p.Y / 6)), y1 = Math.Min(height,(int)Math.Ceiling((p.Y + label.ActualHeight) / 6));
            if (x0 >= x1 || y0 >= y1) return Brushes.Black;
            if(Native!=null)
            {
                int ink=Native(pixels,pixels.Length,width,x0,y0,x1,y1,Linear);
                if(ink>=0) return ink==1 ? Brushes.White : Brushes.Black;
            }
            double light = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int pixel = pixels[y * width + x];
                    // Neutral estimate for the part of the desktop not drawn by WPF.
                    int grey = (255 - (int)((uint)pixel >> 24)) / 2;
                    light += Luminance(((pixel >> 16) & 255) + grey, ((pixel >> 8) & 255) + grey, (pixel & 255) + grey);
                }
            return Ink(light, (x1-x0)*(y1-y0));
        }

        private static readonly double[] Linear = Enumerable.Range(0,256).Select(i =>
            i <= 10 ? i / 3294.6 : Math.Pow((i / 255.0 + 0.055) / 1.055, 2.4)).ToArray();

        private static double Luminance(int r, int g, int b)
        {
            return 0.2126 * Linear[r] + 0.7152 * Linear[g] + 0.0722 * Linear[b];
        }

        // Black and white have equal contrast when (L + .05)^2 = .05 * 1.05.
        private static Brush Ink(double sum, int count)
        {
            return sum < 0.17913 * count ? Brushes.White : Brushes.Black;
        }

        private bool CanSampleGlass
        {
            get { return panel != null && fixedBrush == null && backdrop.Opacity < 1 &&
                panel.IsVisible && panel.IsActive && panel.IsEnabled && items.IsVisible; }
        }

        private void QueueGlass()
        {
            glassRevision++;
            if (!CanSampleGlass) return;
            afterPaint.Stop();
            afterPaint.Start();
        }

        // For desktop transparency only, read a one-pixel strip in the blank gap above
        // each row. Do not sample the text itself or keep any desktop pixels.
        private sealed class Sample
        {
            internal int X, Y, Width;
            internal Brush Foreground;
        }

        private async void ReadGlass()
        {
            if (sampling) { QueueGlass(); return; }
            int revision=glassRevision;
            var handle = new WindowInteropHelper(panel).Handle;
            var scale = VisualTreeHelper.GetDpi(items).DpiScaleX;
            var labels = Labels().ToArray();
            var samples = labels.Select(label => {
                var start=label.PointToScreen(new Point());
                return new Sample { X=(int)start.X, Y=(int)Math.Round(start.Y)-1, Width=(int)(label.ActualWidth*scale) };
            }).ToArray();
            sampling=true;
            try { await Task.Run(()=>SampleGlass(handle,samples)); }
            catch (System.ComponentModel.Win32Exception) { return; }
            catch (ExternalException) { return; }
            finally { sampling=false; }
            if (revision!=glassRevision || !CanSampleGlass) return;
            for (int i=0;i<labels.Length;i++)
                if (samples[i].Foreground!=null && labels[i].IsVisible) labels[i].Foreground=samples[i].Foreground;
        }

        private static void SampleGlass(IntPtr handle,Sample[] samples)
        {
            foreach (var row in samples.GroupBy(s => s.Y))
            {
                int left = row.Min(s => s.X), right = row.Max(s => s.X + s.Width);
                if (right <= left || WindowFromPoint(new Drawing.Point((left + right)/2, row.Key)) != handle) continue;
                using (var strip = new Drawing.Bitmap(right - left, 1))
                using (var graphics = Drawing.Graphics.FromImage(strip))
                {
                    graphics.CopyFromScreen(left, row.Key, 0, 0, strip.Size);
                    foreach (var s in row)
                    {
                        int start = s.X;
                        if (WindowFromPoint(new Drawing.Point(start + s.Width/2, row.Key)) != handle) continue;
                        double light = 0;
                        int count = 0;
                        for (int x = start-left; x < Math.Min(strip.Width, start-left+s.Width); x += 3)
                        {
                            var c = strip.GetPixel(x, 0);
                            light += Luminance(c.R, c.G, c.B);
                            count++;
                        }
                        s.Foreground = Ink(light, count);
                    }
                }
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Drawing.Point point);
    }
}
