using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace WallpaperStudio;

internal static class WallpaperScanner
{
	private sealed class ScanContext
	{
		private readonly CancellationToken token;

		private readonly ScanResult result = new ScanResult();

		private readonly List<string> libraries = new List<string>();

		private readonly HashSet<string> seenLibraries = new HashSet<string>(Paths);

		private readonly List<string> contentRoots = new List<string>();

		private readonly HashSet<string> seenContentRoots = new HashSet<string>(Paths);

		private readonly HashSet<string> seenRoots = new HashSet<string>(Paths);

		private readonly HashSet<string> seenProjects = new HashSet<string>(Paths);

		private readonly HashSet<string> seenWorkshopIds = new HashSet<string>(StringComparer.Ordinal);

		private readonly HashSet<string> visitedManualDirectories = new HashSet<string>(Paths);

		private readonly JavaScriptSerializer json = new JavaScriptSerializer
		{
			MaxJsonLength = 4194304,
			RecursionLimit = 64
		};

		public ScanContext(CancellationToken token)
		{
			this.token = token;
		}

		public ScanResult Run(IEnumerable<string> extraRoots)
		{
			token.ThrowIfCancellationRequested();
			DiscoverRegistry();
			DiscoverDrives();
			AddSteamInstall(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
			AddSteamInstall(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
			List<string> list = new List<string>();
			if (extraRoots != null)
			{
				foreach (string extraRoot in extraRoots)
				{
					token.ThrowIfCancellationRequested();
					string text = Normalize(extraRoot);
					if (text == null)
					{
						continue;
					}
					string text2 = (File.Exists(text) ? Path.GetDirectoryName(text) : text);
					if (!Directory.Exists(text2) || IsEngineDefaultDirectory(text2))
					{
						continue;
					}
					string text3 = SteamAppsAncestor(text2);
					if (text3 != null)
					{
						AddLibrary(text3);
						continue;
					}
					AddRoot(text2);
					bool num = AddLibrary(text2);
					bool flag = DiscoverEngine(text2);
					DiscoverManualContainers(text2);
					if (!num && !flag)
					{
						list.Add(text2);
					}
				}
			}
			for (int i = 0; i < libraries.Count; i++)
			{
				token.ThrowIfCancellationRequested();
				string path = libraries[i];
				string text4 = Path.Combine(path, "steamapps");
				ReadLibraries(Path.Combine(text4, "libraryfolders.vdf"));
				ReadLibraries(Path.Combine(path, "config", "libraryfolders.vdf"));
				if (DiscoverSteamEngine(text4))
				{
					ScanSteamWorkshop(text4);
				}
			}
			foreach (string contentRoot in contentRoots)
			{
				token.ThrowIfCancellationRequested();
				string[] array = ListDirectories(contentRoot);
				foreach (string directory in array)
				{
					token.ThrowIfCancellationRequested();
					InspectProject(directory, workshop: false, allowPreviewOnly: true);
				}
			}
			foreach (string item in list)
			{
				ScanManual(item);
			}
			token.ThrowIfCancellationRequested();
			result.Items.Sort(CompareItems);
			token.ThrowIfCancellationRequested();
			return result;
		}

		private void DiscoverRegistry()
		{
			RegistryHive[] array = new RegistryHive[2]
			{
				RegistryHive.CurrentUser,
				RegistryHive.LocalMachine
			};
			foreach (RegistryHive hKey in array)
			{
				RegistryView[] array2 = new RegistryView[2]
				{
					RegistryView.Registry32,
					RegistryView.Registry64
				};
				foreach (RegistryView view in array2)
				{
					token.ThrowIfCancellationRequested();
					try
					{
						using RegistryKey baseKey = RegistryKey.OpenBaseKey(hKey, view);
						ReadRegistrySteamKey(baseKey, "SOFTWARE\\Valve\\Steam");
						ReadRegistrySteamKey(baseKey, "SOFTWARE\\WOW6432Node\\Valve\\Steam");
					}
					catch (Exception ex)
					{
						if (!IsFileError(ex))
						{
							throw;
						}
					}
				}
			}
		}

		private void ReadRegistrySteamKey(RegistryKey baseKey, string name)
		{
			try
			{
				using RegistryKey registryKey = baseKey.OpenSubKey(name);
				if (registryKey != null)
				{
					AddLibrary(registryKey.GetValue("SteamPath") as string);
					AddLibrary(registryKey.GetValue("InstallPath") as string);
					string text = Normalize(registryKey.GetValue("SteamExe") as string);
					if (text != null && File.Exists(text))
					{
						AddLibrary(Path.GetDirectoryName(text));
					}
				}
			}
			catch (Exception ex)
			{
				if (!IsFileError(ex))
				{
					throw;
				}
			}
		}

		private void DiscoverDrives()
		{
			DriveInfo[] array;
			try
			{
				array = DriveInfo.GetDrives();
			}
			catch (Exception ex)
			{
				if (!IsFileError(ex))
				{
					throw;
				}
				array = new DriveInfo[0];
			}
			DriveInfo[] array2 = array;
			foreach (DriveInfo driveInfo in array2)
			{
				token.ThrowIfCancellationRequested();
				try
				{
					DriveType driveType = driveInfo.DriveType;
					if ((driveType == DriveType.Fixed || driveType == DriveType.Removable || driveType == DriveType.Ram) && driveInfo.IsReady)
					{
						string fullName = driveInfo.RootDirectory.FullName;
						AddLibrary(fullName);
						AddSteamInstall(fullName);
						AddLibrary(Path.Combine(fullName, "SteamLibrary"));
						AddSteamInstall(Path.Combine(fullName, "Games"));
						AddLibrary(Path.Combine(fullName, "Games", "SteamLibrary"));
						AddSteamInstall(Path.Combine(fullName, "Program Files"));
						AddSteamInstall(Path.Combine(fullName, "Program Files (x86)"));
					}
				}
				catch (Exception ex2)
				{
					if (!IsFileError(ex2))
					{
						throw;
					}
				}
			}
		}

		private void AddSteamInstall(string parent)
		{
			if (!string.IsNullOrEmpty(parent))
			{
				AddLibrary(Path.Combine(parent, "Steam"));
			}
		}

		private bool AddLibrary(string value)
		{
			string text = Normalize(value);
			if (text == null)
			{
				return false;
			}
			if (Paths.Equals(Path.GetFileName(text), "steamapps"))
			{
				text = Path.GetDirectoryName(text);
			}
			if (string.IsNullOrEmpty(text) || !Directory.Exists(Path.Combine(text, "steamapps")))
			{
				return false;
			}
			if (seenLibraries.Add(text))
			{
				libraries.Add(text);
			}
			return true;
		}

		private void ReadLibraries(string path)
		{
			string text = ReadText(path, 8388608);
			if (text == null)
			{
				return;
			}
			VdfNode vdfNode = new VdfReader(text, token).Read();
			VdfNode vdfNode2 = vdfNode.Find("libraryfolders") ?? vdfNode;
			if (vdfNode2.Children == null)
			{
				return;
			}
			foreach (VdfNode child in vdfNode2.Children)
			{
				token.ThrowIfCancellationRequested();
				if (IsDigits(child.Name))
				{
					VdfNode vdfNode3 = child.Find("path");
					string value = ((vdfNode3 == null) ? child.Value : vdfNode3.Value);
					if (!string.IsNullOrWhiteSpace(value))
					{
						AddLibrary(value);
					}
				}
			}
		}

		private bool DiscoverSteamEngine(string steamapps)
		{
			string text = ReadText(Path.Combine(steamapps, "appmanifest_431960.acf"), 1048576);
			if (text == null)
			{
				return false;
			}
			VdfNode vdfNode = new VdfReader(text, token).Read().Find("AppState");
			VdfNode vdfNode2 = vdfNode?.Find("appid");
			VdfNode vdfNode3 = vdfNode?.Find("installdir");
			if (vdfNode2 == null || vdfNode2.Value != "431960" || vdfNode3 == null || string.IsNullOrWhiteSpace(vdfNode3.Value) || vdfNode3.Value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || vdfNode3.Value != vdfNode3.Value.TrimEnd(' ', '.') || vdfNode3.Value == "." || vdfNode3.Value == "..")
			{
				return false;
			}
			return DiscoverEngine(Path.Combine(steamapps, "common", vdfNode3.Value));
		}

		private void ScanSteamWorkshop(string steamapps)
		{
			string path = Path.Combine(steamapps, "workshop");
			string path2 = Path.Combine(path, "appworkshop_431960.acf");
			string text = ReadText(path2, 8388608);
			if (text == null)
			{
				return;
			}
			VdfNode vdfNode = new VdfReader(text, token).Read().Find("AppWorkshop");
			VdfNode vdfNode2 = vdfNode?.Find("appid");
			VdfNode vdfNode3 = vdfNode?.Find("WorkshopItemsInstalled");
			VdfNode vdfNode4 = vdfNode?.Find("WorkshopItemDetails");
			if (vdfNode2 == null || vdfNode2.Value != "431960" || vdfNode3 == null || vdfNode3.Children == null || vdfNode4 == null || vdfNode4.Children == null)
			{
				return;
			}
			string text2 = Path.Combine(path, "content", "431960");
			if (!Directory.Exists(text2))
			{
				return;
			}
			AddRoot(text2);
			HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
			foreach (VdfNode child in vdfNode4.Children)
			{
				token.ThrowIfCancellationRequested();
				if (IsDigits(child.Name) && child.Children != null)
				{
					hashSet.Add(child.Name);
				}
			}
			foreach (VdfNode child2 in vdfNode3.Children)
			{
				token.ThrowIfCancellationRequested();
				if (child2.Children != null && hashSet.Contains(child2.Name))
				{
					string text3 = Path.Combine(text2, child2.Name);
					if (Directory.Exists(text3))
					{
						InspectProject(text3, workshop: true, allowPreviewOnly: true);
					}
				}
			}
		}

		private bool DiscoverEngine(string directory)
		{
			string text = Path.Combine(directory, "wallpaper64.exe");
			string text2 = Path.Combine(directory, "wallpaper32.exe");
			bool flag = File.Exists(text);
			bool flag2 = File.Exists(text2);
			if (!flag && !flag2)
			{
				return false;
			}
			if (flag && (result.EnginePath == null || !Paths.Equals(Path.GetFileName(result.EnginePath), "wallpaper64.exe")))
			{
				result.EnginePath = text;
			}
			else if (result.EnginePath == null && flag2)
			{
				result.EnginePath = text2;
			}
			string path = Path.Combine(directory, "projects");
			AddContentRoot(Path.Combine(path, "myprojects"));
			AddContentRoot(Path.Combine(directory, "myprojects"));
			return true;
		}

		private void DiscoverManualContainers(string directory)
		{
			string fileName = Path.GetFileName(directory);
			if (Paths.Equals(fileName, "myprojects"))
			{
				AddContentRoot(directory);
			}
			else if (Paths.Equals(fileName, "projects"))
			{
				AddContentRoot(Path.Combine(directory, "myprojects"));
			}
		}

		private bool AddContentRoot(string directory)
		{
			directory = Normalize(directory);
			if (directory == null || !Directory.Exists(directory))
			{
				return false;
			}
			if (seenContentRoots.Add(directory))
			{
				contentRoots.Add(directory);
			}
			AddRoot(directory);
			return true;
		}

		private void AddRoot(string directory)
		{
			if (seenRoots.Add(directory))
			{
				result.Roots.Add(directory);
			}
		}

		private void ScanManual(string root)
		{
			Stack<string> stack = new Stack<string>();
			stack.Push(root);
			while (stack.Count != 0)
			{
				token.ThrowIfCancellationRequested();
				string text = stack.Pop();
				if (!visitedManualDirectories.Add(text) || seenContentRoots.Contains(text) || Paths.Equals(Path.GetFileName(text), "steamapps") || IsEngineDefaultDirectory(text) || (!HasEngineExecutable(text) && InspectProject(text, workshop: false, allowPreviewOnly: false)))
				{
					continue;
				}
				string[] array = ListDirectories(text);
				foreach (string text2 in array)
				{
					token.ThrowIfCancellationRequested();
					if (!IsReparsePoint(text2))
					{
						stack.Push(text2);
					}
				}
			}
		}

		private bool InspectProject(string directory, bool workshop, bool allowPreviewOnly)
		{
			token.ThrowIfCancellationRequested();
			if (seenProjects.Contains(directory))
			{
				return true;
			}
			string text = Path.Combine(directory, "project.json");
			bool flag = File.Exists(text);
			Dictionary<string, object> values = ReadProject(text);
			string text2 = Meta(values, "file", "entry", "entrypoint", "main");
			string text3 = LocalFile(directory, text2);
			string text4 = LocalFile(directory, Meta(values, "preview", "previewfile", "thumbnail"));
			if (text4 == null)
			{
				text4 = FirstExisting(directory, PreviewNames);
			}
			string text5 = Classify(Meta(values, "type"));
			if (text5 != "Video")
			{
				string text6 = FirstExisting(directory, "scene.pkg", "scene.json");
				string text7 = FirstExisting(directory, "index.html", "index.htm", "wallpaper.html", "main.html");
				string text8 = FirstExisting(directory, "wallpaper.exe", "main.exe");
				string text9 = FileKind(text3 ?? text2);
				if (text5 == "Unknown")
				{
					if (text6 != null || text9 == "Scene")
					{
						text5 = "Scene";
					}
					else if (text9 == "Web" || text7 != null)
					{
						text5 = "Web";
					}
					else if (text9 == "Application" || text8 != null)
					{
						text5 = "Application";
					}
				}
				switch (text5)
				{
				case "Scene":
					text3 = ((text3 != null && (text9 == "Scene" || Paths.Equals(Path.GetExtension(text3), ".json"))) ? text3 : text6);
					break;
				case "Web":
					text3 = ((text9 == "Web" && text3 != null) ? text3 : text7);
					break;
				case "Application":
					text3 = ((text9 == "Application" && text3 != null) ? text3 : text8);
					break;
				}
				if (text5 == "Unknown" || text3 == null)
				{
					string text10 = null;
					string text11 = null;
					string text12 = null;
					bool flag2 = text9 == "Video";
					string[] array = ListFiles(directory);
					foreach (string text13 in array)
					{
						token.ThrowIfCancellationRequested();
						switch (FileKind(text13))
						{
						case "Scene":
							if (text10 == null)
							{
								text10 = text13;
							}
							break;
						case "Web":
							if (text11 == null)
							{
								text11 = text13;
							}
							break;
						case "Application":
							if (text12 == null)
							{
								text12 = text13;
							}
							break;
						case "Video":
							flag2 = true;
							break;
						}
					}
					switch (text5)
					{
					case "Scene":
						text3 = text10;
						break;
					case "Web":
						text3 = text11;
						break;
					case "Application":
						text3 = text12;
						break;
					default:
						if (text10 != null)
						{
							text5 = "Scene";
							text3 = text10;
						}
						else if (text11 != null)
						{
							text5 = "Web";
							text3 = text11;
						}
						else if (text12 != null && (flag || allowPreviewOnly || !flag2))
						{
							text5 = "Application";
							text3 = text12;
						}
						else if (flag2)
						{
							text5 = "Video";
						}
						break;
					}
				}
			}
			if (!flag && text5 == "Unknown" && (!allowPreviewOnly || text4 == null))
			{
				return false;
			}
			seenProjects.Add(directory);
			string fileName = Path.GetFileName(directory);
			string text14 = Meta(values, "publishedfileid", "workshopid", "steamworkshopid");
			if (!IsDigits(text14))
			{
				text14 = ((workshop && IsDigits(fileName)) ? fileName : null);
			}
			if (text14 != null && !seenWorkshopIds.Add(text14))
			{
				return true;
			}
			if (text5 == "Video")
			{
				result.SkippedVideos++;
				return true;
			}
			result.Items.Add(new WallpaperItem
			{
				Title = (Meta(values, "title", "name") ?? (string.IsNullOrEmpty(fileName) ? directory : fileName)),
				Kind = text5,
				DirectoryPath = directory,
				EntryPath = text3,
				PreviewPath = text4,
				Id = (text14 ?? Meta(values, "id") ?? (string.IsNullOrEmpty(fileName) ? directory : fileName))
			});
			return true;
		}

		private Dictionary<string, object> ReadProject(string project)
		{
			string text = ReadText(project, 4194304);
			if (text == null)
			{
				return null;
			}
			try
			{
				return json.DeserializeObject(text) as Dictionary<string, object>;
			}
			catch (ArgumentException)
			{
				return null;
			}
			catch (InvalidOperationException)
			{
				return null;
			}
			catch (FormatException)
			{
				return null;
			}
			catch (OverflowException)
			{
				return null;
			}
		}

		private string ReadText(string path, int maxSize)
		{
			token.ThrowIfCancellationRequested();
			try
			{
				if (!File.Exists(path))
				{
					return null;
				}
				using FileStream fileStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				using StreamReader streamReader = new StreamReader(fileStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
				if (fileStream.Length > maxSize)
				{
					return null;
				}
				StringBuilder stringBuilder = new StringBuilder();
				char[] array = new char[4096];
				int num;
				while ((num = streamReader.Read(array, 0, array.Length)) != 0)
				{
					token.ThrowIfCancellationRequested();
					if (stringBuilder.Length + num > maxSize)
					{
						return null;
					}
					stringBuilder.Append(array, 0, num);
				}
				return stringBuilder.ToString();
			}
			catch (Exception ex)
			{
				if (!IsFileError(ex))
				{
					throw;
				}
				return null;
			}
		}
	}

	private sealed class VdfNode
	{
		public string Name;

		public string Value;

		public List<VdfNode> Children;

		public VdfNode Find(string name)
		{
			if (Children != null)
			{
				foreach (VdfNode child in Children)
				{
					if (Paths.Equals(child.Name, name))
					{
						return child;
					}
				}
			}
			return null;
		}
	}

	private sealed class VdfReader
	{
		private readonly string text;

		private readonly CancellationToken token;

		private int index;

		public VdfReader(string text, CancellationToken token)
		{
			this.text = text;
			this.token = token;
		}

		public VdfNode Read()
		{
			VdfNode vdfNode = new VdfNode
			{
				Children = new List<VdfNode>()
			};
			Stack<VdfNode> stack = new Stack<VdfNode>();
			stack.Push(vdfNode);
			string text = null;
			string value;
			int brace;
			while (Next(out value, out brace))
			{
				token.ThrowIfCancellationRequested();
				switch (brace)
				{
				case 1:
					if (text != null)
					{
						VdfNode item = new VdfNode
						{
							Name = text,
							Children = new List<VdfNode>()
						};
						stack.Peek().Children.Add(item);
						stack.Push(item);
						text = null;
					}
					break;
				case -1:
					if (stack.Count > 1)
					{
						stack.Pop();
					}
					text = null;
					break;
				default:
					if (text == null)
					{
						text = value;
						break;
					}
					stack.Peek().Children.Add(new VdfNode
					{
						Name = text,
						Value = value
					});
					text = null;
					break;
				}
			}
			return vdfNode;
		}

		private bool Next(out string value, out int brace)
		{
			value = null;
			brace = 0;
			while (index < text.Length)
			{
				token.ThrowIfCancellationRequested();
				if (char.IsWhiteSpace(text[index]))
				{
					index++;
					continue;
				}
				if (text[index] != '/' || index + 1 >= text.Length || text[index + 1] != '/')
				{
					break;
				}
				while (index < text.Length && text[index] != '\n' && text[index] != '\r')
				{
					index++;
				}
			}
			if (index == text.Length)
			{
				return false;
			}
			char c = text[index++];
			switch (c)
			{
			case '{':
			case '}':
				brace = ((c == '{') ? 1 : (-1));
				return true;
			default:
			{
				int num = index - 1;
				while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '{' && text[index] != '}')
				{
					index++;
				}
				value = text.Substring(num, index - num);
				return true;
			}
			case '"':
			{
				StringBuilder stringBuilder;
				char c2;
				for (stringBuilder = new StringBuilder(); index < text.Length; stringBuilder.Append(c2))
				{
					c2 = text[index++];
					switch (c2)
					{
					case '\\':
						if (index < text.Length && (text[index] == '\\' || text[index] == '"'))
						{
							c2 = text[index++];
						}
						continue;
					default:
						continue;
					case '"':
						break;
					}
					break;
				}
				value = stringBuilder.ToString();
				return true;
			}
			}
		}
	}

	private const string AppId = "431960";

	private const string Scene = "Scene";

	private const string Web = "Web";

	private const string Application = "Application";

	private const string Unknown = "Unknown";

	private const string Video = "Video";

	private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

	private static readonly HashSet<string> VideoExtensions = new HashSet<string>(Paths)
	{
		".mp4", ".webm", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".mpg", ".mpeg", ".ogv",
		".m2ts", ".mts", ".3gp", ".flv", ".ts", ".mpe", ".asf"
	};

	private static readonly string[] PreviewNames = new string[6] { "preview.jpg", "preview.png", "preview.gif", "preview.jpeg", "preview.webp", "preview.bmp" };

	public static ScanResult Scan(IEnumerable<string> extraRoots, CancellationToken token)
	{
		return new ScanContext(token).Run(extraRoots);
	}

	private static int CompareItems(WallpaperItem left, WallpaperItem right)
	{
		int num = StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title);
		if (num == 0)
		{
			return Paths.Compare(left.DirectoryPath, right.DirectoryPath);
		}
		return num;
	}

