using System;
using System.Collections.Generic;

namespace OmsiMapEditor.Core
{
    /// <summary>Computed slice and display range for a paginated catalog view.</summary>
    public readonly struct CatalogPageState
    {
        public CatalogPageState(int totalItems, int pageSize, int totalPages, int currentPage, int startIndex, int count)
        {
            TotalItems = totalItems;
            PageSize = pageSize;
            TotalPages = totalPages;
            CurrentPage = currentPage;
            StartIndex = startIndex;
            Count = count;
        }

        public int TotalItems { get; }
        public int PageSize { get; }
        public int TotalPages { get; }
        public int CurrentPage { get; }
        public int StartIndex { get; }
        public int Count { get; }
        public int FirstItemNumber => Count > 0 ? StartIndex + 1 : 0;
        public int LastItemNumber => Count > 0 ? StartIndex + Count : 0;
    }

    /// <summary>Single slot in a compact page strip: either a page number or an ellipsis gap.</summary>
    public readonly struct CatalogPageSlot
    {
        private CatalogPageSlot(bool isEllipsis, int pageNumber)
        {
            IsEllipsis = isEllipsis;
            PageNumber = pageNumber;
        }

        public bool IsEllipsis { get; }
        public int PageNumber { get; }

        public static CatalogPageSlot Ellipsis => new CatalogPageSlot(true, 0);

        public static CatalogPageSlot Page(int number)
        {
            return new CatalogPageSlot(false, number);
        }
    }

    /// <summary>Pure pagination calculations for catalog item lists.</summary>
    public static class CatalogPagination
    {
        public static readonly int[] PageSizes = { 24, 48, 96 };
        public const int DefaultPageSize = 48;

        /// <summary>Returns <paramref name="requested"/> if supported, otherwise <see cref="DefaultPageSize"/>.</summary>
        public static int NormalizePageSize(int requested)
        {
            foreach (var size in PageSizes)
            {
                if (size == requested)
                {
                    return size;
                }
            }

            return DefaultPageSize;
        }

        /// <summary>Computes clamped page bounds and item slice indices for the requested page.</summary>
        public static CatalogPageState Compute(int totalItems, int requestedPage, int pageSize)
        {
            var safeTotal = Math.Max(0, totalItems);
            var safeSize = Math.Max(1, pageSize);
            var totalPages = safeTotal == 0 ? 1 : (safeTotal - 1) / safeSize + 1;
            var currentPage = Math.Max(1, Math.Min(totalPages, requestedPage));
            var start = (currentPage - 1) * safeSize;
            var count = Math.Min(safeSize, Math.Max(0, safeTotal - start));
            return new CatalogPageState(safeTotal, safeSize, totalPages, currentPage, start, count);
        }

        /// <summary>Builds a compact list of page slots (at most 7 entries) with ellipsis gaps when needed.</summary>
        public static List<CatalogPageSlot> PageSlots(int currentPage, int totalPages)
        {
            var result = new List<CatalogPageSlot>();
            if (totalPages <= 0)
            {
                return result;
            }

            var clamped = Math.Max(1, Math.Min(totalPages, currentPage));
            if (totalPages <= 7)
            {
                for (var page = 1; page <= totalPages; page++)
                {
                    result.Add(CatalogPageSlot.Page(page));
                }

                return result;
            }

            result.Add(CatalogPageSlot.Page(1));
            var windowStart = Math.Max(2, clamped - 1);
            var windowEnd = Math.Min(totalPages - 1, clamped + 1);
            if (windowStart > 2)
            {
                result.Add(CatalogPageSlot.Ellipsis);
            }

            for (var page = windowStart; page <= windowEnd; page++)
            {
                result.Add(CatalogPageSlot.Page(page));
            }

            if (windowEnd < totalPages - 1)
            {
                result.Add(CatalogPageSlot.Ellipsis);
            }

            result.Add(CatalogPageSlot.Page(totalPages));
            return result;
        }
    }
}
