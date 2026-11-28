using System;
using System.Threading;

namespace WallpaperStudio;

internal sealed class ExportOptions
{
	public string OutputPath;

	public int Width;

	public int Height;

	public int Fps;

	public decimal Seconds;

	public decimal FrameTime;

	public bool Image;

	public bool Capture;

	public double? PointerX;

	public double? PointerY;

	public bool HoldPointer;

	public Action<IntPtr, CancellationToken> BeforeCapture;

	public string NativeProperties;

	public double? NativeCapturedFps;
}