	private static string Meta(Dictionary<string, object> values, params string[] keys)
	{
		if (values == null)
		{
			return null;
		}
		foreach (string x in keys)
		{
			foreach (KeyValuePair<string, object> value in values)
			{
				if (Paths.Equals(x, value.Key))
				{
					string text = value.Value as string;
					if (value.Value is int || value.Value is long || value.Value is decimal)
					{
						text = Convert.ToString(value.Value, CultureInfo.InvariantCulture);
					}
					if (!string.IsNullOrWhiteSpace(text))
					{
						return text.Trim();
					}
				}
			}
		}
		return null;
	}

	private static string Classify(string type)
	{
		switch ((type == null) ? string.Empty : type.ToLowerInvariant())
		{
		case "scene":
			return "Scene";
		case "web":
		case "website":
		case "html":
			return "Web";
		case "app":
		case "exe":
		case "application":
			return "Application";
		case "video":
			return "Video";
		default:
			return "Unknown";
		}
	}

	private static string FileKind(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
		{
			return "Unknown";
		}
		string fileName = Path.GetFileName(path);
		if (Paths.Equals(fileName, "scene.json") || Paths.Equals(fileName, "scene.pkg"))
		{
			return "Scene";
		}
		string extension = Path.GetExtension(path);
		if (Paths.Equals(extension, ".pkg"))
		{
			return "Scene";
		}
		if (Paths.Equals(extension, ".html") || Paths.Equals(extension, ".htm"))
		{
			return "Web";
		}
		if (Paths.Equals(extension, ".exe"))
		{
			return "Application";
		}
		if (!VideoExtensions.Contains(extension))
		{
			return "Unknown";
		}
		return "Video";
	}

