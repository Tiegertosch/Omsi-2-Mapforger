using System;
using System.Collections.Generic;
using System.IO;

namespace OmsiMapEditor.Core
{
    /// <summary>Immutable folder node in a hierarchical catalog tree with recursive item counts and ownership flags.</summary>
    public sealed class CatalogFolderNode
    {
        internal CatalogFolderNode(
            string path,
            string name,
            int depth,
            int itemCount,
            bool isBaseGame,
            bool isMarkedDlc,
            IReadOnlyList<CatalogFolderNode> children)
        {
            Path = path;
            Name = name;
            Depth = depth;
            ItemCount = itemCount;
            IsBaseGame = isBaseGame;
            IsMarkedDlc = isMarkedDlc;
            Children = children;
        }

        public string Path { get; }
        public string Name { get; }
        public int Depth { get; }
        public int ItemCount { get; }
        public bool IsBaseGame { get; }
        public bool IsMarkedDlc { get; }
        public IReadOnlyList<CatalogFolderNode> Children { get; }
        public bool HasChildren => Children.Count > 0;
    }

    /// <summary>Pure hierarchical folder tree built from relative OMSI catalog asset paths.</summary>
    public sealed class CatalogFolderTree
    {
        private CatalogFolderTree(string rootFolder, int totalItemCount, IReadOnlyList<CatalogFolderNode> roots)
        {
            RootFolder = rootFolder;
            TotalItemCount = totalItemCount;
            Roots = roots;
        }

        public string RootFolder { get; }
        public int TotalItemCount { get; }
        public IReadOnlyList<CatalogFolderNode> Roots { get; }

        /// <summary>Builds a sorted folder tree under <paramref name="rootFolder"/> from asset paths.</summary>
        public static CatalogFolderTree Build(
            string rootFolder,
            IEnumerable<string> assetPaths,
            Func<string, bool> isBaseGame = null,
            Func<string, bool> isMarkedDlc = null,
            string ensureSelectedFolder = null)
        {
            var normalizedRoot = NormalizePath(rootFolder);
            var prefix = string.IsNullOrEmpty(normalizedRoot)
                ? string.Empty
                : normalizedRoot + Path.DirectorySeparatorChar;

            var rootChildren = new Dictionary<string, NodeBuilder>(StringComparer.OrdinalIgnoreCase);
            var totalItemCount = 0;

            if (assetPaths != null)
            {
                foreach (var rawPath in assetPaths)
                {
                    var normalizedAsset = NormalizePath(rawPath);
                    if (!TryGetRelative(normalizedAsset, normalizedRoot, prefix, out var relative))
                    {
                        continue;
                    }

                    var segments = relative.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length == 0)
                    {
                        continue;
                    }

                    totalItemCount++;
                    if (segments.Length == 1)
                    {
                        continue;
                    }

                    var assetIsBaseGame = isBaseGame != null && isBaseGame(rawPath);
                    var currentMap = rootChildren;
                    var currentPath = normalizedRoot;
                    for (var i = 0; i < segments.Length - 1; i++)
                    {
                        var segment = segments[i];
                        currentPath = string.IsNullOrEmpty(currentPath)
                            ? segment
                            : currentPath + Path.DirectorySeparatorChar + segment;

                        if (!currentMap.TryGetValue(segment, out var builder))
                        {
                            builder = new NodeBuilder(currentPath, segment, i);
                            currentMap[segment] = builder;
                        }

                        builder.ItemCount++;
                        if (!assetIsBaseGame)
                        {
                            builder.HasNonBaseGame = true;
                        }

                        currentMap = builder.Children;
                    }
                }
            }

            EnsureFolder(rootChildren, normalizedRoot, prefix, ensureSelectedFolder);

            var hasBasePredicate = isBaseGame != null;
            var frozenRoots = FreezeChildren(rootChildren, hasBasePredicate, isMarkedDlc);
            return new CatalogFolderTree(normalizedRoot, totalItemCount, frozenRoots);
        }

        /// <summary>Returns visible folder nodes in depth-first display order according to <paramref name="expandedPaths"/>.</summary>
        public List<CatalogFolderNode> FlattenVisible(IReadOnlyCollection<string> expandedPaths)
        {
            var visible = new List<CatalogFolderNode>();
            if (Roots.Count == 0)
            {
                return visible;
            }

            HashSet<string> expanded = null;
            if (expandedPaths != null && expandedPaths.Count > 0)
            {
                expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in expandedPaths)
                {
                    var normalized = NormalizePath(path);
                    if (!string.IsNullOrEmpty(normalized))
                    {
                        expanded.Add(normalized);
                    }
                }
            }

