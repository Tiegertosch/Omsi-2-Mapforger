using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class CatalogPaginationTests
    {
        [Test]
        public void ComputeHandlesEmptyAndExactMultiplesAndClampsOutOfRangePages()
        {
            var empty = CatalogPagination.Compute(0, 3, 48);
            Assert.AreEqual(1, empty.TotalPages);
            Assert.AreEqual(1, empty.CurrentPage);
            Assert.AreEqual(0, empty.StartIndex);
            Assert.AreEqual(0, empty.Count);
            Assert.AreEqual(0, empty.FirstItemNumber);
            Assert.AreEqual(0, empty.LastItemNumber);

            var exact = CatalogPagination.Compute(96, 2, 48);
            Assert.AreEqual(2, exact.TotalPages);
            Assert.AreEqual(2, exact.CurrentPage);
            Assert.AreEqual(48, exact.StartIndex);
            Assert.AreEqual(48, exact.Count);
            Assert.AreEqual(49, exact.FirstItemNumber);
            Assert.AreEqual(96, exact.LastItemNumber);

            var clampedHigh = CatalogPagination.Compute(100, 99, 48);
            Assert.AreEqual(3, clampedHigh.TotalPages);
            Assert.AreEqual(3, clampedHigh.CurrentPage);
            Assert.AreEqual(96, clampedHigh.StartIndex);
            Assert.AreEqual(4, clampedHigh.Count);
            Assert.AreEqual(97, clampedHigh.FirstItemNumber);
            Assert.AreEqual(100, clampedHigh.LastItemNumber);

            var clampedLow = CatalogPagination.Compute(100, 0, 48);
            Assert.AreEqual(1, clampedLow.CurrentPage);
        }

        [Test]
        public void PageSlotsProduceCompactEllipsesAtMostSevenSlots()
        {
            var small = CatalogPagination.PageSlots(2, 5);
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "4", "5" }, small.Select(Format));

            var nearStart = CatalogPagination.PageSlots(2, 20);
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "...", "20" }, nearStart.Select(Format));

            var middle = CatalogPagination.PageSlots(10, 20);
            CollectionAssert.AreEqual(new[] { "1", "...", "9", "10", "11", "...", "20" }, middle.Select(Format));
            Assert.LessOrEqual(middle.Count, 7);

            var nearEnd = CatalogPagination.PageSlots(19, 20);
            CollectionAssert.AreEqual(new[] { "1", "...", "18", "19", "20" }, nearEnd.Select(Format));
        }

        [Test]
        public void NormalizePageSizeSnapsUnknownValuesToDefault48()
        {
            Assert.AreEqual(24, CatalogPagination.NormalizePageSize(24));
            Assert.AreEqual(48, CatalogPagination.NormalizePageSize(48));
            Assert.AreEqual(96, CatalogPagination.NormalizePageSize(96));
            Assert.AreEqual(48, CatalogPagination.NormalizePageSize(120));
            Assert.AreEqual(48, CatalogPagination.NormalizePageSize(-1));
        }

        [Test]
        public void ComputeAndPageSlotsHandleBoundaryInputs()
        {
            var negativeInputs = CatalogPagination.Compute(-5, -2, 0);
            Assert.AreEqual(0, negativeInputs.TotalItems);
            Assert.AreEqual(1, negativeInputs.PageSize);
            Assert.AreEqual(1, negativeInputs.TotalPages);
            Assert.AreEqual(1, negativeInputs.CurrentPage);
            Assert.AreEqual(0, negativeInputs.StartIndex);
            Assert.AreEqual(0, negativeInputs.Count);

            CollectionAssert.IsEmpty(CatalogPagination.PageSlots(1, 0));
            CollectionAssert.IsEmpty(CatalogPagination.PageSlots(1, -3));

            var seven = CatalogPagination.PageSlots(4, 7);
            CollectionAssert.AreEqual(new[] { "1", "2", "3", "4", "5", "6", "7" }, seven.Select(Format));
        }

        private static string Format(CatalogPageSlot slot)
        {
            return slot.IsEllipsis ? "..." : slot.PageNumber.ToString();
        }
    }
}
