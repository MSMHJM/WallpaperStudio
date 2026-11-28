using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Map = System.Collections.Generic.Dictionary<string, object>;
using static WallpaperStudio.SceneValues;

namespace WallpaperStudio
{
    internal sealed class SceneValues
    {
        private readonly Map defaults;
        internal SceneValues(Map project)
        {
            defaults = Object(Get(Object(Get(project, "general"), "项目常规设置"), "properties"), "项目属性");
        }

        private bool TrySelected(string name, out object value)
        {
            value = null;
            return Get(defaults, name) is Map property && property.TryGetValue("value", out value);
        }

        internal object Resolve(object raw, object fallback)
        {
            if (!(raw is Map binding)) return raw ?? fallback;
            var user = Get(binding, "user");
            if (user is Map condition && Get(condition, "name") is string name && TrySelected(name, out var selected))
            {
                var expected = Get(condition, "condition");
                if (!(expected is string || expected is bool || expected is int || expected is long))
                    throw new NotSupportedException("不支持该用户属性条件。");
                return string.Equals(Text(selected, string.Empty), Text(expected, string.Empty), StringComparison.OrdinalIgnoreCase);
            }
            if (user is string property && TrySelected(property, out selected)) return selected;
            if (binding.TryGetValue("value", out var value)) return value;
            throw new NotSupportedException("不支持该场景属性绑定。");
        }

