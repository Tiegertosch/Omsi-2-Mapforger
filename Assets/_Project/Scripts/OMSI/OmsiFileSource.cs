using System;
using System.Collections.Generic;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>
    /// Read access to the files of one OMSI map folder by relative path. The plain folder and the project workspace,
    /// which overlays edited files on the original map, both implement it.
    /// </summary>
    public interface IOmsiFileSource
    {
        /// <summary>Full path of the original map folder, for display and messages.</summary>
        string RootPath { get; }

        bool FileExists(string relativePath);

        byte[] ReadAllBytes(string relativePath);

        /// <summary>
        /// Relative paths of the files in a folder of the map ("" for the map folder itself), sorted and without
        /// duplicates. A missing folder yields no files.
        /// </summary>
        IReadOnlyList<string> EnumerateFiles(string relativeFolder, string searchPattern, bool recursive);
    }

    /// <summary>Reads a map folder directly.</summary>
    public sealed class OmsiFolderSource : IOmsiFileSource
    {
        public OmsiFolderSource(string rootPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                throw new ArgumentException("Select an OMSI map folder.", nameof(rootPath));
            RootPath = Path.GetFullPath(rootPath);
        }

        public string RootPath { get; }

        public bool FileExists(string relativePath)
        {
            return OmsiRelativePath.ResolveExistingFile(RootPath, relativePath) != null;
        }

        public byte[] ReadAllBytes(string relativePath)
        {
            var file = OmsiRelativePath.ResolveExistingFile(RootPath, relativePath);
            if (file == null)
                throw new FileNotFoundException("The map file is missing or its path is ambiguous.", OmsiRelativePath.Resolve(RootPath, relativePath));
            return File.ReadAllBytes(file);
        }

        public IReadOnlyList<string> EnumerateFiles(string relativeFolder, string searchPattern, bool recursive)
        {
            var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            OmsiRelativePath.AddFiles(RootPath, relativeFolder, searchPattern, recursive, result);
            return new List<string>(result);
        }
    }

    /// <summary>Normalizes the relative paths OMSI files use and keeps them inside their folder.</summary>
    public static class OmsiRelativePath
    {
        /// <summary>Converts OMSI's backslashes to the platform separator and rejects rooted or escaping paths.</summary>
        public static string Normalize(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                throw new ArgumentException("A relative file path is required.", nameof(relativePath));

            var normalized = relativePath.Trim().Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized))
                throw new ArgumentException("Expected a path relative to the map folder: " + relativePath, nameof(relativePath));

            var parts = new List<string>();
            foreach (var part in normalized.Split(Path.DirectorySeparatorChar))
            {
                if (part.Length == 0 || part == ".")
                    continue;
                if (part == "..")
                    throw new ArgumentException("The path leaves the map folder: " + relativePath, nameof(relativePath));
                parts.Add(part);
            }

            if (parts.Count == 0)
                throw new ArgumentException("A relative file path is required.", nameof(relativePath));
            return string.Join(Path.DirectorySeparatorChar.ToString(), parts);
        }

        /// <summary>Combines the path without inspecting the file system, including for write destinations.</summary>
        public static string Resolve(string rootPath, string relativePath)
        {
            return Path.Combine(rootPath, Normalize(relativePath));
        }

        /// <summary>Finds an existing asset file, preferring exact casing. Missing or ambiguous paths return null.</summary>
        public static string ResolveExistingFile(string rootPath, string relativePath)
        {
            return ResolveExisting(rootPath, relativePath, false);
        }

        /// <summary>Finds an existing asset file and returns its path relative to the installation.</summary>
        public static string ResolveExistingAssetPath(string rootPath, string relativePath)
        {
            var file = ResolveExistingFile(rootPath, relativePath);
            return file == null ? null : Path.GetRelativePath(rootPath, file);
        }

        internal static string ResolveExistingDirectory(string rootPath, string relativePath)
        {
            return ResolveExisting(rootPath, relativePath, true);
        }

        private static string ResolveExisting(string rootPath, string relativePath, bool directory)
        {
            var normalized = Normalize(relativePath);
            if (normalized.Length >= 2 && normalized[1] == ':' && char.IsLetter(normalized[0]))
                throw new ArgumentException("Expected a path relative to the installation: " + relativePath, nameof(relativePath));

            var exact = Path.Combine(rootPath, normalized);
            if (directory ? Directory.Exists(exact) : File.Exists(exact))
                return exact;

            var parts = normalized.Split(Path.DirectorySeparatorChar);
            var current = rootPath;
            for (var index = 0; index < parts.Length; index++)
            {
                if (!Directory.Exists(current))
                    return null;
                var wantDirectory = directory || index < parts.Length - 1;
                exact = Path.Combine(current, parts[index]);
                if (wantDirectory ? Directory.Exists(exact) : File.Exists(exact))
                {
                    current = exact;
                    continue;
                }

                string match = null;
                var entries = wantDirectory ? Directory.EnumerateDirectories(current) : Directory.EnumerateFiles(current);
                foreach (var entry in entries)
                {
                    if (!string.Equals(Path.GetFileName(entry), parts[index], StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (match != null)
                        return null;
                    match = entry;
                }
                if (match == null)
                    return null;
                current = match;
            }
            return current;
        }

        // Reuse the spelling of an existing parent directory when adding a file.
        internal static string ResolveNewFile(string rootPath, string relativePath)
        {
            var normalized = Normalize(relativePath);
            var directory = Path.GetDirectoryName(normalized);
            var parent = string.IsNullOrEmpty(directory) ? null : ResolveExistingDirectory(rootPath, directory);
            return parent == null ? Path.Combine(rootPath, normalized) : Path.Combine(parent, Path.GetFileName(normalized));
        }

        /// <summary>Adds the relative paths of matching files below <paramref name="root"/> to <paramref name="result"/>.</summary>
        internal static void AddFiles(string root, string relativeFolder, string searchPattern, bool recursive, ISet<string> result)
        {
            var folder = string.IsNullOrEmpty(relativeFolder) ? root : ResolveExistingDirectory(root, relativeFolder);
            if (!Directory.Exists(folder))
                return;
            var options = new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive,
                MatchType = MatchType.Win32,
                RecurseSubdirectories = recursive,
                AttributesToSkip = 0,
                IgnoreInaccessible = false
            };
            foreach (var path in Directory.EnumerateFiles(folder, searchPattern, options))
                result.Add(Path.GetRelativePath(root, path));
        }

        /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it.</summary>
        public static bool IsSameOrInside(string path, string folder)
        {
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(fullPath, fullFolder, StringComparison.OrdinalIgnoreCase) ||
                   fullPath.StartsWith(fullFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }
}
