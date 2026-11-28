using System.Collections.Generic;

namespace WallpaperStudio;

internal sealed class ScanResult
{
	public List<WallpaperItem> Items = new List<WallpaperItem>();

	public List<string> Roots = new List<string>();

	public int SkippedVideos;

	public string EnginePath;
}
