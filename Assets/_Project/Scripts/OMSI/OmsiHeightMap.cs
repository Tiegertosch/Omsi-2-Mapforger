using System;
using System.Globalization;
using System.Text;

namespace OmsiMapEditor.OMSI
{
    /// <summary>The heights a height map's black and white stand for, as its text file beside it names them.</summary>
    public struct OmsiHeightRange
    {
        public double Lowest;
        public double Highest;
    }

    /// <summary>A height map written: its size in pixels and the heights black and white stand for.</summary>
    public sealed class OmsiHeightMapExport
    {
        public int Width { get; internal set; }
        public int Height { get; internal set; }
        public OmsiHeightRange Range { get; internal set; }

        /// <summary>The 16-bit grey PNG.</summary>
        public byte[] Png { get; internal set; }

        /// <summary>The text file beside it: lowest and highest height, metres per pixel and the tiles.</summary>
        public string Note { get; internal set; }
    }

    /// <summary>
    /// The map's ground as a grey picture and back, as openMapper's height map does (`src/heightmap.rs`), so the two can
    /// pass height maps to each other: a 16-bit grey PNG over all the map's tiles, one pixel per terrain sample, north up,
    /// its lowest and highest height in a text file beside it; any grey picture laid back over the tiles, stretched to
    /// their outer edges.
    /// </summary>
    public static class OmsiHeightMap
    {
        private static readonly double[] SmoothWeights = { 1.0, 2.0, 1.0 };
        private const int Cells = OmsiTerrain.Resolution - 1;

        /// <summary>The map's rectangle of tiles with terrain: the lowest and highest tile numbers.</summary>
        public static bool Extent(OmsiMapSummary summary, out int minX, out int minY, out int maxX, out int maxY)
        {
            if (summary == null)
                throw new ArgumentNullException(nameof(summary));
            minX = minY = int.MaxValue;
            maxX = maxY = int.MinValue;
            foreach (var tile in summary.Tiles)
            {
                if (!tile.IsAvailable || !tile.HasTerrain)
                    continue;
                minX = Math.Min(minX, tile.X);
                minY = Math.Min(minY, tile.Y);
                maxX = Math.Max(maxX, tile.X);
                maxY = Math.Max(maxY, tile.Y);
            }
            return minX <= maxX;
        }

