using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace WallpaperStudio
{
    internal static partial class SceneTexture
    {
        private static Bitmap DecodeContainer(byte[] data, int offset, int length, string name)
        {
            Size? dimensions = ProbeContainer(data, offset, length, name);
            if (!dimensions.HasValue)
                throw new NotSupportedException("Unknown image container: " + name);
            Size size = dimensions.Value;
            if (Match(data, offset, "DDS "))
                return DecodeDds(data, offset, length, size, name);
            if (IsWebp(data, offset, length))
                return DecodeWebp(data, offset, length, size, name);
            if (!IsPng(data, offset, length) && !IsJpeg(data, offset, length) && !Match(data, offset, "BM"))
                return DecodeTga(data, offset, length, size, name);

            try
            {
                using (var stream = new MemoryStream(data, offset, length, false))
                using (Image source = Image.FromStream(stream, false, true))
                {
                    if (source.Size != size)
                        throw InvalidTexture(name);
                    var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
                    try
                    {
                        using (Graphics graphics = Graphics.FromImage(bitmap))
                        {
                            graphics.CompositingMode = CompositingMode.SourceCopy;
                            graphics.DrawImageUnscaled(source, 0, 0);
                        }
                        return bitmap;
                    }
                    catch
                    {
                        bitmap.Dispose();
                        throw;
                    }
                }
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("Unable to decode image: " + name, ex);
            }
            catch (ExternalException ex)
            {
                throw new InvalidDataException("Unable to decode image: " + name, ex);
            }
        }

        private static Size? ProbeContainer(byte[] data, int offset, int length, string name)
        {
            uint width, height;
            if (IsPng(data, offset, length))
            {
                if (length < 33 || BigU32(data, offset + 8) != 13 || !Match(data, offset + 12, "IHDR"))
                    throw InvalidTexture(name);
                width = BigU32(data, offset + 16);
                height = BigU32(data, offset + 20);
                int end = offset + length;
                for (int i = offset + 8; i <= end - 12;)
                {
                    uint chunkLength = BigU32(data, i);
                    if (chunkLength > end - i - 12)
                        throw InvalidTexture(name);
                    if (Match(data, i + 4, "acTL"))
                        throw new NotSupportedException("Animated PNG is unsupported: " + name);
                    if (Match(data, i + 4, "IDAT"))
                        break;
                    i += 12 + (int)chunkLength;
                }
            }
            else if (IsJpeg(data, offset, length))
                return ProbeJpeg(data, offset, length, name);
            else if (length >= 2 && Match(data, offset, "BM"))
            {
                if (length < 26)
                    throw InvalidTexture(name);
                uint headerSize = U32(data, offset + 14);
                if (headerSize == 12)
                {
                    width = (uint)U16(data, offset + 18);
                    height = (uint)U16(data, offset + 20);
                }
                else if (headerSize >= 40 && headerSize <= length - 14)
                {
                    width = U32(data, offset + 18);
                    height = (uint)Math.Abs((long)unchecked((int)U32(data, offset + 22)));
                }
                else
                    throw InvalidTexture(name);
            }
            else if (length >= 4 && Match(data, offset, "DDS "))
            {
                if (length < 128 || U32(data, offset + 4) != 124 || U32(data, offset + 76) != 32)
                    throw InvalidTexture(name);
                width = U32(data, offset + 16);
                height = U32(data, offset + 12);
            }
            else if (IsWebp(data, offset, length))
                return ProbeWebp(data, offset, length, name);
            else if (length >= 18 && data[offset + 1] == 0 && IsTgaType(data[offset + 2]) &&
                (name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase)))
            {
                width = (uint)U16(data, offset + 12);
                height = (uint)U16(data, offset + 14);
            }
            else
                return null;
            ValidateSize(width, height, name);
            return new Size((int)width, (int)height);
        }

        private static bool IsPng(byte[] data, int offset, int length)
        {
            return length >= 8 && data[offset] == 0x89 && Match(data, offset + 1, "PNG\r\n\x1a\n");
        }

        private static bool IsJpeg(byte[] data, int offset, int length)
        {
            return length >= 3 && data[offset] == 0xff && data[offset + 1] == 0xd8 && data[offset + 2] == 0xff;
        }

        private static bool IsWebp(byte[] data, int offset, int length)
        {
            return length >= 12 && Match(data, offset, "RIFF") && Match(data, offset + 8, "WEBP");
        }

        private static Size ProbeJpeg(byte[] data, int offset, int length, string name)
        {
            int position = offset + 2, end = offset + length;
            while (position < end && data[position++] == 0xff)
            {
                while (position < end && data[position] == 0xff)
                    position++;
                if (position == end)
                    break;
                int marker = data[position++];
                if (marker == 0xd9 || marker == 0xda || end - position < 2)
                    break;
                if (marker == 1 || (marker >= 0xd0 && marker <= 0xd7))
                    continue;
                int segmentLength = data[position] * 256 + data[position + 1];
                if (segmentLength < 2 || segmentLength > end - position)
                    break;
                if (marker >= 0xc0 && marker <= 0xcf && marker != 0xc4 && marker != 0xc8 && marker != 0xcc)
                {
                    if (segmentLength < 8)
                        break;
                    int height = data[position + 3] * 256 + data[position + 4];
                    int width = data[position + 5] * 256 + data[position + 6];
                    ValidateSize((uint)width, (uint)height, name);
                    return new Size(width, height);
                }
                position += segmentLength;
            }
            throw InvalidTexture(name);
        }

        private static Bitmap DecodeDds(byte[] data, int offset, int length, Size size, string name)
        {
            uint flags = U32(data, offset + 80), caps2 = U32(data, offset + 112);
            if ((caps2 & 0x0020fe00) != 0)
                throw new NotSupportedException("Cubemap or volume DDS is unsupported: " + name);
            int position = offset + 128;
            int kind = 0;
            if ((flags & 4) != 0)
            {
                int code = offset + 84;
                if (Match(data, code, "DXT1")) kind = 1;
                else if (Match(data, code, "DXT3")) kind = 2;
                else if (Match(data, code, "DXT5")) kind = 3;
                else if (Match(data, code, "DX10"))
                {
                    if (length < 148)
                        throw InvalidTexture(name);
                    uint format = U32(data, position);
                    if (U32(data, position + 4) != 3 || (U32(data, position + 8) & 4) != 0 || U32(data, position + 12) != 1)
                        throw new NotSupportedException("DDS arrays, cubemaps and volumes are unsupported: " + name);
                    if (format >= 70 && format <= 72) kind = 1;
                    else if (format >= 73 && format <= 75) kind = 2;
                    else if (format >= 76 && format <= 78) kind = 3;
                    position += 20;
                }
            }
            if (kind == 0)
                throw new NotSupportedException("DDS texture must use BC1, BC2 or BC3: " + name);
            return DecodeBc(data, position, offset + length - position, size.Width, size.Height, size.Width, size.Height, kind, name);
        }

        private static bool IsTgaType(int type) { return type == 2 || type == 3 || type == 10 || type == 11; }

        private static Bitmap DecodeTga(byte[] data, int offset, int length, Size size, string name)
        {
            int type = data[offset + 2], bits = data[offset + 16], descriptor = data[offset + 17];
            bool grayscale = type == 3 || type == 11;
            if ((descriptor & 0xc0) != 0 || (grayscale ? bits != 8 && bits != 16 : bits != 16 && bits != 24 && bits != 32))
                throw new NotSupportedException("Unsupported TGA pixel format: " + name);
            int channels = bits / 8, position = offset + 18 + data[offset], end = offset + length;
            bool compressed = type == 10 || type == 11;
            int remaining = 0, repeatedPixel = 0;
            bool repeated = false;
            var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
            try
            {
                var locked = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int[] row = new int[size.Width];
                    for (int y = 0; y < size.Height; y++)
                    {
                        for (int x = 0; x < row.Length; x++)
                        {
                            if (compressed && remaining == 0)
                            {
                                if (position >= end)
                                    throw InvalidTexture(name);
                                int token = data[position++];
                                repeated = (token & 128) != 0;
                                remaining = (token & 127) + 1;
                                if (remaining > (size.Height - y) * size.Width - x)
                                    throw InvalidTexture(name);
                                if (repeated)
                                    repeatedPixel = ReadTgaPixel(data, ref position, end, channels, grayscale, descriptor, name);
                            }
                            int pixel = repeated ? repeatedPixel : ReadTgaPixel(data, ref position, end, channels, grayscale, descriptor, name);
                            if (compressed) remaining--;
                            int targetX = (descriptor & 16) != 0 ? row.Length - 1 - x : x;
                            row[targetX] = pixel;
                        }
                        int targetY = (descriptor & 32) != 0 ? y : size.Height - 1 - y;
                        Marshal.Copy(row, 0, IntPtr.Add(locked.Scan0, targetY * locked.Stride), row.Length);
                    }
                }
                finally { bitmap.UnlockBits(locked); }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static int ReadTgaPixel(byte[] data, ref int offset, int end, int channels, bool grayscale, int descriptor, string name)
        {
            if (offset > end - channels)
                throw InvalidTexture(name);
            int pixel;
            if (grayscale)
            {
                int value = data[offset];
                pixel = Argb(value, value, value, channels == 2 ? data[offset + 1] : 255);
            }
            else if (channels == 2)
            {
                int value = U16(data, offset);
                int alpha = (descriptor & 15) == 0 || (value & 32768) != 0 ? 255 : 0;
                pixel = Argb(Expand5((value >> 10) & 31), Expand5((value >> 5) & 31), Expand5(value & 31), alpha);
            }
            else
                pixel = Argb(data[offset + 2], data[offset + 1], data[offset], channels == 4 ? data[offset + 3] : 255);
            offset += channels;
            return pixel;
        }

        private static Bitmap DecodeWebp(byte[] data, int offset, int length, Size size, string name)
        {
            try
            {
                using (var stream = new MemoryStream(data, offset, length, false))
                {
                    var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(stream,
                        System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation | System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnDemand);
                    if (decoder.Frames.Count != 1)
                        throw new InvalidDataException("Expected a single WebP image: " + name);
                    var frame = decoder.Frames[0];
                    if (frame.PixelWidth != size.Width || frame.PixelHeight != size.Height)
                        throw InvalidTexture(name);
                    var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
                    try
                    {
                        var locked = bitmap.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                        try
                        {
                            var row = new int[size.Width];
                            for (int y = 0; y < size.Height; y++)
                            {
                                converted.CopyPixels(new System.Windows.Int32Rect(0, y, size.Width, 1), row, size.Width * sizeof(int), 0);
                                Marshal.Copy(row, 0, IntPtr.Add(locked.Scan0, y * locked.Stride), row.Length);
                            }
                        }
                        finally { bitmap.UnlockBits(locked); }
                        return bitmap;
                    }
                    catch
                    {
                        bitmap.Dispose();
                        throw;
                    }
                }
            }
            catch (NotSupportedException ex)
            {
                throw new NotSupportedException("WebP textures require Windows' WebP Image Extensions codec: " + name, ex);
            }
            catch (System.IO.FileFormatException ex)
            {
                throw new InvalidDataException("Unable to decode WebP texture: " + name, ex);
            }
        }

        private static Size ProbeWebp(byte[] data, int offset, int length, string name)
        {
            if (length < 25 || U32(data, offset + 4) > length - 8)
                throw InvalidTexture(name);
            int chunk = offset + 12;
            uint chunkSize = U32(data, chunk + 4);
            if (chunkSize > length - 20)
                throw InvalidTexture(name);
            int position = chunk + 8;
            uint width, height;
            if (Match(data, chunk, "VP8X") && chunkSize >= 10)
            {
                if ((data[position] & 2) != 0)
                    throw new NotSupportedException("Animated WebP is unsupported: " + name);
                width = (uint)(U16(data, position + 4) + (data[position + 6] << 16) + 1);
                height = (uint)(U16(data, position + 7) + (data[position + 9] << 16) + 1);
            }
            else if (Match(data, chunk, "VP8L") && chunkSize >= 5 && data[position] == 0x2f)
            {
                uint bits = U32(data, position + 1);
                width = (bits & 0x3fff) + 1;
                height = ((bits >> 14) & 0x3fff) + 1;
            }
            else if (Match(data, chunk, "VP8 ") && chunkSize >= 10 && data[position + 3] == 0x9d && data[position + 4] == 1 && data[position + 5] == 0x2a)
            {
                width = (uint)(U16(data, position + 6) & 0x3fff);
                height = (uint)(U16(data, position + 8) & 0x3fff);
            }
            else
                throw InvalidTexture(name);
            ValidateSize(width, height, name);
            return new Size((int)width, (int)height);
        }
    }
}
