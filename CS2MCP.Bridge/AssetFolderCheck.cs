using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CS2MCP
{
    /// <summary>
    /// Checks an asset source folder against the rules of the game's asset
    /// pipeline before an import. Uses no game types, so it is tested outside
    /// the game (tests/AssetFolderCheckTests.cs).
    ///
    /// The pipeline takes every folder that holds supported files, at any
    /// depth, as one asset named after that folder. Textures are assigned by
    /// their name suffix.
    /// </summary>
    internal sealed class AssetFolderCheck
    {
        private const int MaxEntries = 2000;
        private const int MaxLogEntries = 40;

        private static readonly string[] kTextureExtensions = { ".png", ".tif", ".tiff" };
        private static readonly string[] kIgnoredImageExtensions = { ".jpg", ".jpeg", ".tga", ".dds", ".bmp", ".psd" };
        private static readonly string[] kCatalogFiles = { "AssetCatalog.json", "CharacterDescriptor.json" };

        /// <summary>Full path with forward slashes, starting with Root.</summary>
        public string Folder { get; private set; }

        /// <summary>Project root, without a trailing slash.</summary>
        public string Root { get; private set; }

        /// <summary>Folder relative to Root; the game derives asset ids from it.</summary>
        public string RelativePath { get; private set; }

        /// <summary>Folder name, which becomes the asset's name.</summary>
        public string AssetName { get; private set; }

        public List<string> Models { get; } = new List<string>();
        public List<string> Textures { get; } = new List<string>();
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();

        public bool Ok => Errors.Count == 0;

        /// <summary>
        /// Without root, uses preferredRoot (the editor's last project root) if
        /// the folder is inside it, otherwise the folder's parent.
        /// </summary>
        public static AssetFolderCheck Run(string folder, string root, string preferredRoot)
        {
            var check = new AssetFolderCheck();
            try
            {
                if (check.ResolvePaths(folder, root, preferredRoot))
                {
                    check.Scan();
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException
                || e is ArgumentException || e is NotSupportedException)
            {
                check.Errors.Add($"cannot read the folder: {e.Message}");
            }
            return check;
        }

        private bool ResolvePaths(string folder, string root, string preferredRoot)
        {
            if (!TryNormalize(folder, out string fullFolder))
            {
                Errors.Add("folder must be an absolute path on a local drive, such as D:/assets/MyBench");
                return false;
            }
            if (!Directory.Exists(fullFolder))
            {
                Errors.Add($"folder not found: {fullFolder}");
                return false;
            }

            string relative;
            string fullRoot;
            if (!string.IsNullOrWhiteSpace(root))
            {
                if (!TryNormalize(root, out fullRoot) || !TryGetRelative(fullFolder, fullRoot, out relative))
                {
                    Errors.Add("root must be an absolute path of a folder above the asset folder");
                    return false;
                }
            }
            else if (!TryNormalize(preferredRoot, out fullRoot) || !TryGetRelative(fullFolder, fullRoot, out relative))
            {
                int slash = fullFolder.LastIndexOf('/');
                if (slash < 0)
                {
                    Errors.Add("folder must not be a drive root");
                    return false;
                }
                fullRoot = fullFolder.Substring(0, slash);
                relative = fullFolder.Substring(slash + 1);
            }

            Root = fullRoot;
            RelativePath = relative;
            // The pipeline matches the root case-sensitively.
            Folder = fullRoot + "/" + relative;
            AssetName = relative.Substring(relative.LastIndexOf('/') + 1);
            return true;
        }

        private static bool TryNormalize(string path, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }
            string trimmed = path.Trim();
            // Drive paths only: a UNC path would make the game contact that host.
            if (trimmed.Length < 3 || !char.IsLetter(trimmed[0]) || trimmed[1] != ':'
                || (trimmed[2] != '/' && trimmed[2] != '\\'))
            {
                return false;
            }
            normalized = Path.GetFullPath(trimmed).Replace('\\', '/').TrimEnd('/');
            return true;
        }

        private static bool TryGetRelative(string folder, string root, out string relative)
        {
            relative = null;
            if (!folder.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            relative = folder.Substring(root.Length + 1);
            return relative.Length > 0;
        }

        private void Scan()
        {
            foreach (string path in Directory.EnumerateFiles(Folder).Take(MaxEntries))
            {
                string name = Path.GetFileName(path);
                string extension = Path.GetExtension(name).ToLowerInvariant();
                if (extension == ".fbx")
                {
                    Models.Add(name);
                    if (new FileInfo(path).Length == 0)
                    {
                        Errors.Add($"{name} is empty");
                    }
                }
                else if (kTextureExtensions.Contains(extension))
                {
                    Textures.Add(name);
                }
                else if (kIgnoredImageExtensions.Contains(extension))
                {
                    Warnings.Add($"{name} is ignored: the game reads only PNG and TIFF textures");
                }
                else if (kCatalogFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    Errors.Add($"{name}: character and catalog imports are not supported");
                }
            }
            Models.Sort(StringComparer.OrdinalIgnoreCase);
            Textures.Sort(StringComparer.OrdinalIgnoreCase);

            if (Models.Count == 0)
            {
                Errors.Add("no .fbx model directly in the folder");
            }
            else if (!Models.Contains(AssetName + ".fbx", StringComparer.OrdinalIgnoreCase))
            {
                Warnings.Add($"no {AssetName}.fbx: the main model should be named after the folder, which names the asset");
            }
            CheckTexture("_BaseColor", "the model will have no color texture");
            CheckTexture("_Normal", "no surface detail");
            CheckTexture("_MaskMap", "default metalness and smoothness");
            ScanSubfolders();
        }

        private void CheckTexture(string suffix, string effect)
        {
            string expected = AssetName + suffix;
            if (Models.Count > 0
                && !Textures.Any(t => string.Equals(Path.GetFileNameWithoutExtension(t), expected, StringComparison.OrdinalIgnoreCase)))
            {
                Warnings.Add($"no {expected}.png: {effect}, unless settings.json shares a texture");
            }
        }

        private void ScanSubfolders()
        {
            int visited = 0;
            var pending = new Stack<string>();
            pending.Push(Folder);
            while (pending.Count > 0)
            {
                foreach (string sub in Directory.EnumerateDirectories(pending.Pop()))
                {
                    if (Path.GetFileName(sub).StartsWith(".", StringComparison.Ordinal))
                    {
                        continue; // skipped by the pipeline too
                    }
                    string shown = sub.Substring(Folder.Length + 1).Replace('\\', '/');
                    bool hasModel = false;
                    bool hasTexture = false;
                    foreach (string file in Directory.EnumerateFiles(sub))
                    {
                        if (++visited > MaxEntries)
                        {
                            Errors.Add($"more than {MaxEntries} files in subfolders; choose the folder of a single asset");
                            return;
                        }
                        string extension = Path.GetExtension(file).ToLowerInvariant();
                        hasModel |= extension == ".fbx";
                        hasTexture |= kTextureExtensions.Contains(extension);
                    }
                    if (hasModel)
                    {
                        Errors.Add($"subfolder {shown} contains models and would become a separate asset; import one asset folder at a time");
                    }
                    else if (hasTexture)
                    {
                        Warnings.Add($"subfolder {shown} contains images that the game will also process; move them out or start its name with a dot");
                    }
                    if (++visited > MaxEntries)
                    {
                        Errors.Add($"more than {MaxEntries} subfolder entries; choose the folder of a single asset");
                        return;
                    }
                    pending.Push(sub);
                }
            }
        }

        /// <summary>
        /// Warnings and errors from game log text, whose entries start with
        /// "[time] {context} [LEVEL]". An error keeps the line after it, which
        /// names the exception.
        /// </summary>
        public static void ParseLog(string text, List<string> warnings, List<string> errors)
        {
            bool afterError = false;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r', ' ');
                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    afterError = false;
                    if (TryStripLevel(line, "[WARN]", out string message))
                    {
                        AddCapped(warnings, message);
                    }
                    else if (TryStripLevel(line, "[ERROR]", out message)
                        || TryStripLevel(line, "[CRITICAL]", out message)
                        || TryStripLevel(line, "[FATAL]", out message))
                    {
                        afterError = AddCapped(errors, message);
                    }
                }
                else if (afterError && line.Trim().Length > 0)
                {
                    errors[errors.Count - 1] = (errors[errors.Count - 1] + " " + line.Trim()).Trim();
                    afterError = false;
                }
            }
        }

        private static bool TryStripLevel(string line, string level, out string message)
        {
            int index = line.IndexOf(level, StringComparison.Ordinal);
            message = index < 0 ? null : line.Substring(index + level.Length).Trim();
            return index >= 0;
        }

        private static bool AddCapped(List<string> list, string message)
        {
            if (list.Count >= MaxLogEntries)
            {
                return false;
            }
            list.Add(message);
            return true;
        }
    }
}
