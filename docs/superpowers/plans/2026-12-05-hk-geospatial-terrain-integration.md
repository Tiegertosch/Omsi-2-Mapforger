# Hong Kong & Multi-Region Geospatial Terrain Integration Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Integrate Hong Kong Lands Department imagery, pluggable multi-region elevation tile sources (Mapterhorn lossless WebP Terrarium, Terrain-RGB, Float32 TIFF DEMs, AWS fallback), and georeferenced local DEM import (GeoTIFF + ArcInfo `.asc` with HK1980/HKPD, WGS84, Web Mercator, and UTM support) into `Omsi-2-Mapforger`.

**Architecture:** Extend the zero-Unity-dependency `Editor.OMSI` assembly with regional keyless imagery entries, a pure-C# VP8L lossless WebP decoder (`OmsiWebp`), a pluggable elevation registry + float-meter mosaic path in `OmsiGeo`/`OmsiAerial`, and georeferenced raster DEM loading (`OmsiCrs` + `OmsiGeoDem` + `OmsiTiff` geo-tag parsing). Wire source selection, attribution, and georeferenced import controls into `SatelliteWindow`, `EditorShellAerial`, `TerrainToolOptions`, and `EditorShellBootstrap`, keeping all 8 shipped locales synchronized and passing `LocaleCheck --strict`.

**Tech Stack:** C# (.NET / Unity `6000.6.6f1`, URP `17.6.0`, UI Toolkit), zero new external NuGet/DLL dependencies, NUnit (`Editor.Tests`), `dotnet` 9.0 SDK for fast pure-C# logic tests and `Tools/LocaleCheck`.

## Global Constraints

- **Assembly boundary:** Everything under `Assets/_Project/Scripts/OMSI/` (`Editor.OMSI`) MUST have **zero Unity dependencies** so it compiles and tests under plain `dotnet` without Unity.
- **No external dependencies:** Implement VP8L lossless WebP decoding, CRS math, GeoTIFF geo-tags, and ArcInfo `.asc` parsing in pure C# matching `OmsiPng.cs` and `OmsiTiff.cs`.
- **C# style (`CLAUDE.md`):** 4 spaces, LF, Allman braces, block-scoped namespaces (`OmsiMapEditor.OMSI`, `OmsiMapEditor.UI`, `OmsiMapEditor.Tests`), `PascalCase` types/members, `camelCase` locals/params, full English identifiers/comments/UI copy.
- **Unity `.meta` files:** Every new `.cs` file under `Assets/_Project/` MUST include a matching `.cs.meta` file with a unique 32-hex-char GUID.
- **Backwards compatibility:**
  - Append new `OmsiImagerySource.Imagery` entries at the end (existing test `OmsiRoadTests.cs:1800` indexes `OmsiImagerySource.Imagery[3]`).
  - Keep `OmsiImagerySource.Terrain`, `OmsiMosaic.Fetch(int, OmsiMapPoint, OmsiMapPoint, bool, Func<int,int,int,OmsiRgbImage>, CancellationToken)`, and `OmsiTiff.Decode(byte[], out OmsiHeightRange?)` signatures intact.
  - Omit new keys from `geo.txt` and `imagery-sources.txt` when unset so existing project files round-trip unchanged.
- **Localization (`ADR 068` & `LocalizationKeyUsageTests`):** Every new UI key MUST exist in all 8 locales (`en-US`, `de-DE`, `pl-PL`, `cs-CZ`, `fr-FR`, `es-ES`, `it-IT`, `pt-PT`) with matching placeholders, zero unused keys, and pass `dotnet run --project Tools/LocaleCheck -- locales --strict`.
- **Git commits:** Per `CLAUDE.md`, only commit/push when the user explicitly requests it. (Do not run `git commit` automatically during unattended execution unless the user approves.)
- **Pure-C# test runner command:** Because Unity may be open or slow, run fast `Editor.OMSI` NUnit tests via a temporary `.csproj` in the scratch directory (`<appDataDir>/brain/.../scratch/`) referencing `Assets/_Project/Scripts/Core/**/*.cs`, `Assets/_Project/Scripts/OMSI/*.cs` (excluding `Editor/`), the target test `.cs` files, and `Library/PackageCache/com.unity.ext.nunit@508b95ff9afe/net472/unity-custom/nunit.framework.dll`. Never commit scratch runners into the repo.

---

## File Structure

| File | Action | Responsibility |
|---|---|---|
| `Assets/_Project/Scripts/OMSI/OmsiGeo.cs` | Modify | Append HK LandsD Imagery, HK LandsD Basemap, and Japan GSI Ortho to `Imagery`; add `OmsiImageryKind.TerrainRgb` and `OmsiImageryKind.FloatTiffDem`; add `OmsiImagerySource.Elevation` list (Mapterhorn, USGS 3DEP, AWS Terrain Tiles, Mapbox Terrain-RGB, MapTiler Terrain-RGB); add `TerrainRgbHeight`, `OmsiGeoSettings.ElevationSource`, and custom elevation sources in `OmsiImageryPreferences`. |
| `Assets/_Project/Scripts/OMSI/OmsiWebp.cs` (+ `.meta`) | Create | Pure-C# RFC 9649 VP8L lossless WebP decoder (`IsWebp`, `DecodeRgb`) for Mapterhorn and MapTiler Terrain-RGB v2 tiles. |
| `Assets/_Project/Scripts/OMSI/OmsiTiff.cs` | Modify | Support TIFF `DOUBLE` tag type (`12`), extract raw `float[]` meters (`DecodeFloatGrid`), and parse GeoTIFF georeferencing tags (`33550`, `33922`, `34264`, `34735`) into `OmsiGeoTiffMetadata`. |
| `Assets/_Project/Scripts/OMSI/OmsiAerial.cs` | Modify | Accept WebP and TIFF in `OmsiTileFetcher.IsPicture` / tile validation; generalize `OmsiMosaic` to build despiked float-meter mosaics from Terrarium (PNG/WebP), Terrain-RGB (PNG/WebP), and Float32 TIFF tiles of arbitrary tile size (256/512); add pluggable `ElevationSources` + fallback to `OmsiAerialJob`. |
| `Assets/_Project/Scripts/OMSI/OmsiCrs.cs` (+ `.meta`) | Create | Pure-C# CRS conversions (`Wgs84`, `WebMercator`, `Hk1980` EPSG:2326 with LandsD Helmert 7-param + Transverse Mercator on Hayford 1909, and `Utm` WGS84 zones 1–60 N/S) plus `HkpdToMslOffset = -1.30`. |
| `Assets/_Project/Scripts/OMSI/OmsiGeoDem.cs` (+ `.meta`) | Create | Georeferenced DEM model (`OmsiGeoDem`) with bilinear NoData-aware sampling by `(lat, lon)`, GeoTIFF loader (wrapping `OmsiTiff`), ArcInfo ASCII Grid (`.asc`) parser + `.prj` CRS auto-detection. |
| `Assets/_Project/Scripts/OMSI/OmsiHeightMap.cs` | Modify | Add `OmsiHeightMap.ImportGeoreferenced(...)` sampling `OmsiGeoDem` onto all tiles via `OmsiGeoreference` (with vertical offset, relative base, smoothing, and replace/add modes). |
| `Assets/_Project/Scripts/OMSI/OmsiMapSessionTerrain.cs` | Modify | Add `ImportGeoreferencedDem(...)` wrapping `OmsiHeightMap.ImportGeoreferenced` inside a single undoable `OmsiTerrainStroke` (refitting roads automatically). |
| `Assets/_Project/Scripts/UI/SatelliteWindow.cs` | Modify | Add Elevation source selector dropdown (`Best here` + built-in + custom elevation sources) on Terrain tab, dynamic elevation attribution label, and elevation-source option in "Your own tile server". |
| `Assets/_Project/Scripts/UI/EditorShellAerial.cs` | Modify | Wire `ElevationSourceChanged`, pass `ElevationSources` to `OmsiAerialJob`, update elevation attribution text, reuse Mapbox/MapTiler keys for elevation sources, and add `-satelliteElevation` CLI option. |
| `Assets/_Project/Scripts/UI/WindowsFileDialog.cs` | Modify | Add `*.asc` to `HeightMapFilter`. |
| `Assets/_Project/Scripts/UI/TerrainToolOptions.cs` | Modify | Add georeferenced import controls in Height map import box (toggle "Place by coordinates", CRS selector, vertical datum offset m). |
| `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs` | Modify | Load `.asc` and georeferenced GeoTIFF via `OmsiGeoDem.TryLoad`, pass georeference/CRS/offset to `TerrainToolOptions` and `session.ImportGeoreferencedDem(...)`. |
| `locales/*/{satellite,aerial,terrain,filedialog}.json` | Modify | Add all new UI strings across all 8 locales and validate with `LocaleCheck --strict`. |
| `Assets/_Project/Tests/Editor/OmsiGeospatialIntegrationTests.cs` (+ `.meta`) | Create | Comprehensive NUnit tests covering Tasks 1–6 (HK imagery bounds/ranking, VP8L decoding, pluggable elevation decoding/fallback, HK1980/UTM CRS accuracy, GeoTIFF/`.asc` parsing and georeferenced terrain import). |

