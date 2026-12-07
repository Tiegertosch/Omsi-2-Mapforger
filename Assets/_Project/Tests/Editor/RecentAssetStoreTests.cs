using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class RecentAssetStoreTests
    {
        [Test]
        public void RecordMovesExistingToFrontDeduplicatesCaseInsensitivelyAndCapsAtCapacity()
        {
            var store = new RecentAssetStore(3);
            store.Record(@"Splines\a.sli");
            store.Record(@"Splines\b.sli");
            store.Record(@"Splines\c.sli");
            store.Record(@"splines\A.sli");

            CollectionAssert.AreEqual(new[] { @"splines\A.sli", @"Splines\c.sli", @"Splines\b.sli" }, store.Items);

            store.Record(@"Splines\d.sli");
            CollectionAssert.AreEqual(new[] { @"Splines\d.sli", @"splines\A.sli", @"Splines\c.sli" }, store.Items);
        }

        [Test]
        public void SerializeAndLoadRoundTripsOrderAndIgnoresBlankEntries()
        {
            var store = new RecentAssetStore(30);
            store.Record(@"Sceneryobjects\x.sco");
            store.Record(@"Sceneryobjects\y.sco");
            var saved = store.Serialize();

            var loaded = new RecentAssetStore(30);
            loaded.Load("\n" + saved + "\n  \n");
            CollectionAssert.AreEqual(new[] { @"Sceneryobjects\y.sco", @"Sceneryobjects\x.sco" }, loaded.Items);
        }

        [Test]
        public void ContainsAndIndexOfTrimAndIgnoreCaseAndBlankPaths()
        {
            var store = new RecentAssetStore();
            Assert.AreEqual(30, RecentAssetStore.DefaultCapacity);
            Assert.AreEqual(0, store.Count);

            store.Record(null);
            store.Record("   ");
            Assert.AreEqual(0, store.Count);

            store.Record(@"  Splines\One.sli  ");
            store.Record(@"Splines\Two.sli");

            Assert.AreEqual(2, store.Count);
            Assert.IsTrue(store.Contains(@"splines\one.sli"));
            Assert.IsFalse(store.Contains(@"Splines\Missing.sli"));
            Assert.IsFalse(store.Contains(" "));
            Assert.AreEqual(0, store.IndexOf(@"SPLINES\TWO.SLI"));
            Assert.AreEqual(1, store.IndexOf(@"  splines\one.sli "));
            Assert.AreEqual(-1, store.IndexOf(null));
        }

        [Test]
        public void LoadDeduplicatesAndCapsAtCapacityAndHandlesNullOrEmpty()
        {
            var store = new RecentAssetStore(2);
            store.Record(@"Splines\existing.sli");
            store.Load(null);
            Assert.AreEqual(0, store.Count);

            store.Load("Splines\\a.sli\r\nSPLINES\\A.SLI\r\nSplines\\b.sli\r\nSplines\\c.sli");
            CollectionAssert.AreEqual(new[] { @"Splines\a.sli", @"Splines\b.sli" }, store.Items);

            var minCapacity = new RecentAssetStore(0);
            minCapacity.Record(@"Splines\first.sli");
            minCapacity.Record(@"Splines\second.sli");
            CollectionAssert.AreEqual(new[] { @"Splines\second.sli" }, minCapacity.Items);
        }
    }
}