        internal double Number(object raw, double fallback) => AsNumber(Resolve(raw, fallback));
        internal static double AsNumber(object raw)
        {
            if (raw is bool flag) return flag ? 1 : 0;
            if (!double.TryParse(Text(raw, string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
                double.IsInfinity(parsed) || double.IsNaN(parsed) || Math.Abs(parsed) > 1000000)
                throw new InvalidDataException("场景数值属性无效或超出范围。");
            return parsed;
        }

        internal double[] Vector(object raw, params double[] fallback)
        {
            var value = Resolve(raw, fallback);
            var result = (double[])fallback.Clone();
            if (ReferenceEquals(value, fallback)) return result;
            if (value is string text) value = text.Replace(',', ' ').Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (!(value is object[] parts) || parts.Length < 1 || parts.Length > 4)
                throw new InvalidDataException("场景向量属性无效。");
            for (int i = 0; i < parts.Length; i++)
            {
                double number = AsNumber(parts[i]);
                if (i < result.Length) result[i] = number;
            }
            return result;
        }

        internal bool Flag(object raw, bool fallback = false)
        {
            var value = Resolve(raw, fallback);
            if (value is bool flag) return flag;
            if (value is string text)
            {
                if (text == "true" || text == "1") return true;
                if (text == "false" || text == "0") return false;
            }
            else if (value != null)
            {
                var number = AsNumber(value);
                if (number == 0 || number == 1) return number == 1;
            }
            throw new InvalidDataException("场景布尔属性无效。");
        }

        internal static object Get(Map map, string key) => map != null && map.TryGetValue(key, out var value) ? value : null;
        internal static string Text(object value, string fallback) => value == null ? fallback : Convert.ToString(value, CultureInfo.InvariantCulture);
        internal static double Unit(double value) => Math.Min(1, Math.Max(0, value));

        internal static Map Object(object value, string subject)
        {
            if (!Nonempty(value)) return new Map();
            if (value is Map map) return map;
            throw new InvalidDataException(subject + "必须是对象。");
        }

        internal static object[] Sequence(object value, string subject)
        {
            if (!Nonempty(value)) return Array.Empty<object>();
            if (value is object[] sequence) return sequence;
            throw new InvalidDataException(subject + "必须是数组。");
        }

        internal static bool Nonempty(object value)
        {
            if (value == null) return false;
            if (value is string text) return text.Length != 0;
            if (value is object[] array) return array.Length != 0;
            if (value is Map map) return map.Count != 0;
            if (value is bool flag) return flag;
            if (value is int integer) return integer != 0;
            if (value is long wide) return wide != 0;
            if (value is decimal precise) return precise != 0;
            if (value is double real) return real != 0;
            return true;
        }

        internal static void RejectScripts(object node, int depth = 0)
        {
            if (depth > 64) throw new InvalidDataException("场景数据嵌套过深。");
            if (node is Map map)
            {
                foreach (var entry in map)
                {
                    if (Nonempty(entry.Value) && (entry.Key.Equals("script", StringComparison.OrdinalIgnoreCase) ||
                        entry.Key.Equals("scripts", StringComparison.OrdinalIgnoreCase) || entry.Key.Equals("scriptproperties", StringComparison.OrdinalIgnoreCase)))
                        throw new NotSupportedException("离线渲染不支持 SceneScript。请使用 Wallpaper Engine 原生渲染。");
                    RejectScripts(entry.Value, depth + 1);
                }
            }
            else if (node is object[] array)
            {
                foreach (var entry in array) RejectScripts(entry, depth + 1);
            }
        }
    }

    internal sealed class SceneTrack
    {
        private readonly double[] fallback;
        private readonly double[] positions;
        private readonly double[][] values;
        private readonly double loop;
        internal bool Animated => positions != null;

        internal SceneTrack(SceneValues properties, object raw, params double[] defaults)
        {
            fallback = Read(properties, raw, defaults);
            var animation = Get(raw as Map, "animation");
            if (!Nonempty(animation)) return;
            if (!(animation is Map binding)) throw new NotSupportedException("不支持该时间轴属性绑定。");
            var options = Object(Get(binding, "options"), "时间轴选项");
            if (!binding.TryGetValue("frames", out var keyframes)) keyframes = Get(binding, "keyframes");
            if (!(keyframes is object[] frames) || frames.Length > 10000 || frames.Length == 0)
                throw new NotSupportedException("不支持该时间轴关键帧布局。");
            var fps = properties.Number(Get(options, "fps"), 30);
            var mode = Text(Get(options, "mode"), "once");
            if (fps <= 0 || fps > 1000 || (mode != "once" && mode != "loop"))
                throw new NotSupportedException("不支持该时间轴播放设置。");
            var points = new List<KeyValuePair<double, double[]>>(frames.Length);
            foreach (var rawFrame in frames)
            {
                if (!(rawFrame is Map frame) || !frame.TryGetValue("value", out var value) || Text(Get(frame, "interpolation"), "linear") != "linear")
                    throw new NotSupportedException("离线渲染只支持线性关键帧。");
                double time;
                if (frame.TryGetValue("time", out var position)) time = AsNumber(position);
                else if (frame.TryGetValue("frame", out position)) time = AsNumber(position) / fps;
                else throw new NotSupportedException("时间轴关键帧缺少位置。");
                points.Add(new KeyValuePair<double, double[]>(time, Read(properties, value, defaults)));
            }
            points.Sort((left, right) => left.Key.CompareTo(right.Key));
            positions = new double[points.Count];
            values = new double[points.Count][];
            for (int i = 0; i < points.Count; i++)
            {
                positions[i] = points[i].Key;
                values[i] = points[i].Value;
                if (double.IsInfinity(positions[i]) || positions[i] < 0 || (i > 0 && positions[i] == positions[i - 1]))
                    throw new NotSupportedException("时间轴关键帧位置无效。");
            }
            if (mode == "loop")
            {
                var last = positions[positions.Length - 1];
                loop = properties.Number(Get(options, "length"), last * fps) / fps;
                if (double.IsInfinity(loop) || loop <= 0 || loop < last) throw new NotSupportedException("时间轴循环长度无效。");
            }
        }

        private static double[] Read(SceneValues properties, object raw, double[] defaults) =>
            defaults.Length == 1 ? new[] { properties.Number(raw, defaults[0]) } : properties.Vector(raw, defaults);

        internal double[] At(double time)
        {
            if (!Animated) return fallback;
            if (loop > 0) time %= loop;
            int index = Array.BinarySearch(positions, time);
            if (index >= 0) return values[index];
            int right = ~index;
            if (right == 0 || right == positions.Length) return values[Math.Max(0, right - 1)];
            int left = right - 1;
            var progress = (time - positions[left]) / (positions[right] - positions[left]);
            var result = new double[fallback.Length];
            for (int i = 0; i < result.Length; i++) result[i] = values[left][i] + (values[right][i] - values[left][i]) * progress;
            return result;
        }
    }
}