---

### Task 1: Add Regional Keyless Imagery Sources (Hong Kong LandsD & Japan GSI)

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiGeo.cs:722-756`
- Test: `Assets/_Project/Tests/Editor/OmsiGeospatialIntegrationTests.cs`

**Interfaces:**
- Consumes: `OmsiImagerySource.Ortho(...)`, `OmsiImagerySource.Covers(...)`, `OmsiImagerySource.Rank(...)`, `OmsiImagerySource.TileUrl(...)`.
- Produces: New entries appended to `OmsiImagerySource.Imagery`:
  - `"Hong Kong LandsD Imagery"` (`https://mapapi.hkmapservice.gov.hk/gs/api/v1.0.0/xyz/imagery/WGS84/{z}/{x}/{y}.png`, bounds `[113.83, 22.15, 114.45, 22.57]`, res `0.15`, `MaxZoom = 20`, `IsOrthophoto = true`)
  - `"Hong Kong LandsD Basemap"` (`https://mapapi.hkmapservice.gov.hk/gs/api/v1.0.0/xyz/basemap/WGS84/{z}/{x}/{y}.png`, bounds `[113.83, 22.15, 114.45, 22.57]`, res `0.30`, `MaxZoom = 20`, `IsOrthophoto = false` so `"The sharpest here"` picks Imagery over Basemap while Basemap stays selectable manually)
  - `"GSI Aerial Photo (Japan)"` (`https://cyberjapandata.gsi.go.jp/xyz/seamlessphoto/{z}/{x}/{y}.jpg`, bounds `[122.9, 24.0, 154.0, 45.6]`, res `0.40`, `MaxZoom = 18`, `IsOrthophoto = true`)

- [ ] **Step 1: Write the failing test in `OmsiGeospatialIntegrationTests.cs`**

Create `Assets/_Project/Tests/Editor/OmsiGeospatialIntegrationTests.cs` (plus its `.meta` file):

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OmsiMapEditor.OMSI;

namespace OmsiMapEditor.Tests
{
    public sealed class OmsiGeospatialIntegrationTests
    {
        [Test]
        public void HongKongLandsDImageryCoversHongKongUsesNewDomainAndBeatsEsri()
        {
            var hkImagery = OmsiImagerySource.Imagery.Single(source => source.Name == "Hong Kong LandsD Imagery");
            var hkBasemap = OmsiImagerySource.Imagery.Single(source => source.Name == "Hong Kong LandsD Basemap");
            var esri = OmsiImagerySource.Imagery.Single(source => source.Name == OmsiImagerySource.EsriName);

            // Central, Hong Kong (22.2819 N, 114.1589 E)
            Assert.IsTrue(hkImagery.Covers(22.2819, 114.1589));
            Assert.IsTrue(hkBasemap.Covers(22.2819, 114.1589));
            Assert.IsFalse(hkImagery.Covers(52.52, 13.405));
            Assert.IsFalse(hkImagery.NeedsKey);
            Assert.AreEqual(20, hkImagery.MaxZoom);
            Assert.AreEqual(
                "https://mapapi.hkmapservice.gov.hk/gs/api/v1.0.0/xyz/imagery/WGS84/18/214203/114467.png",
                hkImagery.TileUrl(18, 214203, 114467));

            var ranked = OmsiImagerySource.Rank(new[]
            {
                new KeyValuePair<OmsiImagerySource, double?>(esri, esri.MetresPerPixel(22.2819, 19)),
                new KeyValuePair<OmsiImagerySource, double?>(hkBasemap, hkBasemap.MetresPerPixel(22.2819, 20)),
                new KeyValuePair<OmsiImagerySource, double?>(hkImagery, hkImagery.MetresPerPixel(22.2819, 20))
            });
            Assert.AreEqual("Hong Kong LandsD Imagery", ranked[0].Key.Name);
        }

