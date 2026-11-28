using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace WallpaperStudio;

internal static class Exporter
{
	private struct Rect
	{
		public int Left;

		public int Top;

		public int Right;

		public int Bottom;
	}

	private struct Point
	{
		public int X;

		public int Y;
	}

	private static readonly string AppRoot = AppDomain.CurrentDomain.BaseDirectory;

	private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

	private static readonly Regex FpsSummary = new Regex("[0-9]+ frames in, ([0-9]+) frames out; [0-9]+ frames dropped, ([0-9]+) frames duplicated", RegexOptions.CultureInvariant);

	private static readonly Regex NativePropertiesFormat = new Regex("\\A\\{\\s*(?:\"[A-Za-z0-9_]{1,64}\"\\s*:\\s*(?:true|false|-?(?:0|[1-9][0-9]*)(?:\\.[0-9]+)?(?:[eE][+-]?[0-9]+)?))(?:\\s*,\\s*\"[A-Za-z0-9_]{1,64}\"\\s*:\\s*(?:true|false|-?(?:0|[1-9][0-9]*)(?:\\.[0-9]+)?(?:[eE][+-]?[0-9]+)?))*\\s*\\}\\z", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100.0));

	public static bool EngineRunning(string engine)
	{
		if (string.IsNullOrEmpty(engine))
		{
			return false;
		}
		string directoryName = Path.GetDirectoryName(engine);
		string[] array = new string[2] { "wallpaper64", "wallpaper32" };
		foreach (string processName in array)
		{
			bool flag = false;
			Process[] processesByName = Process.GetProcessesByName(processName);
			foreach (Process process in processesByName)
			{
				using (process)
				{
					try
					{
						flag |= StringComparer.OrdinalIgnoreCase.Equals(directoryName, Path.GetDirectoryName(process.MainModule.FileName));
					}
					catch (Exception ex) when (ex is InvalidOperationException || ex is Win32Exception)
					{
					}
				}
			}
			if (flag)
			{
				return true;
			}
		}
		return false;
	}

	public static int? ReadNativeFpsLimit(string engine)
	{
		if (string.IsNullOrEmpty(engine))
		{
			return null;
		}
		string text = Path.Combine(Path.GetDirectoryName(engine), "config.json");
		try
		{
			FileInfo fileInfo = new FileInfo(text);
			if (!fileInfo.Exists || fileInfo.Length > 8388608)
			{
				return null;
			}
			if (!(new JavaScriptSerializer
			{
				MaxJsonLength = 8388608,
				RecursionLimit = 100
			}.DeserializeObject(File.ReadAllText(text)) is IDictionary<string, object> dictionary))
			{
				return null;
			}
			foreach (KeyValuePair<string, object> item in dictionary)
			{
				if (StringComparer.OrdinalIgnoreCase.Equals(item.Key, Environment.UserName) && int.TryParse(Convert.ToString(JsonMember(JsonMember(JsonMember(item.Value, "general"), "user"), "fps"), Invariant), out var result) && result >= 1 && result <= 1000)
				{
					return result;
				}
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
		{
		}
		return null;
	}

	private static object JsonMember(object parent, string name)
	{
		if (!(parent is IDictionary<string, object> dictionary) || !dictionary.TryGetValue(name, out var value))
		{
			return null;
		}
		return value;
	}

	public static Size? ProbeSize(string folder)
	{
		string text = Path.Combine(AppRoot, "runtime", "python", "python.exe");
		string text2 = Path.Combine(AppRoot, "renderer", "render.py");
		if (!File.Exists(text) || !File.Exists(text2))
		{
			return null;
		}
		try
		{
			using Process process = Process.Start(new ProcessStartInfo(text, Args(new string[6] { "-I", "-X", "utf8", text2, "--probe", folder }))
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				WorkingDirectory = AppRoot,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			});
			Task<string> task = process.StandardOutput.ReadToEndAsync();
			process.BeginErrorReadLine();
			if (!process.WaitForExit(7000))
			{
				process.Kill();
				return null;
			}
			string[] array = task.GetAwaiter().GetResult().Trim()
				.Split(' ');
			if (array.Length == 3 && array[0] == "SIZE" && int.TryParse(array[1], out var result) && int.TryParse(array[2], out var result2) && result > 0 && result2 > 0)
			{
				return new Size(result, result2);
			}
		}
		catch (Exception ex) when (ex is IOException || ex is InvalidOperationException || ex is Win32Exception)
		{
		}
		return null;
	}

	public static void Export(WallpaperItem item, ExportOptions options, string engine, Action<int, string> progress, CancellationToken token)
	{
		string text = FindFfmpeg();
		if (text == null)
		{
			throw new InvalidOperationException("找不到 FFmpeg。请完整解压便携包后重试。");
		}
		string fullPath = Path.GetFullPath(options.OutputPath);
		string text2 = Path.Combine(Path.GetDirectoryName(fullPath), ".wallpaper-" + Guid.NewGuid().ToString("N"));
		string text3 = text2 + ".mp4";
		string text4 = text2 + ".png";
		try
		{
			token.ThrowIfCancellationRequested();
			if (options.Capture)
			{
				Capture(item, options, engine, text, text3, text4, progress, token);
			}
			else
			{
				Render(item, options, engine, text, options.Image ? text4 : text3, progress, token);
			}
			token.ThrowIfCancellationRequested();
			string text5 = (options.Image ? text4 : text3);
			DemandOutput(text5);
			if (File.Exists(fullPath))
			{
				File.Replace(text5, fullPath, null);
			}
			else
			{
				File.Move(text5, fullPath);
			}
			progress(100, "导出完成");
		}
		finally
		{
			TryDelete(text3);
			TryDelete(text4);
		}
	}

	private static void Render(WallpaperItem item, ExportOptions options, string engine, string ffmpeg, string output, Action<int, string> progress, CancellationToken token)
	{
		string text = Path.Combine(AppRoot, "runtime", "python", "python.exe");
		string text2 = Path.Combine(AppRoot, "renderer", "render.py");
		if (!File.Exists(text) || !File.Exists(text2))
		{
			throw new InvalidOperationException("找不到便携渲染组件。请完整解压便携包后重试。");
		}
		progress(2, "正在初始化渲染器…");
		List<string> list = new List<string>
		{
			"-I",
			"-X",
			"utf8",
			"-u",
			text2,
			"--kind",
			item.Kind,
			"--input",
			item.DirectoryPath,
			"--output",
			output,
			"--width",
			Number(options.Width),
			"--height",
			Number(options.Height),
			"--fps",
			Number(options.Fps),
			"--seconds",
			Number(options.Seconds),
			"--ffmpeg",
			ffmpeg
		};
		if (!string.IsNullOrEmpty(engine))
		{
			list.AddRange(new string[2]
			{
				"--engine",
				Path.GetDirectoryName(engine)
			});
		}
		if (options.Image)
		{
			list.AddRange(new string[2]
			{
				"--image-at",
				Number(options.FrameTime)
			});
		}
		Run(text, list, progress, token);
	}

	private static void Capture(WallpaperItem item, ExportOptions options, string engine, string ffmpeg, string video, string image, Action<int, string> progress, CancellationToken token)
	{
		if (!EngineRunning(engine))
		{
			throw new InvalidOperationException("请先启动 Wallpaper Engine，再使用窗口采集。场景壁纸也可使用便携渲染。");
		}
		string text = Path.Combine(item.DirectoryPath, "project.json");
		string text2 = ((item.Kind == "Scene" && File.Exists(text)) ? text : item.EntryPath);
		if (string.IsNullOrEmpty(text2) || !File.Exists(text2))
		{
			throw new InvalidOperationException("该壁纸没有可打开的项目入口。");
		}
		string text3 = "Wallpaper Studio " + Guid.NewGuid().ToString("N");
		Rectangle workingArea = Screen.PrimaryScreen.WorkingArea;
		bool num = options.PointerX.HasValue || options.BeforeCapture != null;
		int num2 = ((options.BeforeCapture != null) ? 110 : 0);
		double num3 = (num ? Math.Min(1.0, Math.Min((double)workingArea.Width / (double)options.Width, (double)Math.Max(2, workingArea.Height - num2) / (double)options.Height)) : 1.0);
		int num4 = Math.Max(2, (int)((double)options.Width * num3));
		int num5 = Math.Max(2, (int)((double)options.Height * num3));
		int num6 = (num ? (workingArea.Left + (workingArea.Width - num4) / 2) : workingArea.Left);
		IntPtr handle = IntPtr.Zero;
		Point point = default(Point);
		Point captureCursor = default(Point);
		bool flag = false;
		bool flag2 = false;
		Action action = null;
		try
		{
			progress(4, "正在打开小红车壁纸窗口…");
			LaunchEngine(engine, "-control", "openWallpaper", "-file", text2, "-playInWindow", text3, "-borderless", "true", "-activate", "true", "-x", Number(num6), "-y", Number(workingArea.Y), "-width", Number(num4), "-height", Number(num5));
			Stopwatch stopwatch = Stopwatch.StartNew();
			while (handle == IntPtr.Zero && stopwatch.Elapsed < TimeSpan.FromSeconds(15.0))
			{
				Pause(150, token);
				handle = FindWindow(null, text3);
			}
			if (handle == IntPtr.Zero)
			{
				throw new InvalidOperationException("找不到小红车壁纸窗口。请先启动 Wallpaper Engine，再重试。");
			}
			SetForegroundWindow(handle);
			Pause(800, token);
			if (!string.IsNullOrWhiteSpace(options.NativeProperties))
			{
				ApplyNativeProperties(engine, text3, options.NativeProperties);
				Pause(300, token);
			}
			if (options.PointerX.HasValue && options.PointerY.HasValue)
			{
				captureCursor = WindowPoint(handle, options.PointerX.Value, options.PointerY.Value);
				IntPtr intPtr = WindowFromPoint(captureCursor);
				if (intPtr != handle && !IsChild(handle, intPtr))
				{
					throw new InvalidOperationException("选点被其他窗口挡住了。请让壁纸窗口保持在前面再试。");
				}
				flag = GetCursorPos(out point);
				action = delegate
				{
					IntPtr intPtr2 = WindowFromPoint(captureCursor);
					if (intPtr2 != handle && !IsChild(handle, intPtr2))
					{
						throw new InvalidOperationException("壁纸交互区域被遮挡，已停止采集。请保持壁纸窗口可见。");
					}
					if ((!GetCursorPos(out var point3) || point3.X != captureCursor.X || point3.Y != captureCursor.Y) && !SetCursorPos(captureCursor.X, captureCursor.Y))
					{
						throw new InvalidOperationException("Windows 无法将鼠标移到选定位置。");
					}
				};
				action();
				if (options.HoldPointer)
				{
					mouse_event(2u, 0u, 0u, 0u, UIntPtr.Zero);
					flag2 = true;
				}
				Pause(650, token);
			}
			options.BeforeCapture?.Invoke(handle, token);
			token.ThrowIfCancellationRequested();
			progress(8, "正在采集小红车壁纸窗口…");
			if (options.Image)
			{
				string text4 = NativeSource(handle, options.Width, options.Height, 30) + ",hwdownload,format=bgra[wall]";
				string[] args = new string[16]
				{
					"-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-filter_complex", text4, "-map", "[wall]", "-frames:v",
					"1", "-threads", "1", "-update", "1", image
				};
				Pause((int)(options.FrameTime * 1000m), token);
				Run(ffmpeg, args, progress, token, TimeSpan.FromSeconds(35.0), null, action);
			}
			else
			{
				CaptureVideo(handle, options, ffmpeg, video, ReadNativeFpsLimit(engine), progress, token, action);
			}
		}
		finally
		{
			if (flag2)
			{
				mouse_event(4u, 0u, 0u, 0u, UIntPtr.Zero);
			}
			if (flag && GetCursorPos(out var point2) && point2.X == captureCursor.X && point2.Y == captureCursor.Y)
			{
				SetCursorPos(point.X, point.Y);
			}
			try
			{
				LaunchEngine(engine, "-control", "closeWallpaper", "-location", text3);
			}
			catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is IOException)
			{
			}
		}
	}

	private static string NativeSource(IntPtr handle, int width, int height, int captureFps)
	{
		return string.Format(Invariant, "gfxcapture=hwnd={0}:capture_cursor=0:max_framerate={1}:width={2}:height={3}:resize_mode=scale_aspect", handle.ToInt64(), captureFps, width, height);
	}

	private static void CaptureVideo(IntPtr handle, ExportOptions options, string ffmpeg, string video, int? sourceLimit, Action<int, string> progress, CancellationToken token, Action maintainPointer)
	{
		int frameCount = Math.Max(1, (int)Math.Round(options.Seconds * (decimal)options.Fps, MidpointRounding.AwayFromZero));
		int captureFps = Math.Max(60, options.Fps * 2);
		string text = "fps=fps=" + Number(options.Fps) + ":start_time=0";
		string text2 = ((sourceLimit.HasValue && sourceLimit.Value < options.Fps) ? ("hwdownload,format=bgra," + text) : (text + ",hwdownload,format=bgra"));
		string text3 = NativeSource(handle, options.Width, options.Height, captureFps) + "," + text2 + "[wall]";
		string text4 = ((options.Width % 2 == 0 && options.Height % 2 == 0) ? "yuv420p" : "yuv444p");
		string[] args = new string[34]
		{
			"-hide_banner",
			"-nostdin",
			"-loglevel",
			"level+verbose",
			"-nostats",
			"-stats_period",
			"0.25",
			"-progress",
			"pipe:1",
			"-y",
			"-filter_complex_threads",
			"2",
			"-filter_complex",
			text3,
			"-map",
			"[wall]",
			"-frames:v",
			Number(frameCount),
			"-fps_mode",
			"passthrough",
			"-an",
			"-c:v",
			"libx264",
			"-preset",
			"ultrafast",
			"-tune",
			"zerolatency",
			"-crf",
			"19",
			"-pix_fmt",
			text4,
			"-movflags",
			"+faststart",
			video
		};
		int encoded = 0;
		int sampled = 0;
		int duplicated = 0;
		Run(ffmpeg, args, progress, token, TimeSpan.FromSeconds((double)options.Seconds + 35.0), delegate(string line)
		{
			if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line.Substring(6), out var result))
			{
				encoded = result;
				int arg = 8 + (int)(90.0 * (double)Math.Min(frameCount, encoded) / (double)frameCount);
				progress(arg, $"正在采集 {encoded} / {frameCount} 帧…");
			}
			else if (line.Contains("Parsed_fps_") && line.Contains(" frames duplicated"))
			{
				Match match = FpsSummary.Match(line);
				if (match.Success && int.TryParse(match.Groups[1].Value, out var result2) && result2 >= sampled && int.TryParse(match.Groups[2].Value, out var result3))
				{
					sampled = result2;
					duplicated = result3;
				}
			}
		}, maintainPointer);
		if (encoded != frameCount)
		{
			throw new InvalidOperationException($"壁纸窗口提前结束，只录到 {encoded} / {frameCount} 帧。");
		}
		if (sampled > 0)
		{
			options.NativeCapturedFps = (double)Math.Max(0, sampled - duplicated) * (double)options.Fps / (double)sampled;
		}
	}

	internal static void ApplyNativeProperties(string engine, string windowTitle, string json)
	{
		if (string.IsNullOrWhiteSpace(json) || json.Trim() == "{}")
		{
			return;
		}
		if (json.Length > 8192 || !NativePropertiesFormat.IsMatch(json))
		{
			throw new ArgumentException("小红车壁纸属性必须由有效的属性名和数值或开关组成。", "json");
		}
		string arguments = "-control applyProperties -properties RAW~(" + json + ")~END -location " + Quote(windowTitle);
		using (Process.Start(new ProcessStartInfo(engine, arguments)
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(engine)
		}))
		{
		}
	}

	private static Point WindowPoint(IntPtr handle, double x, double y)
	{
		if (!GetClientRect(handle, out var rect) || rect.Right <= 0 || rect.Bottom <= 0)
		{
			throw new InvalidOperationException("无法读取壁纸窗口的可交互区域。");
		}
		Point point = new Point
		{
			X = Math.Max(0, Math.Min(rect.Right - 1, (int)(x * (double)rect.Right))),
			Y = Math.Max(0, Math.Min(rect.Bottom - 1, (int)(y * (double)rect.Bottom)))
		};
		if (!ClientToScreen(handle, ref point))
		{
			throw new InvalidOperationException("无法定位选定的壁纸位置。");
		}
		return point;
	}

	private static void Pause(int milliseconds, CancellationToken token)
	{
		if (token.WaitHandle.WaitOne(milliseconds))
		{
			token.ThrowIfCancellationRequested();
		}
	}

	private static void LaunchEngine(string exe, params string[] args)
	{
		using (Process.Start(new ProcessStartInfo(exe, Args(args))
		{
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(exe)
		}))
		{
		}
	}

	private static string FindFfmpeg()
	{
		string text = Path.Combine(AppRoot, "runtime", "ffmpeg", "ffmpeg.exe");
		if (File.Exists(text))
		{
			return text;
		}
		string[] array = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
		for (int i = 0; i < array.Length; i++)
		{
			string text2 = array[i].Trim().Trim('"');
			if (Path.IsPathRooted(text2))
			{
				string text3 = Path.Combine(text2, "ffmpeg.exe");
				if (File.Exists(text3))
				{
					return text3;
				}
			}
		}
		return null;
	}

	private static void Run(string exe, IEnumerable<string> args, Action<int, string> progress, CancellationToken token, TimeSpan? timeout = null, Action<string> observe = null, Action maintain = null)
	{
		Queue<string> errors = new Queue<string>();
		Action<string> onLine = delegate(string line)
		{
			if (!string.IsNullOrWhiteSpace(line))
			{
				observe?.Invoke(line);
				string[] array = line.Split(' ');
				if (array.Length == 3 && array[0] == "PROGRESS" && int.TryParse(array[1], out var result) && int.TryParse(array[2], out var result2) && result2 > 0)
				{
					progress(4 + (int)(88.0 * Math.Max(0.0, Math.Min(1.0, (double)result / (double)result2))), $"正在渲染 {result} / {result2} 帧…");
				}
				else if (line != "OK" && (observe == null || line.Contains("[error]") || line.Contains("[fatal]") || line.Contains("[warning]")))
				{
					lock (errors)
					{
						if (errors.Count == 8)
						{
							errors.Dequeue();
						}
						errors.Enqueue((line.Length > 400) ? line.Substring(0, 400) : line);
					}
				}
			}
		};
		using Process process = new Process();
		process.StartInfo = new ProcessStartInfo(exe, Args(args))
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8,
			WorkingDirectory = AppRoot
		};
		process.StartInfo.EnvironmentVariables["PYTHONUTF8"] = "1";
		process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
		{
			onLine(e.Data);
		};
		process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
		{
			onLine(e.Data);
		};
		token.ThrowIfCancellationRequested();
		process.Start();
		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
		Stopwatch stopwatch = Stopwatch.StartNew();
		try
		{
			while (!process.WaitForExit(50))
			{
				token.ThrowIfCancellationRequested();
				if (timeout.HasValue && stopwatch.Elapsed >= timeout.Value)
				{
					throw new InvalidOperationException("窗口采集超时，请确认壁纸正在播放。");
				}
				maintain?.Invoke();
			}
		}
		catch
		{
			try
			{
				process.Kill();
			}
			catch (InvalidOperationException)
			{
			}
			catch (Win32Exception)
			{
			}
			process.WaitForExit(1500);
			throw;
		}
		process.WaitForExit();
		token.ThrowIfCancellationRequested();
		if (process.ExitCode != 0)
		{
			string text;
			lock (errors)
			{
				text = string.Join(Environment.NewLine, errors);
			}
			throw new InvalidOperationException("导出组件退出，代码 " + process.ExitCode + ((text.Length == 0) ? "。" : (Environment.NewLine + text)));
		}
	}

	private static void DemandOutput(string path)
	{
		if (!File.Exists(path) || new FileInfo(path).Length == 0L)
		{
			throw new IOException("导出组件未生成有效的输出文件。");
		}
	}

	private static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	private static string Number(decimal value)
	{
		return value.ToString(Invariant);
	}

	private static string Args(IEnumerable<string> arguments)
	{
		return string.Join(" ", arguments.Select(Quote));
	}

	private static string Quote(string value)
	{
		StringBuilder stringBuilder = new StringBuilder().Append('"');
		int num = 0;
		foreach (char c in value)
		{
			if (c == '\\')
			{
				num++;
				continue;
			}
			stringBuilder.Append('\\', (c == '"') ? (num * 2 + 1) : num).Append(c);
			num = 0;
		}
		return stringBuilder.Append('\\', num * 2).Append('"').ToString();
	}

	[DllImport("user32.dll")]
	private static extern bool GetClientRect(IntPtr window, out Rect rect);

	[DllImport("user32.dll")]
	private static extern bool ClientToScreen(IntPtr window, ref Point point);

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out Point point);

	[DllImport("user32.dll")]
	private static extern bool SetCursorPos(int x, int y);

	[DllImport("user32.dll")]
	private static extern IntPtr WindowFromPoint(Point point);

	[DllImport("user32.dll")]
	private static extern bool IsChild(IntPtr parent, IntPtr child);

	[DllImport("user32.dll")]
	private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern IntPtr FindWindow(string className, string title);

	[DllImport("user32.dll")]
	private static extern bool SetForegroundWindow(IntPtr window);
}
