using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Halo
{
    sealed partial class Widget
    {
        static readonly object BackdropModule = new object();
        readonly List<Border> glassSurfaces = new List<Border>();
        BitmapSource backdropImage;
        Rect backdropBounds;

        void CaptureBackdrop()
        {
            DropBackdrop();
            if (!glass || collapsed || !IsVisible) return;
            var handle = new WindowInteropHelper(this).Handle;
            var start = PointToScreen(new Point(0, 0));
            var end = PointToScreen(new Point(ActualWidth, ActualHeight));
            var pixels = Drawing.Rectangle.FromLTRB((int)Math.Floor(start.X), (int)Math.Floor(start.Y),
                (int)Math.Ceiling(end.X), (int)Math.Ceiling(end.Y));
            pixels.Intersect(Forms.Screen.FromHandle(handle).Bounds);
            if (pixels.Width < 12 || pixels.Height < 12) return;

            Point topLeft = PointFromScreen(new Point(pixels.Left, pixels.Top));
            Point bottomRight = PointFromScreen(new Point(pixels.Right, pixels.Bottom));
            backdropBounds = new Rect(topLeft, bottomRight);
            try { backdropImage = ReadBlurredBackdrop(pixels, backdropBounds.Size); }
            catch (ExternalException) { return; }
            ApplyBackdrop();
        }

        void ApplyBackdrop()
        {
            RestoreGlassSurfaces();
            if (backdropImage == null || closed || collapsed || !IsVisible) return;
            if (page == "main")
            {
                foreach (var tile in GlassModules(body)) PaintBackdrop(tile, GlassWidget);
            }
            else PaintBackdrop(bodyHost, DetailGlass);
        }

        void PaintBackdrop(Border border, Brush glassFace)
        {
            var size = new Size(border.ActualWidth, border.ActualHeight);
            var origin = border.TranslatePoint(new Point(0, 0), this);
            var tile = new Rect(origin, size);
            if (size.Width <= 0 || size.Height <= 0 || !backdropBounds.Contains(tile)) return;
            var visibleArea = new Rect(new Point(0, 0), size);
            var source = backdropBounds;
            source.Offset(-origin.X, -origin.Y);
            var geometry = new RectangleGeometry(visibleArea);
            var filtered = new DrawingGroup { Opacity = 0.78 };
            filtered.Children.Add(new ImageDrawing(backdropImage, source));
            var drawing = new DrawingGroup { ClipGeometry = geometry };
            drawing.Children.Add(filtered);
            drawing.Children.Add(new GeometryDrawing(glassFace, null, geometry));
            var fill = new DrawingBrush(drawing) { Viewbox = visibleArea, ViewboxUnits = BrushMappingMode.Absolute };
            fill.Freeze();
            border.Background = fill;
            glassSurfaces.Add(border);
        }

        static IEnumerable<Border> GlassModules(DependencyObject root)
        {
            var tile = root as Border;
            if (tile != null && tile.Tag == BackdropModule)
            {
                yield return tile;
                yield break;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                foreach (var child in GlassModules(VisualTreeHelper.GetChild(root, i)))
                    yield return child;
        }

        void RestoreGlassSurfaces()
        {
            foreach (var surface in glassSurfaces)
            {
                if (surface == bodyHost && page == "main") surface.ClearValue(Border.BackgroundProperty);
                else surface.SetResourceReference(Border.BackgroundProperty, surface == bodyHost ? DetailSurfaceKey : WidgetSurfaceKey);
            }
            glassSurfaces.Clear();
        }

        void DropBackdrop()
        {
            RestoreGlassSurfaces();
            backdropImage = null;
        }

        static BitmapSource ReadBlurredBackdrop(Drawing.Rectangle region, Size size)
        {
            const Drawing.Imaging.PixelFormat pixelFormat = Drawing.Imaging.PixelFormat.Format32bppRgb;
            int width = Math.Max(1, (int)Math.Ceiling(size.Width / 2.5));
            int height = Math.Max(1, (int)Math.Ceiling(size.Height / 2.5));
            using (var desktop = new Drawing.Bitmap(region.Width, region.Height, pixelFormat))
            using (var reduced = new Drawing.Bitmap(width, height, pixelFormat))
            {
                if (!CopyDesktopPixels(desktop, region.X, region.Y)) return null;
                using (var graphics = Drawing.Graphics.FromImage(reduced))
                {
                    graphics.InterpolationMode = Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    graphics.DrawImage(desktop, 0, 0, width, height);
                }
                var area = new Drawing.Rectangle(0, 0, width, height);
                var data = reduced.LockBits(area, Drawing.Imaging.ImageLockMode.ReadOnly, pixelFormat);
                byte[] samples = new byte[width * height * 4];
                try
                {
                    for (int row = 0; row < height; row++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), samples, row * width * 4, width * 4);
                }
                finally { reduced.UnlockBits(data); }
                var horizontal = new byte[samples.Length];
                Smooth(samples, horizontal, width, height, true);
                Smooth(horizontal, samples, width, height, false);
                var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, samples, width * 4);
                result.Freeze();
                return result;
            }
        }

        static void Smooth(byte[] source, byte[] target, int width, int height, bool horizontal)
        {
            int stride = horizontal ? 4 : width * 4;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int position = horizontal ? x : y;
                    int length = horizontal ? width : height;
                    int center = (y * width + x) * 4;
                    int before = position == 0 ? center : center - stride;
                    int after = position == length - 1 ? center : center + stride;
                    for (int channel = 0; channel < 3; channel++)
                        target[center + channel] = (byte)((source[before + channel] +
                            2 * source[center + channel] + source[after + channel] + 2) / 4);
                }
        }

        static bool CopyDesktopPixels(Drawing.Bitmap pixels, int x, int y)
        {
            using (var graphics = Drawing.Graphics.FromImage(pixels))
            using (var desktop = Drawing.Graphics.FromHwnd(IntPtr.Zero))
            {
                var target = graphics.GetHdc();
                try
                {
                    var source = desktop.GetHdc();
                    try
                    {
                        const uint copyLayeredWindows = 0x40CC0020; // SRCCOPY | CAPTUREBLT
                        return BitBlt(target, 0, 0, pixels.Width, pixels.Height, source, x, y, copyLayeredWindows);
                    }
                    finally { desktop.ReleaseHdc(source); }
                }
                finally { graphics.ReleaseHdc(target); }
            }
        }

        async Task CaptureTestBackdrop()
        {
            Opacity = 0;
            try
            {
                await Task.Delay(55);
                CaptureBackdrop();
            }
            finally { Opacity = 1; }
            await Task.Delay(90);
        }
    }
}
