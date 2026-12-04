using System;
using System.Collections.Generic;

namespace OmsiMapEditor.Core
{
    /// <summary>Bounded most-recently-used list of relative asset paths with case-insensitive deduplication.</summary>
    public sealed class RecentAssetStore
    {
        public const int DefaultCapacity = 30;

        private readonly int capacity;
        private readonly List<string> items = new List<string>();

        /// <summary>Initializes an empty store capped to at least one entry.</summary>
        public RecentAssetStore(int capacity = DefaultCapacity)
        {
            this.capacity = Math.Max(1, capacity);
        }

        public IReadOnlyList<string> Items => items;

        public int Count => items.Count;

        /// <summary>Returns whether <paramref name="path"/> is currently in the recent list.</summary>
        public bool Contains(string path)
        {
            return IndexOf(path) >= 0;
        }

        /// <summary>Returns the zero-based index of <paramref name="path"/> using ordinal case-insensitive matching, or -1 if absent.</summary>
        public int IndexOf(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return -1;
            }

            var trimmed = path.Trim();
            for (var index = 0; index < items.Count; index++)
            {
                if (string.Equals(items[index], trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }

            return -1;
        }

        /// <summary>Inserts <paramref name="path"/> at the front, removing any prior case-insensitive match and trimming beyond capacity.</summary>
        public void Record(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var trimmed = path.Trim();
            var existing = IndexOf(trimmed);
            if (existing >= 0)
            {
                items.RemoveAt(existing);
            }

            items.Insert(0, trimmed);
            if (items.Count > capacity)
            {
                items.RemoveRange(capacity, items.Count - capacity);
            }
        }

        /// <summary>Replaces the list from newline-delimited serialized entries, ignoring blanks and duplicates beyond capacity.</summary>
        public void Load(string serialized)
        {
            items.Clear();
            if (string.IsNullOrEmpty(serialized))
            {
                return;
            }

            foreach (var raw in serialized.Split('\n'))
            {
                var trimmed = raw.Trim();
                if (trimmed.Length == 0 || IndexOf(trimmed) >= 0)
                {
                    continue;
                }

                items.Add(trimmed);
                if (items.Count >= capacity)
                {
                    break;
                }
            }
        }

        /// <summary>Serializes the recent list as newline-delimited entries in MRU order.</summary>
        public string Serialize()
        {
            return string.Join("\n", items);
        }
    }
}
