// Scene traversal and transforms adapted from WPE2M by Creator Xv.
// Copyright (c) 2026 Wallpaper Engine to Lively Converter Contributors. See LICENSE-WPE2M.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;
using static WallpaperStudio.SceneValues;

namespace WallpaperStudio
{
    internal sealed class SceneRenderer : IDisposable
    {
        private readonly SceneAssets assets;
        private readonly SceneValues properties;
        private readonly List<Layer> layers = new List<Layer>();
        private readonly Dictionary<string, Bitmap> textures = new Dictionary<string, Bitmap>(StringComparer.Ordinal);
        private readonly List<Bitmap> tintedTextures = new List<Bitmap>();
        private readonly double[] size;
        private readonly Color background;
        private long texturePixels;
        private bool disposed;
        public bool Animated { get; }

        private static Map Project(string folder)
        {
            var project = SceneAssets.ReadProject(folder);
            if (!string.Equals((Get(project, "type") as string)?.Trim(), "Scene", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("离线渲染仅支持 Scene 壁纸。");
            return project;
        }

        private static double[] Projection(Map general, SceneValues properties)
        {
            if (!(Get(general, "orthogonalprojection") is Map projection))
                throw new NotSupportedException("场景没有二维正交画布。");
            double width = properties.Number(Get(projection, "width"), 0);
            double height = properties.Number(Get(projection, "height"), 0);
            if (width < 1 || width > 32768 || height < 1 || height > 32768)
                throw new NotSupportedException("不支持该场景的正交画布尺寸。");
            return new[] { width, height };
        }

        public static Size? Probe(string folder)
        {
            try
            {
                var project = Project(folder);
                using (var source = new SceneAssets(folder, project, null))
                {
                    var data = source.ReadJson(source.SceneName, false);
                    var general = Object(Get(data, "general"), "场景常规设置");
                    var projection = Get(general, "orthogonalprojection") as Map;
                    if (Nonempty(Get(projection, "width")) && Nonempty(Get(projection, "height")))
                    {
                        var native = Projection(general, new SceneValues(project));
                        return new Size((int)Math.Round(native[0]), (int)Math.Round(native[1]));
                    }
                    var names = new HashSet<string>(StringComparer.Ordinal);
                    if (Get(data, "objects") is object[] objects)
                    {
                        for (int i = 0; i < Math.Min(objects.Length, 512); i++)
                        {
                            var obj = objects[i] as Map;
                            if (!(Get(obj, "image") is string modelName) || Equals(Get(obj, "visible"), false)) continue;
                            try
                            {
                                var model = source.ReadJson(modelName, false);
                                if (!(Get(model, "material") is string materialName)) continue;
                                var material = source.ReadJson(materialName, false);
                                if (!(Get(material, "passes") is object[] passes)) continue;
                                foreach (var pass in passes)
                                {
                                    if (Get(pass as Map, "textures") is object[] slots && slots.Length > 0 && slots[0] is string texture)
                                        names.Add(texture);
                                }
                            }
                            catch (NotSupportedException) { }
                        }
                    }
                    var largest = LargestTexture(source, names);
                    if (largest.HasValue) return largest;
                    names.Clear();
                    foreach (var name in source.PackagedNames)
                    {
                        if (name.StartsWith("materials/", StringComparison.OrdinalIgnoreCase) &&
                            name.EndsWith(".tex", StringComparison.OrdinalIgnoreCase) &&
                            !name.StartsWith("materials/effects/", StringComparison.OrdinalIgnoreCase) &&
                            !name.StartsWith("materials/masks/", StringComparison.OrdinalIgnoreCase)) names.Add(name);
                    }
                    return LargestTexture(source, names);
                }
            }
            catch (NotSupportedException) { return null; }
        }

        private static Size? LargestTexture(SceneAssets source, IEnumerable<string> names)
        {
            Size? largest = null;
            long largestArea = 0;
            foreach (var name in names)
            {
                Size? candidate;
                try { candidate = source.ReadTextureSize(name); }
                catch (NotSupportedException) { continue; }
                if (!candidate.HasValue) continue;
                Size value = candidate.Value;
                long area = (long)value.Width * value.Height;
                if (!largest.HasValue || area > largestArea || (area == largestArea && value.Width > largest.Value.Width))
                {
                    largest = value;
                    largestArea = area;
                }
            }
            return largest;
        }

        public SceneRenderer(string folder, string engine)
        {
            var project = Project(folder);
            properties = new SceneValues(project);
            assets = new SceneAssets(folder, project, engine);
            try
            {
                var data = assets.ReadJson(assets.SceneName, false);
                RejectScripts(data);
                var general = Object(Get(data, "general"), "场景常规设置");
                size = Projection(general, properties);
                foreach (var key in new[] { "hdr", "bloom", "cameraparallax", "camerashake" })
                    if (properties.Flag(Get(general, key))) throw new NotSupportedException("离线渲染不支持场景设置 " + key + "。");
                if (properties.Number(Get(general, "zoom"), 1) != 1) throw new NotSupportedException("离线渲染不支持镜头缩放。");
                var clear = properties.Flag(Get(general, "clearenabled"), true)
                    ? properties.Vector(Get(general, "clearcolor"), 0, 0, 0) : new double[3];
                background = Color.FromArgb(SceneRaster.Channel(clear[0] * 255), SceneRaster.Channel(clear[1] * 255), SceneRaster.Channel(clear[2] * 255));
                if (!(Get(data, "objects") is object[] objects) || objects.Length > 512)
                    throw new NotSupportedException("不支持该场景的对象数量或布局。");
                foreach (object raw in objects)
                {
                    if (!(raw is Map item)) throw new InvalidDataException("场景对象格式无效。");
                    if (!properties.Flag(Get(item, "visible"), true)) continue;
                    if (item.ContainsKey("sound") && !Nonempty(Get(item, "image"))) continue;
                    foreach (var key in new[] { "model", "instance", "particle", "light", "text", "shape", "parent", "perspective", "animationlayers", "castshadow" })
                        if (Nonempty(Get(item, key))) throw new NotSupportedException("离线渲染不支持场景对象类型 " + key + "。");
                    if (!(Get(item, "image") is string path)) throw new NotSupportedException("离线渲染仅支持图像对象。");
                    if (path.StartsWith("models/util/", StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException("离线渲染不支持内置合成模型 " + path + "。");
                    var layer = LoadLayer(item, path);
                    layers.Add(layer);
                    Animated |= layer.Animated;
                }
                if (layers.Count == 0) throw new NotSupportedException("场景中没有可渲染的图像对象。");
            }
            catch { Dispose(); throw; }
        }

        private Bitmap Texture(string name)
        {
            if (textures.TryGetValue(name, out var texture)) return texture;
            texture = assets.ReadTexture(name);
            try { ReserveTexture(texture.Width, texture.Height); }
            catch { texture.Dispose(); throw; }
            textures.Add(name, texture);
            return texture;
        }

        private void ReserveTexture(int width, int height)
        {
            texturePixels += (long)width * height;
            if (texturePixels > 64000000) throw new NotSupportedException("场景纹理超过离线渲染的大小限制。");
        }

        private Layer LoadLayer(Map item, string path)
        {
            var model = assets.ReadJson(path);
            RejectScripts(model);
            foreach (var key in new[] { "mesh", "puppet", "model" })
                if (Nonempty(Get(model, key))) throw new NotSupportedException("离线渲染不支持网格或骨骼模型。");
            if (!(Get(model, "material") is string materialName)) throw new InvalidDataException("图像模型的材质路径无效。");
            var material = assets.ReadJson(materialName);
            RejectScripts(material);
            if (!(Get(material, "passes") is object[] passes) || passes.Length != 1 || !(passes[0] is Map pass))
                throw new NotSupportedException("离线渲染不支持多通道材质。");
            string shader = Text(Get(pass, "shader"), "genericimage");
            if (shader != "genericimage" && shader != "genericimage2" && shader != "genericimage3" && shader != "genericimage4")
                throw new NotSupportedException("离线渲染不支持自定义着色器 " + shader + "。");
            foreach (var option in Object(Get(pass, "combos"), "材质着色器选项"))
                if (!option.Key.Equals("version", StringComparison.OrdinalIgnoreCase) && Nonempty(option.Value))
                    throw new NotSupportedException("离线渲染不支持材质着色器选项 " + option.Key + "。");
            if (Text(Get(pass, "depthtest"), "disabled") != "disabled" || Text(Get(pass, "depthwrite"), "disabled") != "disabled" ||
                Nonempty(Get(pass, "constantshadervalues"))) throw new NotSupportedException("离线渲染不支持该材质状态。");
            if (!(Get(pass, "textures") is object[] slots) || slots.Length != 1 || !(slots[0] is string textureName) || textureName.Length == 0)
                throw new NotSupportedException("材质必须引用一张纹理。");
            var image = Texture(textureName);
            var effects = Sequence(Get(item, "effects"), "场景效果");
            if (effects.Length > 16) throw new NotSupportedException("不支持该效果链长度。");
            var active = new List<SceneEffect>();
            foreach (var raw in effects)
            {
                if (!(raw is Map effect)) throw new InvalidDataException("场景效果格式无效。");
                if (!properties.Flag(Get(effect, "visible"), true)) continue;
                var reference = Get(effect, "file") as string;
                if (reference != "effects/clouds/effect.json" && reference != "effects/waterripple/effect.json")
                    throw new NotSupportedException("离线渲染不支持场景效果 " + (reference ?? "（无路径）") + "。");
                active.Add(new SceneEffect(reference == "effects/clouds/effect.json", Get(effect, "passes"), properties, EffectTexture));
            }
            var blend = Text(Get(pass, "blending"), "translucent");
            if (blend != "translucent" && blend != "normal" && blend != "additive")
                throw new NotSupportedException("离线渲染不支持混合模式 " + blend + "。");
            double mode = properties.Number(Get(item, "colorBlendMode"), 0);
            if (mode != 0 && mode != 12) throw new NotSupportedException("离线渲染不支持该颜色混合模式。");
            var alignment = properties.Resolve(Get(item, "alignment"), "center") as string;
            if (!Alignments.TryGetValue(alignment ?? string.Empty, out var anchor))
                throw new NotSupportedException("离线渲染不支持该对齐方式。");
            if (layers.Count > 0 && properties.Flag(Get(item, "copybackground")))
                throw new NotSupportedException("离线渲染不支持读取已合成的背景图层。");
            foreach (var key in new[] { "size", "color", "brightness", "visible", "alignment", "colorBlendMode" })
                if (Nonempty(Get(Get(item, key) as Map, "animation")))
                    throw new NotSupportedException("离线渲染不支持该属性的动画 " + key + "。");
            var tint = properties.Vector(Get(item, "color"), 1, 1, 1);
            var brightness = properties.Number(Get(item, "brightness"), 1);
            for (int i = 0; i < tint.Length; i++) tint[i] = Math.Max(0, tint[i] * brightness);
            if (tint[0] != 1 || tint[1] != 1 || tint[2] != 1 || mode == 12)
            {
                ReserveTexture(image.Width, image.Height);
                image = SceneRaster.Tint(image, tint, mode == 12);
                tintedTextures.Add(image);
            }
            var layerSize = properties.Vector(Get(item, "size"), image.Width, image.Height);
            if (layerSize[0] <= 0 || layerSize[1] <= 0) throw new NotSupportedException("场景图像尺寸无效。");
            return new Layer(image, layerSize, anchor, blend == "additive", active,
                new SceneTrack(properties, Get(item, "origin"), size[0] / 2, size[1] / 2, 0),
                new SceneTrack(properties, Get(item, "scale"), 1, 1, 1),
                new SceneTrack(properties, Get(item, "angles"), 0, 0, 0),
                new SceneTrack(properties, Get(item, "alpha"), 1));
        }

        private readonly Dictionary<string, SceneRaster> effectTextures = new Dictionary<string, SceneRaster>(StringComparer.Ordinal);

        private SceneRaster EffectTexture(string name)
        {
            if (effectTextures.TryGetValue(name, out var raster)) return raster;
            var image = Texture(name);
            ReserveTexture(image.Width, image.Height);
            raster = SceneRaster.Read(image);
            effectTextures.Add(name, raster);
            return raster;
        }

        public Bitmap Render(int width, int height, double time, CancellationToken token)
        {
            if (disposed) throw new ObjectDisposedException(nameof(SceneRenderer));
            if (width < 1 || width > 8192 || height < 1 || height > 8192 || (long)width * height > 34000000)
                throw new ArgumentOutOfRangeException(nameof(width), "离线画面不能超过 8192 像素边长或 3400 万像素。");
            if (double.IsNaN(time) || double.IsInfinity(time) || time < 0 || time > 3600)
                throw new ArgumentOutOfRangeException(nameof(time));
            token.ThrowIfCancellationRequested();
            var canvas = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            try
            {
                using (var graphics = Graphics.FromImage(canvas)) graphics.Clear(background);
                foreach (var layer in layers)
                {
                    token.ThrowIfCancellationRequested();
                    layer.Draw(canvas, time, size, token);
                }
                return canvas;
            }
            catch { canvas.Dispose(); throw; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            foreach (var texture in textures.Values) texture.Dispose();
            foreach (var texture in tintedTextures) texture.Dispose();
            textures.Clear();
            tintedTextures.Clear();
            effectTextures.Clear();
            layers.Clear();
            assets.Dispose();
        }

        private static readonly Dictionary<string, PointF> Alignments = new Dictionary<string, PointF>(StringComparer.Ordinal)
        {
            { "center", new PointF(0, 0) }, { "left", new PointF(.5f, 0) }, { "right", new PointF(-.5f, 0) },
            { "top", new PointF(0, -.5f) }, { "bottom", new PointF(0, .5f) }, { "topleft", new PointF(.5f, -.5f) },
            { "topright", new PointF(-.5f, -.5f) }, { "bottomleft", new PointF(.5f, .5f) }, { "bottomright", new PointF(-.5f, .5f) }
        };

        private sealed class Layer
        {
            private readonly Bitmap texture;
            private readonly double[] size;
            private readonly PointF anchor;
            private readonly bool additive;
            private readonly List<SceneEffect> effects;
            private readonly SceneTrack origin, scale, angles, alpha;

            public Layer(Bitmap texture, double[] size, PointF anchor, bool additive, List<SceneEffect> effects,
                SceneTrack origin, SceneTrack scale, SceneTrack angles, SceneTrack alpha)
            {
                this.texture = texture;
                this.size = size;
                this.anchor = anchor;
                this.additive = additive;
                this.effects = effects;
                this.origin = origin;
                this.scale = scale;
                this.angles = angles;
                this.alpha = alpha;
            }

            public bool Animated => effects.Count > 0 || origin.Animated || scale.Animated || angles.Animated || alpha.Animated;

            public void Draw(Bitmap canvas, double time, double[] sceneSize, CancellationToken token)
            {
                var position = origin.At(time);
                var scaling = scale.At(time);
                var rotation = angles.At(time);
                if (Math.Abs(rotation[0]) > .0001 || Math.Abs(rotation[1]) > .0001)
                    throw new NotSupportedException("离线渲染不支持 3D 图像旋转。");
                double opacity = Unit(alpha.At(time)[0]);
                double width = size[0] * scaling[0], height = size[1] * scaling[1];
                double sx = canvas.Width / sceneSize[0], sy = canvas.Height / sceneSize[1];
                if (opacity == 0 || Math.Abs(width * sx) < .01 || Math.Abs(height * sy) < .01) return;
                double cos = Math.Cos(rotation[2]), sin = Math.Sin(rotation[2]);
                PointF ProjectPoint(double u, double v)
                {
                    double x = width * (u + anchor.X), y = height * (v + anchor.Y);
                    return new PointF((float)((position[0] + cos * x - sin * y) * sx),
                        (float)((sceneSize[1] - position[1] - sin * x - cos * y) * sy));
                }
                var points = new[] { ProjectPoint(-.5, .5), ProjectPoint(.5, .5), ProjectPoint(-.5, -.5) };
                var bounds = ClipBounds(points, ProjectPoint(.5, -.5), canvas.Size);
                if (bounds.IsEmpty) return;
                Bitmap working = texture;
                try
                {
                    if (effects.Count > 0)
                    {
                        double pw = Math.Abs(width * sx), ph = Math.Abs(height * sy);
                        double shrink = Math.Min(1, Math.Min(1920 / pw, 1080 / ph));
                        int workWidth = Math.Max(1, (int)Math.Round(pw * shrink));
                        int workHeight = Math.Max(1, (int)Math.Round(ph * shrink));
                        if (texture.Width != workWidth || texture.Height != workHeight)
                            working = SceneRaster.Resize(texture, workWidth, workHeight);
                        foreach (var effect in effects)
                        {
                            var updated = effect.Render(working, time, token);
                            if (!ReferenceEquals(working, texture)) working.Dispose();
                            working = updated;
                        }
                    }
                    if (!additive) Paint(canvas, working, points, opacity);
                    else
                    {
                        using (var overlay = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb))
                        {
                            for (int i = 0; i < points.Length; i++) points[i] = new PointF(points[i].X - bounds.X, points[i].Y - bounds.Y);
                            Paint(overlay, working, points, opacity);
                            SceneRaster.Add(canvas, bounds, overlay, token);
                        }
                    }
                }
                finally { if (!ReferenceEquals(working, texture)) working.Dispose(); }
            }

            private static Rectangle ClipBounds(PointF[] points, PointF last, Size canvas)
            {
                float left = last.X, right = last.X, top = last.Y, bottom = last.Y;
                foreach (var point in points)
                {
                    left = Math.Min(left, point.X);
                    right = Math.Max(right, point.X);
                    top = Math.Min(top, point.Y);
                    bottom = Math.Max(bottom, point.Y);
                }
                if (right <= 0 || bottom <= 0 || left >= canvas.Width || top >= canvas.Height) return Rectangle.Empty;
                return Rectangle.FromLTRB((int)Math.Max(0, Math.Floor(left)), (int)Math.Max(0, Math.Floor(top)),
                    (int)Math.Min(canvas.Width, Math.Ceiling(right)), (int)Math.Min(canvas.Height, Math.Ceiling(bottom)));
            }

            private static void Paint(Bitmap canvas, Bitmap image, PointF[] points, double opacity)
            {
                using (var graphics = Graphics.FromImage(canvas))
                using (var attributes = new ImageAttributes())
                {
                    graphics.InterpolationMode = InterpolationMode.Bilinear;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    if (opacity < 1) attributes.SetColorMatrix(new ColorMatrix { Matrix33 = (float)opacity });
                    graphics.DrawImage(image, points, new RectangleF(0, 0, image.Width, image.Height), GraphicsUnit.Pixel, attributes);
                }
            }
        }
    }
}
