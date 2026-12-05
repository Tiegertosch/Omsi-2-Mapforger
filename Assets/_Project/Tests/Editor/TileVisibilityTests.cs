using NUnit.Framework;
using OmsiMapEditor.Core;

namespace OmsiMapEditor.Tests
{
    public sealed class TileVisibilityTests
    {
        [TestCase(3, 3)]
        [TestCase(5, 5)]
        [TestCase(7, 7)]
        [TestCase(10, 10)]
        [TestCase(15, 15)]
        [TestCase(0, 0)]
        [TestCase(-1, 7)]
        [TestCase(4, 7)]
        [TestCase(99, 7)]
        public void NormalizeRadiusKeepsSupportedValuesAndDefaultsInvalidOnes(int stored, int expected)
        {
            Assert.AreEqual(expected, TileVisibilitySettings.NormalizeRadius(stored));
        }

        [TestCase(0, true)]
        [TestCase(-1, true)]
        [TestCase(7, false)]
        public void UnlimitedWindowIncludesEveryTileAndHasNoBounds(int radius, bool apply)
        {
            var window = TileVisibilityWindow.FromView(150.0, 150.0, 0.0, 0.0, 300.0, radius, apply);

            Assert.AreEqual(default(TileVisibilityWindow), window);
            Assert.IsFalse(window.IsLimited);
            Assert.IsTrue(window.ContainsTile(int.MaxValue, int.MinValue));
            Assert.IsFalse(window.TryGetBounds(0.0, 0.0, 300.0, out _, out _, out _, out _));
        }

        [Test]
        public void FromViewUsesAnInclusiveSquareAroundTheAbsoluteTile()
        {
            const double tileSize = 371.9;
            const double originX = 2400 * tileSize;
            const double originY = 11270 * tileSize;
            var window = TileVisibilityWindow.FromView(2 * tileSize + 100.0, 9 * tileSize + 200.0,
                originX, originY, tileSize, 7, true);

            Assert.IsTrue(window.IsLimited);
            Assert.AreEqual(2402, window.CenterTileX);
            Assert.AreEqual(11279, window.CenterTileY);
            Assert.AreEqual(7, window.RadiusTiles);
            Assert.IsTrue(window.ContainsTile(2395, 11272));
            Assert.IsTrue(window.ContainsTile(2409, 11286));
            Assert.IsFalse(window.ContainsTile(2394, 11279));
            Assert.IsFalse(window.ContainsTile(2410, 11279));
            Assert.IsFalse(window.ContainsTile(2402, 11271));
            Assert.IsFalse(window.ContainsTile(2402, 11287));
            Assert.IsTrue(window.TryGetBounds(originX, originY, tileSize, out var minX, out var minY, out var maxX, out var maxY));
            Assert.AreEqual(-1859.5, minX, 1e-6);
            Assert.AreEqual(743.8, minY, 1e-6);
            Assert.AreEqual(3719.0, maxX, 1e-6);
            Assert.AreEqual(6322.3, maxY, 1e-6);
        }

        [Test]
        public void NegativeWorldCoordinatesFloorToTheContainingTiles()
        {
            var window = TileVisibilityWindow.FromView(-10.0, -305.0, 0.0, 0.0, 300.0, 3, true);

            Assert.AreEqual(-1, window.CenterTileX);
            Assert.AreEqual(-2, window.CenterTileY);
            Assert.IsTrue(window.TryGetBounds(0.0, 0.0, 300.0, out var minX, out var minY, out var maxX, out var maxY));
            Assert.AreEqual(-1200.0, minX);
            Assert.AreEqual(-1500.0, minY);
            Assert.AreEqual(900.0, maxX);
            Assert.AreEqual(600.0, maxY);
        }