	private static bool IsDigits(string value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return false;
		}
		foreach (char c in value)
		{
			if (c < '0' || c > '9')
			{
				return false;
			}
		}
		return true;
	}

	private static bool IsEngineDefaultDirectory(string directory)
	{
		for (string text = directory; text != null; text = Path.GetDirectoryName(text))
		{
			if (Paths.Equals(Path.GetFileName(text), "defaultprojects"))
			{
				string directoryName = Path.GetDirectoryName(text);
				if (HasEngineExecutable(directoryName))
				{
					return true;
				}
				if (Paths.Equals(Path.GetFileName(directoryName), "projects") && HasEngineExecutable(Path.GetDirectoryName(directoryName)))
				{
					return true;
				}
			}
		}
		return false;
	}

	private static bool HasEngineExecutable(string directory)
	{
		if (!string.IsNullOrEmpty(directory))
		{
			if (!File.Exists(Path.Combine(directory, "wallpaper64.exe")))
			{
				return File.Exists(Path.Combine(directory, "wallpaper32.exe"));
			}
			return true;
		}
		return false;
	}

	private static string SteamAppsAncestor(string directory)
	{
		for (string text = directory; text != null; text = Path.GetDirectoryName(text))
		{
			if (Paths.Equals(Path.GetFileName(text), "steamapps"))
			{
				return text;
			}
		}
		return null;
	}

