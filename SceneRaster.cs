using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace WallpaperStudio
{
    internal sealed class SceneRaster
    {
        internal readonly int Width, Height;
        internal readonly byte[] Pixels;

        internal SceneRaster(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = new byte[checked(width * height * 4)];
        }

        internal static byte Channel(double value) => (byte)Math.Round(Math.Max(0, Math.Min(255, value)));

        internal static SceneRaster Read(Bitmap bitmap)
        {
            var result = new SceneRaster(bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = result.Width * 4;
                for (int y = 0; y < result.Height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), result.Pixels, y * rowBytes, rowBytes);
            }
            finally { bitmap.UnlockBits(data); }
            return result;
        }

        internal Bitmap ToBitmap()
        {
            var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            try
            {
                var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int rowBytes = Width * 4;
                    for (int y = 0; y < Height; y++)
                        Marshal.Copy(Pixels, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                }
                finally { bitmap.UnlockBits(data); }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        internal static Bitmap Resize(Bitmap source, int width, int height)
        {
            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            try
            {
                using (var graphics = Graphics.FromImage(bitmap))
                using (var attributes = new ImageAttributes())
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    graphics.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
                }
                return bitmap;
            }
            catch { bitmap.Dispose(); throw; }
        }

        internal static Bitmap Tint(Bitmap source, double[] rgb, bool gray)
        {
            var raster = Read(source);
            var pixels = raster.Pixels;
            var blue = new byte[256];
            var green = new byte[256];
            var red = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                blue[i] = Channel(i * rgb[2]);
                green[i] = Channel(i * rgb[1]);
                red[i] = Channel(i * rgb[0]);
            }
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (gray)
                {
                    int luma = (114 * pixels[i] + 587 * pixels[i + 1] + 299 * pixels[i + 2] + 500) / 1000;
                    pixels[i] = blue[luma];
                    pixels[i + 1] = green[luma];
                    pixels[i + 2] = red[luma];
                }
                else
                {
                    pixels[i] = blue[pixels[i]];
                    pixels[i + 1] = green[pixels[i + 1]];
                    pixels[i + 2] = red[pixels[i + 2]];
                }
            }
            return raster.ToBitmap();
        }

        internal static void Add(Bitmap canvas, Rectangle area, Bitmap overlay, CancellationToken token)
        {
            var target = canvas.LockBits(new Rectangle(Point.Empty, canvas.Size), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                var source = overlay.LockBits(new Rectangle(Point.Empty, overlay.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var targetRow = new byte[area.Width * 4];
                    var sourceRow = new byte[targetRow.Length];
                    for (int y = 0; y < area.Height; y++)
                    {
                        token.ThrowIfCancellationRequested();
                        IntPtr row = IntPtr.Add(target.Scan0, (area.Y + y) * target.Stride + area.X * 4);
                        Marshal.Copy(row, targetRow, 0, targetRow.Length);
                        Marshal.Copy(IntPtr.Add(source.Scan0, y * source.Stride), sourceRow, 0, sourceRow.Length);
                        for (int x = 0; x < targetRow.Length; x += 4)
                        {
                            int alpha = sourceRow[x + 3];
                            if (alpha == 0) continue;
                            for (int channel = 0; channel < 3; channel++)
                                targetRow[x + channel] = (byte)Math.Min(255, targetRow[x + channel] + (sourceRow[x + channel] * alpha + 127) / 255);
                        }
                        Marshal.Copy(targetRow, 0, row, targetRow.Length);
                    }
                }
                finally { overlay.UnlockBits(source); }
            }
            finally { canvas.UnlockBits(target); }
        }

        internal Sample At(double u, double v, bool wrap = false)
        {
            if (wrap)
            {
                u -= Math.Floor(u);
                v -= Math.Floor(v);
            }
            double x = u * Width - .5, y = v * Height - .5;
            if (!wrap)
            {
                x = Math.Max(0, Math.Min(Width - 1, x));
                y = Math.Max(0, Math.Min(Height - 1, y));
            }
            int x0 = (int)Math.Floor(x), y0 = (int)Math.Floor(y);
            double dx = x - x0, dy = y - y0;
            int x1 = x0 + 1, y1 = y0 + 1;
            if (wrap)
            {
                if (x0 < 0) x0 = Width - 1;
                if (y0 < 0) y0 = Height - 1;
                if (x1 == Width) x1 = 0;
                if (y1 == Height) y1 = 0;
            }
            else
            {
                if (x1 == Width) x1 = x0;
                if (y1 == Height) y1 = y0;
            }
            return new Sample(Pixels, 4 * (y0 * Width + x0), 4 * (y0 * Width + x1),
                4 * (y1 * Width + x0), 4 * (y1 * Width + x1), dx, dy);
        }

        internal readonly struct Sample
        {
            private readonly byte[] pixels;
            private readonly int topLeft, topRight, bottomLeft, bottomRight;
            private readonly double dx, dy;

            internal Sample(byte[] pixels, int topLeft, int topRight, int bottomLeft, int bottomRight, double dx, double dy)
            {
                this.pixels = pixels;
                this.topLeft = topLeft;
                this.topRight = topRight;
                this.bottomLeft = bottomLeft;
                this.bottomRight = bottomRight;
                this.dx = dx;
                this.dy = dy;
            }

            internal double Channel(int channel)
            {
                double top = pixels[topLeft + channel] * (1 - dx) + pixels[topRight + channel] * dx;
                double bottom = pixels[bottomLeft + channel] * (1 - dx) + pixels[bottomRight + channel] * dx;
                return top * (1 - dy) + bottom * dy;
            }
        }
    }
}
