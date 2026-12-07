using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiMapPathsTests
    {
        // A two-way road: lane 0 runs along the spline 2 m to its right, lane 1 against it 2 m to its left.
        private static readonly OmsiSplineProfile Road = OmsiSplineProfile.Parse(
            Encoding.UTF8.GetBytes("[path]\r\n0\r\n2\r\n0\r\n3\r\n0\r\n[path]\r\n0\r\n-2\r\n0\r\n3\r\n1\r\n"), @"Splines\road.sli");

        // A crossing with one path 10 m straight ahead, 3 m wide, one way, with the right indicator.
        private static readonly OmsiSceneryObject Crossing = OmsiSceneryObject.Parse(
            Encoding.UTF8.GetBytes("[path]\r\n0\r\n0\r\n0\r\n0\r\n0\r\n10\r\n0\r\n0\r\n0\r\n3\r\n0\r\n3\r\n"));

        private string mapFolder;

        [SetUp]
        public void CreateMap()
        {
            mapFolder = Path.Combine(Path.GetTempPath(), "mapforge-paths-" + Guid.NewGuid().ToString("N"), "Testmap");
            Directory.CreateDirectory(mapFolder);
            WriteTile("global.cfg", "[map]", "0", "0", "tile_0_0.map", "");
            // Splines 30 and 31 run east one after the other from 0, 0; spline 32 runs east from 0, 20, mirrored (x, height, y).
            WriteTile("tile_0_0.map", "[version]", "14", "",
                "[spline]", "0", @"Splines\road.sli", "30", "0", "31", "0", "0", "0", "90", "50", "0", "0", "0", "0", "0", "0", "0", "0", "",
                "[rule]", "0", "priority", "192", "0", "",
                "[spline]", "0", @"Splines\road.sli", "31", "30", "0", "50", "0", "0", "90", "50", "0", "0", "0", "0", "0", "0", "0", "0", "",
                "[spline]", "0", @"Splines\road.sli", "32", "0", "0", "0", "0", "20", "90", "50", "0", "0", "0", "0", "0", "0", "0", "0", "mirror", "",
                "[object]", "0", @"Sceneryobjects\crossing.sco", "12", "150", "150", "0", "0", "0", "0", "0", "",
                "[rule]", "0", "speedlimit", "30", "0", "",
                "[kill_rule]", "0", "speedlimit", "30", "0", "",
                "[rule]", "0", "trafficdensity", "0.5", "2", "");
        }

        [TearDown]
        public void DeleteMap()
        {
            var root = Directory.GetParent(mapFolder).FullName;
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }

        [Test]
        public void PathsLieBesideSplinesAndInObjectsWithTheirRules()
        {
            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            var tile = summary.Tiles[0];

            var rules = tile.Splines.Single(spline => spline.Id == 30).Rules;
            Assert.AreEqual("priority", rules.Single().Name);
            Assert.AreEqual(192.0, rules.Single().Value);
            Assert.AreEqual(3, tile.Objects.Single().Rules.Count);
            Assert.IsEmpty(tile.Splines.Single(spline => spline.Id == 31).Rules);

            var paths = OmsiMapPaths.OfTile(summary, tile, asset => asset.EndsWith("crossing.sco", StringComparison.OrdinalIgnoreCase) ? Crossing : null,
                asset => asset.EndsWith("road.sli", StringComparison.OrdinalIgnoreCase) ? Road : null);

            Assert.AreEqual(7, paths.Count);
            var right = paths.Single(path => path.ElementId == 30 && path.PathIndex == 0);
            Assert.IsTrue(right.OnSpline);
            Assert.AreEqual(0, right.Direction);
            Assert.AreEqual(0.0, right.Points[0].X, 1e-9);
            Assert.AreEqual(-2.0, right.Points[0].Y, 1e-9);
            Assert.AreEqual(50.0, right.Points.Last().X, 1e-9);
            Assert.AreEqual(192.0, right.Rule("priority"));
            Assert.IsNull(paths.Single(path => path.ElementId == 30 && path.PathIndex == 1).Rule("priority"));

            // Mirrored: lane 0 lies on the left and runs against the spline.
            var mirrored = paths.Single(path => path.ElementId == 32 && path.PathIndex == 0);
            Assert.AreEqual(22.0, mirrored.Points[0].Y, 1e-9);
            Assert.AreEqual(1, mirrored.Direction);

            var crossing = paths.Single(path => path.ElementId == 12);
            Assert.IsFalse(crossing.OnSpline);
            Assert.AreEqual(3, crossing.Blinker);
            Assert.AreEqual(150.0, crossing.Points[0].Y, 1e-9);
            Assert.AreEqual(160.0, crossing.Points.Last().Y, 1e-9);
            // The speed limit is taken away again; the density stays.
            Assert.IsNull(crossing.Rule("speedlimit"));
            Assert.AreEqual(0.5, crossing.Rule("trafficdensity"));
        }

        [Test]
        public void EndsNoOtherPathJoinsAreOpen()
        {
            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            var paths = OmsiMapPaths.OfTile(summary, summary.Tiles[0], asset => asset.EndsWith("crossing.sco", StringComparison.OrdinalIgnoreCase) ? Crossing : null,
                asset => asset.EndsWith("road.sli", StringComparison.OrdinalIgnoreCase) ? Road : null);

            OmsiMapPaths.FindOpenEnds(paths);

            OmsiMapPath Lane(int id, int index) => paths.Single(path => path.ElementId == id && path.PathIndex == index);
            // Eastbound: spline 30's lane goes on into spline 31's at x = 50.
            Assert.IsTrue(Lane(30, 0).OpenStart);
            Assert.IsFalse(Lane(30, 0).OpenEnd);
            Assert.IsFalse(Lane(31, 0).OpenStart);
            Assert.IsTrue(Lane(31, 0).OpenEnd);
            // Westbound the other way round: spline 31's lane feeds spline 30's at x = 50.
            Assert.IsFalse(Lane(30, 1).OpenEnd);
            Assert.IsTrue(Lane(30, 1).OpenStart);
            Assert.IsFalse(Lane(31, 1).OpenStart);
            // Nothing joins the crossing's path or the mirrored spline's.
            Assert.IsTrue(paths.Single(path => path.ElementId == 12).OpenStart);
            Assert.IsTrue(paths.Single(path => path.ElementId == 12).OpenEnd);
            Assert.IsTrue(Lane(32, 0).OpenStart && Lane(32, 0).OpenEnd);
        }

        [Test]
        public void SplinePathsCarryRenderedLinearElevationsAndMirroredCurvePlacement()
        {
            // Invisible path profile (no surface strips) with a single road lane 2 m to the right and 0.25 m above spline base.
            var elevatedProfile = OmsiSplineProfile.Parse(
                Encoding.UTF8.GetBytes("[path]\r\n0\r\n2\r\n0.25\r\n3\r\n0\r\n"), @"Splines\elevated.sli");

            // Spline 40: 48 m [spline_h] rising from 12 m to 16 m with changing gradients (0% -> 16%) so HeightAt(24) != 14 m.
            // Spline 41: 32 m mirrored curved [spline_h] (radius 40 m) rising from 8 m to 12 m with nonzero lateral offset.
            WriteTile("tile_0_0.map", "[version]", "14", "",
                "[spline_h]", "0", @"Splines\elevated.sli", "40", "0", "0", "0", "12", "40", "90", "48", "0", "0", "16", "4", "0", "0", "0", "0", "0", "",
                "[spline_h]", "0", @"Splines\elevated.sli", "41", "0", "0", "10", "8", "80", "0", "32", "40", "0", "0", "4", "0", "0", "0", "0", "0", "mirror", "",
                "[object]", "0", @"Sceneryobjects\crossing.sco", "12", "150", "150", "0", "0", "0", "0", "0", "");

            var summary = OmsiMapReader.Read(Path.Combine(mapFolder, "global.cfg"));
            var tile = summary.Tiles[0];
            var spline40 = tile.Splines.Single(spline => spline.Id == 40);
            Assert.IsTrue(spline40.IsSplineH);
            Assert.AreEqual(12.0, spline40.Height, 1e-9);
            Assert.AreEqual(16.0, spline40.EndHeight, 1e-9);
            // Confirm gradient-based HeightAt differs from the linear surface midpoint (14.0 m).
            Assert.That(Math.Abs(spline40.HeightAt(24.0) - 14.0), Is.GreaterThan(0.5));

            var paths = OmsiMapPaths.OfTile(summary, tile,
                asset => asset.EndsWith("crossing.sco", StringComparison.OrdinalIgnoreCase) ? Crossing : null,
                asset => asset.EndsWith("elevated.sli", StringComparison.OrdinalIgnoreCase) ? elevatedProfile : null);

            var raised = paths.Single(path => path.ElementId == 40 && path.PathIndex == 0);
            Assert.AreEqual(13, raised.Points.Length);
            Assert.IsNotNull(raised.SampleHeights);
            Assert.AreEqual(raised.Points.Length, raised.SampleHeights.Length);
            Assert.AreEqual(12.25, raised.SampleHeights[0], 1e-9);
            Assert.AreEqual(14.25, raised.SampleHeights[6], 1e-9);
            Assert.AreEqual(16.25, raised.SampleHeights[12], 1e-9);

            // Mirrored curved lane: lateral offset flips to -2 m (west of north-heading start), direction flips to 1.
            var mirrored = paths.Single(path => path.ElementId == 41 && path.PathIndex == 0);
            Assert.AreEqual(9, mirrored.Points.Length);
            Assert.AreEqual(1, mirrored.Direction);
            Assert.AreEqual(8.0, mirrored.Points[0].X, 1e-9);
            Assert.AreEqual(80.0, mirrored.Points[0].Y, 1e-9);
            var endAngle = 32.0 / 40.0;
            var expectedEndX = 10.0 + 40.0 * (1.0 - Math.Cos(endAngle)) - 2.0 * Math.Cos(endAngle);
            var expectedEndY = 80.0 + 40.0 * Math.Sin(endAngle) + 2.0 * Math.Sin(endAngle);
            Assert.AreEqual(expectedEndX, mirrored.Points[8].X, 1e-9);
            Assert.AreEqual(expectedEndY, mirrored.Points[8].Y, 1e-9);
            Assert.IsNotNull(mirrored.SampleHeights);
            Assert.AreEqual(mirrored.Points.Length, mirrored.SampleHeights.Length);
            Assert.AreEqual(8.25, mirrored.SampleHeights[0], 1e-9);
            Assert.AreEqual(10.25, mirrored.SampleHeights[4], 1e-9);
            Assert.AreEqual(12.25, mirrored.SampleHeights[8], 1e-9);

            // Object lanes retain terrain fallback (no explicit sample heights).
            var crossing = paths.Single(path => path.ElementId == 12);
            Assert.IsNull(crossing.SampleHeights);
        }

        private void WriteTile(string relative, params string[] lines)
        {
            var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(string.Join("\r\n", lines) + "\r\n")).ToArray();
            File.WriteAllBytes(Path.Combine(mapFolder, relative), bytes);
        }
    }
}
