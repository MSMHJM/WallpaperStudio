using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace WallpaperStudio
{
    internal sealed class ExportOptions
    {
        public string OutputPath;
        public int Width, Height, Fps;
        public decimal Seconds, FrameTime;
        public bool Image, Capture;
        public double? PointerX, PointerY;
        public bool HoldPointer;
        public Action<IntPtr, CancellationToken> BeforeCapture;
        public string NativeProperties;
        public double? NativeCapturedFps;
    }

    internal static class Exporter
    {
        private static readonly string AppRoot = AppDomain.CurrentDomain.BaseDirectory;
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        public static bool EngineRunning(string engine)
        {
            if (string.IsNullOrEmpty(engine)) return false;
            string folder = Path.GetDirectoryName(engine);
            foreach (string name in new[] { "wallpaper64", "wallpaper32" })
            {
                bool found = false;
                foreach (var process in Process.GetProcessesByName(name))
                {
                    using (process)
                    {
                        try { found |= StringComparer.OrdinalIgnoreCase.Equals(folder, Path.GetDirectoryName(process.MainModule.FileName)); }
                        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception) { }
                    }
                }
                if (found) return true;
            }
            return false;
        }

        public static int? ReadNativeFpsLimit(string engine)
        {
            if (string.IsNullOrEmpty(engine)) return null;
            string path = Path.Combine(Path.GetDirectoryName(engine), "config.json");
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > 8 * 1024 * 1024) return null;
                var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024, RecursionLimit = 100 };
                var settings = serializer.DeserializeObject(File.ReadAllText(path)) as IDictionary<string, object>;
                object profile;
                if (settings == null) return null;
                foreach (var pair in settings)
                {
                    if (!StringComparer.OrdinalIgnoreCase.Equals(pair.Key, Environment.UserName)) continue;
                    profile = pair.Value;
                    int limit;
                    if (int.TryParse(Convert.ToString(JsonMember(JsonMember(JsonMember(profile, "general"), "user"), "fps"), Invariant), out limit)
                        && limit >= 1 && limit <= 1000)
                        return limit;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException) { }
            return null;
        }

        private static object JsonMember(object parent, string name)
        {
            var dictionary = parent as IDictionary<string, object>;
            object value;
            return dictionary != null && dictionary.TryGetValue(name, out value) ? value : null;
        }

        public static Size? ProbeSize(string folder)
        {
            try { return SceneRenderer.Probe(folder); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException)
            {
                return null;
            }
        }

        public static void Export(WallpaperItem item, ExportOptions options, string engine, Action<int, string> progress, CancellationToken token)
        {
            if (options.Width < 2 || options.Height < 2 || options.Width > 8192 || options.Height > 8192 ||
                (long)options.Width * options.Height > 34000000)
                throw new ArgumentOutOfRangeException(nameof(options), "输出尺寸超出支持范围。");
            if (options.Fps < 1 || options.Fps > 120 || options.Seconds <= 0 || options.Seconds > 120 || options.FrameTime < 0 || options.FrameTime > 30)
                throw new ArgumentOutOfRangeException(nameof(options), "输出帧率、时长或取帧时间超出支持范围。");
            bool needsEncoder = options.Capture || !options.Image;
            var ffmpeg = needsEncoder ? FindFfmpeg() : null;
            if (needsEncoder && ffmpeg == null)
                throw new InvalidOperationException("找不到 FFmpeg。请完整解压便携包后重试。");
            string destination = Path.GetFullPath(options.OutputPath);
            string directory = Path.GetDirectoryName(destination);
            string prefix = Path.Combine(directory, ".wallpaper-" + Guid.NewGuid().ToString("N"));
            string video = prefix + ".mp4";
            string image = prefix + ".png";
            try
            {
                token.ThrowIfCancellationRequested();
                if (options.Capture)
                {
                    Capture(item, options, engine, ffmpeg, video, image, progress, token);
                }
                else
                {
                    Render(item, options, engine, ffmpeg, options.Image ? image : video, progress, token);
                }
                token.ThrowIfCancellationRequested();
                string source = options.Image ? image : video;
                DemandOutput(source);
                if (File.Exists(destination)) File.Replace(source, destination, null);
                else File.Move(source, destination);
                progress(100, "导出完成");
            }
            finally
            {
                TryDelete(video);
                TryDelete(image);
            }
        }

        private static void Render(WallpaperItem item, ExportOptions options, string engine, string ffmpeg, string output, Action<int, string> progress, CancellationToken token)
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(item.Kind, "Scene"))
                throw new NotSupportedException("这种壁纸需要小红车采集。内置渲染器支持二维场景。");
            progress(2, "正在读取场景和纹理…");
            using (var renderer = new SceneRenderer(item.DirectoryPath, engine))
            {
                token.ThrowIfCancellationRequested();
                if (options.Image)
                {
                    using (var bitmap = renderer.Render(options.Width, options.Height, (double)options.FrameTime, token))
                    {
                        token.ThrowIfCancellationRequested();
                        bitmap.Save(output, ImageFormat.Png);
                    }
                    return;
                }
                EncodeScene(renderer, options, ffmpeg, output, progress, token);
            }
        }

        private static void EncodeScene(SceneRenderer renderer, ExportOptions options, string ffmpeg, string output, Action<int, string> progress, CancellationToken token)
        {
            int frameCount = Math.Max(1, (int)Math.Round(options.Seconds * options.Fps, MidpointRounding.AwayFromZero));
            string pixelFormat = options.Width % 2 == 0 && options.Height % 2 == 0 ? "yuv420p" : "yuv444p";
            var arguments = new[] {
                "-hide_banner", "-loglevel", "error", "-y", "-f", "rawvideo", "-pixel_format", "bgra", "-video_size",
                options.Width + "x" + options.Height, "-framerate", Number(options.Fps), "-i", "pipe:0", "-an",
                "-c:v", "libx264", "-preset", "fast", "-crf", "17", "-pix_fmt", pixelFormat, "-movflags", "+faststart", output
            };
            var start = new ProcessStartInfo(ffmpeg, Args(arguments))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true,
                StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = AppRoot
            };
            using (var process = Process.Start(start))
            using (token.Register(() => StopEncoder(process)))
            {
                var diagnostics = process.StandardError.ReadToEndAsync();
                var frameBytes = new byte[checked(options.Width * options.Height * 4)];
                try
                {
                    var stream = process.StandardInput.BaseStream;
                    for (int index = 0; index < frameCount; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (index == 0 || renderer.Animated)
                        {
                            using (var bitmap = renderer.Render(options.Width, options.Height, (double)index / options.Fps, token))
                                CopyPixels(bitmap, frameBytes);
                        }
                        stream.Write(frameBytes, 0, frameBytes.Length);
                        int complete = index + 1;
                        if (complete == 1 || complete == frameCount || complete % Math.Max(1, frameCount / 100) == 0)
                            progress(4 + 90 * complete / frameCount, string.Format("正在渲染并编码 {0} / {1} 帧…", complete, frameCount));
                    }
                    stream.Close();
                }
                catch (IOException ex)
                {
                    token.ThrowIfCancellationRequested();
                    StopEncoder(process);
                    if (!process.WaitForExit(1500)) throw;
                    string detail = diagnostics.GetAwaiter().GetResult().Trim();
                    throw new IOException(detail.Length == 0 ? "FFmpeg 提前关闭了编码管道。" : detail, ex);
                }
                catch
                {
                    StopEncoder(process);
                    throw;
                }
                if (!process.WaitForExit(90000))
                {
                    StopEncoder(process);
                    throw new IOException("FFmpeg 编码收尾超时。");
                }
                token.ThrowIfCancellationRequested();
                string error = diagnostics.GetAwaiter().GetResult().Trim();
                if (process.ExitCode != 0)
                    throw new IOException(error.Length == 0 ? "FFmpeg 未完成编码。" : error);
            }
        }

        private static void StopEncoder(Process process)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        private static void CopyPixels(Bitmap bitmap, byte[] buffer)
        {
            int rowSize = bitmap.Width * 4;
            var bounds = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                if (data.Stride == rowSize)
                    Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
                else
                    for (int row = 0; row < bitmap.Height; row++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), buffer, row * rowSize, rowSize);
            }
            finally { bitmap.UnlockBits(data); }
        }

        private static void Capture(WallpaperItem item, ExportOptions options, string engine, string ffmpeg, string video, string image, Action<int, string> progress, CancellationToken token)
        {
            if (!EngineRunning(engine))
                throw new InvalidOperationException("请先启动 Wallpaper Engine，再使用窗口采集。场景壁纸也可使用便携渲染。");
            var project = Path.Combine(item.DirectoryPath, "project.json");
            var entry = item.Kind == "Scene" && File.Exists(project) ? project : item.EntryPath;
            if (string.IsNullOrEmpty(entry) || !File.Exists(entry))
                throw new InvalidOperationException("该壁纸没有可打开的项目入口。");
            var title = "Wallpaper Studio " + Guid.NewGuid().ToString("N");
            var desktop = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
            bool fitScreen = options.PointerX.HasValue || options.BeforeCapture != null;
            int toolbar = options.BeforeCapture != null ? 110 : 0;
            var scale = fitScreen
                ? Math.Min(1.0, Math.Min((double)desktop.Width / options.Width, (double)Math.Max(2, desktop.Height - toolbar) / options.Height))
                : 1.0;
            var width = Math.Max(2, (int)(options.Width * scale));
            var height = Math.Max(2, (int)(options.Height * scale));
            var x = fitScreen ? desktop.Left + (desktop.Width - width) / 2 : desktop.Left;
            IntPtr handle = IntPtr.Zero;
            Point savedCursor = new Point();
            Point captureCursor = new Point();
            bool restoreCursor = false;
            bool holding = false;
            Action maintainPointer = null;
            try
            {
                progress(4, "正在打开小红车壁纸窗口…");
                LaunchEngine(engine, "-control", "openWallpaper", "-file", entry, "-playInWindow", title, "-borderless", "true", "-activate", "true", "-x", Number(x), "-y", Number(desktop.Y), "-width", Number(width), "-height", Number(height));
                var timer = Stopwatch.StartNew();
                while (handle == IntPtr.Zero && timer.Elapsed < TimeSpan.FromSeconds(15))
                {
                    Pause(150, token);
                    handle = FindWindow(null, title);
                }
                if (handle == IntPtr.Zero)
                    throw new InvalidOperationException("找不到小红车壁纸窗口。请先启动 Wallpaper Engine，再重试。");
                SetForegroundWindow(handle);
                Pause(800, token);
                if (!string.IsNullOrWhiteSpace(options.NativeProperties))
                {
                    ApplyNativeProperties(engine, title, options.NativeProperties);
                    Pause(300, token);
                }
                if (options.PointerX.HasValue && options.PointerY.HasValue)
                {
                    captureCursor = WindowPoint(handle, options.PointerX.Value, options.PointerY.Value);
                    IntPtr target = WindowFromPoint(captureCursor);
                    if (target != handle && !IsChild(handle, target))
                        throw new InvalidOperationException("选点被其他窗口挡住了。请让壁纸窗口保持在前面再试。");
                    restoreCursor = GetCursorPos(out savedCursor);
                    maintainPointer = () =>
                    {
                        var currentTarget = WindowFromPoint(captureCursor);
                        if (currentTarget != handle && !IsChild(handle, currentTarget))
                            throw new InvalidOperationException("壁纸交互区域被遮挡，已停止采集。请保持壁纸窗口可见。");
                        Point current;
                        if (!GetCursorPos(out current) || current.X != captureCursor.X || current.Y != captureCursor.Y)
                        {
                            if (!SetCursorPos(captureCursor.X, captureCursor.Y))
                                throw new InvalidOperationException("Windows 无法将鼠标移到选定位置。");
                        }
                    };
                    maintainPointer();
                    if (options.HoldPointer)
                    {
                        mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
                        holding = true;
                    }
                    Pause(650, token);
                }
                options.BeforeCapture?.Invoke(handle, token);
                token.ThrowIfCancellationRequested();
                progress(8, "正在采集小红车壁纸窗口…");
                if (options.Image)
                {
                    string input = NativeSource(handle, options.Width, options.Height, 30) + ",hwdownload,format=bgra[wall]";
                    var args = new[] { "-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-filter_complex", input, "-map", "[wall]", "-frames:v", "1", "-threads", "1", "-update", "1", image };
                    Pause((int)(options.FrameTime * 1000), token);
                    Run(ffmpeg, args, progress, token, TimeSpan.FromSeconds(35), maintain: maintainPointer);
                }
                else
                {
                    CaptureVideo(handle, options, ffmpeg, video, ReadNativeFpsLimit(engine), progress, token, maintainPointer);
                }
            }
            finally
            {
                if (holding) mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
                Point current;
                if (restoreCursor && GetCursorPos(out current) && current.X == captureCursor.X && current.Y == captureCursor.Y)
                    SetCursorPos(savedCursor.X, savedCursor.Y);
                try { LaunchEngine(engine, "-control", "closeWallpaper", "-location", title); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException) { }
            }
        }

        private static string NativeSource(IntPtr handle, int width, int height, int captureFps)
        {
            return string.Format(Invariant,
                "gfxcapture=hwnd={0}:capture_cursor=0:max_framerate={1}:width={2}:height={3}:resize_mode=scale_aspect",
                handle.ToInt64(), captureFps, width, height);
        }

        private static void CaptureVideo(IntPtr handle, ExportOptions options, string ffmpeg, string video, int? sourceLimit, Action<int, string> progress, CancellationToken token, Action maintainPointer)
        {
            int frameCount = Math.Max(1, checked((int)Math.Round(options.Seconds * options.Fps, MidpointRounding.AwayFromZero)));
            // Leave headroom for quantization at the capture API's minimum update interval.
            int captureFps = Math.Max(60, options.Fps * 2);
            string samples = "fps=fps=" + Number(options.Fps) + ":start_time=0";
            const string download = "hwdownload,format=bgra";
            string filters = sourceLimit.HasValue && sourceLimit.Value < options.Fps
                ? download + "," + samples // Reuse the downloaded frame across duplicate output timestamps.
                : samples + "," + download; // Keep frames that will be discarded on the GPU.
            string graph = NativeSource(handle, options.Width, options.Height, captureFps) + "," + filters + "[wall]";
            string pixelFormat = options.Width % 2 == 0 && options.Height % 2 == 0 ? "yuv420p" : "yuv444p";
            var args = new[] {
                "-hide_banner", "-nostdin", "-loglevel", "level+verbose", "-nostats", "-stats_period", "0.25",
                "-progress", "pipe:1", "-y", "-filter_complex_threads", "2", "-filter_complex", graph, "-map", "[wall]",
                "-frames:v", Number(frameCount), "-fps_mode", "passthrough", "-an", "-c:v", "libx264",
                "-preset", "ultrafast", "-tune", "zerolatency", "-crf", "19", "-pix_fmt", pixelFormat,
                "-movflags", "+faststart", video
            };
            int encoded = 0;
            int sampled = 0;
            int duplicated = 0;
            Run(ffmpeg, args, progress, token, TimeSpan.FromSeconds((double)options.Seconds + 35),
                line =>
                {
                    if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line.Substring(6), out int updatedFrameCount))
                    {
                        encoded = updatedFrameCount;
                        int percent = 8 + (int)(90.0 * Math.Min(frameCount, encoded) / frameCount);
                        progress(percent, string.Format("正在采集 {0} / {1} 帧…", encoded, frameCount));
                    }
                    else if (line.Contains("Parsed_fps_") && line.Contains(" frames duplicated"))
                    {
                        var match = FpsSummary.Match(line);
                        int total, repeated;
                        if (match.Success && int.TryParse(match.Groups[1].Value, out total) && total >= sampled
                            && int.TryParse(match.Groups[2].Value, out repeated))
                        {
                            sampled = total;
                            duplicated = repeated;
                        }
                    }
                }, maintainPointer);
            if (encoded != frameCount)
                throw new InvalidOperationException(string.Format("壁纸窗口提前结束，只录到 {0} / {1} 帧。", encoded, frameCount));
            if (sampled > 0)
                options.NativeCapturedFps = (double)Math.Max(0, sampled - duplicated) * options.Fps / sampled;
        }

        private static readonly Regex FpsSummary = new Regex(@"[0-9]+ frames in, ([0-9]+) frames out; [0-9]+ frames dropped, ([0-9]+) frames duplicated", RegexOptions.CultureInvariant);

        internal static void ApplyNativeProperties(string engine, string windowTitle, string json)
        {
            if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}") return;
            string arguments = "-control applyProperties -properties RAW~(" + NativePropertyCommand.Encode(json) + ")~END -location " + Quote(windowTitle);
            using (Process.Start(new ProcessStartInfo(engine, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(engine) })) { }
        }

        private static Point WindowPoint(IntPtr handle, double x, double y)
        {
            Rect bounds;
            if (!GetClientRect(handle, out bounds) || bounds.Right <= 0 || bounds.Bottom <= 0)
                throw new InvalidOperationException("无法读取壁纸窗口的可交互区域。");
            Point point = new Point
            {
                X = Math.Max(0, Math.Min(bounds.Right - 1, (int)(x * bounds.Right))),
                Y = Math.Max(0, Math.Min(bounds.Bottom - 1, (int)(y * bounds.Bottom)))
            };
            if (!ClientToScreen(handle, ref point))
                throw new InvalidOperationException("无法定位选定的壁纸位置。");
            return point;
        }

        private static void Pause(int milliseconds, CancellationToken token)
        {
            if (token.WaitHandle.WaitOne(milliseconds)) token.ThrowIfCancellationRequested();
        }

        private static void LaunchEngine(string exe, params string[] args)
        {
            using (Process.Start(new ProcessStartInfo(exe, Args(args)) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
        }

        private static string FindFfmpeg()
        {
            var bundled = Path.Combine(AppRoot, "runtime", "ffmpeg", "ffmpeg.exe");
            if (File.Exists(bundled)) return bundled;
            foreach (string location in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                var dir = location.Trim().Trim('"');
                if (!Path.IsPathRooted(dir)) continue;
                var exe = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(exe)) return exe;
            }
            return null;
        }

        private static void Run(string exe, IEnumerable<string> args, Action<int, string> progress, CancellationToken token, TimeSpan? timeout = null, Action<string> observe = null, Action maintain = null)
        {
            var errors = new Queue<string>();
            Action<string> onLine = line =>
            {
                if (string.IsNullOrWhiteSpace(line)) return;
                observe?.Invoke(line);
                var words = line.Split(' ');
                int done, count;
                if (words.Length == 3 && words[0] == "PROGRESS" && int.TryParse(words[1], out done) && int.TryParse(words[2], out count) && count > 0)
                    progress(4 + (int)(88 * Math.Max(0d, Math.Min(1d, (double)done / count))), string.Format("正在渲染 {0} / {1} 帧…", done, count));
                else if (line != "OK" && (observe == null || line.Contains("[error]") || line.Contains("[fatal]") || line.Contains("[warning]"))) lock (errors)
                {
                    if (errors.Count == 8) errors.Dequeue();
                    errors.Enqueue(line.Length > 400 ? line.Substring(0, 400) : line);
                }
            };
            using (var process = new Process())
            {
                process.StartInfo = new ProcessStartInfo(exe, Args(args))
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    WorkingDirectory = AppRoot
                };
                process.OutputDataReceived += (sender, e) => onLine(e.Data);
                process.ErrorDataReceived += (sender, e) => onLine(e.Data);
                token.ThrowIfCancellationRequested();
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                var timer = Stopwatch.StartNew();
                try
                {
                    while (!process.WaitForExit(50))
                    {
                        token.ThrowIfCancellationRequested();
                        if (timeout.HasValue && timer.Elapsed >= timeout.Value)
                            throw new InvalidOperationException("窗口采集超时，请确认壁纸正在播放。");
                        maintain?.Invoke();
                    }
                }
                catch
                {
                    try { process.Kill(); }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                    process.WaitForExit(1500);
                    throw;
                }
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0)
                {
                    string detail;
                    lock (errors) detail = string.Join(Environment.NewLine, errors);
                    throw new InvalidOperationException("导出组件退出，代码 " + process.ExitCode + (detail.Length == 0 ? "。" : Environment.NewLine + detail));
                }
            }
        }

        private static void DemandOutput(string path)
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw new IOException("导出组件未生成有效的输出文件。");
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static string Number(decimal value) { return value.ToString(Invariant); }
        private static string Args(IEnumerable<string> arguments) { return string.Join(" ", arguments.Select(Quote)); }

        private static string Quote(string value)
        {
            var result = new StringBuilder().Append('"');
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            return result.Append('\\', slashes * 2).Append('"').ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        private struct Point { public int X, Y; }
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    }
}
