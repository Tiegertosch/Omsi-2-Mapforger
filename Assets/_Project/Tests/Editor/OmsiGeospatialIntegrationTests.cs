using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiGeospatialIntegrationTests
    {
        private static byte[] ConstantTerrarium(int size, float metres)
        {
            var rgba = new byte[size * size * 4];
            var code = (int)Math.Round((metres + 32768.0) * 256);
            for (var index = 0; index < rgba.Length; index += 4)
            {
                rgba[index] = (byte)(code >> 16);
                rgba[index + 1] = (byte)(code >> 8);
                rgba[index + 2] = (byte)code;
                rgba[index + 3] = 255;
            }
            return OmsiPng.EncodeRgba32(size, size, rgba);
        }

        private static byte[] FloatTiff(params float[] samples)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new byte[] { 73, 73, 42, 0 });
                writer.Write(8u);
                writer.Write((ushort)11);
                const uint data = 8 + 2 + 11 * 12 + 4;
                void Entry(ushort tag, ushort type, uint count, uint value)
                {
                    writer.Write(tag);
                    writer.Write(type);
                    writer.Write(count);
                    writer.Write(value);
                }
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
                Entry(42113, 2, 6, data + 16);
                writer.Write(0u);
                foreach (var sample in samples)
                    writer.Write(sample);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("-9999\0"));
                return stream.ToArray();
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ElevationJobDecodesFloatTiffAnd512WebpThroughTheRealFetcher(bool webp)
        {
            var source = OmsiImagerySource.Elevation.Single(item => item.Name == (webp ? "Mapterhorn" : "USGS 3DEP Bare Earth"));
            // Independent libwebp/Pillow 512x512 encoding of Terrarium RGB (128,42,64).
            var bytes = webp ? Convert.FromBase64String("UklGRi4AAABXRUJQVlA4TCIAAAAv/8F/AAdQlQIWqP8BgUCyv/cMRfQ/4z//+c9//vOf//wf")
                : FloatTiff(25, 25, 25, -9999);
            Assert.IsTrue(OmsiTileFetcher.IsPicture(bytes));
            var decoded = OmsiAerial.DecodeElevationTile(source, bytes);
            Assert.AreEqual(webp ? 512 : 2, decoded.Width);
            Assert.AreEqual(webp ? 42.25f : 25f, decoded.Metres[0]);
            if (!webp)
                Assert.IsTrue(float.IsNaN(decoded.Metres[3]));
            var folder = Path.Combine(Path.GetTempPath(), "mapforge-dem-tiles-" + Guid.NewGuid().ToString("N"));
            try
            {
                var requests = new List<string>();
                var responseBytes = webp ? bytes : FloatTiff(25, 25, 25, 25);
                var fetcher = new OmsiTileFetcher(folder, (url, cancel) =>
                {
                    lock (requests)
                        requests.Add(url);
                    return new KeyValuePair<int, byte[]>(200, responseBytes);
                });
                var results = new Dictionary<int, float[]>();
                var job = new OmsiAerialJob
                {
                    Geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = webp ? 22.28 : 40, Longitude = webp ? 114.16 : -105 }, 300),
                    TileSize = 300, Fetcher = fetcher,
                    Heights = new OmsiGeoHeightOptions { Relative = false, Smoothing = 10, LevelWater = false },
                    HeightsReady = (tile, values) => results[tile.X] = values
                };
                job.Tiles.Add(new OmsiTileSummary { X = 0, Y = 0 });
                job.Tiles.Add(new OmsiTileSummary { X = 1, Y = 0 });
                job.ElevationSources.Add(source);
                job.Run(CancellationToken.None);
                Assert.AreSame(source, job.ChosenElevationSource);
                Assert.AreEqual(2, results.Count);
                Assert.IsTrue(results[0].All(value => Math.Abs(value - (webp ? 42.25 : 25)) < 1e-5));
                for (var row = 0; row < 61; row++)
                    Assert.AreEqual(results[0][row * 61 + 60], results[1][row * 61], 1e-4);
                if (!webp)
                    Assert.IsTrue(requests.All(url => url.Contains("bbox=") && !url.Contains("{bbox}")));
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }

        [Test]
        public void FetchHeightsDoesNotClimbParentZoomWhenTileHasValidSamplesAndNoDataHoles()
        {
            var requestedZooms = new List<int>();
            OmsiFloatTile Tile(int z, int tx, int ty)
            {
                lock (requestedZooms)
                    requestedZooms.Add(z);
                if (z < 2)
                    return new OmsiFloatTile { Width = 4, Height = 4, Metres = Enumerable.Repeat(99f, 16).ToArray() };
                var values = new float[4 * 4];
                for (var y = 0; y < 4; y++)
                    for (var x = 0; x < 4; x++)
                        values[y * 4 + x] = y < 2 ? 12f : float.NaN;
                return new OmsiFloatTile { Width = 4, Height = 4, Metres = values };
            }
            var mosaic = OmsiMosaic.FetchHeights(2, new OmsiMapPoint(0.26, 0.26), new OmsiMapPoint(0.27, 0.27), 4, Tile, CancellationToken.None);
            Assert.IsFalse(mosaic.Coarser);
            CollectionAssert.AreEqual(new[] { 2 }, requestedZooms.Distinct().OrderBy(z => z));
            // Tile (1, 1) at zoom 2 spans [0.25, 0.50]: row 0 is y in [0.25, 0.3125], row 3 is y in [0.4375, 0.50].
            Assert.AreEqual(12.0, mosaic.Height(new OmsiMapPoint(0.28125, 0.28125)), 1e-5);
            Assert.IsTrue(double.IsNaN(mosaic.Height(new OmsiMapPoint(0.28125, 0.46875))));
        }

        [Test]
        public void BestHereElevationPrefersRegionalAndCustomSourcesOverGlobalFallback()
        {
            var webp512 = Convert.FromBase64String("UklGRi4AAABXRUJQVlA4TCIAAAAv/8F/AAdQlQIWqP8BgUCyv/cMRfQ/4z//+c9//vOf//wf");
            var png256 = ConstantTerrarium(256, 30f);
            var tiff = FloatTiff(50, 50, 50, 50);

            OmsiImagerySource RunAt(double lat, double lon, IEnumerable<OmsiImagerySource> sources)
            {
                var folder = Path.Combine(Path.GetTempPath(), "mapforge-dem-best-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var fetcher = new OmsiTileFetcher(folder, (url, cancel) =>
                    {
                        if (url.Contains("nationalmap.gov"))
                            return new KeyValuePair<int, byte[]>(200, tiff);
                        if (url.Contains("mapterhorn.com"))
                            return new KeyValuePair<int, byte[]>(200, webp512);
                        return new KeyValuePair<int, byte[]>(200, png256);
                    });
                    var job = new OmsiAerialJob
                    {
                        Geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = lat, Longitude = lon }, 300),
                        TileSize = 300, Fetcher = fetcher,
                        Heights = new OmsiGeoHeightOptions { Relative = false, Smoothing = 0, LevelWater = false },
                        HeightsReady = (tile, values) => { }
                    };
                    job.Tiles.Add(new OmsiTileSummary { X = 0, Y = 0 });
                    job.ElevationSources.AddRange(sources);
                    job.Run(CancellationToken.None);
                    return job.ChosenElevationSource;
                }
                finally
                {
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, true);
                }
            }

            // US coordinates: regional USGS 3DEP wins over global Mapterhorn even if Mapterhorn is listed first.
            var reversed = new List<OmsiImagerySource>
            {
                OmsiImagerySource.Elevation.Single(source => source.Name == "Mapterhorn"),
                OmsiImagerySource.Elevation.Single(source => source.Name == "USGS 3DEP Bare Earth"),
                OmsiImagerySource.Terrain
            };
            Assert.AreEqual("USGS 3DEP Bare Earth", RunAt(40, -105, reversed).Name);

            // Hong Kong coordinates: USGS 3DEP does not cover HK, so global Mapterhorn wins.
            Assert.AreEqual("Mapterhorn", RunAt(22.28, 114.16, OmsiImagerySource.Elevation).Name);

            // Hong Kong coordinates with a user-added custom elevation server: custom server wins over global Mapterhorn.
            var preferences = new OmsiImageryPreferences();
            preferences.ElevationSources.Add(OmsiImagerySource.Own("My HK DEM", "https://hk-dem.example/{z}/{x}/{y}.png", "HK", 15, OmsiImageryKind.Terrarium));
            Assert.AreEqual("My HK DEM", RunAt(22.28, 114.16, preferences.AllElevation().Where(preferences.Usable)).Name);
        }

        [Test]
        public void TerrainRgbTilesDecodeWithoutLosingFractionalMetres()
        {
            var bytes = OmsiPng.EncodeRgba32(2, 1, new byte[] { 1, 134, 160, 255, 1, 134, 161, 255 });
            var source = OmsiImagerySource.Elevation.Single(item => item.Name == "Mapbox Terrain-RGB");
            var tile = OmsiAerial.DecodeElevationTile(source, bytes);
            CollectionAssert.AreEqual(new[] { 0f, 0.1f }, tile.Metres);
            Assert.Throws<ArgumentException>(() => OmsiAerial.DecodeElevationTile(OmsiImagerySource.Imagery[0], bytes));
        }

        [Test]
        public void CrsDetectedFromPrjPlacesAsciiDemInHongKongWithoutStretching()
        {
            var dem = OmsiGeoDem.Load(System.Text.Encoding.ASCII.GetBytes(
                "ncols 2\nnrows 2\nxllcenter 835400\nyllcenter 820000\ncellsize 100\nNODATA_value -9999\n10 20\n30 -9999\n"),
                "hk.asc", "PROJCS[\"Hong_Kong_1980_Grid\"]");
            Assert.AreEqual(2326, dem.Crs.Value.EpsgCode);
            var position = OmsiCrs.ToLatLon(dem.Crs.Value, 835450, 820050);
            Assert.AreEqual(20, dem.SampleAtLatLon(position.Latitude, position.Longitude, dem.Crs.Value).Value, 1e-5);
            var outside = OmsiCrs.ToLatLon(dem.Crs.Value, 836000, 820050);
            Assert.IsNull(dem.SampleAtLatLon(outside.Latitude, outside.Longitude, dem.Crs.Value));
            Assert.AreEqual(-1.30, dem.Crs.Value.DefaultVerticalOffsetMetres);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ElevationJobFallsBackFromUnavailableMapterhornToAws(bool corruptTile)
        {
            var folder = Path.Combine(Path.GetTempPath(), "mapforge-elevation-" + Guid.NewGuid().ToString("N"));
            try
            {
                var bytes = ConstantTerrarium(256, 42.25f);
                var requests = new List<string>();
                var fetcher = new OmsiTileFetcher(folder, (url, cancel) =>
                {
                    lock (requests)
                        requests.Add(url);
                    if (url.Contains("mapterhorn"))
                        return new KeyValuePair<int, byte[]>(corruptTile ? 200 : 503,
                            corruptTile ? new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0 } : bytes);
                    return new KeyValuePair<int, byte[]>(200, bytes);
                });
                float[] result = null;
                var job = new OmsiAerialJob
                {
                    Geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 22.28, Longitude = 114.16 }, 300),
                    TileSize = 300, Fetcher = fetcher,
                    Heights = new OmsiGeoHeightOptions { Relative = false, Smoothing = 0, LevelWater = false },
                    HeightsReady = (tile, values) => result = values
                };
                job.Tiles.Add(new OmsiTileSummary { X = 0, Y = 0 });
                job.ElevationSources.Add(OmsiImagerySource.Elevation.Single(source => source.Name == "Mapterhorn"));
                job.ElevationSources.Add(OmsiImagerySource.Terrain);
                job.Run(CancellationToken.None);
                Assert.AreSame(OmsiImagerySource.Terrain, job.ChosenElevationSource);
                Assert.IsTrue(job.PassedOver.Any(message => message.Contains("Mapterhorn")));
                Assert.IsNotNull(result);
                Assert.IsTrue(result.All(value => value == 42.25f));
                Assert.IsTrue(requests.Any(url => url.Contains("mapterhorn")));
                Assert.IsTrue(requests.Any(url => url.Contains("s3.amazonaws.com")));
            }
            finally
            {
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
            }
        }

        [Test]
        public void FloatMosaicDespikesNaNAndEnlargesParentInMetres()
        {
            var values = Enumerable.Repeat(8.25f, 32 * 32).ToArray();
            values[10 * 32 + 10] = float.NaN;
            values[20 * 32 + 20] = -198f;
            var mosaic = OmsiMosaic.FetchHeights(2, new OmsiMapPoint(0.26, 0.26), new OmsiMapPoint(0.27, 0.27), 32,
                (z, x, y) => new OmsiFloatTile { Width = 32, Height = 32, Metres = values }, CancellationToken.None);
            Assert.AreEqual(8.25, mosaic.Height(new OmsiMapPoint((32 + 10.5) / 128.0, (32 + 10.5) / 128.0)), 1e-6);
            Assert.AreEqual(8.25, mosaic.Height(new OmsiMapPoint((32 + 20.5) / 128.0, (32 + 20.5) / 128.0)), 1e-6);
            var coarse = OmsiMosaic.FetchHeights(2, new OmsiMapPoint(0.26, 0.26), new OmsiMapPoint(0.27, 0.27), 32,
                (z, x, y) => z == 1 ? new OmsiFloatTile { Width = 32, Height = 32, Metres = Enumerable.Repeat(255.998f, 1024).ToArray() } : null,
                CancellationToken.None);
            Assert.IsTrue(coarse.Coarser);
            Assert.AreEqual(255.998f, coarse.Height(new OmsiMapPoint(0.26, 0.26)), 1e-5);
            var missing = OmsiMosaic.FetchHeights(2, new OmsiMapPoint(0.26, 0.26), new OmsiMapPoint(0.27, 0.27), 32,
                (z, x, y) => null, CancellationToken.None);
            Assert.IsTrue(double.IsNaN(missing.Height(new OmsiMapPoint(0.26, 0.26))));
        }

        [Test]
        public void Float512TilesShareTerrainEdgesAcrossSmoothingAndZooms()
        {
            var source = OmsiImagerySource.Elevation.Single(item => item.Name == "Mapterhorn");
            var geo = OmsiGeoreference.Placed(new OmsiGeoAnchor { Latitude = 22.28, Longitude = 114.16 }, 300);
            OmsiFloatTile Tile(int z, int tx, int ty)
            {
                var values = new float[512 * 512];
                for (var y = 0; y < 512; y++)
                    for (var x = 0; x < 512; x++)
                        values[y * 512 + x] = x % 7 == 3 && y % 7 == 3 ? -198f : (float)(100 + (tx * 512L + x) * 0.0001);
                return new OmsiFloatTile { Width = 512, Height = 512, Metres = values };
            }
            foreach (var zoom in new[] { 13, 15 })
                foreach (var smoothing in new[] { 0.0, 10.0 })
                {
                    var west = OmsiAerial.SampleHeights(geo, 0, 0, 300, zoom, smoothing, source, Tile, CancellationToken.None);
                    var east = OmsiAerial.SampleHeights(geo, 1, 0, 300, zoom, smoothing, source, Tile, CancellationToken.None);
                    for (var row = 0; row < 61; row++)
                        Assert.AreEqual(west[row * 61 + 60], east[row * 61], 1e-4);
                    Assert.IsTrue(west.All(height => height > 90));
                }
        }

        [Test]
        public void ElevationRegistryAndPreferencesPreserveKindsAndReuseKeys()
        {
            Assert.AreEqual(0f, OmsiImagerySource.TerrainRgbHeight(1, 134, 160));
            Assert.AreEqual(256f, OmsiImagerySource.TerrainRgbHeight(1, 144, 160));
            var sources = OmsiImagerySource.Elevation;
            Assert.AreEqual(5, sources.Count);
            Assert.AreSame(OmsiImagerySource.Terrain, sources.Single(source => source.Name == OmsiImagerySource.TerrainName));
            var mapterhorn = sources.Single(source => source.Name == "Mapterhorn");
            Assert.AreEqual(512, mapterhorn.TilePixels);
            Assert.AreEqual(17, mapterhorn.MaxZoom);
            Assert.AreEqual(OmsiImageryKind.Terrarium, mapterhorn.Kind);
            Assert.IsFalse(mapterhorn.NeedsKey);
            Assert.AreEqual(OmsiImageryKind.FloatTiffDem, sources.Single(source => source.Name == "USGS 3DEP Bare Earth").Kind);
            var preferences = OmsiImageryPreferences.Parse("key\tMapbox Satellite\tsecret\nsource\tOwn DEM\tdemtiff\t15\thttps://dem/{bbox}\tSurvey\nsource\tOwn RGB\tterrainrgb\t14\thttps://dem/{z}/{x}/{y}\tSurvey\nsource\tOwn Terrarium\tterrarium\t15\thttps://dem/{z}/{x}/{y}\tSurvey\n");
            var mapbox = sources.Single(source => source.Name == "Mapbox Terrain-RGB");
            Assert.AreEqual("Mapbox Satellite", mapbox.KeyAlias);
            Assert.AreEqual("secret", preferences.Key(mapbox));
            Assert.IsTrue(preferences.Usable(mapbox));
            Assert.AreEqual(3, preferences.ElevationSources.Count);
            Assert.AreEqual(0, preferences.Sources.Count);
            Assert.AreEqual(8, preferences.AllElevation().Count);
            var restored = OmsiImageryPreferences.Parse(preferences.ToString());
            CollectionAssert.AreEqual(preferences.ElevationSources.Select(source => source.Kind), restored.ElevationSources.Select(source => source.Kind));
            StringAssert.DoesNotContain("elevationsource", new OmsiGeoSettings().ToString());
            var settings = new OmsiGeoSettings { ElevationSource = "Mapterhorn" };
            Assert.AreEqual("Mapterhorn", OmsiGeoSettings.Parse(settings.ToString()).ElevationSource);
        }

        [Test]
        public void RegionalImageryCoversItsRegionAndKeepsExistingIndices()
        {
            Assert.AreEqual("Berlin TrueDOP 2024", OmsiImagerySource.Imagery[3].Name);
            var imagery = OmsiImagerySource.Imagery.Single(source => source.Name == "Hong Kong LandsD Imagery");
            var basemap = OmsiImagerySource.Imagery.Single(source => source.Name == "Hong Kong LandsD Basemap");
            Assert.IsTrue(imagery.Covers(22.2819, 114.1589));
            Assert.IsTrue(basemap.Covers(22.2819, 114.1589));
            Assert.IsFalse(imagery.Covers(52.52, 13.405));
            Assert.IsFalse(imagery.NeedsKey);
            Assert.AreEqual(20, imagery.MaxZoom);
            Assert.IsFalse(basemap.IsOrthophoto);
            Assert.AreEqual("https://mapapi.hkmapservice.gov.hk/gs/api/v1.0.0/xyz/imagery/WGS84/18/214203/114467.png", imagery.TileUrl(18, 214203, 114467));
            var ranked = OmsiImagerySource.Rank(new[] { imagery, basemap, OmsiImagerySource.Imagery[0] }
                .Select(source => new KeyValuePair<OmsiImagerySource, double?>(source, source.MetresPerPixel(22.2819, source.Name == OmsiImagerySource.EsriName ? 19 : 20))));
            Assert.AreSame(imagery, ranked[0].Key);
            var japan = OmsiImagerySource.Imagery.Single(source => source.Name == "GSI Aerial Photo (Japan)");
            Assert.IsTrue(japan.Covers(35.6812, 139.7671));
            Assert.IsFalse(japan.Covers(22.2819, 114.1589));
            Assert.AreEqual(18, japan.MaxZoom);
        }
    }
}
