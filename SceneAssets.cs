// PKGV format handling adapted from WPE2M by Creator Xv (@XvRendering).
// Copyright (c) 2026 Wallpaper Engine to Lively Converter Contributors.
// Licensed under MIT. See LICENSE-WPE2M.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace WallpaperStudio
{
    internal sealed class SceneAssets : IDisposable
    {
        internal const int MaxAsset = 192 * 1024 * 1024;
        private const int MaxJson = 8 * 1024 * 1024;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly char[] InvalidNameCharacters = { ':', '*', '?', '"', '<', '>', '|' };
        private readonly string root;
        private readonly string engineAssets;
        private readonly Package package;

        public SceneAssets(string root, IDictionary<string, object> project, string engine)
        {
            this.root = DirectoryRoot(root);
            object value;
            project.TryGetValue("file", out value);
            string entry = value as string;
            if (value != null && entry == null)
                throw new InvalidDataException("The Scene entry must be a relative asset name.");
            entry = ResourceName(string.IsNullOrEmpty(entry) ? "scene.json" : entry);
            string extension = Path.GetExtension(entry);
            bool isPackage = extension.Equals(".pkg", StringComparison.OrdinalIgnoreCase);
            if (!isPackage && !extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException("The Scene entry must be a JSON document or PKGV package.");
            SceneName = isPackage ? "scene.json" : entry;
            if (!string.IsNullOrWhiteSpace(engine))
            {
                string candidate = File.Exists(engine) ? Path.GetDirectoryName(Path.GetFullPath(engine)) : engine;
                candidate = Path.GetFullPath(candidate);
                if (!new DirectoryInfo(candidate).Name.Equals("assets", StringComparison.OrdinalIgnoreCase))
                    candidate = Path.Combine(candidate, "assets");
                if (Directory.Exists(candidate))
                    engineAssets = DirectoryRoot(candidate);
            }
            string packagePath = LocalFile(this.root, isPackage ? entry : "scene.pkg");
            if (packagePath != null)
                package = new Package(packagePath);
            else if (isPackage)
                throw new NotSupportedException("Missing Scene package: " + entry);
        }

        public string SceneName { get; private set; }
        public IEnumerable<string> PackagedNames { get { return package == null ? (IEnumerable<string>)Array.Empty<string>() : package.Names; } }

        public static Dictionary<string, object> ReadProject(string root)
        {
            string project = LocalFile(DirectoryRoot(root), "project.json");
            if (project == null)
                throw new NotSupportedException("Missing Scene asset: project.json");
            return ParseJson(ReadFile(project, MaxJson, false), "project.json");
        }

        public Dictionary<string, object> ReadJson(string name, bool allowEngine = true)
        {
            byte[] bytes = Read(name, MaxJson, allowEngine);
            if (bytes == null)
                throw new NotSupportedException("Missing Scene asset: " + name);
            return ParseJson(bytes, name);
        }

        public Bitmap ReadTexture(string name)
        {
            foreach (string candidate in TextureOptions(name))
            {
                byte[] bytes = Read(candidate, MaxAsset);
                if (bytes != null)
                    return SceneTexture.Decode(bytes, candidate);
            }
            throw new NotSupportedException("Missing texture: " + name);
        }

        public Size? ReadTextureSize(string name)
        {
            foreach (string candidate in TextureOptions(name))
            {
                bool tex = candidate.EndsWith(".tex", StringComparison.OrdinalIgnoreCase);
                byte[] bytes = ReadCore(candidate, tex ? 46 : MaxAsset, tex, true);
                if (bytes == null)
                    continue;
                Size? size = SceneTexture.Probe(bytes, candidate);
                if (size.HasValue)
                    return size;
            }
            return null;
        }

        // Absence is represented by null. Oversized or malformed assets throw.
        public byte[] Read(string name, int limit, bool allowEngine = true)
        {
            if (limit < 0 || limit > MaxAsset)
                throw new ArgumentOutOfRangeException(nameof(limit));
            return ReadCore(ResourceName(name), limit, false, allowEngine);
        }

        public void Dispose()
        {
            if (package != null)
                package.Dispose();
        }

        private byte[] ReadCore(string name, int limit, bool prefix, bool allowEngine)
        {
            byte[] bytes = package == null ? null : package.Read(name, limit, prefix);
            if (bytes != null)
                return bytes;
            string path = LocalFile(root, name);
            if (path == null && allowEngine && engineAssets != null)
                path = LocalFile(engineAssets, name);
            return path == null ? null : ReadFile(path, limit, prefix);
        }

        private static Dictionary<string, object> ParseJson(byte[] bytes, string name)
        {
            try
            {
                int start = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf ? 3 : 0;
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxJson, RecursionLimit = 96 };
                var result = serializer.DeserializeObject(StrictUtf8.GetString(bytes, start, bytes.Length - start)) as Dictionary<string, object>;
                if (result == null)
                    throw new InvalidDataException("Expected a JSON object: " + name);
                return result;
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException("Invalid UTF-8 JSON: " + name, ex);
            }
            catch (InvalidOperationException ex)
            {
                throw new InvalidDataException("Invalid UTF-8 JSON: " + name, ex);
            }
        }

        private static IEnumerable<string> TextureOptions(string name)
        {
            name = ResourceName(name);
            string material = name.StartsWith("materials/", StringComparison.OrdinalIgnoreCase) ? name : "materials/" + name;
            switch (Path.GetExtension(name).ToLowerInvariant())
            {
                case ".tex": case ".png": case ".jpg": case ".jpeg": case ".webp": case ".bmp": case ".tga": case ".dds":
                    yield return material;
                    if (material != name)
                        yield return name;
                    break;
                default:
                    yield return material + ".tex";
                    yield return material + ".png";
                    yield return material + ".jpg";
                    if (material != name)
                    {
                        yield return name + ".tex";
                        yield return name + ".png";
                        yield return name + ".jpg";
                    }
                    break;
            }
        }

        private static string ResourceName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 4096)
                throw new InvalidDataException("Invalid relative asset path.");
            name = name.Replace('\\', '/');
            foreach (string part in name.Split('/'))
            {
                if (part.Length == 0 || part.Length > 255 || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOfAny(InvalidNameCharacters) >= 0)
                    throw new InvalidDataException("Invalid relative asset path: " + name);
                foreach (char character in part)
                    if (character < 32)
                        throw new InvalidDataException("Invalid character in asset path.");
                int dot = part.IndexOf('.');
                string device = (dot < 0 ? part : part.Substring(0, dot)).TrimEnd(' ').ToUpperInvariant();
                if (device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" ||
                    (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) &&
                    "0123456789¹²³".IndexOf(device[3]) >= 0))
                    throw new InvalidDataException("Reserved device name in asset path: " + name);
            }
            return name;
        }

        private static string DirectoryRoot(string path)
        {
            var directory = new DirectoryInfo(Path.GetFullPath(path));
            for (DirectoryInfo current = directory; current != null; current = current.Parent)
            {
                FileAttributes attributes = File.GetAttributes(current.FullName);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                    throw new InvalidDataException("Invalid or linked asset directory: " + current.FullName);
            }
            return directory.FullName;
        }

        private static string LocalFile(string directory, string normalizedName)
        {
            string[] parts = normalizedName.Split('/');
            for (int index = 0; index < parts.Length; index++)
            {
                string path = Path.Combine(directory, parts[index]);
                FileAttributes attributes;
                if (!TryGetAttributes(path, out attributes))
                    return null;
                if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                    throw new InvalidDataException("Linked or device asset is unsupported: " + normalizedName);
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (index == parts.Length - 1)
                    return isDirectory ? null : path;
                if (!isDirectory)
                    return null;
                directory = path;
            }
            return null;
        }

        private static bool TryGetAttributes(string path, out FileAttributes attributes)
        {
            try
            {
                attributes = File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            attributes = 0;
            return false;
        }

        private static byte[] ReadFile(string path, int limit, bool prefix)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                long size = stream.Length;
                if (!prefix && size > limit)
                    throw new InvalidDataException("Asset exceeds the size limit: " + Path.GetFileName(path));
                return ReadExact(stream, (int)Math.Min(size, limit), "Truncated asset: " + Path.GetFileName(path));
            }
        }

        private static byte[] ReadExact(Stream stream, int length, string error)
        {
            byte[] bytes = new byte[length];
            int offset = 0;
            while (offset < bytes.Length)
            {
                int count = stream.Read(bytes, offset, bytes.Length - offset);
                if (count == 0)
                    throw new InvalidDataException(error);
                offset += count;
            }
            return bytes;
        }

        private sealed class Package : IDisposable
        {
            private sealed class Entry
            {
                public uint Offset;
                public uint Length;
            }

            private const long MaxIndex = 64L * 1024 * 1024;
            private const string DirectoryError = "Truncated or oversized Scene package directory.";
            private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            private readonly FileStream stream;
            private readonly long baseOffset;
            private readonly object sync = new object();

            public Package(string path)
            {
                stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    using (var reader = new BinaryReader(stream, StrictUtf8, true))
                    {
                        string version = ReadText(reader, 16);
                        if (version.Length != 8 || !version.StartsWith("PKGV", StringComparison.Ordinal) ||
                            version[4] < '0' || version[4] > '9' || version[5] < '0' || version[5] > '9' ||
                            version[6] < '0' || version[6] > '9' || version[7] < '0' || version[7] > '9')
                            throw new NotSupportedException("Expected a PKGV Scene package.");
                        CheckIndex(4);
                        uint count = reader.ReadUInt32();
                        if (count > 100000 || count > (stream.Length - stream.Position) / 13)
                            throw new InvalidDataException("Invalid Scene package entry count.");
                        for (uint index = 0; index < count; index++)
                        {
                            string name = ResourceName(ReadText(reader, 4096));
                            CheckIndex(8);
                            var entry = new Entry { Offset = reader.ReadUInt32(), Length = reader.ReadUInt32() };
                            if (entries.ContainsKey(name))
                                throw new InvalidDataException("Duplicate Scene package entry: " + name);
                            entries.Add(name, entry);
                        }
                        baseOffset = stream.Position;
                        foreach (Entry entry in entries.Values)
                            if (baseOffset + entry.Offset + entry.Length > stream.Length)
                                throw new InvalidDataException("Scene package entry extends beyond end of file.");
                    }
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
            }

            public IEnumerable<string> Names { get { return entries.Keys; } }

            public byte[] Read(string name, int limit, bool prefix)
            {
                Entry entry;
                if (!entries.TryGetValue(name, out entry))
                    return null;
                if (!prefix && entry.Length > limit)
                    throw new InvalidDataException("Asset exceeds the size limit: " + name);
                lock (sync)
                {
                    stream.Position = baseOffset + entry.Offset;
                    return ReadExact(stream, (int)Math.Min(entry.Length, limit), "Truncated package asset: " + name);
                }
            }

            public void Dispose()
            {
                lock (sync)
                    stream.Dispose();
            }

            private void CheckIndex(int length)
            {
                if (stream.Position + length > Math.Min(MaxIndex, stream.Length))
                    throw new InvalidDataException(DirectoryError);
            }

            private string ReadText(BinaryReader reader, int limit)
            {
                CheckIndex(4);
                uint length = reader.ReadUInt32();
                if (length > limit)
                    throw new InvalidDataException("Overlong Scene package entry name.");
                CheckIndex((int)length);
                try
                {
                    return StrictUtf8.GetString(ReadExact(stream, (int)length, DirectoryError));
                }
                catch (DecoderFallbackException ex)
                {
                    throw new InvalidDataException("Scene package directory is not UTF-8.", ex);
                }
            }
        }
    }
}
