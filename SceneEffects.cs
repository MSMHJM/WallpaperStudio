using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using static WallpaperStudio.SceneValues;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace WallpaperStudio
{
    internal sealed class SceneEffect
    {
        private static readonly Lazy<SceneRaster> DefaultCloudNoise = new Lazy<SceneRaster>(MakeCloudNoise);
        private readonly bool clouds, shaded;
        private readonly SceneRaster noiseOrNormal, mask;
        private readonly double[] cloudScale, cloudSpeed, cloudStart, cloudEnd;
        private readonly double threshold, feather, cloudAlpha;
        private readonly double rippleSpeed, rippleX, rippleY, rippleScale, rippleRatio, strength;

        internal SceneEffect(bool clouds, object raw, SceneValues properties, Func<string, SceneRaster> texture)
        {
            this.clouds = clouds;
            var passes = Sequence(raw, "效果通道");
            if (passes.Length > 1 || (passes.Length == 1 && !(passes[0] is Map)))
                throw new NotSupportedException("离线渲染不支持该效果的通道布局。");
            var pass = passes.Length == 0 ? null : (Map)passes[0];
            var values = Object(Get(pass, "constantshadervalues"), "效果的着色器常量");
            var combos = Object(Get(pass, "combos"), "效果的着色器选项");
            var textures = Sequence(Get(pass, "textures"), "效果纹理");
            foreach (var entry in values)
                if (Nonempty(Get(entry.Value as Map, "animation")))
                    throw new NotSupportedException("离线渲染不支持效果属性动画 " + entry.Key + "。");

            if (clouds)
            {
                foreach (var choice in combos)
                {
                    switch (choice.Key)
                    {
                        case "MASK": case "SHADING": continue;
                        case "PERSPECTIVE": case "BLENDMODE": case "WRITEALPHA":
                            if (!Nonempty(choice.Value)) continue;
                            break;
                    }
                    throw new NotSupportedException("离线渲染不支持云层效果的着色器选项 " + choice.Key + "。");
                }
                double shading = properties.Number(Get(combos, "SHADING"), 7);
                if (shading != 0 && shading != 7) throw new NotSupportedException("离线渲染不支持该云层光照选项。");
                if (properties.Number(Get(values, "smoothness"), 0) != 0)
                    throw new NotSupportedException("离线渲染不支持云层平滑选项。");

                string noise = PathAt(textures, 1);
                noiseOrNormal = noise == null || noise == "util/clouds_256" ? DefaultCloudNoise.Value : texture(noise);
                mask = OptionalTexture(textures, 2, texture);
                shaded = shading != 0;
                cloudScale = properties.Vector(Get(values, "scale"), 1.3, 1.3, .5, .5);
                cloudSpeed = properties.Vector(Get(values, "speed"), .01, -.02);
                cloudStart = properties.Vector(Get(values, "colorstart"), 1, 1, 1);
                cloudEnd = properties.Vector(Get(values, "colorend"), 1, 1, 1);
                threshold = properties.Number(Get(values, "threshold"), 0);
                feather = Math.Max(.000001, properties.Number(Get(values, "feather"), .5));
                cloudAlpha = properties.Number(Get(values, "alpha"), 1);
            }
            else
            {
                foreach (var choice in combos)
                {
                    if (choice.Key == "MASK" || (choice.Key == "SPECULAR" && !Nonempty(choice.Value))) continue;
                    throw new NotSupportedException("离线渲染不支持水波纹效果的着色器选项 " + choice.Key + "。");
                }
                noiseOrNormal = OptionalTexture(textures, 2, texture) ?? texture("effects/waterripplenormal");
                mask = OptionalTexture(textures, 1, texture);
                rippleSpeed = Square(properties.Number(Get(values, "animationspeed"), .15));
                double scroll = Square(properties.Number(Get(values, "scrollspeed"), 0));
                double direction = properties.Number(Get(values, "scrolldirection"), 0);
                rippleX = -Math.Sin(direction) * scroll;
                rippleY = Math.Cos(direction) * scroll;
                rippleScale = properties.Number(Get(values, "scale"), 1);
                rippleRatio = properties.Number(Get(values, "ratio"), 1);
                strength = Square(properties.Number(Get(values, "ripplestrength"), .1));
            }
        }

        private static string PathAt(object[] textures, int slot)
        {
            if (textures.Length <= slot || !Nonempty(textures[slot])) return null;
            if (textures[slot] is string path) return path;
            throw new InvalidDataException("效果纹理路径无效。");
        }

        private static SceneRaster OptionalTexture(object[] textures, int slot, Func<string, SceneRaster> texture)
        {
            string path = PathAt(textures, slot);
            return path == null || path == "util/white" ? null : texture(path);
        }

        internal Bitmap Render(Bitmap bitmap, double time, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var source = SceneRaster.Read(bitmap);
            var target = new SceneRaster(source.Width, source.Height);
            var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) };
            if (clouds) Parallel.For(0, source.Height, options, y => RenderCloudRow(source, target, time, y));
            else Parallel.For(0, source.Height, options, y => RenderRippleRow(source, target, time, y));
            return target.ToBitmap();
        }

        private void RenderCloudRow(SceneRaster source, SceneRaster target, double time, int y)
        {
            double aspect = (double)source.Width / source.Height;
            double v = (y + .5) / source.Height;
            double firstOffset = time * cloudSpeed[0], secondOffset = time * cloudSpeed[1];
            double firstY = (v + firstOffset) * cloudScale[1], secondX = -(v + secondOffset) * cloudScale[3];
            int offset = y * source.Width * 4;
            for (int x = 0; x < source.Width; x++, offset += 4)
            {
                double u = (x + .5) / source.Width;
                double a = noiseOrNormal.At((u + firstOffset) * cloudScale[0] * aspect, firstY, true).Channel(2) / 255;
                double b = noiseOrNormal.At(secondX, (u + secondOffset) * cloudScale[2] * aspect, true).Channel(2) / 255;
                double product = a * b;
                double transition = Unit((product - threshold) / feather);
                double blend = Unit(transition * transition * (3 - 2 * transition) * cloudAlpha);
                double appliedBlend = mask == null ? blend : blend * mask.At(u, v).Channel(2) / 255;
                for (int channel = 0; channel < 3; channel++)
                {
                    int rgbIndex = 2 - channel;
                    double color = (cloudEnd[rgbIndex] * (1 - blend) + cloudStart[rgbIndex] * blend) * 255;
                    if (shaded) color *= product;
                    target.Pixels[offset + channel] = SceneRaster.Channel(source.Pixels[offset + channel] * (1 - appliedBlend) + color * appliedBlend);
                }
                target.Pixels[offset + 3] = source.Pixels[offset + 3];
            }
        }

        private void RenderRippleRow(SceneRaster source, SceneRaster target, double time, int y)
        {
            double scaleX = rippleScale * source.Width / source.Height, scaleY = rippleScale * rippleRatio;
            double speed = rippleSpeed * time, scrollX = rippleX * time, scrollY = rippleY * time;
            double v = (y + .5) / source.Height;
            double v1 = (v + speed + scrollY) * scaleY, v2 = (v * 1.333 - speed + scrollY) * scaleY;
            int offset = y * source.Width * 4;
            for (int x = 0; x < source.Width; x++, offset += 4)
            {
                double u = (x + .5) / source.Width;
                var first = noiseOrNormal.At((u + speed + scrollX) * scaleX, v1, true);
                var second = noiseOrNormal.At((u * 1.333 - speed + scrollX) * scaleX, v2, true);
                double nx = (first.Channel(2) + second.Channel(2)) * (2d / 255) - 2;
                double ny = (first.Channel(1) + second.Channel(1)) * (2d / 255) - 2;
                double nz = first.Channel(0) * (2d / 255) - 1;
                double motion = strength / Math.Max(.000001, Math.Sqrt(nx * nx + ny * ny + nz * nz));
                if (mask != null) motion *= mask.At(u, v).Channel(2) / 255;
                var sample = source.At(u + nx * motion, v + ny * motion);
                for (int channel = 0; channel < 4; channel++) target.Pixels[offset + channel] = SceneRaster.Channel(sample.Channel(channel));
            }
        }

        private static double Square(double value) => value * value;

        private static SceneRaster MakeCloudNoise()
        {
            var random = new Random(2026);
            var result = new SceneRaster(256, 256);
            int[] frequencies = { 6, 13, 27, 53 };
            double[] weights = { .48, .30, .15, .07 };
            var layers = new SceneRaster[frequencies.Length];
            for (int layer = 0; layer < layers.Length; layer++)
            {
                int size = frequencies[layer];
                layers[layer] = new SceneRaster(size, size);
                for (int i = 2; i < layers[layer].Pixels.Length; i += 4) layers[layer].Pixels[i] = (byte)random.Next(256);
            }
            for (int y = 0; y < result.Height; y++)
            for (int x = 0; x < result.Width; x++)
            {
                double value = 0;
                for (int layer = 0; layer < layers.Length; layer++)
                    value += layers[layer].At((x + .5) / result.Width, (y + .5) / result.Height, true).Channel(2) * weights[layer];
                result.Pixels[(y * result.Width + x) * 4 + 2] = SceneRaster.Channel(value * 1.3 - .15 * 255);
            }
            return result;
        }
    }
}