            AppendVisible(Roots, expanded, visible);
            return visible;
        }

        /// <summary>Returns true when <paramref name="assetPath"/> falls inside <paramref name="selectedFolder"/> (or any folder when root/null).</summary>
        public static bool ContainsPath(string rootFolder, string selectedFolder, string assetPath)
        {
            var normalizedAsset = NormalizePath(assetPath);
            if (string.IsNullOrEmpty(normalizedAsset))
            {
                return false;
            }

            var normalizedRoot = NormalizePath(rootFolder);
            var normalizedSelected = NormalizePath(selectedFolder);
            if (string.IsNullOrEmpty(normalizedSelected) ||
                string.Equals(normalizedSelected, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return normalizedAsset.StartsWith(normalizedSelected + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Returns the final folder segment name from a relative folder path.</summary>
        public static string DisplayName(string folderPath)
        {
            var normalized = NormalizePath(folderPath);
            if (string.IsNullOrEmpty(normalized))
            {
                return string.Empty;
            }

            var lastSeparator = normalized.LastIndexOf(Path.DirectorySeparatorChar);
            return lastSeparator >= 0 ? normalized.Substring(lastSeparator + 1) : normalized;
        }

        private static void EnsureFolder(
            Dictionary<string, NodeBuilder> rootChildren,
            string normalizedRoot,
            string prefix,
            string ensureSelectedFolder)
        {
            var normalizedEnsure = NormalizePath(ensureSelectedFolder);
            if (string.IsNullOrEmpty(normalizedEnsure) ||
                string.Equals(normalizedEnsure, normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (!TryGetRelative(normalizedEnsure, normalizedRoot, prefix, out var relative))
            {
                return;
            }

            var segments = relative.Split(new[] { Path.DirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            var currentMap = rootChildren;
            var currentPath = normalizedRoot;
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                currentPath = string.IsNullOrEmpty(currentPath)
                    ? segment
                    : currentPath + Path.DirectorySeparatorChar + segment;

                if (!currentMap.TryGetValue(segment, out var builder))
                {
                    builder = new NodeBuilder(currentPath, segment, i);
                    currentMap[segment] = builder;
                }

                currentMap = builder.Children;
            }
        }

        private static bool TryGetRelative(string normalizedPath, string normalizedRoot, string prefix, out string relative)
        {
            if (string.IsNullOrEmpty(normalizedPath))
            {
                relative = string.Empty;
                return false;
            }

            if (string.IsNullOrEmpty(normalizedRoot))
            {
                relative = normalizedPath;
                return true;
            }

            if (!normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                relative = string.Empty;
                return false;
            }

            relative = normalizedPath.Substring(prefix.Length);
            return !string.IsNullOrEmpty(relative);
        }

        private static IReadOnlyList<CatalogFolderNode> FreezeChildren(
            Dictionary<string, NodeBuilder> builders,
            bool hasBasePredicate,
            Func<string, bool> isMarkedDlc)
        {
            if (builders.Count == 0)
            {
                return Array.Empty<CatalogFolderNode>();
            }

            var sorted = new List<NodeBuilder>(builders.Values);
            sorted.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            var nodes = new CatalogFolderNode[sorted.Count];
            for (var i = 0; i < sorted.Count; i++)
            {
                var builder = sorted[i];
                var nodeIsBaseGame = hasBasePredicate && !builder.HasNonBaseGame && builder.ItemCount > 0;
                var nodeIsMarkedDlc = !nodeIsBaseGame && isMarkedDlc != null && isMarkedDlc(builder.Path);
                var children = FreezeChildren(builder.Children, hasBasePredicate, isMarkedDlc);
                nodes[i] = new CatalogFolderNode(
                    builder.Path,
                    builder.Name,
                    builder.Depth,
                    builder.ItemCount,
                    nodeIsBaseGame,
                    nodeIsMarkedDlc,
                    children);
            }

            return Array.AsReadOnly(nodes);
        }

        private static void AppendVisible(
            IReadOnlyList<CatalogFolderNode> nodes,
            HashSet<string> expanded,
            List<CatalogFolderNode> visible)
        {
            for (var i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                visible.Add(node);
                if (node.HasChildren && expanded != null && expanded.Contains(node.Path))
                {
                    AppendVisible(node.Children, expanded, visible);
                }
            }
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            var sep = Path.DirectorySeparatorChar;
            var unified = path.Trim()
                .Replace('\\', sep)
                .Replace('/', sep);
            if (unified.IndexOf(sep) < 0)
            {
                return unified;
            }

            var parts = unified.Split(new[] { sep }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join(sep.ToString(), parts);
        }

        private sealed class NodeBuilder
        {
            public NodeBuilder(string path, string name, int depth)
            {
                Path = path;
                Name = name;
                Depth = depth;
                Children = new Dictionary<string, NodeBuilder>(StringComparer.OrdinalIgnoreCase);
            }

            public string Path { get; }
            public string Name { get; }
            public int Depth { get; }
            public int ItemCount { get; set; }
            public bool HasNonBaseGame { get; set; }
            public Dictionary<string, NodeBuilder> Children { get; }
        }
    }
}