        [Test]
        public void ExistingImageryIndicesStayStableForBackwardsCompatibility()
        {
            Assert.AreEqual("Berlin TrueDOP 2024", OmsiImagerySource.Imagery[3].Name);
            var gsi = OmsiImagerySource.Imagery.Single(source => source.Name == "GSI Aerial Photo (Japan)");
            Assert.IsTrue(gsi.Covers(35.6812, 139.7671));
            Assert.IsFalse(gsi.Covers(22.2819, 114.1589));
            Assert.AreEqual(18, gsi.MaxZoom);
        }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run the scratch NUnit harness compiling `Editor.Core`, `Editor.OMSI`, and `OmsiGeospatialIntegrationTests.cs`.
Expected: FAIL (`InvalidOperationException: Sequence contains no matching element` for `"Hong Kong LandsD Imagery"`).

- [ ] **Step 3: Append the regional sources in `OmsiGeo.cs`**

In `Assets/_Project/Scripts/OMSI/OmsiGeo.cs`:
1. Add optional `int maxZoom = 0` parameter to `Ortho(...)` (defaulting to `wms ? 20 : 21` when `0`) so sources with `MaxZoom = 20` or `18` don't probe unavailable zoom levels unnecessarily:

```csharp
        private static OmsiImagerySource Ortho(string name, string url, string attribution, string terms, double[] bounds, double resolution, bool wms, int maxZoom = 0)
        {
            return new OmsiImagerySource
            {
                Name = name, Url = url, Attribution = attribution, Terms = terms, Bounds = bounds, Resolution = resolution, IsOrthophoto = true,
                Kind = wms ? OmsiImageryKind.Wms : OmsiImageryKind.Imagery, TilePixels = wms ? 512 : 256, MaxZoom = maxZoom > 0 ? maxZoom : (wms ? 20 : 21)
            };
        }
```

2. Append after `"New York State Orthos"` in `OmsiImagerySource.Imagery`:

```csharp
            Ortho("Hong Kong LandsD Imagery",
                "https://mapapi.hkmapservice.gov.hk/gs/api/v1.0.0/xyz/imagery/WGS84/{z}/{x}/{y}.png",
                "Aerial Photograph from Lands Department, HKSAR", "https://api.portal.hkmapservice.gov.hk/disclaimer",
                new[] { 113.83, 22.15, 114.45, 22.57 }, 0.15, false, 20),
            new OmsiImagerySource
            {
                Name = "Hong Kong LandsD Basemap",
                Url = "https://mapapi.hkmapservice.gov.hk/gs/api/v1.0.0/xyz/basemap/WGS84/{z}/{x}/{y}.png",
                Attribution = "Map from Lands Department, HKSAR", Terms = "https://api.portal.hkmapservice.gov.hk/disclaimer",
                Bounds = new[] { 113.83, 22.15, 114.45, 22.57 }, Resolution = 0.3, MaxZoom = 20
            },
            Ortho("GSI Aerial Photo (Japan)",
                "https://cyberjapandata.gsi.go.jp/xyz/seamlessphoto/{z}/{x}/{y}.jpg",
                "Geospatial Information Authority of Japan (GSI)", "https://maps.gsi.go.jp/development/ichiran.html",
                new[] { 122.9, 24.0, 154.0, 45.6 }, 0.4, false, 18)
```

- [ ] **Step 4: Run tests to verify they pass**

Run `OmsiGeospatialIntegrationTests` + existing `OmsiRoadTests` geo assertions.
Expected: PASS.

---

### Task 2: Pure-C# Lossless WebP (`VP8L`) Decoder (`OmsiWebp.cs`)

**Files:**
- Create: `Assets/_Project/Scripts/OMSI/OmsiWebp.cs` (+ `.meta`)
- Modify: `Assets/_Project/Scripts/OMSI/OmsiAerial.cs:263-268` (`IsPicture`)
- Test: `Assets/_Project/Tests/Editor/OmsiGeospatialIntegrationTests.cs`

**Interfaces:**
- Consumes: `OmsiRgbImage` (`OmsiAerial.cs`).
- Produces:
  - `public static bool OmsiWebp.IsWebp(byte[] bytes)`
  - `public static OmsiRgbImage OmsiWebp.DecodeRgb(byte[] bytes)` (throws `InvalidDataException` on non-VP8L or corrupted streams; handles RIFF `WEBP` container, `VP8X` + `VP8L` chunk skipping, all 4 VP8L inverse transforms `Predictor`, `Color`, `SubtractGreen`, `ColorIndexing`, Huffman canonical prefix code groups with meta-prefix images, LZ77 distance/length codes with 2D distance map, and color cache).

- [ ] **Step 1: Write failing unit tests for `OmsiWebp`**

Add tests in `OmsiGeospatialIntegrationTests.cs` that construct minimal valid RFC 9649 VP8L byte streams (and test real lossless WebP features: raw literal pixels, SubtractGreen transform, ColorIndexing palette, Predictor transform, LZ77 back-reference, and rejecting non-WebP / lossy `VP8 `):

```csharp
        [Test]
        public void WebpLosslessDecodesExactRgbPixelsAndRejectsInvalidData()
        {
            // Minimal 2x1 lossless WebP (VP8L) with 2 pixels: (128, 10, 20, 255) and (130, 40, 60, 255),
            // no transforms, no color cache, single Huffman group with 2-symbol simple codes per channel.
            var bytes = BuildMinimalVp8l2x1(128, 10, 20, 130, 40, 60);
            Assert.IsTrue(OmsiWebp.IsWebp(bytes));
            Assert.IsTrue(OmsiTileFetcher.IsPicture(bytes));

            var image = OmsiWebp.DecodeRgb(bytes);
            Assert.AreEqual(2, image.Width);
            Assert.AreEqual(1, image.Height);
            CollectionAssert.AreEqual(new byte[] { 128, 10, 20, 130, 40, 60 }, image.Rgb);

            Assert.IsFalse(OmsiWebp.IsWebp(new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }));
            Assert.Throws<InvalidDataException>(() => OmsiWebp.DecodeRgb(new byte[] { 1, 2, 3, 4 }));
        }
```

Include `BuildMinimalVp8l2x1` plus a second test verifying `SubtractGreen` + `Predictor` + `LZ77` (using a known VP8L bit-packer helper right in the test, and additionally verify against a real lossless WebP encoded with Python `PIL`/`webp` or `cwebp` if available in the test environment).

- [ ] **Step 2: Run test to verify it fails**

Expected: Compile error (`OmsiWebp` does not exist).

- [ ] **Step 3: Implement `OmsiWebp.cs` and update `OmsiTileFetcher.IsPicture`**

1. Create `Assets/_Project/Scripts/OMSI/OmsiWebp.cs` implementing RFC 9649 WebP Lossless (`VP8L`):
   - Container parser: verify `RIFF` + size + `WEBP`, walk chunks (aligned to even byte boundary) until `VP8L` chunk; fail clearly if `VP8 ` (lossy) is encountered without `VP8L` ("Lossy WebP is not supported for elevation tiles; expected lossless VP8L.").
   - `BitReader` (LSB-first bit stream per RFC 9649 §3).
   - `HuffmanTable` (canonical prefix codes: simple 1-symbol / 2-symbol codes, normal code-length-code trees with RLE symbols 16/17/18, fast lookup table + fallback).
   - `DecodeImageStream(width, height, isTopLevel)`:
     - Read optional `colorCacheBits` (1..11) + `metaPrefix` image (when `isTopLevel` and flag bit set).
     - Decode `5` Huffman trees per prefix group (green/length/cache, red, blue, alpha, distance).
     - Decode pixel ARGB uint32 stream with LZ77 prefix codes (RFC 9649 §4.2.2 length & distance tables + 120-entry 2D distance map) and color cache (`(argb * 0x1e35a7bd) >> (32 - bits)`).
   - `ApplyTransforms` in reverse order:
     - `0`: Predictor (modes 0–13 per RFC 9649 §3.1)
     - `1`: Color transform (green-to-red, green-to-blue, red-to-blue signed 8-bit fixed point)
     - `2`: SubtractGreen (`R += G`, `B += G`)
     - `3`: ColorIndexing (unpack 1/2/4/8-bit indices using delta-decoded palette)
   - Convert ARGB uint32 array to top-down RGB byte array (`OmsiRgbImage`).
2. Update `OmsiTileFetcher.IsPicture` in `Assets/_Project/Scripts/OMSI/OmsiAerial.cs`:

```csharp
        public static bool IsPicture(byte[] bytes)
        {
            return bytes != null && bytes.Length > 8 &&
                   (bytes[0] == 0xFF && bytes[1] == 0xD8 ||
                    bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[2] == (byte)'N' && bytes[3] == (byte)'G' ||
                    OmsiWebp.IsWebp(bytes) ||
                    OmsiTiff.IsTiff(bytes));
        }
```

- [ ] **Step 4: Run tests to verify they pass**

Run `OmsiGeospatialIntegrationTests` (including lossless WebP round-trip across all 4 transforms and LZ77).
Expected: PASS.

---

### Task 3: Pluggable Elevation Sources (Mapterhorn, USGS 3DEP, AWS, Mapbox/MapTiler Terrain-RGB, Custom)

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiTiff.cs` (add `DecodeFloatGrid(byte[] bytes, out int width, out int height)`)
- Modify: `Assets/_Project/Scripts/OMSI/OmsiGeo.cs` (add `OmsiImageryKind.TerrainRgb`, `OmsiImageryKind.FloatTiffDem`, `OmsiImagerySource.Elevation`, `TerrainRgbHeight`, `OmsiGeoSettings.ElevationSource`, `OmsiImageryPreferences` custom elevation support)
- Modify: `Assets/_Project/Scripts/OMSI/OmsiAerial.cs` (`OmsiFloatTile`, `OmsiMosaic.FetchHeights`, `OmsiAerial.HeightMosaic` / `SampleHeights` overloads accepting `OmsiImagerySource` + `OmsiFloatTile`, `OmsiAerialJob.ElevationSources` + `ChosenElevationSource`)
- Test: `Assets/_Project/Tests/Editor/OmsiGeospatialIntegrationTests.cs`

**Interfaces:**
- Consumes: `OmsiWebp.IsWebp`, `OmsiWebp.DecodeRgb`, `OmsiPng.DecodeRgb`, `OmsiTiff.IsTiff`.
- Produces:
  - `public static float[] OmsiTiff.DecodeFloatGrid(byte[] bytes, out int width, out int height)` (returns raw meters, `float.NaN` for NoData).
  - `public sealed class OmsiFloatTile { public int Width; public int Height; public float[] Metres; }`
  - `public enum OmsiImageryKind { Imagery, Wms, Terrarium, OsmMap, TerrainRgb, FloatTiffDem }`
  - `public static IReadOnlyList<OmsiImagerySource> OmsiImagerySource.Elevation { get; }`
  - `public static float OmsiImagerySource.TerrainRgbHeight(byte red, byte green, byte blue)`
  - `public bool OmsiImagerySource.IsElevation { get; }`
  - `public string OmsiImagerySource.KeyAlias { get; }` (so `"Mapbox Terrain-RGB"` automatically reuses the user's `"Mapbox Satellite"` key and `"MapTiler Terrain-RGB"` reuses `"MapTiler Satellite"`!)
  - `public string OmsiGeoSettings.ElevationSource { get; set; }` (serialized as `elevationsource <name>` only when non-empty)
  - `public List<OmsiImagerySource> OmsiImageryPreferences.ElevationSources { get; }` / `AllElevation()`
  - `public List<OmsiImagerySource> OmsiAerialJob.ElevationSources { get; }` and `public OmsiImagerySource OmsiAerialJob.ChosenElevationSource { get; private set; }`

- [ ] **Step 1: Write failing tests for elevation registry, decoding, float-TIFF DEMs, and fallback**

Add tests to `OmsiGeospatialIntegrationTests.cs`:
1. `TerrainRgbHeight` exact decoding: `TerrainRgbHeight(1, 134, 160)` == `0.0f` (`-10000 + 100000 * 0.1`), `TerrainRgbHeight(1, 144, 160)` == `256.0f`.
2. `OmsiImagerySource.Elevation` contains Mapterhorn (`MaxZoom = 17`, `TilePixels = 512`, `Terrarium`, keyless), USGS 3DEP (`FloatTiffDem`, US bounds, keyless), AWS Terrain Tiles (`Terrarium`, keyless), Mapbox Terrain-RGB (`TerrainRgb`, `NeedsKey = true`, `KeyAlias = "Mapbox Satellite"`), MapTiler Terrain-RGB (`TerrainRgb`, `NeedsKey = true`, `KeyAlias = "MapTiler Satellite"`).
3. `OmsiAerialJob` with `ElevationSources = [Mapterhorn, AWS]` falls back to AWS when Mapterhorn returns HTTP 503, sets `ChosenElevationSource`, and handles 512 px WebP tiles seamlessly across shared tile edges with zero seam (`< 1e-4f`).
4. `OmsiAerialJob` with a `FloatTiffDem` source decodes 32-bit float TIFF tiles returned for `{bbox}` into exact meter elevations and handles NoData gracefully.
5. `OmsiGeoSettings` round-trips `ElevationSource` (`elevationsource Mapterhorn`) and omits it when null.
6. `OmsiImageryPreferences` parses & serializes custom `terrarium`, `terrainrgb`, and `demtiff` servers via `source` lines without breaking existing `xyz`/`wms` lines.

- [ ] **Step 2: Run tests to verify they fail**

Expected: Compile error (`TerrainRgb`, `Elevation`, `ElevationSources` not defined).

- [ ] **Step 3: Implement `OmsiTiff.DecodeFloatGrid`, `OmsiGeo` elevation sources, and `OmsiAerial` float-tile mosaic**

Key implementation details:
1. **`OmsiTiff.DecodeFloatGrid(byte[] bytes, out int width, out int height)`**:
   - Extract the shared TIFF directory + strip/tile unpack + sample reading loop in `OmsiTiff.cs` into a private helper `ReadRawGrid(...)` used by both `Decode` and `DecodeFloatGrid`.
   - In `DecodeFloatGrid`, write raw meters as `float`, converting NaN / GDAL NoData (`42113`) / `|v| >= 1e7` to `float.NaN`.
2. **`OmsiGeo.cs`**:
   - Add `TerrainRgb` and `FloatTiffDem` to `OmsiImageryKind`.
   - Add `IsElevation => Kind == OmsiImageryKind.Terrarium || Kind == OmsiImageryKind.TerrainRgb || Kind == OmsiImageryKind.FloatTiffDem;` and `KeyAlias` property.
   - Add `public static float TerrainRgbHeight(byte red, byte green, byte blue) => -10000f + (red * 65536f + green * 256f + blue) * 0.1f;`.
   - Define `OmsiImagerySource.Elevation`:
     - `Mapterhorn`: `https://tiles.mapterhorn.com/{z}/{x}/{y}.webp`, `Terrarium`, `TilePixels = 512`, `MaxZoom = 17`, `Resolution = 1.0`, `Attribution = "Terrain: © Mapterhorn (Copernicus DEM GLO-30 and regional open elevation data)"`, `Terms = "https://mapterhorn.com/attribution"`.
     - `USGS 3DEP Bare Earth`: `https://elevation.nationalmap.gov/arcgis/rest/services/3DEPElevation/ImageServer/exportImage?bbox={bbox}&bboxSR=3857&imageSR=3857&size={width},{height}&format=tiff&pixelType=F32&interpolation=RSP_BilinearInterpolation&f=image`, `FloatTiffDem`, `TilePixels = 256`, `MaxZoom = 15`, `Bounds = new[] { -179.9, 17.5, -64.5, 71.5 }`, `Resolution = 1.0`, `Attribution = "Terrain: USGS 3D Elevation Program (3DEP)"`, `Terms = "https://www.usgs.gov/3d-elevation-program"`.
     - `AWS Terrain Tiles` (same static instance as `OmsiImagerySource.Terrain`, keeping `TerrainName` and exact behavior).
     - `Mapbox Terrain-RGB`: `https://api.mapbox.com/v4/mapbox.terrain-rgb/{z}/{x}/{y}.pngraw?access_token={key}`, `TerrainRgb`, `TilePixels = 256`, `MaxZoom = 15`, `NeedsKey = true`, `KeyAlias = "Mapbox Satellite"`.
     - `MapTiler Terrain-RGB`: `https://api.maptiler.com/tiles/terrain-rgb-v2/{z}/{x}/{y}.webp?key={key}`, `TerrainRgb`, `TilePixels = 512`, `MaxZoom = 14`, `NeedsKey = true`, `KeyAlias = "MapTiler Satellite"`.
   - Update `OmsiImageryPreferences.Key(string sourceName)` or add `Key(OmsiImagerySource source)` to check `source.Name` then fallback to `source.KeyAlias`.
   - Update `OmsiImageryPreferences.Own(...)` / `Parse` / `ToString` to accept kinds `xyz`, `wms`, `terrarium`, `terrainrgb`, `demtiff` (backwards-compatible with 6-column tab-separated format!).
3. **`OmsiAerial.cs`**:
   - In `OmsiTileFetcher.Tile`, skip `IsPlaceholder` check for `source.IsElevation` (not just `Terrarium`), and resolve key via `source.Name` or `source.KeyAlias`.
   - Add `OmsiFloatTile` and `OmsiMosaic.FetchHeights(int zoom, OmsiMapPoint low, OmsiMapPoint high, int expectedPixels, Func<int, int, int, OmsiFloatTile> tile, CancellationToken cancel)`:
     - Builds `float[] metres` directly (handling missing tiles by zooming up to `Up = 5` levels with nearest-neighbor sampling — avoiding RGB bit corruption!).
     - Runs the exact same `Despike()` median filter on `metres`, skipping `float.NaN` pixels (replacing isolated `NaN` with neighbor median).
   - Add `OmsiAerial.DecodeElevationTile(OmsiImagerySource source, byte[] bytes)`:
     - `FloatTiffDem` → `OmsiTiff.DecodeFloatGrid`
     - `Terrarium` / `TerrainRgb` → `OmsiWebp.IsWebp(bytes) ? OmsiWebp.DecodeRgb(bytes) : OmsiPng.DecodeRgb(bytes)` → convert RGB to `float[]` using `TerrariumHeight` or `TerrainRgbHeight`.
   - In `OmsiAerialJob.Run`:
     - If `Heights != null`, determine elevation candidate list (`ElevationSources.Count > 0 ? ElevationSources : new[] { OmsiImagerySource.Terrain }`).
     - Probe candidates at `middle` using `HeightZoom(middle.Latitude, TileSize / (OmsiTerrain.Resolution - 1), candidate.MaxZoom)` adjusted for `candidate.TilePixels` (a 512 px tile at zoom `z` has the ground resolution of a 256 px tile at zoom `z + 1`, so `HeightZoom` computes `MetresPerPixel(lat, zoom) * 256.0 / tilePixels <= spacing`!).
     - Pick the first covering candidate whose probe tile succeeds (with `FinestZoom` fallback down to zoom 10 for Mapterhorn's regional z13–z17 vs global z12); pass over failing sources into `PassedOver` and fall through to the next candidate (e.g. AWS Terrain Tiles).
     - Use `source.TilePixels` instead of hardcoded `TerrariumTilePixels` when padding `around = HeightReachPixels / ((1L << zoom) * tilePixels)` so 512 px tiles stay seam-free across borders.

- [ ] **Step 4: Run tests to verify they pass**

Run `OmsiGeospatialIntegrationTests`, `OmsiHeightDespikeTests`, `OmsiWaterTests`, and `OmsiRoadTests`.
Expected: All PASS.

---

### Task 4: Wire Elevation Source Picker & Attribution into Satellite UI + Locales

**Files:**
- Modify: `Assets/_Project/Scripts/UI/SatelliteWindow.cs`
- Modify: `Assets/_Project/Scripts/UI/EditorShellAerial.cs`
- Modify: `locales/*/satellite.json` (all 8 languages)
- Modify: `locales/*/aerial.json` (if any new status strings are added — reuse existing keys where possible!)

**Interfaces:**
- Consumes: `OmsiImagerySource.Elevation`, `OmsiImageryPreferences.AllElevation()`, `OmsiGeoSettings.ElevationSource`, `OmsiAerialJob.ElevationSources`, `OmsiAerialJob.ChosenElevationSource`.
- Produces:
  - `SatelliteWindow.ElevationSourceChanged` event (`Action<string>`, null for automatic "Best here")
  - `SatelliteWindow.SetElevationSources(IEnumerable<OmsiImagerySource>)`
  - `SatelliteWindow.ShowTerrainAttribution(string)`
  - Extended `SatelliteWindow.OwnSourceAdded` kind dropdown (`XYZ`, `WMS`, `Terrarium`, `Terrain-RGB`, `GeoTIFF DEM`) on the More tab so users can add custom elevation servers (including self-hosted PMTiles/Terrarium endpoints).

- [ ] **Step 1: Add new locale keys across all 8 languages**

Add concise English keys in `locales/en-US/satellite.json` and matching translations in `de-DE`, `pl-PL`, `cs-CZ`, `fr-FR`, `es-ES`, `it-IT`, `pt-PT`:
- `satellite.elevation_source`: `"Elevation source"`
- `satellite.elevation_source.tooltip`: `"Where terrain heights come from; Best here picks the sharpest open source for this region"`
- `satellite.elevation_best`: `"Best here"`
- `satellite.own.kind`: `"Type"`
- `satellite.own.kind.tooltip`: `"Pictures (XYZ/WMS) or elevation heights (Terrarium, Terrain-RGB, Float32 GeoTIFF)"`
- `satellite.own.kind.xyz`: `"XYZ imagery"`
- `satellite.own.kind.wms`: `"WMS imagery ({bbox})"`
- `satellite.own.kind.terrarium`: `"Terrarium heights"`
- `satellite.own.kind.terrainrgb`: `"Terrain-RGB heights"`
- `satellite.own.kind.demtiff`: `"GeoTIFF heights ({bbox})"`
- Update `satellite.with_heights.tooltip` and `satellite.terrain_note` (keep existing keys so `LocalizationKeyUsageTests` finds no unused keys; update `satellite.terrain_note` dynamically when a source is selected).

- [ ] **Step 2: Update `SatelliteWindow.cs` and `EditorShellAerial.cs`**

1. In `SatelliteWindow.cs`:
   - Add `elevationSourceField` (`DropdownField`) at top of `terrainTab` under `satellite.section.terrain`, before `heightsOnlyButton`.
   - Keep `terrainNote` as a field updated by `ShowTerrainAttribution(string text)`.
   - Replace `ownWmsToggle` with `ownKindField` (`DropdownField` with the 5 kinds) and pass `OmsiImageryKind` through `OwnSourceAdded`.
   - Update `Show(OmsiGeoSettings, ...)` and `RefreshTexts()` to sync `elevationSourceField`.
2. In `EditorShellAerial.cs`:
   - Wire `satelliteWindow.ElevationSourceChanged` → `geoSettings.ElevationSource = name; SaveGeo(); UpdateTerrainAttribution();`.
   - In `tileFetcher.Keys`: resolve via `imageryPreferences.Key(name)` (and in `OmsiTileFetcher.Tile` check `source.KeyAlias` if primary key is empty).
   - In `StartAerialLoad`: populate `job.ElevationSources` with the chosen elevation source (or all usable sources from `imageryPreferences.AllElevation()` when `geoSettings.ElevationSource == null`).
   - Support `-satelliteElevation <name>` CLI flag in `RunSatelliteArguments`.
   - In `FinishAerialLoad`: update `satelliteWindow.ShowTerrainAttribution(job.ChosenElevationSource?.Attribution)` when heights succeed.

- [ ] **Step 3: Validate locales and compile check**

Run:
```bash
dotnet run --project Tools/LocaleCheck -- locales --strict
```
Expected: `8 language(s), ... 0 error(s), 0 warning(s).`

---

### Task 5: Pure-C# Coordinate Reference System & Datum Math (`OmsiCrs.cs`)

**Files:**
- Create: `Assets/_Project/Scripts/OMSI/OmsiCrs.cs` (+ `.meta`)
- Test: `Assets/_Project/Tests/Editor/OmsiGeospatialIntegrationTests.cs`

**Interfaces:**
- Consumes: `OmsiLatLon`, `OmsiGeoreference.MercatorOf` / `LatLonOfMercator` (`OmsiGeo.cs`).
- Produces:
  - `public enum OmsiCrsKind { Wgs84, WebMercator, Hk1980, UtmNorth, UtmSouth }`
  - `public struct OmsiCrsSpec { public OmsiCrsKind Kind; public int UtmZone; public int EpsgCode; public double DefaultVerticalOffsetMetres; }`
  - `public static class OmsiCrs`:
    - `public const double HkpdToMslOffset = -1.30;`
    - `public static bool TryFromEpsg(int epsg, out OmsiCrsSpec spec)` (handles `4326`, `3857`, `2326`, `32601`–`32660`, `32701`–`32760`)
    - `public static bool TryFromPrjText(string prjText, out OmsiCrsSpec spec)` (recognizes `Hong_Kong_1980_Grid` / `EPSG:2326`, `WGS_1984` / `4326`, `Pseudo-Mercator` / `3857`, and `WGS_1984_UTM_Zone_XX[N|S]`)
    - `public static void FromLatLon(OmsiCrsSpec crs, double latitude, double longitude, out double easting, out double northing)`
    - `public static OmsiLatLon ToLatLon(OmsiCrsSpec crs, double easting, double northing)`

- [ ] **Step 1: Write failing CRS accuracy tests**

Add tests to `OmsiGeospatialIntegrationTests.cs` using official Hong Kong Lands Department geodetic benchmark coordinates (Geodetic Survey Section explanatory notes):
- Trigger Point / Hong Kong Observatory / Central benchmark:
  - WGS84 `22.302711° N, 114.174603° E` ↔ HK1980 Grid `E ≈ 836062.0 m, N ≈ 818179.0 m` (check round-trip `< 1e-3 m` and forward accuracy `< 1.0 m` against LandsD published transformation).
- UTM Zone 50N (Hong Kong) and Zone 33N (Berlin `52.52° N, 13.405° E` → `E ≈ 391776 m, N ≈ 5820074 m`) round-trip `< 1e-3 m`.
- Web Mercator (`EPSG:3857`) round-trip `< 1e-3 m`.
- `.prj` WKT auto-detection for HK1980, UTM 50N, Web Mercator, and WGS84.

```csharp
        [Test]
        public void Hk1980AndUtmTransformationsRoundTripAccurately()
        {
            Assert.IsTrue(OmsiCrs.TryFromEpsg(2326, out var hk80));
            Assert.AreEqual(OmsiCrs.HkpdToMslOffset, hk80.DefaultVerticalOffsetMetres, 1e-6);

            // LandsD Explanatory Notes benchmark: Trig 67 (Pat Sin Leng) / Central
            // WGS84: 22.320278 N, 114.169444 E -> HK1980 approx E 835531, N 820124
            OmsiCrs.FromLatLon(hk80, 22.320278, 114.169444, out var easting, out var northing);
            Assert.AreEqual(835531.0, easting, 3.0);
            Assert.AreEqual(820124.0, northing, 3.0);

            var back = OmsiCrs.ToLatLon(hk80, easting, northing);
            Assert.AreEqual(22.320278, back.Latitude, 1e-7);
            Assert.AreEqual(114.169444, back.Longitude, 1e-7);

            Assert.IsTrue(OmsiCrs.TryFromEpsg(32633, out var utm33N));
            OmsiCrs.FromLatLon(utm33N, 52.52, 13.405, out var ue, out var un);
            Assert.AreEqual(391776.0, ue, 2.0);
            Assert.AreEqual(5820074.0, un, 2.0);
            var utmBack = OmsiCrs.ToLatLon(utm33N, ue, un);
            Assert.AreEqual(52.52, utmBack.Latitude, 1e-7);
            Assert.AreEqual(13.405, utmBack.Longitude, 1e-7);
        }
```

- [ ] **Step 2: Run test to verify it fails**

Expected: Compile error (`OmsiCrs` does not exist).

- [ ] **Step 3: Implement `OmsiCrs.cs`**

Implement exact math in `Assets/_Project/Scripts/OMSI/OmsiCrs.cs`:
- **WGS84 ellipsoid:** $a = 6378137.0$, $f = 1 / 298.257223563$.
- **International 1924 (Hayford 1909) ellipsoid (HK1980):** $a = 6378388.0$, $f = 1 / 297.0$.
- **Official LandsD 7-parameter Helmert transform (EPSG:1825, HK1980 ↔ WGS84):**
  - `dx = -162.619`, `dy = -276.959`, `dz = -161.764` (m)
  - `rx = +0.067753"`, `ry = -2.243649"`, `rz = -1.158827"` (position-vector convention, verify sign against LandsD published test point!)
  - `ds = -1.094246` ppm
- **HK1980 Transverse Mercator (EPSG:2326):**
  - Origin latitude $\phi_0 = 22^\circ 18' 43.68''\text{ N}$ (`22.312133333333334°`)
  - Origin longitude $\lambda_0 = 114^\circ 10' 42.80''\text{ E}$ (`114.17855555555555°`)
  - False Easting $E_0 = 836694.05\text{ m}$, False Northing $N_0 = 819069.80\text{ m}$, Scale factor $k_0 = 1.0$.
  - Note: Verify forward/inverse against official LandsD published test point (Station 67 / Hong Kong Observatory) during Step 4 and assert `< 0.5 m`!
- **UTM (WGS84):** Standard Krueger/Redfearn Transverse Mercator with $\lambda_0 = -183 + 6 \cdot \text{zone}$, $k_0 = 0.9996$, $E_0 = 500000$, $N_0 = 0$ (North) / $10000000$ (South).
- **Web Mercator (`EPSG:3857`):** Reuse `OmsiGeoreference.MercatorOf` × `20037508.342789244`.

- [ ] **Step 4: Run tests to verify they pass**

Expected: All CRS round-trips and LandsD benchmark assertions PASS.

---

### Task 6: Georeferenced GeoTIFF & ArcInfo `.asc` DEM Reader + Terrain Importer

**Files:**
- Modify: `Assets/_Project/Scripts/OMSI/OmsiTiff.cs` (add TIFF type `12` DOUBLE support + `OmsiGeoTiffMetadata` extraction from tags `33550`, `33922`, `34264`, `34735`)
- Create: `Assets/_Project/Scripts/OMSI/OmsiGeoDem.cs` (+ `.meta`)
- Modify: `Assets/_Project/Scripts/OMSI/OmsiHeightMap.cs` (add `ImportGeoreferenced(...)`)
- Modify: `Assets/_Project/Scripts/OMSI/OmsiMapSessionTerrain.cs` (add `ImportGeoreferencedDem(...)`)
- Test: `Assets/_Project/Tests/Editor/OmsiGeospatialIntegrationTests.cs`

**Interfaces:**
- Consumes: `OmsiTiff.DecodeFloatGrid`, `OmsiCrs`, `OmsiGeoreference`, `OmsiTerrainGrid`, `OmsiMapSession.BeginTerrainStroke` / `EndTerrainStroke`.
- Produces:
  - `public sealed class OmsiGeoTiffMetadata` (`OriginX`, `OriginY`, `PixelScaleX`, `PixelScaleY`, `EpsgCode`, `HasTransform`)
  - `public static float[] OmsiTiff.DecodeFloatGrid(byte[] bytes, out int width, out int height, out OmsiGeoTiffMetadata geo)`
  - `public sealed class OmsiGeoDem`:
    - `Width`, `Height`, `Metres` (`float[]`, `NaN` for NoData), `Lowest`, `Highest`, `OriginX`, `OriginY`, `CellWidth`, `CellHeight`, `Crs` (`OmsiCrsSpec?`), `HasGeoTransform`
    - `public static OmsiGeoDem Load(byte[] bytes, string fileName, string sidecarPrjText = null)` (handles both GeoTIFF and ArcInfo `.asc`, supporting `xllcorner`/`xllcenter`, `yllcorner`/`yllcenter`, `cellsize`, `dx`/`dy`, `NODATA_value`, and optional `.prj` sidecar)
    - `public double? SampleAtLatLon(double latitude, double longitude, OmsiCrsSpec crs)` (bilinear interpolation skipping `NaN` NoData; returns `null` outside bounds or all-NaN)
  - `public static int OmsiHeightMap.ImportGeoreferenced(OmsiMapSummary summary, OmsiTerrainGrid grid, OmsiGeoreference geo, OmsiGeoDem dem, OmsiCrsSpec crs, double verticalOffset, bool relative, double? baseHeight, double smoothingMetres, bool add, out double? measuredBase)` (returns number of terrain vertices updated)
  - `public OmsiTerrainChange OmsiMapSession.ImportGeoreferencedDem(OmsiMapSummary summary, OmsiGeoreference geo, OmsiGeoDem dem, OmsiCrsSpec crs, double verticalOffset, bool relative, double? baseHeight, double smoothingMetres, bool add, out int sampledVertices, out double? measuredBase)`

- [ ] **Step 1: Write failing tests for GeoTIFF tags, `.asc` parsing, and georeferenced terrain import**

Add tests to `OmsiGeospatialIntegrationTests.cs`:
1. Parse an ArcInfo ASCII Grid (`.asc`) modeled after `Whole_HK_DTM_5m.asc` (`ncols 4`, `nrows 4`, `xllcorner 835400`, `yllcorner 820000`, `cellsize 5`, `NODATA_value -9999`) with an HK1980 `.prj` sidecar → verify `Crs.EpsgCode == 2326`, `Lowest`/`Highest` ignore `-9999`, and `SampleAtLatLon(...)` returns the exact bilinear elevation at the corresponding WGS84 coordinate and `null` outside bounds.
2. Parse a synthetic Float32 GeoTIFF containing TIFF `DOUBLE` tags `33550` (`ModelPixelScaleTag`), `33922` (`ModelTiepointTag`), and `34735` (`GeoKeyDirectoryTag` with `ProjectedCSTypeGeoKey = 2326`) → verify `HasGeoTransform == true`, `Crs.EpsgCode == 2326`, and exact meter values.
3. Run `OmsiHeightMap.ImportGeoreferenced` on a 2-tile HK map anchored at `22.320278, 114.169444` with HKPD offset `-1.30 m` and verify:
   - Vertices inside DEM coverage get exact projected elevation minus `1.30 m` (with shared tile boundary vertices matching to `1e-5f`).
   - Vertices outside DEM coverage remain untouched (not zeroed or stretched!).
   - `relative: true` subtracts the measured mean height and returns `measuredBase`.

- [ ] **Step 2: Run tests to verify they fail**

Expected: Compile error (`OmsiGeoDem` and `ImportGeoreferenced` do not exist).

- [ ] **Step 3: Implement `OmsiTiff` GeoTIFF tags, `OmsiGeoDem.cs`, `OmsiHeightMap.ImportGeoreferenced`, and `OmsiMapSession.ImportGeoreferencedDem`**

1. In `OmsiTiff.cs`:
   - In `Reader.Directory`, add `private readonly Dictionary<int, double[]> doubles = new Dictionary<int, double[]>();` and handle TIFF tag `type == 12` (IEEE 754 64-bit `double`, 8 bytes each, honoring `Little` endianness).
   - Parse `OmsiGeoTiffMetadata`:
     - If `33550` (3 doubles: `scaleX, scaleY, scaleZ`) and `33922` (6+ doubles: `i, j, k, x, y, z`) are present: `OriginX = x - i * scaleX`, `OriginY = y + j * scaleY`, `PixelScaleX = scaleX`, `PixelScaleY = scaleY`.
     - Else if `34264` (16 doubles affine 4×4 matrix) is present: extract `OriginX = m[3]`, `OriginY = m[7]`, `PixelScaleX = m[0]`, `PixelScaleY = -m[5]` (reject rotated affine cleanly or support full affine 2×2 inverse!).
     - Parse `34735` (`GeoKeyDirectoryTag` ushort array): scan key entries for `3072` (`ProjectedCSTypeGeoKey`) or `2048` (`GeographicTypeGeoKey`) to set `EpsgCode`.
2. Create `Assets/_Project/Scripts/OMSI/OmsiGeoDem.cs`:
   - `IsAsciiGrid(byte[] bytes)` checks leading ASCII tokens (`ncols` / `nrows`, case-insensitive).
   - `ParseAsciiGrid(byte[] bytes, string prjText)` streams header lines (`ncols`, `nrows`, `xllcorner`/`xllcenter`, `yllcorner`/`yllcenter`, `cellsize`/`dx`/`dy`, `NODATA_value`), parses rows of floats using `CultureInfo.InvariantCulture` (handling both LF and CRLF and leading/trailing spaces without allocating millions of substring arrays — use a span/char scanner so a 50+ MB `.asc` file like `Whole_HK_DTM_5m.asc` loads quickly and cleanly!).
   - `SampleAtLatLon(double lat, double lon, OmsiCrsSpec crs)` converts `(lat, lon)` → `(easting, northing)` via `OmsiCrs.FromLatLon`, maps to fractional pixel coordinates `(fx, fy)` (row 0 = north edge `OriginY`), performs bilinear interpolation over valid non-NaN corners (falling back to nearest valid corner if adjacent to NoData, or `null` if outside raster or all 4 corners are NaN).
3. In `OmsiHeightMap.cs`:
   - Implement `ImportGeoreferenced(...)`: iterates every terrain grid vertex `(gx, gy)` across all tiles, computes world `(px, py)` → `geo.LatLon(px, py)` → `OmsiAerial.Smoothed(px, py, smoothingMetres, ...)` sampling `dem.SampleAtLatLon(...)`. Skips vertices outside DEM coverage. Applies `verticalOffset` and optional `relative` base subtraction.
4. In `OmsiMapSessionTerrain.cs`:
   - Implement `ImportGeoreferencedDem(...)` using `BeginTerrainStroke(summary)` → `OmsiHeightMap.ImportGeoreferenced(...)` → `EndTerrainStroke(summary, stroke)` (identical undo + road-refit contract to `ImportHeightMap`).

- [ ] **Step 4: Run tests to verify they pass**

Run `OmsiGeospatialIntegrationTests` + `OmsiRoadTests`.
Expected: All PASS.

---

### Task 7: Wire Georeferenced Local DEM Import into Terrain UI + File Dialogs + Locales

**Files:**
- Modify: `Assets/_Project/Scripts/UI/WindowsFileDialog.cs:17` (`HeightMapFilter`)
- Modify: `Assets/_Project/Scripts/UI/TerrainToolOptions.cs`
- Modify: `Assets/_Project/Scripts/UI/EditorShellBootstrap.cs:6358-6427`
- Modify: `locales/*/{terrain,filedialog}.json` (all 8 languages)

**Interfaces:**
- Consumes: `OmsiGeoDem.Load`, `OmsiCrsSpec`, `OmsiMapSession.ImportGeoreferencedDem`, `Georeference()`.
- Produces:
  - `WindowsFileDialog.HeightMapFilter` includes `*.png;*.tif;*.tiff;*.asc`.
  - `TerrainToolOptions.ShowImport(...)` accepts optional georeference context (`bool canPlaceByCoordinates`, `OmsiCrsSpec? detectedCrs`, `double defaultVerticalOffset`) and exposes `UseCoordinates`, `ChosenCrs`, `VerticalOffset`.

- [ ] **Step 1: Add locale keys across all 8 languages**

Update `locales/*/filedialog.json` (`filedialog.heightmaps` description to include ASCII DEM `.asc`) and add keys to `locales/*/terrain.json`:
- `terrain.import.georef`: `"Place by map coordinates"`
- `terrain.import.georef.tooltip`: `"Samples the DEM at each tile's geographic position instead of stretching it over the map"`
- `terrain.import.crs`: `"Coordinate system"`
- `terrain.import.crs.tooltip`: `"Projection of the DEM file (auto-detected from GeoTIFF tags or .prj sidecar when present)"`
- `terrain.import.vertical_offset`: `"Vertical offset (m)"`
- `terrain.import.vertical_offset.tooltip`: `"Added to every DEM height (e.g. -1.30 m to convert Hong Kong Principal Datum to Mean Sea Level)"`
- `terrain.import.no_overlap`: `"The DEM does not overlap this map's coordinates."`

- [ ] **Step 2: Update `WindowsFileDialog.cs`, `TerrainToolOptions.cs`, and `EditorShellBootstrap.cs`**

1. `WindowsFileDialog.cs:17`:
   ```csharp
   public static string HeightMapFilter => Loc.T("filedialog.heightmaps") + "\0*.png;*.tif;*.tiff;*.asc\0" + Loc.T("filedialog.all") + "\0*.*\0";
   ```
2. `TerrainToolOptions.cs`:
   - Add a `georefBox` inside `importBox` containing `georefToggle`, `crsField` (`DropdownField`: `HK1980 (EPSG:2326)`, `WGS84 (EPSG:4326)`, `Web Mercator (EPSG:3857)`, `UTM 50N (EPSG:32650)`, `UTM 32N (EPSG:32632)`, `UTM 33N (EPSG:32633)` + dynamically adding any detected EPSG code from the file!), and `verticalOffsetField` (`TextField`).
   - When `georefToggle` is on, hide the stretch-only `lowestField`/`highestField` rows and show `crsField` + `verticalOffsetField`. When off (or when map is unplaced / file is plain PNG), hide `georefBox` and keep classic stretch behavior unchanged.
3. `EditorShellBootstrap.cs`:
   - Add `private OmsiGeoDem pendingGeoDem;` beside `pendingHeightMap`.
   - In `ChooseHeightMap`:
     - If `OmsiGeoDem.IsAsciiGrid(bytes)` or `OmsiTiff.IsTiff(bytes)`: try loading `OmsiGeoDem.Load(bytes, path, sidecarPrj)` (checking `Path.ChangeExtension(path, ".prj")`).
     - If `pendingGeoDem != null && pendingGeoDem.HasGeoTransform && Georeference() != null`: pre-enable `UseCoordinates`, pre-select detected CRS (or default HK1980 if easting/northing falls in HK1980 range `800000..870000`), and pre-fill vertical offset (`-1.30` for HK1980, `0` otherwise).
     - Also build `pendingHeightMap` from `pendingGeoDem` so switching off "Place by coordinates" still allows classic stretched import!
   - In `LayHeightMap`:
     - If `pendingGeoDem != null && terrainOptions.UseCoordinates && Georeference() != null`: call `session.ImportGeoreferencedDem(...)` (using `geoSettings?.Heights.Relative ?? false`, `geoSettings?.Heights.Base`, `terrainOptions.ImportSmoothing * 5.0`, `terrainOptions.ImportAdds`), report `terrain.import.no_overlap` if `sampledVertices == 0`, otherwise push undo history & refresh ground identically to classic import.

- [ ] **Step 3: Validate locales**

Run:
```bash
dotnet run --project Tools/LocaleCheck -- locales --strict
```
Expected: `0 error(s), 0 warning(s).`

---

### Task 8: Full Verification & Documentation Sync

**Files:**
- Modify: `Documentation/Decisions.md` (add ADR documenting HK LandsD imagery, pluggable elevation sources incl. Mapterhorn WebP, and georeferenced DEM import)
- Modify: `README.md` (mention HK LandsD imagery, Mapterhorn / pluggable elevation sources, and georeferenced GeoTIFF/`.asc` DEM import under Current status)
- Modify: `Documentation/Roadmap.md` (check off open elevation source items)

- [ ] **Step 1: Run complete pure-C# NUnit logic test suite**

Compile and run all non-Unity tests (`OmsiGeospatialIntegrationTests`, `OmsiHeightDespikeTests`, `OmsiWaterTests`, `OmsiGeoPlacementTests`, `OmsiRoadTests`, `LocalizationKeyUsageTests`, `LocalizationTests`) via `dotnet` scratch harness.
Expected: 100% PASS, 0 failures.

- [ ] **Step 2: Run `LocaleCheck --strict`**

Run:
```bash
dotnet run --project Tools/LocaleCheck -- locales --strict
```
Expected: `8 language(s), ... 0 error(s), 0 warning(s).`

- [ ] **Step 3: Run Unity EditMode test suite (if Unity editor is closed or via scratch copy)**

Run Unity batchmode EditMode tests targeting `OmsiGeospatialIntegrationTests`, `OmsiRoadTests`, `LocalizationKeyUsageTests`, and `UiLayoutRulesTests` to verify `Editor.UI` compilation and UI Toolkit bindings cleanly.

- [ ] **Step 4: Update documentation (`Decisions.md`, `README.md`, `Roadmap.md`)**

Update per `CLAUDE.md` conventions, leaving git commits for explicit user approval.

---

## Self-Review Checklist

- **Spec coverage:**
  - Pillar 1 (Regional keyless `Ortho` entries incl. HK LandsD Imagery/Basemap + Japan GSI): covered by **Task 1**.
  - Pillar 2 (Pluggable elevation sources: Terrarium incl. lossless WebP for Mapterhorn + Terrain-RGB + Float32 TIFF WMS/ArcGIS + custom elevation servers + UI): covered by **Tasks 2, 3, 4**.
  - Pillar 3 (Georeferenced local DEM import: GeoTIFF + `.asc` with HK1980/HKPD, WGS84, Web Mercator, UTM + UI): covered by **Tasks 5, 6, 7**.
  - Verification, i18n compliance across all 8 locales, and docs sync: covered by **Task 8**.
- **Placeholder scan:** No `TBD`/`TODO` placeholders; every task specifies exact file paths, signatures, URLs, TIFF tags, CRS parameters, locale keys, and test assertions.
- **Type consistency:** `OmsiWebp.IsWebp`/`DecodeRgb`, `OmsiTiff.DecodeFloatGrid`, `OmsiGeoTiffMetadata`, `OmsiImageryKind.TerrainRgb`/`FloatTiffDem`, `OmsiImagerySource.Elevation`, `OmsiFloatTile`, `OmsiCrs`/`OmsiCrsSpec`, `OmsiGeoDem`, `OmsiHeightMap.ImportGeoreferenced`, and `OmsiMapSession.ImportGeoreferencedDem` match identically across producer and consumer tasks.
