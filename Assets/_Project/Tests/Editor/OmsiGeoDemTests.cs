using System;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiGeoDemTests
    {
        // Independent references: installed PROJ 9 / EPSG database, operation EPSG:1825.
        // EPSG uses coordinate-frame rotations (-0.067753, 2.243648, 1.158828) arcsec;
        // the equivalent position-vector signs are opposite. The plan's HK examples are ~30 m off.
        [TestCase(2326, 22.320278, 114.169444, 835502.4596997203, 820141.2327103829)]
        [TestCase(2326, 22.302711, 114.174603, 836033.9562690125, 818195.9415147243)]
        [TestCase(32633, 52.52, 13.405, 391779.25925275, 5820072.1592110265)]
        [TestCase(32650, 22.32, 114.17, 208459.98307776958, 2470983.098747583)]
        [TestCase(32756, -33.86, 151.21, 334416.3939896525, 6251925.360352391)]
        [TestCase(4326, 22.32, 114.17, 114.17, 22.32)]
        [TestCase(3857, 0.0, 180.0, 20037508.342789244, 0.0)]
        public void CoordinatesMatchProjAndRoundTrip(int epsg, double lat, double lon, double expectedX, double expectedY)
        {
            Assert.IsTrue(OmsiCrs.TryFromEpsg(epsg, out var crs));
            OmsiCrs.FromLatLon(crs, lat, lon, out var x, out var y);
            Assert.AreEqual(expectedX, x, 0.002);
            Assert.AreEqual(expectedY, y, 0.002);
            var back = OmsiCrs.ToLatLon(crs, x, y);
            Assert.AreEqual(lat, back.Latitude, 8e-9);
            Assert.AreEqual(lon, back.Longitude, 8e-9);
        }

        [TestCase("PROJCS[\"Hong_Kong_1980_Grid\",GEOGCS[\"Hong_Kong_1980\"]]", 2326)]
        [TestCase("PROJCS[\"WGS_1984_UTM_Zone_50N\",GEOGCS[\"GCS_WGS_1984\",AUTHORITY[\"EPSG\",\"4326\"]]]", 32650)]
        [TestCase("PROJCS[\"WGS_1984_UTM_Zone_56S\"]", 32756)]
        [TestCase("PROJCRS[\"WGS 84 / Pseudo-Mercator\",BASEGEOGCRS[\"WGS 84\",ID[\"EPSG\",4326]],ID[\"EPSG\",3857]]", 3857)]
        [TestCase("GEOGCS[\"GCS_WGS_1984\"]", 4326)]
        [TestCase("EPSG:2326", 2326)]
        public void DetectsProjectedCrsBeforeNestedGeographicAuthority(string wkt, int expected)
        {
            Assert.IsTrue(OmsiCrs.TryFromPrjText(wkt, out var crs));
            Assert.AreEqual(expected, crs.EpsgCode);
        }

        [Test]
        public void RejectsUnknownProjectedWktInsteadOfUsingItsWgs84Base()
        {
            Assert.IsFalse(OmsiCrs.TryFromPrjText("PROJCS[\"Unknown\",GEOGCS[\"WGS_1984\",AUTHORITY[\"EPSG\",\"4326\"]],AUTHORITY[\"EPSG\",\"27700\"]]", out _));
            Assert.IsFalse(OmsiCrs.TryFromEpsg(32600, out _));
            Assert.IsTrue(OmsiCrs.TryFromEpsg(2326, out var hk));
            Assert.AreEqual(-1.30, hk.DefaultVerticalOffsetMetres);
        }

        [Test]
        public void AsciiGridUsesCellCentresAndRenormalizesNoDataWeights()
        {
            var dem = OmsiGeoDem.Load(Encoding.ASCII.GetBytes(" ncols 2\r\nnrows 2\r\nxllcorner 10\r\nyllcorner 20\r\ncellsize 2\r\nNODATA_value -9999\r\n 10 -9999\r\n30 50\r\n"), "height.asc", "EPSG:4326");
            Assert.AreEqual(11, dem.OriginX);
            Assert.AreEqual(23, dem.OriginY);
            Assert.AreEqual(10, dem.Lowest);
            Assert.AreEqual(50, dem.Highest);
            Assert.IsTrue(float.IsNaN(dem.Metres[1]));
            Assert.AreEqual(30, dem.SampleAtLatLon(22, 12, dem.Crs.Value).Value, 1e-8);
            Assert.AreEqual(10, dem.SampleAtLatLon(23, 11, dem.Crs.Value).Value, 1e-8);
            Assert.IsNull(dem.SampleAtLatLon(23, 13, dem.Crs.Value));
            Assert.IsNull(dem.SampleAtLatLon(24.1, 11, dem.Crs.Value));
        }

        [Test]
        public void AsciiSupportsCentreOriginsSeparateSpacingAndStrictSampleCount()
        {
            var text = "ncols 2\nnrows 2\nxllcenter 100\nyllcenter 200\ndx 5\ndy 10\n1 2\n3 4\n";
            var dem = OmsiGeoDem.ParseAsciiGrid(Encoding.ASCII.GetBytes(text), "EPSG:2326");
            Assert.AreEqual(100, dem.OriginX);
            Assert.AreEqual(210, dem.OriginY);
            Assert.AreEqual(5, dem.CellWidth);
            Assert.AreEqual(10, dem.CellHeight);
            Assert.IsTrue(OmsiGeoDem.IsAsciiGrid(Encoding.ASCII.GetBytes(text)));
            Assert.Throws<InvalidDataException>(() => OmsiGeoDem.Load(Encoding.ASCII.GetBytes(text.Replace("3 4", "3")), "a.asc"));
            Assert.Throws<InvalidDataException>(() => OmsiGeoDem.Load(Encoding.ASCII.GetBytes(text + "5"), "a.asc"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void FloatTiffPreservesMetersNoDataAndGeoTagsInEitherByteOrder(bool bigEndian)
        {
            var bytes = FloatTiff(bigEndian);
            var raw = OmsiTiff.DecodeFloatGrid(bytes, out var width, out var height, out var geo);
            Assert.AreEqual(2, width);
            Assert.AreEqual(2, height);
            Assert.AreEqual(-12.5f, raw[0]);
            Assert.AreEqual(123.25f, raw[1]);
            Assert.IsTrue(float.IsNaN(raw[2]));
            Assert.IsTrue(float.IsNaN(raw[3]));
            Assert.IsTrue(geo.HasTransform);
            Assert.AreEqual(835400, geo.OriginX);
            Assert.AreEqual(820020, geo.OriginY);
            Assert.AreEqual(2326, geo.EpsgCode);
            var dem = OmsiGeoDem.Load(bytes, "height.tif");
            Assert.AreEqual(835402.5, dem.OriginX);
            Assert.AreEqual(820017.5, dem.OriginY);
            Assert.AreEqual(2326, dem.Crs.Value.EpsgCode);
            Assert.AreEqual(-12.5, dem.Lowest);
            Assert.AreEqual(123.25, dem.Highest);
            var grey = OmsiTiff.Decode(bytes, out var range);
            Assert.AreEqual(-12.5, range.Value.Lowest);
            Assert.AreEqual(123.25, range.Value.Highest);
            Assert.AreEqual(1f, grey.At(1, 0));
        }

        [Test]
        public void GeoreferencedImportLeavesUncoveredTerrainAndSynchronizesSharedVertices()
        {
            var summary = new OmsiMapSummary();
            summary.Tiles.Add(new OmsiTileSummary { X = 0, Y = 0, IsAvailable = true, HasTerrain = true });
            summary.Tiles.Add(new OmsiTileSummary { X = 1, Y = 0, IsAvailable = true, HasTerrain = true });
            var geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 22.320278, Longitude = 114.169444 }, summary.TileSizeMeters);
            OmsiCrs.TryFromEpsg(2326, out var crs);
            // Raster covers the entire north/south range and the shared tile edge, but not the far east.
            var dem = OmsiGeoDem.Load(Encoding.ASCII.GetBytes("ncols 2\nnrows 2\nxllcenter 835250\nyllcenter 819500\ndx 400\ndy 1500\n100 100\n100 100\n"), "hk.asc", "EPSG:2326");
            var grid = new OmsiTerrainGrid(summary, _ => Enumerable.Repeat(7f, 61 * 61).ToArray());
            var count = OmsiHeightMap.ImportGeoreferenced(summary, grid, geo, dem, crs, -1.30, false, null, 0, false, out var measured);
            Assert.Greater(count, 0);
            Assert.Less(count, 121 * 61);
            Assert.IsNull(measured);
            Assert.AreEqual(98.7f, grid.Get(60, 30).Value, 1e-5);
            Assert.AreEqual(7f, grid.Get(120, 30).Value);
            Assert.AreEqual(grid.Loaded[summary.Tiles[0]][30 * 61 + 60], grid.Loaded[summary.Tiles[1]][30 * 61]);
            OmsiHeightMap.ImportGeoreferenced(summary, grid, geo, dem, crs, -1.30, true, null, 20, false, out measured);
            Assert.AreEqual(98.7, measured.Value, 1e-8);
            Assert.AreEqual(0f, grid.Get(60, 30).Value, 1e-5);
            OmsiHeightMap.ImportGeoreferenced(summary, grid, geo, dem, crs, -1.30, true, 90, 0, true, out measured);
            Assert.AreEqual(8.7f, grid.Get(60, 30).Value, 1e-5);
        }

        [Test]
        public void ClassicHeightMapRejectsNonfiniteRangeBeforeChangingTerrain()
        {
            var summary = new OmsiMapSummary();
            summary.Tiles.Add(new OmsiTileSummary { X = 0, Y = 0, IsAvailable = true, HasTerrain = true });
            var grid = new OmsiTerrainGrid(summary, _ => Enumerable.Repeat(7f, 61 * 61).ToArray());
            var picture = new OmsiGreyPicture(1, 1, new[] { 0f }, false);
            Assert.Throws<ArgumentException>(() => OmsiHeightMap.Import(summary, grid, picture, new OmsiHeightRange { Lowest = double.NaN, Highest = double.NaN }, false));
            Assert.Throws<ArgumentException>(() => OmsiHeightMap.Import(summary, grid, picture, new OmsiHeightRange { Lowest = 0, Highest = double.PositiveInfinity }, false));
            Assert.AreEqual(7, grid.Get(30, 30).Value);
            Assert.IsEmpty(grid.Changed);
        }

        [Test]
        public void MissingFloatTileDoesNotOverwriteValidNeighbourOrItsSharedEdge()
        {
            WithMap((session, summary, root) =>
            {
                var valid = Enumerable.Repeat(100f, 61 * 61).ToArray();
                var missing = Enumerable.Repeat(float.NaN, 61 * 61).ToArray();
                missing[30 * 61 + 30] = float.PositiveInfinity;
                var change = session.ImportTerrainHeights(summary, new[] { new System.Collections.Generic.KeyValuePair<OmsiTileSummary, float[]>(summary.Tiles[0], valid), new System.Collections.Generic.KeyValuePair<OmsiTileSummary, float[]>(summary.Tiles[1], missing) });
                Assert.IsNotNull(change);
                var east = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_1_0.map.terrain"));
                Assert.AreEqual(100, east[0, 30]);
                Assert.AreEqual(7, east[30, 30]);
                Assert.IsFalse(east.CopyHeights().Any(value => float.IsNaN(value) || float.IsInfinity(value)));
                session.Undo(summary, change);
                Assert.AreEqual(7, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[30, 30]);
            });
        }

        [Test]
        public void GeoreferencedSessionImportSupportsUndoRedoAndNeverChangesOriginalFiles()
        {
            WithMap((session, summary, root) =>
            {
                var original = File.ReadAllBytes(Path.Combine(root, "maps", "Dem", "tile_0_0.map.terrain"));
                var dem = OmsiGeoDem.Load(Encoding.ASCII.GetBytes("ncols 2\nnrows 2\nxllcorner 113\nyllcorner 21\ncellsize 2\n25 25\n25 25\n"), "height.asc", "EPSG:4326");
                var geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 22.32, Longitude = 114.17 }, 300);
                var change = session.ImportGeoreferencedDem(summary, geo, dem, dem.Crs.Value, -1.3, false, null, 0, false, out var sampled, out var measured);
                Assert.AreEqual(121 * 61, sampled);
                Assert.IsNull(measured);
                Assert.AreEqual(23.7, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[30, 30], 1e-5);
                session.Undo(summary, change);
                Assert.AreEqual(7, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[30, 30]);
                session.Redo(summary, change);
                Assert.AreEqual(23.7, OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"))[30, 30], 1e-5);
                CollectionAssert.AreEqual(original, File.ReadAllBytes(Path.Combine(root, "maps", "Dem", "tile_0_0.map.terrain")));
            });
        }

        [Test]
        public void GeoreferencedImportSmoothingBlendsValidNeighboursWithoutExpandingCoverage()
        {
            WithMap((session, summary, root) =>
            {
                // 3x2 HK1980 grid (cellsize 100 m) covering the eastern half of tile_0_0 with a step from 10 m to 40 m and NoData on the west.
                Assert.IsTrue(OmsiCrs.TryFromEpsg(2326, out var hk1980));
                var origin = OmsiCrs.ToLatLon(hk1980, 835400, 820000);
                var demAscii = "ncols 3\nnrows 2\nxllcenter 835300\nyllcenter 819950\ncellsize 100\nNODATA_value -9999\n-9999 10 40\n-9999 10 40\n";
                var dem = OmsiGeoDem.Load(Encoding.ASCII.GetBytes(demAscii), "height.asc", "PROJCS[\"Hong_Kong_1980_Grid\"]");
                var geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = origin.Latitude, Longitude = origin.Longitude }, 300);

                session.ImportGeoreferencedDem(summary, geo, dem, dem.Crs.Value, 0, false, null, 20.0, false, out var sampled, out var measured);
                Assert.Greater(sampled, 0);
                Assert.IsNull(measured);

                var terrain = OmsiTerrain.Parse(session.Workspace.ReadAllBytes("tile_0_0.map.terrain"));
                // Vertices far outside the DEM footprint (e.g. x = 0 west edge, y = 0 south edge) remain at initial height 7 m.
                Assert.AreEqual(7f, terrain[0, 0], "Coverage must not expand outside the DEM footprint.");

                var foundUntouched = false;
                var foundBlended = false;
                for (var y = 0; y < 61; y++)
                    for (var x = 0; x < 61; x++)
                    {
                        var val = terrain[x, y];
                        Assert.IsFalse(float.IsNaN(val) || float.IsInfinity(val), "Imported values must be finite.");
                        if (val == 7f)
                            foundUntouched = true;
                        else
                        {
                            // Valid smoothed heights must remain within the DEM's [10, 40] range, never pulled toward 0 by missing neighbours.
                            Assert.GreaterOrEqual(val, 10f - 1e-4f);
                            Assert.LessOrEqual(val, 40f + 1e-4f);
                            if (val > 11f && val < 39f)
                                foundBlended = true;
                        }
                    }
                Assert.IsTrue(foundUntouched, "Some vertices outside the DEM must remain untouched.");
                Assert.IsTrue(foundBlended, "Smoothing should blend interior heights across the 10 m to 40 m ramp.");
            });
        }

        private static void WithMap(Action<OmsiMapSession, OmsiMapSummary, string> action)
        {
            var root = Path.Combine(Path.GetTempPath(), "mapforge-geodem-" + Guid.NewGuid().ToString("N"));
            var folder = Path.Combine(root, "maps", "Dem");
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(Path.Combine(folder, "global.cfg"), "[NextIDCode]\n100\n\n[map]\n0\n0\ntile_0_0.map\n\n[map]\n1\n0\ntile_1_0.map\n");
                foreach (var tile in new[]
                {
                    "tile_0_0.map",
                    "tile_1_0.map"
                }

                )
                {
                    File.WriteAllText(Path.Combine(folder, tile), "[version]\n14\n\n[terrain]\n");
                    File.WriteAllBytes(Path.Combine(folder, tile + ".terrain"), OmsiTerrain.Encode(Enumerable.Repeat(7f, 61 * 61).ToArray()));
                }

                var session = OmsiMapSession.OpenProject(Path.Combine(folder, "global.cfg"), Path.Combine(root, "project.omproj"));
                action(session, session.Read(), root);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }

        private static byte[] FloatTiff(bool bigEndian)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                void Word(ushort value)
                {
                    var b = BitConverter.GetBytes(value);
                    if (bigEndian)
                        Array.Reverse(b);
                    writer.Write(b);
                }

                void Long(uint value)
                {
                    var b = BitConverter.GetBytes(value);
                    if (bigEndian)
                        Array.Reverse(b);
                    writer.Write(b);
                }

                void Double(double value)
                {
                    var b = BitConverter.GetBytes(value);
                    if (bigEndian)
                        Array.Reverse(b);
                    writer.Write(b);
                }

                void Entry(ushort tag, ushort type, uint count, uint value)
                {
                    Word(tag);
                    Word(type);
                    Long(count);
                    if (type == 3 && count == 1)
                    {
                        Word((ushort)value);
                        Word(0);
                    }
                    else
                        Long(value);
                }

                writer.Write((byte)(bigEndian ? 'M' : 'I'));
                writer.Write((byte)(bigEndian ? 'M' : 'I'));
                Word(42);
                Long(8);
                const uint data = 8 + 2 + 14 * 12 + 4;
                Word(14);
                Entry(256, 4, 1, 2);
                Entry(257, 4, 1, 2);
                Entry(258, 3, 1, 32);
                Entry(259, 3, 1, 1);
                Entry(262, 3, 1, 1);
                Entry(273, 4, 1, data);
                Entry(277, 3, 1, 1);
                Entry(278, 4, 1, 2);
                Entry(279, 4, 1, 16);
                Entry(339, 3, 1, 3);
                Entry(33550, 12, 3, data + 16);
                Entry(33922, 12, 6, data + 40);
                Entry(34735, 3, 8, data + 88);
                Entry(42113, 2, 6, data + 104);
                Long(0);
                foreach (var value in new[]
                {
                    -12.5f,
                    123.25f,
                    -9999f,
                    1e8f
                }

                )
                {
                    var b = BitConverter.GetBytes(value);
                    if (bigEndian)
                        Array.Reverse(b);
                    writer.Write(b);
                }

                Double(5);
                Double(5);
                Double(0);
                Double(0);
                Double(0);
                Double(0);
                Double(835400);
                Double(820020);
                Double(0);
                foreach (ushort value in new ushort[]
                {
                    1,
                    1,
                    0,
                    1,
                    3072,
                    0,
                    1,
                    2326
                }

                )
                    Word(value);
                writer.Write(Encoding.ASCII.GetBytes("-9999\0"));
                return stream.ToArray();
            }
        }
    }
}