        [TestCase(0.0, 3, 11270)]
        [TestCase(-1e-12, 2, 11269)]
        [TestCase(1e-12, 3, 11270)]
        public void FromViewDistinguishesEitherSideOfAFractionalTileBoundary(double offset, int expectedX, int expectedY)
        {
            const double tileSize = 371.9;
            const double originX = tileSize;
            const double originY = 11270 * tileSize;
            const double boundaryX = 3 * tileSize - originX;
            var window = TileVisibilityWindow.FromView(boundaryX + offset, offset, originX, originY, tileSize, 7, true);

            Assert.AreEqual(expectedX, window.CenterTileX);
            Assert.AreEqual(expectedY, window.CenterTileY);
        }

        [Test]
        public void WindowsCompareByCenterAndRadiusNotByPositionWithinATile()
        {
            var window = TileVisibilityWindow.FromView(30.0, 30.0, 0.0, 0.0, 300.0, 7, true);
            var same = TileVisibilityWindow.FromView(299.0, 299.0, 0.0, 0.0, 300.0, 7, true);

            Assert.IsTrue(window.Equals(same));
            Assert.IsTrue(window.Equals((object)same));
            Assert.IsTrue(window == same);
            Assert.AreEqual(window.GetHashCode(), same.GetHashCode());
            Assert.IsTrue(window != TileVisibilityWindow.FromView(300.0, 30.0, 0.0, 0.0, 300.0, 7, true));
            Assert.IsTrue(window != TileVisibilityWindow.FromView(30.0, 300.0, 0.0, 0.0, 300.0, 7, true));
            Assert.IsTrue(window != TileVisibilityWindow.FromView(30.0, 30.0, 0.0, 0.0, 300.0, 10, true));
            Assert.IsTrue(window != TileVisibilityWindow.Unlimited);
        }

        [TestCase(0.0, 0.0, 0.0)]
        [TestCase(0.0, 0.0, -1.0)]
        [TestCase(0.0, 0.0, double.NaN)]
        [TestCase(0.0, 0.0, double.PositiveInfinity)]
        [TestCase(double.NaN, 0.0, 300.0)]
        [TestCase(0.0, double.NegativeInfinity, 300.0)]
        [TestCase(double.MaxValue, double.MaxValue, 300.0)]
        [TestCase(2147483648.0, 0.0, 1.0)]
        [TestCase(-2147483649.0, 0.0, 1.0)]
        public void FromViewFallsBackToUnlimitedForInvalidGeometry(double center, double origin, double tileSize)
        {
            Assert.AreEqual(TileVisibilityWindow.Unlimited,
                TileVisibilityWindow.FromView(center, 0.0, origin, 0.0, tileSize, 7, true));
        }

        [Test]
        public void ContainmentAndBoundsDoNotWrapAtIntLimits()
        {
            var window = TileVisibilityWindow.FromView(int.MaxValue + 0.75, int.MinValue, 0.0, 0.0, 1.0, 3, true);

            Assert.IsTrue(window.IsLimited);
            Assert.IsTrue(window.ContainsTile(int.MaxValue, int.MinValue));
            Assert.IsFalse(window.ContainsTile(int.MinValue, int.MaxValue));
            Assert.IsTrue(window.TryGetBounds(0.0, 0.0, 1.0, out _, out var minY, out var maxX, out _));
            Assert.AreEqual(-2147483651.0, minY);
            Assert.AreEqual(2147483651.0, maxX);
        }

        [TestCase(double.NaN, 300.0)]
        [TestCase(double.PositiveInfinity, 300.0)]
        [TestCase(0.0, double.PositiveInfinity)]
        [TestCase(0.0, double.MaxValue)]
        [TestCase(double.MaxValue, 300.0)]
        public void TryGetBoundsRejectsUnusableRectangles(double origin, double tileSize)
        {
            var window = TileVisibilityWindow.FromView(30.0, 30.0, 0.0, 0.0, 300.0, 7, true);

            Assert.IsFalse(window.TryGetBounds(origin, 0.0, tileSize, out var minX, out var minY, out var maxX, out var maxY));
            Assert.AreEqual(0.0, minX);
            Assert.AreEqual(0.0, minY);
            Assert.AreEqual(0.0, maxX);
            Assert.AreEqual(0.0, maxY);
        }
    }
}