        /// <summary>
        /// The ground of the grid as a 16-bit grey picture: lowest black, highest white (a metre apart at least), where
        /// the map has no tile the lowest height.
        /// </summary>
        public static OmsiHeightMapExport Export(OmsiMapSummary summary, OmsiTerrainGrid grid, string mapName)
        {
            if (grid == null)
                throw new ArgumentNullException(nameof(grid));
            if (!Extent(summary, out var minX, out var minY, out var maxX, out var maxY))
                throw new InvalidOperationException("The map has no terrain.");
            var width = (maxX - minX + 1) * Cells + 1;
            var height = (maxY - minY + 1) * Cells + 1;
            var values = new float?[width * height];
            var lowest = float.MaxValue;
            var highest = float.MinValue;
            for (var py = 0; py < height; py++)
                for (var px = 0; px < width; px++)
                {
                    // Row 0 is the north edge.
                    var value = grid.Get((long)minX * Cells + px, ((long)maxY + 1) * Cells - py);
                    values[py * width + px] = value;
                    if (!value.HasValue)
                        continue;
                    lowest = Math.Min(lowest, value.Value);
                    highest = Math.Max(highest, value.Value);
                }
            if (lowest > highest)
                throw new InvalidOperationException("The map has no terrain.");
            if (highest - lowest < 0.01f)
                highest = lowest + 1f;
            var span = highest - lowest;
            var pixels = new ushort[width * height];
            for (var index = 0; index < pixels.Length; index++)
                pixels[index] = (ushort)Math.Round(Math.Max(0.0, Math.Min(1.0, ((values[index] ?? lowest) - lowest) / span)) * 65535.0);
            var note = new StringBuilder();
            note.Append("OMSI MapWorks height map of ").Append(mapName ?? string.Empty).Append('\n');
            note.Append("lowest ").Append(lowest.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            note.Append("highest ").Append(highest.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            note.Append("metres per pixel ").Append(grid.CellMeters.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
            note.Append("tiles ").Append(minX).Append(' ').Append(minY).Append(" to ").Append(maxX).Append(' ').Append(maxY).Append('\n');
            return new OmsiHeightMapExport
            {
                Width = width, Height = height, Range = new OmsiHeightRange { Lowest = lowest, Highest = highest }, Png = OmsiPng.EncodeGrey16(width, height, pixels),
                Note = note.ToString()
            };
        }

        /// <summary>The heights a height map's text file names (its "lowest" and "highest" lines), or null.</summary>
        public static OmsiHeightRange? ReadRange(string note)
        {
            if (string.IsNullOrEmpty(note))
                return null;
            double? lowest = null, highest = null;
            foreach (var line in note.Split('\n'))
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("lowest", StringComparison.Ordinal) &&
                    double.TryParse(trimmed.Substring(6).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var low))
                    lowest = low;
                else if (trimmed.StartsWith("highest", StringComparison.Ordinal) &&
                         double.TryParse(trimmed.Substring(7).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var high))
                    highest = high;
            }
            return lowest.HasValue && highest.HasValue ? new OmsiHeightRange { Lowest = lowest.Value, Highest = highest.Value } : (OmsiHeightRange?)null;
        }

        public static int ImportGeoreferenced(OmsiMapSummary summary, OmsiTerrainGrid grid, OmsiGeoreference geo, OmsiGeoDem dem,
            OmsiCrsSpec crs, double verticalOffset, bool relative, double? baseHeight, double smoothingMetres, bool add, out double? measuredBase)
        {
            if (grid == null)
                throw new ArgumentNullException(nameof(grid));
            if (geo == null)
                throw new ArgumentNullException(nameof(geo));
            if (dem == null)
                throw new ArgumentNullException(nameof(dem));
            if (!dem.HasGeoTransform)
                throw new ArgumentException("The elevation grid has no geographic transform.", nameof(dem));
            if (double.IsNaN(verticalOffset) || double.IsInfinity(verticalOffset) || double.IsNaN(smoothingMetres) || double.IsInfinity(smoothingMetres) ||
                smoothingMetres < 0 || baseHeight.HasValue && (double.IsNaN(baseHeight.Value) || double.IsInfinity(baseHeight.Value)))
                throw new ArgumentOutOfRangeException(nameof(verticalOffset), "Elevation offsets, base and smoothing must be finite; smoothing cannot be negative.");
            measuredBase = null;
            if (!Extent(summary, out var minX, out var minY, out var maxX, out var maxY)) return 0;
            var samples = new System.Collections.Generic.List<(long X, long Y, double Height, float Before)>();
            double sum = 0;
            double? At(double x, double y)
            {
                var position = geo.LatLon(x, y);
                return dem.SampleAtLatLon(position.Latitude, position.Longitude, crs);
            }
            for (var gy = (long)minY * Cells; gy <= ((long)maxY + 1) * Cells; gy++)
                for (var gx = (long)minX * Cells; gx <= ((long)maxX + 1) * Cells; gx++)
                {
                    var current = grid.Get(gx, gy);
                    if (!current.HasValue) continue;
                    var x = gx * grid.CellMeters;
                    var y = gy * grid.CellMeters;
                    // Smoothing may use nearby valid samples, but must never expand the DEM's coverage.
                    var centre = At(x, y);
                    if (!centre.HasValue) continue;
                    var height = centre.Value;
                    if (smoothingMetres > 0)
                    {
                        var weighted = 0.0;
                        var weight = 0.0;
                        var step = smoothingMetres * 0.5;
                        for (var j = 0; j < 3; j++)
                            for (var i = 0; i < 3; i++)
                            {
                                var sample = i == 1 && j == 1 ? centre : At(x + (i - 1) * step, y + (j - 1) * step);
                                if (!sample.HasValue)
                                    continue;
                                var part = SmoothWeights[i] * SmoothWeights[j];
                                weighted += sample.Value * part;
                                weight += part;
                            }
                        height = weighted / weight;
                    }
                    height += verticalOffset;
                    sum += height;
                    samples.Add((gx, gy, height, current.Value));
                }
            if (samples.Count == 0) return 0;
            if (relative) measuredBase = baseHeight ?? sum / samples.Count;
            foreach (var sample in samples)
            {
                var value = (float)(sample.Height - (measuredBase ?? 0) + (add ? sample.Before : 0));
                if (value != sample.Before) grid.Set(sample.X, sample.Y, value);
            }
            return samples.Count;
        }

        /// <summary>
        /// A picture laid over all the map's tiles with terrain, its edges on the map's outer edges: black at the lowest
        /// height, white at the highest, taking the ground's place or added to it. Every sample is set once, the edges
        /// between tiles in both.
        /// </summary>
        public static void Import(OmsiMapSummary summary, OmsiTerrainGrid grid, OmsiGreyPicture picture, OmsiHeightRange range, bool add)
        {
            if (grid == null)
                throw new ArgumentNullException(nameof(grid));
            if (picture == null)
                throw new ArgumentNullException(nameof(picture));
            if (double.IsNaN(range.Lowest) || double.IsInfinity(range.Lowest) || double.IsNaN(range.Highest) || double.IsInfinity(range.Highest) ||
                double.IsInfinity(range.Highest - range.Lowest))
                throw new ArgumentException("A height map requires a finite elevation range.", nameof(range));
            if (!Extent(summary, out var minX, out var minY, out var maxX, out var maxY))
                return;
            var columns = (long)(maxX - minX + 1) * Cells;
            var rows = (long)(maxY - minY + 1) * Cells;
            var span = range.Highest - range.Lowest;
            for (var gy = (long)minY * Cells; gy <= ((long)maxY + 1) * Cells; gy++)
                for (var gx = (long)minX * Cells; gx <= ((long)maxX + 1) * Cells; gx++)
                {
                    var current = grid.Get(gx, gy);
                    if (!current.HasValue)
                        continue;
                    var u = (gx - (long)minX * Cells) / (double)columns;
                    var v = 1.0 - (gy - (long)minY * Cells) / (double)rows;
                    var z = range.Lowest + picture.At(u, v) * span;
                    grid.Set(gx, gy, (float)(add ? current.Value + z : z));
                }
        }
    }
}
