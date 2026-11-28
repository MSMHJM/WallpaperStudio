// TEX format handling adapted from WPE2M by Creator Xv (@XvRendering).
// Copyright (c) 2026 Wallpaper Engine to Lively Converter Contributors.
// Licensed under MIT. See LICENSE-WPE2M.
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
        private const int MaxPixels = 36000000;

        public static Size? Probe(byte[] data, string name)
        {
            if (name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
            {
                if (data.Length < 46 || !IsHeader(data, 0, "TEXV") || !IsHeader(data, 9, "TEXI"))
                    return null;
                uint width = U32(data, 34), height = U32(data, 38);
                if (width == 0) width = U32(data, 26);
                if (height == 0) height = U32(data, 30);
                return width > 0 && width <= 32768 && height > 0 && height <= 32768
                    ? new Size((int)width, (int)height) : (Size?)null;
            }
            return ProbeContainer(data, 0, data.Length, name);
        }

        public static Bitmap Decode(byte[] data, string name)
        {
            if (!name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase))
                return DecodeContainer(data, 0, data.Length, name);
            if (data.Length < 46 || !IsHeader(data, 0, "TEXV") || !IsHeader(data, 9, "TEXI"))
                throw new NotSupportedException("Unknown TEX header: " + name);
            uint format = U32(data, 18), flags = U32(data, 22);
            uint imageWidth = U32(data, 34), imageHeight = U32(data, 38);
            int marker = 46;
            while (marker <= 60 && !Match(data, marker, "TEXB"))
                marker++;
            if (marker > 60 || !IsHeader(data, marker, "TEXB") || !Match(data, marker + 4, "000") ||
                data[marker + 7] < '1' || data[marker + 7] > '4')
                throw new NotSupportedException("Unknown or missing TEXB header: " + name);
            int version = data[marker + 7] - '0';
            int position = marker + 9;
            uint images = ReadU32(data, ref position, name);
            int container = version >= 3 ? unchecked((int)ReadU32(data, ref position, name)) : -1;
            if (version == 4 && ReadU32(data, ref position, name) != 0)
                throw new NotSupportedException("Embedded video texture is unsupported: " + name);
            uint mipmaps = ReadU32(data, ref position, name);
            if (images != 1 || mipmaps == 0 || (flags & 4) != 0)
                throw new NotSupportedException("Sprite sheets or empty textures are unsupported: " + name);
            uint width = ReadU32(data, ref position, name), height = ReadU32(data, ref position, name);
            ValidateSize(width, height, name);
            uint compressed = version >= 2 ? ReadU32(data, ref position, name) : 0;
            uint uncompressedSize = version >= 2 ? ReadU32(data, ref position, name) : 0;
            uint packedSize = ReadU32(data, ref position, name);
            if (packedSize == 0 || packedSize > data.Length - position || compressed > 1)
                throw InvalidTexture(name);
            int count = (int)packedSize;
            if (compressed == 1)
            {
                if (uncompressedSize == 0 || uncompressedSize > SceneAssets.MaxAsset)
                    throw InvalidTexture(name);
                data = DecodeLz4(data, position, count, (int)uncompressedSize, name);
                position = 0;
                count = (int)uncompressedSize;
            }
            if (container >= 0 || IsPng(data, position, count) || IsJpeg(data, position, count) || IsWebp(data, position, count))
            {
                Bitmap decoded = DecodeContainer(data, position, count, name);
                int w = Crop(imageWidth, decoded.Width), h = Crop(imageHeight, decoded.Height);
                if (w == decoded.Width && h == decoded.Height)
                    return decoded;
                using (decoded)
                    return decoded.Clone(new Rectangle(0, 0, w, h), PixelFormat.Format32bppArgb);
            }

            int actualWidth = (int)width, actualHeight = (int)height;
            int cropWidth = Crop(imageWidth, actualWidth), cropHeight = Crop(imageHeight, actualHeight);
            switch (format)
            {
                case 0: return DecodeRaw(data, position, count, actualWidth, actualHeight, cropWidth, cropHeight, 4, name);
                case 8: return DecodeRaw(data, position, count, actualWidth, actualHeight, cropWidth, cropHeight, 2, name);
                case 9: return DecodeRaw(data, position, count, actualWidth, actualHeight, cropWidth, cropHeight, 1, name);
                case 7: return DecodeBc(data, position, count, actualWidth, actualHeight, cropWidth, cropHeight, 1, name);
                case 6: return DecodeBc(data, position, count, actualWidth, actualHeight, cropWidth, cropHeight, 2, name);
                case 4: return DecodeBc(data, position, count, actualWidth, actualHeight, cropWidth, cropHeight, 3, name);
                default: throw new NotSupportedException("Unsupported texture format " + format + ": " + name);
            }
        }

        private static Bitmap DecodeRaw(byte[] data, int position, int count, int width, int height,
            int cropWidth, int cropHeight, int channels, string name)
        {
            if ((long)width * height * channels > count)
                throw InvalidTexture(name);
            var bitmap = new Bitmap(cropWidth, cropHeight, PixelFormat.Format32bppArgb);
            try
            {
                var buffer = bitmap.LockBits(new Rectangle(0, 0, cropWidth, cropHeight), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var row = new int[cropWidth];
                    for (int y = 0; y < cropHeight; y++)
                    {
                        int source = position + y * width * channels;
                        for (int x = 0; x < cropWidth; x++, source += channels)
                        {
                            int r = data[source];
                            int g = channels == 1 ? r : data[source + 1];
                            int b = channels == 1 ? r : channels == 2 ? 0 : data[source + 2];
                            int a = channels == 4 ? data[source + 3] : 255;
                            row[x] = Argb(r, g, b, a);
                        }
                        Marshal.Copy(row, 0, IntPtr.Add(buffer.Scan0, y * buffer.Stride), row.Length);
                    }
                }
                finally { bitmap.UnlockBits(buffer); }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static Bitmap DecodeBc(byte[] data, int position, int count, int width, int height,
            int cropWidth, int cropHeight, int kind, string name)
        {
            int blocksAcross = (width + 3) / 4;
            int blockSize = kind == 1 ? 8 : 16;
            if ((long)blocksAcross * ((height + 3) / 4) * blockSize > count)
                throw InvalidTexture(name);
            var bitmap = new Bitmap(cropWidth, cropHeight, PixelFormat.Format32bppArgb);
            try
            {
                var buffer = bitmap.LockBits(new Rectangle(0, 0, cropWidth, cropHeight), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var rows = new int[cropWidth * 4];
                    var color = new int[4];
                    var alpha = new int[8];
                    for (int y = 0; y < cropHeight; y += 4)
                    {
                        int rowCount = Math.Min(4, cropHeight - y);
                        int block = position + (y / 4) * blocksAcross * blockSize;
                        for (int x = 0; x < cropWidth; x += 4, block += blockSize)
                        {
                            int colorPosition = kind == 1 ? block : block + 8;
                            int c0 = U16(data, colorPosition), c1 = U16(data, colorPosition + 2);
                            color[0] = Color565(c0);
                            color[1] = Color565(c1);
                            bool fourColors = kind != 1 || c0 > c1;
                            color[2] = fourColors ? Blend(color[0], color[1], 2, 3) : Blend(color[0], color[1], 1, 2);
                            color[3] = fourColors ? Blend(color[0], color[1], 1, 3) : 0;
                            uint colorBits = U32(data, colorPosition + 4);
                            ulong alphaBits = 0;
                            if (kind == 2)
                                alphaBits = U32(data, block) | ((ulong)U32(data, block + 4) << 32);
                            else if (kind == 3)
                            {
                                alpha[0] = data[block];
                                alpha[1] = data[block + 1];
                                if (alpha[0] > alpha[1])
                                {
                                    for (int i = 2; i < 8; i++)
                                        alpha[i] = ((8 - i) * alpha[0] + (i - 1) * alpha[1]) / 7;
                                }
                                else
                                {
                                    for (int i = 2; i < 6; i++)
                                        alpha[i] = ((6 - i) * alpha[0] + (i - 1) * alpha[1]) / 5;
                                    alpha[6] = 0;
                                    alpha[7] = 255;
                                }
                                alphaBits = U32(data, block + 2) | ((ulong)U16(data, block + 6) << 32);
                            }
                            int columns = Math.Min(4, cropWidth - x);
                            for (int by = 0; by < rowCount; by++)
                                for (int bx = 0; bx < columns; bx++)
                                {
                                    int i = by * 4 + bx;
                                    int pixel = color[(int)((colorBits >> (i * 2)) & 3)];
                                    if (kind == 2)
                                        pixel = (pixel & 0x00ffffff) | ((int)((alphaBits >> (i * 4)) & 15) * 17 << 24);
                                    else if (kind == 3)
                                        pixel = (pixel & 0x00ffffff) | (alpha[(int)((alphaBits >> (i * 3)) & 7)] << 24);
                                    rows[by * cropWidth + x + bx] = pixel;
                                }
                        }
                        for (int by = 0; by < rowCount; by++)
                            Marshal.Copy(rows, by * cropWidth, IntPtr.Add(buffer.Scan0, (y + by) * buffer.Stride), cropWidth);
                    }
                }
                finally { bitmap.UnlockBits(buffer); }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static byte[] DecodeLz4(byte[] input, int start, int length, int decodedLength, string name)
        {
            var output = new byte[decodedLength];
            int end = start + length, source = start, destination = 0;
            while (source < end)
            {
                int token = input[source++];
                int literals = Lz4Length(input, ref source, end, token >> 4, name);
                if (literals > end - source || literals > output.Length - destination)
                    throw InvalidTexture(name);
                Buffer.BlockCopy(input, source, output, destination, literals);
                source += literals;
                destination += literals;
                if (source == end)
                {
                    if (destination == output.Length)
                        return output;
                    break;
                }
                if (end - source < 2)
                    throw InvalidTexture(name);
                int offset = U16(input, source);
                source += 2;
                int match = Lz4Length(input, ref source, end, token & 15, name) + 4;
                if (offset == 0 || offset > destination || match > output.Length - destination)
                    throw InvalidTexture(name);
                if (offset >= match)
                    Buffer.BlockCopy(output, destination - offset, output, destination, match);
                else
                    for (int i = 0; i < match; i++)
                        output[destination + i] = output[destination + i - offset];
                destination += match;
            }
            throw InvalidTexture(name);
        }

        private static int Lz4Length(byte[] data, ref int offset, int end, int length, string name)
        {
            if (length != 15)
                return length;
            int next;
            do
            {
                if (offset >= end || length > SceneAssets.MaxAsset)
                    throw InvalidTexture(name);
                next = data[offset++];
                length += next;
            } while (next == 255);
            return length;
        }

        private static int Crop(uint logical, int actual) { return logical > 0 && logical < actual ? (int)logical : actual; }

        private static void ValidateSize(uint width, uint height, string name)
        {
            if (width == 0 || height == 0 || width > 16384 || height > 16384 || (long)width * height > MaxPixels)
                throw new NotSupportedException("Texture dimensions exceed the renderer limits: " + name);
        }

        private static uint ReadU32(byte[] data, ref int offset, string name)
        {
            if (offset > data.Length - 4)
                throw InvalidTexture(name);
            uint value = U32(data, offset);
            offset += 4;
            return value;
        }

        private static bool IsHeader(byte[] data, int offset, string prefix)
        {
            if (offset > data.Length - 9 || !Match(data, offset, prefix) || data[offset + 8] != 0)
                return false;
            for (int i = 4; i < 8; i++)
                if (data[offset + i] < '0' || data[offset + i] > '9')
                    return false;
            return true;
        }

        private static bool Match(byte[] data, int offset, string pattern)
        {
            if (offset < 0 || offset > data.Length - pattern.Length)
                return false;
            for (int i = 0; i < pattern.Length; i++)
                if (data[offset + i] != pattern[i])
                    return false;
            return true;
        }

        private static int U16(byte[] bytes, int index) { return bytes[index] | bytes[index + 1] << 8; }
        private static uint U32(byte[] bytes, int index) { return (uint)(U16(bytes, index) | U16(bytes, index + 2) << 16); }
        private static uint BigU32(byte[] bytes, int index)
        {
            return (uint)(bytes[index] << 24 | bytes[index + 1] << 16 | bytes[index + 2] << 8 | bytes[index + 3]);
        }
        private static int Argb(int r, int g, int b, int a = 255) { return (a << 24) | (r << 16) | (g << 8) | b; }
        private static int Expand5(int x) { return (x << 3) | (x >> 2); }
        private static int Expand6(int x) { return (x << 2) | (x >> 4); }
        private static int Color565(int color) { return Argb(Expand5(color >> 11), Expand6((color >> 5) & 63), Expand5(color & 31)); }
        private static int Blend(int a, int b, int weightA, int divisor)
        {
            int weightB = divisor - weightA;
            return Argb((weightA * ((a >> 16) & 255) + weightB * ((b >> 16) & 255)) / divisor,
                (weightA * ((a >> 8) & 255) + weightB * ((b >> 8) & 255)) / divisor,
                (weightA * (a & 255) + weightB * (b & 255)) / divisor);
        }
        private static InvalidDataException InvalidTexture(string name) { return new InvalidDataException("Malformed texture payload: " + name); }
    }
}
