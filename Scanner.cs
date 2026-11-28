using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace WallpaperStudio
{
    internal sealed class WallpaperItem
    {
        public string Title;
        public string Kind;
        public string DirectoryPath;
        public string EntryPath;
        public string PreviewPath;
        public string Id;
    }

    internal sealed class ScanResult
    {
        public List<WallpaperItem> Items = new List<WallpaperItem>();
        public List<string> Roots = new List<string>();
        public int SkippedVideos;
        public string EnginePath;
    }

    internal static class WallpaperScanner
    {
        private const string AppId = "431960";
        private const string Scene = "Scene";
        private const string Web = "Web";
        private const string Application = "Application";
        private const string Unknown = "Unknown";
        private const string Video = "Video";
        private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
        private static readonly HashSet<string> VideoExtensions = new HashSet<string>(Paths)
        {
            ".mp4", ".webm", ".m4v", ".mov", ".mkv", ".avi", ".wmv", ".mpg",
            ".mpeg", ".ogv", ".m2ts", ".mts", ".3gp", ".flv", ".ts", ".mpe", ".asf"
        };
        private static readonly string[] PreviewNames =
        {
            "preview.jpg", "preview.png", "preview.gif", "preview.jpeg", "preview.webp", "preview.bmp"
        };

        public static ScanResult Scan(IEnumerable<string> extraRoots, CancellationToken token)
        {
            return new ScanContext(token).Run(extraRoots);
        }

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
                MaxJsonLength = 4 * 1024 * 1024,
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

                var manual = new List<string>();
                if (extraRoots != null)
                {
                    foreach (string value in extraRoots)
                    {
                        token.ThrowIfCancellationRequested();
                        string path = Normalize(value);
                        if (path == null)
                            continue;
                        string directory = File.Exists(path) ? Path.GetDirectoryName(path) : path;
                        if (!Directory.Exists(directory) || IsEngineDefaultDirectory(directory))
                            continue;
                        string steamapps = SteamAppsAncestor(directory);
                        if (steamapps != null)
                        {
                            AddLibrary(steamapps);
                            continue;
                        }
                        AddRoot(directory);
                        bool library = AddLibrary(directory);
                        bool engine = DiscoverEngine(directory);
                        DiscoverManualContainers(directory);
                        if (!library && !engine)
                            manual.Add(directory);
                    }
                }

                // A library can refer to other libraries with their own VDF files.
                for (int index = 0; index < libraries.Count; index++)
                {
                    token.ThrowIfCancellationRequested();
                    string library = libraries[index];
                    string steamapps = Path.Combine(library, "steamapps");
                    ReadLibraries(Path.Combine(steamapps, "libraryfolders.vdf"));
                    ReadLibraries(Path.Combine(library, "config", "libraryfolders.vdf"));
                    if (DiscoverSteamEngine(steamapps))
                        ScanSteamWorkshop(steamapps);
                }

                foreach (string root in contentRoots)
                {
                    token.ThrowIfCancellationRequested();
                    foreach (string child in ListDirectories(root))
                    {
                        token.ThrowIfCancellationRequested();
                        InspectProject(child, false, true);
                    }
                }

                foreach (string root in manual)
                    ScanManual(root);

                token.ThrowIfCancellationRequested();
                result.Items.Sort(CompareItems);
                token.ThrowIfCancellationRequested();
                return result;
            }

            private void DiscoverRegistry()
            {
                foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                {
                    foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                    {
                        token.ThrowIfCancellationRequested();
                        try
                        {
                            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                            {
                                ReadRegistrySteamKey(baseKey, @"SOFTWARE\Valve\Steam");
                                ReadRegistrySteamKey(baseKey, @"SOFTWARE\WOW6432Node\Valve\Steam");
                            }
                        }
                        catch (Exception ex) { if (!IsFileError(ex)) throw; }
                    }
                }
            }

            private void ReadRegistrySteamKey(RegistryKey baseKey, string name)
            {
                try
                {
                    using (RegistryKey key = baseKey.OpenSubKey(name))
                    {
                        if (key == null)
                            return;
                        AddLibrary(key.GetValue("SteamPath") as string);
                        AddLibrary(key.GetValue("InstallPath") as string);
                        string executable = Normalize(key.GetValue("SteamExe") as string);
                        if (executable != null && File.Exists(executable))
                            AddLibrary(Path.GetDirectoryName(executable));
                    }
                }
                catch (Exception ex) { if (!IsFileError(ex)) throw; }
            }

            private void DiscoverDrives()
            {
                DriveInfo[] drives;
                try { drives = DriveInfo.GetDrives(); }
                catch (Exception ex) { if (!IsFileError(ex)) throw; drives = new DriveInfo[0]; }

                foreach (DriveInfo drive in drives)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        DriveType type = drive.DriveType;
                        if ((type != DriveType.Fixed && type != DriveType.Removable && type != DriveType.Ram) ||
                            !drive.IsReady)
                            continue;
                        string root = drive.RootDirectory.FullName;
                        AddLibrary(root);
                        AddSteamInstall(root);
                        AddLibrary(Path.Combine(root, "SteamLibrary"));
                        AddSteamInstall(Path.Combine(root, "Games"));
                        AddLibrary(Path.Combine(root, "Games", "SteamLibrary"));
                        AddSteamInstall(Path.Combine(root, "Program Files"));
                        AddSteamInstall(Path.Combine(root, "Program Files (x86)"));
                    }
                    catch (Exception ex) { if (!IsFileError(ex)) throw; }
                }
            }

            private void AddSteamInstall(string parent)
            {
                if (!String.IsNullOrEmpty(parent))
                    AddLibrary(Path.Combine(parent, "Steam"));
            }

            private bool AddLibrary(string value)
            {
                string directory = Normalize(value);
                if (directory == null)
                    return false;
                if (Paths.Equals(Path.GetFileName(directory), "steamapps"))
                    directory = Path.GetDirectoryName(directory);
                if (String.IsNullOrEmpty(directory) || !Directory.Exists(Path.Combine(directory, "steamapps")))
                    return false;
                if (seenLibraries.Add(directory))
                    libraries.Add(directory);
                return true;
            }

            private void ReadLibraries(string path)
            {
                string text = ReadText(path, 8 * 1024 * 1024);
                if (text == null)
                    return;
                VdfNode vdf = new VdfReader(text, token).Read();
                VdfNode folders = vdf.Find("libraryfolders") ?? vdf;
                if (folders.Children == null)
                    return;
                foreach (VdfNode folder in folders.Children)
                {
                    token.ThrowIfCancellationRequested();
                    if (!IsDigits(folder.Name))
                        continue;
                    VdfNode pathNode = folder.Find("path");
                    string value = pathNode == null ? folder.Value : pathNode.Value;
                    if (!String.IsNullOrWhiteSpace(value))
                        AddLibrary(value);
                }
            }

            private bool DiscoverSteamEngine(string steamapps)
            {
                string text = ReadText(Path.Combine(steamapps, "appmanifest_" + AppId + ".acf"), 1024 * 1024);
                if (text == null)
                    return false;
                VdfNode app = new VdfReader(text, token).Read().Find("AppState");
                VdfNode appId = app == null ? null : app.Find("appid");
                VdfNode installed = app == null ? null : app.Find("installdir");
                if (appId == null || appId.Value != AppId || installed == null ||
                    String.IsNullOrWhiteSpace(installed.Value) ||
                    installed.Value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    installed.Value != installed.Value.TrimEnd(' ', '.') ||
                    installed.Value == "." || installed.Value == "..")
                {
                    return false;
                }
                return DiscoverEngine(Path.Combine(steamapps, "common", installed.Value));
            }

            private void ScanSteamWorkshop(string steamapps)
            {
                string workshop = Path.Combine(steamapps, "workshop");
                string path = Path.Combine(workshop, "appworkshop_" + AppId + ".acf");
                string text = ReadText(path, 8 * 1024 * 1024);
                if (text == null)
                    return;
                VdfNode app = new VdfReader(text, token).Read().Find("AppWorkshop");
                VdfNode appId = app == null ? null : app.Find("appid");
                VdfNode installed = app == null ? null : app.Find("WorkshopItemsInstalled");
                VdfNode details = app == null ? null : app.Find("WorkshopItemDetails");
                if (appId == null || appId.Value != AppId || installed == null || installed.Children == null ||
                    details == null || details.Children == null)
                {
                    return;
                }

                string content = Path.Combine(workshop, "content", AppId);
                if (!Directory.Exists(content))
                    return;
                AddRoot(content);
                var activeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (VdfNode item in details.Children)
                {
                    token.ThrowIfCancellationRequested();
                    if (IsDigits(item.Name) && item.Children != null)
                        activeIds.Add(item.Name);
                }
                // Steam can retain an installed record and folder after an item is removed.
                foreach (VdfNode item in installed.Children)
                {
                    token.ThrowIfCancellationRequested();
                    if (item.Children == null || !activeIds.Contains(item.Name))
                        continue;
                    string directory = Path.Combine(content, item.Name);
                    if (Directory.Exists(directory))
                        InspectProject(directory, true, true);
                }
            }

            private bool DiscoverEngine(string directory)
            {
                string exe64 = Path.Combine(directory, "wallpaper64.exe");
                string exe32 = Path.Combine(directory, "wallpaper32.exe");
                bool has64 = File.Exists(exe64);
                bool has32 = File.Exists(exe32);
                if (!has64 && !has32)
                    return false;
                if (has64 && (result.EnginePath == null || !Paths.Equals(Path.GetFileName(result.EnginePath), "wallpaper64.exe")))
                    result.EnginePath = exe64;
                else if (result.EnginePath == null && has32)
                    result.EnginePath = exe32;

                string projects = Path.Combine(directory, "projects");
                AddContentRoot(Path.Combine(projects, "myprojects"));
                AddContentRoot(Path.Combine(directory, "myprojects"));
                return true;
            }

            private void DiscoverManualContainers(string directory)
            {
                string name = Path.GetFileName(directory);
                if (Paths.Equals(name, "myprojects"))
                    AddContentRoot(directory);
                else if (Paths.Equals(name, "projects"))
                    AddContentRoot(Path.Combine(directory, "myprojects"));
            }

            private bool AddContentRoot(string directory)
            {
                directory = Normalize(directory);
                if (directory == null || !Directory.Exists(directory))
                    return false;
                if (seenContentRoots.Add(directory))
                    contentRoots.Add(directory);
                AddRoot(directory);
                return true;
            }

            private void AddRoot(string directory)
            {
                if (seenRoots.Add(directory))
                    result.Roots.Add(directory);
            }

            private void ScanManual(string root)
            {
                var pending = new Stack<string>();
                pending.Push(root);
                while (pending.Count != 0)
                {
                    token.ThrowIfCancellationRequested();
                    string directory = pending.Pop();
                    if (!visitedManualDirectories.Add(directory) || seenContentRoots.Contains(directory) ||
                        Paths.Equals(Path.GetFileName(directory), "steamapps") || IsEngineDefaultDirectory(directory))
                    {
                        continue;
                    }
                    // A manually added parent folder can contain the engine executable itself.
                    if (!HasEngineExecutable(directory) && InspectProject(directory, false, false))
                        continue;
                    foreach (string child in ListDirectories(directory))
                    {
                        token.ThrowIfCancellationRequested();
                        if (!IsReparsePoint(child))
                            pending.Push(child);
                    }
                }
            }

            private bool InspectProject(string directory, bool workshop, bool allowPreviewOnly)
            {
                token.ThrowIfCancellationRequested();
                if (seenProjects.Contains(directory))
                    return true;

                string project = Path.Combine(directory, "project.json");
                bool hasProject = File.Exists(project);
                Dictionary<string, object> metadata = ReadProject(project);
                string file = Meta(metadata, "file", "entry", "entrypoint", "main");
                string entry = LocalFile(directory, file);
                string preview = LocalFile(directory, Meta(metadata, "preview", "previewfile", "thumbnail"));
                if (preview == null)
                    preview = FirstExisting(directory, PreviewNames);

                string kind = Classify(Meta(metadata, "type"));
                if (kind != Video)
                {
                    string scene = FirstExisting(directory, "scene.pkg", "scene.json");
                    string web = FirstExisting(directory, "index.html", "index.htm", "wallpaper.html", "main.html");
                    string application = FirstExisting(directory, "wallpaper.exe", "main.exe");
                    string entryKind = FileKind(entry ?? file);
                    if (kind == Unknown)
                    {
                        // Scene files are authoritative even when a scene contains or names a video.
                        if (scene != null || entryKind == Scene)
                            kind = Scene;
                        else if (entryKind == Web || web != null)
                            kind = Web;
                        else if (entryKind == Application || application != null)
                            kind = Application;
                    }

                    if (kind == Scene)
                    {
                        bool sceneEntry = entry != null && (entryKind == Scene || Paths.Equals(Path.GetExtension(entry), ".json"));
                        entry = sceneEntry ? entry : scene;
                    }
                    else if (kind == Web)
                        entry = entryKind == Web && entry != null ? entry : web;
                    else if (kind == Application)
                        entry = entryKind == Application && entry != null ? entry : application;

                    if (kind == Unknown || entry == null)
                    {
                        string otherScene = null;
                        string otherWeb = null;
                        string otherApp = null;
                        bool hasVideo = entryKind == Video;
                        foreach (string candidate in ListFiles(directory))
                        {
                            token.ThrowIfCancellationRequested();
                            switch (FileKind(candidate))
                            {
                                case Scene: if (otherScene == null) otherScene = candidate; break;
                                case Web: if (otherWeb == null) otherWeb = candidate; break;
                                case Application: if (otherApp == null) otherApp = candidate; break;
                                case Video: hasVideo = true; break;
                            }
                        }
                        if (kind == Scene)
                            entry = otherScene;
                        else if (kind == Web)
                            entry = otherWeb;
                        else if (kind == Application)
                            entry = otherApp;
                        else if (otherScene != null)
                        {
                            kind = Scene;
                            entry = otherScene;
                        }
                        else if (otherWeb != null)
                        {
                            kind = Web;
                            entry = otherWeb;
                        }
                        else if (otherApp != null && (hasProject || allowPreviewOnly || !hasVideo))
                        {
                            kind = Application;
                            entry = otherApp;
                        }
                        else if (hasVideo)
                            kind = Video;
                    }
                }

                if (!hasProject && kind == Unknown && (!allowPreviewOnly || preview == null))
                    return false;

                seenProjects.Add(directory);
                string folder = Path.GetFileName(directory);
                string publishedId = Meta(metadata, "publishedfileid", "workshopid", "steamworkshopid");
                if (!IsDigits(publishedId))
                    publishedId = workshop && IsDigits(folder) ? folder : null;
                if (publishedId != null && !seenWorkshopIds.Add(publishedId))
                    return true;
                if (kind == Video)
                {
                    result.SkippedVideos++;
                    return true;
                }
                result.Items.Add(new WallpaperItem
                {
                    Title = Meta(metadata, "title", "name") ?? (String.IsNullOrEmpty(folder) ? directory : folder),
                    Kind = kind,
                    DirectoryPath = directory,
                    EntryPath = entry,
                    PreviewPath = preview,
                    Id = publishedId ?? Meta(metadata, "id") ?? (String.IsNullOrEmpty(folder) ? directory : folder)
                });
                return true;
            }

            private Dictionary<string, object> ReadProject(string project)
            {
                string text = ReadText(project, 4 * 1024 * 1024);
                if (text == null)
                    return null;
                try
                {
                    return json.DeserializeObject(text) as Dictionary<string, object>;
                }
                catch (ArgumentException) { return null; }
                catch (InvalidOperationException) { return null; }
                catch (FormatException) { return null; }
                catch (OverflowException) { return null; }
            }

            private string ReadText(string path, int maxSize)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!File.Exists(path))
                        return null;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    {
                        if (stream.Length > maxSize)
                            return null;
                        var text = new StringBuilder();
                        var buffer = new char[4096];
                        int count;
                        while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            if (text.Length + count > maxSize)
                                return null;
                            text.Append(buffer, 0, count);
                        }
                        return text.ToString();
                    }
                }
                catch (Exception ex) { if (!IsFileError(ex)) throw; return null; }
            }
        }

        private static int CompareItems(WallpaperItem left, WallpaperItem right)
        {
            int byTitle = StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title);
            return byTitle != 0 ? byTitle : Paths.Compare(left.DirectoryPath, right.DirectoryPath);
        }

        private static string Meta(Dictionary<string, object> values, params string[] keys)
        {
            if (values == null)
                return null;
            foreach (string key in keys)
            {
                foreach (KeyValuePair<string, object> pair in values)
                {
                    if (!Paths.Equals(key, pair.Key))
                        continue;
                    string value = pair.Value as string;
                    if (pair.Value is int || pair.Value is long || pair.Value is decimal)
                        value = Convert.ToString(pair.Value, System.Globalization.CultureInfo.InvariantCulture);
                    if (!String.IsNullOrWhiteSpace(value))
                        return value.Trim();
                }
            }
            return null;
        }

        private static string Classify(string type)
        {
            switch (type == null ? String.Empty : type.ToLowerInvariant())
            {
                case "scene": return Scene;
                case "web": case "website": case "html": return Web;
                case "application": case "app": case "exe": return Application;
                case "video": return Video;
                default: return Unknown;
            }
        }

        private static string FileKind(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return Unknown;
            string name = Path.GetFileName(path);
            if (Paths.Equals(name, "scene.json") || Paths.Equals(name, "scene.pkg"))
                return Scene;
            string extension = Path.GetExtension(path);
            if (Paths.Equals(extension, ".pkg"))
                return Scene;
            if (Paths.Equals(extension, ".html") || Paths.Equals(extension, ".htm"))
                return Web;
            if (Paths.Equals(extension, ".exe"))
                return Application;
            return VideoExtensions.Contains(extension) ? Video : Unknown;
        }

        private static bool IsDigits(string value)
        {
            if (String.IsNullOrEmpty(value))
                return false;
            foreach (char c in value)
            {
                if (c < '0' || c > '9')
                    return false;
            }
            return true;
        }

        private static bool IsEngineDefaultDirectory(string directory)
        {
            for (string current = directory; current != null; current = Path.GetDirectoryName(current))
            {
                if (!Paths.Equals(Path.GetFileName(current), "defaultprojects"))
                    continue;
                string parent = Path.GetDirectoryName(current);
                if (HasEngineExecutable(parent))
                    return true;
                if (Paths.Equals(Path.GetFileName(parent), "projects") && HasEngineExecutable(Path.GetDirectoryName(parent)))
                    return true;
            }
            return false;
        }

        private static bool HasEngineExecutable(string directory)
        {
            return !String.IsNullOrEmpty(directory) &&
                   (File.Exists(Path.Combine(directory, "wallpaper64.exe")) || File.Exists(Path.Combine(directory, "wallpaper32.exe")));
        }

        private static string SteamAppsAncestor(string directory)
        {
            for (string current = directory; current != null; current = Path.GetDirectoryName(current))
            {
                if (Paths.Equals(Path.GetFileName(current), "steamapps"))
                    return current;
            }
            return null;
        }

        private static string FirstExisting(string directory, params string[] names)
        {
            foreach (string name in names)
            {
                string path = Path.Combine(directory, name);
                if (File.Exists(path))
                    return path;
            }
            return null;
        }

        private static string LocalFile(string directory, string name)
        {
            if (String.IsNullOrWhiteSpace(name))
                return null;
            try
            {
                if (Path.IsPathRooted(name) || name.IndexOf(':') >= 0)
                    return null;
                string path = Path.GetFullPath(Path.Combine(directory, name));
                string prefix = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
            }
            catch (Exception ex) { if (!IsFileError(ex)) throw; return null; }
        }

        private static string Normalize(string value)
        {
            if (String.IsNullOrWhiteSpace(value))
                return null;
            try
            {
                string expanded = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
                if (String.IsNullOrWhiteSpace(expanded))
                    return null;
                string path = Path.GetFullPath(expanded);
                string root = Path.GetPathRoot(path);
                return Paths.Equals(path, root) ? path : path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception ex) { if (!IsFileError(ex)) throw; return null; }
        }

        private static string[] ListDirectories(string directory)
        {
            try { return Directory.GetDirectories(directory); }
            catch (Exception ex) { if (!IsFileError(ex)) throw; return new string[0]; }
        }

        private static string[] ListFiles(string directory)
        {
            try { return Directory.GetFiles(directory); }
            catch (Exception ex) { if (!IsFileError(ex)) throw; return new string[0]; }
        }

        private static bool IsReparsePoint(string directory)
        {
            try { return (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0; }
            catch (Exception ex) { if (!IsFileError(ex)) throw; return true; }
        }

        private static bool IsFileError(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException ||
                   ex is ArgumentException || ex is NotSupportedException;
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
                            return child;
                    }
                }
                return null;
            }
        }

        // Steam KeyValues supports quoted strings, nested blocks, and line comments.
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
                var root = new VdfNode { Children = new List<VdfNode>() };
                var parents = new Stack<VdfNode>();
                parents.Push(root);
                string name = null;
                int brace;
                string value;
                while (Next(out value, out brace))
                {
                    token.ThrowIfCancellationRequested();
                    if (brace == 1)
                    {
                        if (name == null)
                            continue;
                        var current = new VdfNode { Name = name, Children = new List<VdfNode>() };
                        parents.Peek().Children.Add(current);
                        parents.Push(current);
                        name = null;
                    }
                    else if (brace == -1)
                    {
                        if (parents.Count > 1)
                            parents.Pop();
                        name = null;
                    }
                    else if (name == null)
                        name = value;
                    else
                    {
                        parents.Peek().Children.Add(new VdfNode { Name = name, Value = value });
                        name = null;
                    }
                }
                return root;
            }

            private bool Next(out string value, out int brace)
            {
                value = null;
                brace = 0;
                while (index < text.Length)
                {
                    token.ThrowIfCancellationRequested();
                    if (Char.IsWhiteSpace(text[index]))
                        index++;
                    else if (text[index] == '/' && index + 1 < text.Length && text[index + 1] == '/')
                    {
                        while (index < text.Length && text[index] != '\n' && text[index] != '\r')
                            index++;
                    }
                    else
                        break;
                }
                if (index == text.Length)
                    return false;
                char first = text[index++];
                if (first == '{' || first == '}')
                {
                    brace = first == '{' ? 1 : -1;
                    return true;
                }
                if (first != '"')
                {
                    int start = index - 1;
                    while (index < text.Length && !Char.IsWhiteSpace(text[index]) && text[index] != '{' && text[index] != '}')
                        index++;
                    value = text.Substring(start, index - start);
                    return true;
                }
                var quoted = new StringBuilder();
                while (index < text.Length)
                {
                    char c = text[index++];
                    if (c == '"')
                        break;
                    if (c == '\\' && index < text.Length && (text[index] == '\\' || text[index] == '"'))
                        c = text[index++];
                    quoted.Append(c);
                }
                value = quoted.ToString();
                return true;
            }
        }
    }
}