	private static string FirstExisting(string directory, params string[] names)
	{
		foreach (string path in names)
		{
			string text = Path.Combine(directory, path);
			if (File.Exists(text))
			{
				return text;
			}
		}
		return null;
	}

	private static string LocalFile(string directory, string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return null;
		}
		try
		{
			if (Path.IsPathRooted(name) || name.IndexOf(':') >= 0)
			{
				return null;
			}
			string fullPath = Path.GetFullPath(Path.Combine(directory, name));
			string value = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
			return (fullPath.StartsWith(value, StringComparison.OrdinalIgnoreCase) && File.Exists(fullPath)) ? fullPath : null;
		}
		catch (Exception ex)
		{
			if (!IsFileError(ex))
			{
				throw;
			}
			return null;
		}
	}

	private static string Normalize(string value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return null;
		}
		try
		{
			string text = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
			if (string.IsNullOrWhiteSpace(text))
			{
				return null;
			}
			string fullPath = Path.GetFullPath(text);
			string pathRoot = Path.GetPathRoot(fullPath);
			return Paths.Equals(fullPath, pathRoot) ? fullPath : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		}
		catch (Exception ex)
		{
			if (!IsFileError(ex))
			{
				throw;
			}
			return null;
		}
	}

	private static string[] ListDirectories(string directory)
	{
		try
		{
			return Directory.GetDirectories(directory);
		}
		catch (Exception ex)
		{
			if (!IsFileError(ex))
			{
				throw;
			}
			return new string[0];
		}
	}

	private static string[] ListFiles(string directory)
	{
		try
		{
			return Directory.GetFiles(directory);
		}
		catch (Exception ex)
		{
			if (!IsFileError(ex))
			{
				throw;
			}
			return new string[0];
		}
	}

	private static bool IsReparsePoint(string directory)
	{
		try
		{
			return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0;
		}
		catch (Exception ex)
		{
			if (!IsFileError(ex))
			{
				throw;
			}
			return true;
		}
	}

	private static bool IsFileError(Exception ex)
	{
		if (!(ex is IOException) && !(ex is UnauthorizedAccessException) && !(ex is SecurityException) && !(ex is ArgumentException))
		{
			return ex is NotSupportedException;
		}
		return true;
	}
}
