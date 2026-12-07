using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OmsiMapEditor.OMSI
{
    /// <summary>A north-up DEM in raw metres; origins locate the centre of its north-west sample.</summary>
    public sealed class OmsiGeoDem
    {
        public int Width { get; private set; }
        public int Height { get; private set; }
        public float[] Metres { get; private set; }
        public double Lowest { get; private set; }
        public double Highest { get; private set; }
        public double OriginX { get; private set; }
        public double OriginY { get; private set; }
        public double CellWidth { get; private set; }
        public double CellHeight { get; private set; }
        public OmsiCrsSpec? Crs { get; private set; }
        public bool HasGeoTransform { get; private set; }
        public bool IsRealHeights { get; private set; }

        public static OmsiGeoDem Load(byte[] bytes, string fileName, string sidecarPrjText = null)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            if (IsAsciiGrid(bytes))
                return ParseAsciiGrid(bytes, sidecarPrjText);
            if (!OmsiTiff.IsTiff(bytes))
                throw new InvalidDataException("The file is not a TIFF or ArcInfo ASCII elevation grid.");
            var metres = OmsiTiff.DecodeFloatGrid(bytes, out var width, out var height, out var metadata);
            var dem = new OmsiGeoDem
            {
                Width = width,
                Height = height,
                Metres = metres,
                HasGeoTransform = metadata.HasTransform,
                IsRealHeights = metadata.IsRealHeights,
                CellWidth = metadata.PixelScaleX,
                CellHeight = metadata.PixelScaleY,
                // GeoTIFF RasterPixelIsArea ties the outer edge; RasterPixelIsPoint ties the sample.
                OriginX = metadata.OriginX + (metadata.PixelIsPoint ? 0 : metadata.PixelScaleX / 2),
                OriginY = metadata.OriginY - (metadata.PixelIsPoint ? 0 : metadata.PixelScaleY / 2)
            };
            if (OmsiCrs.TryFromEpsg(metadata.EpsgCode, out var crs) || OmsiCrs.TryFromPrjText(sidecarPrjText, out crs))
                dem.Crs = crs;
            dem.MeasureRange();
            return dem;
        }

        public static bool IsAsciiGrid(byte[] bytes)
        {
            if (bytes == null)
                return false;
            var scanner = new TokenReader(bytes);
            var token = scanner.Next();
            return token.Equals("ncols".AsSpan(), StringComparison.OrdinalIgnoreCase) || token.Equals("nrows".AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        public static OmsiGeoDem ParseAsciiGrid(byte[] bytes, string prjText = null)
        {
            if (bytes == null)
                throw new ArgumentNullException(nameof(bytes));
            var scanner = new TokenReader(bytes);
            var header = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var token = scanner.Next();
            while (!token.IsEmpty && char.IsLetter(token[0]) && !token.Equals("nan".AsSpan(), StringComparison.OrdinalIgnoreCase))
            {
                var key = token.ToString();
                switch (key.ToLowerInvariant())
                {
                    case "ncols":
                    case "nrows":
                    case "xllcorner":
                    case "xllcenter":
                    case "yllcorner":
                    case "yllcenter":
                    case "cellsize":
                    case "dx":
                    case "dy":
                    case "nodata_value":
                        break;
                    default:
                        throw new InvalidDataException("Unknown ASCII grid header: " + key + ".");
                }

                if (!double.TryParse(scanner.Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || (key.ToLowerInvariant() != "nodata_value" && !Finite(value)) || header.ContainsKey(key))
                    throw new InvalidDataException("Invalid ASCII grid header value: " + key + ".");
                header.Add(key, value);
                token = scanner.Next();
            }

            int Size(string key)
            {
                if (!header.TryGetValue(key, out var value) || value < 1 || value > int.MaxValue || value != Math.Floor(value))
                    throw new InvalidDataException("The ASCII grid requires a positive integer " + key + ".");
                return (int)value;
            }

            double Coordinate(string corner, string centre, out bool centred)
            {
                centred = header.TryGetValue(centre, out var value);
                if (centred && header.ContainsKey(corner) || !centred && !header.TryGetValue(corner, out value))
                    throw new InvalidDataException("The ASCII grid requires one " + corner + " or " + centre + ".");
                return value;
            }

            var width = Size("ncols");
            var height = Size("nrows");
            if ((long)width * height > (1L << 28))
                throw new InvalidDataException("The ASCII grid is too large.");
            header.TryGetValue("cellsize", out var spacing);
            var dx = header.TryGetValue("dx", out var specifiedX) ? specifiedX : spacing;
            var dy = header.TryGetValue("dy", out var specifiedY) ? specifiedY : spacing;
            if (!(dx > 0) || !(dy > 0))
                throw new InvalidDataException("The ASCII grid requires positive cellsize or dx/dy.");
            var x = Coordinate("xllcorner", "xllcenter", out var xCentred);
            var y = Coordinate("yllcorner", "yllcenter", out var yCentred);
            var noData = header.TryGetValue("nodata_value", out var sentinel) ? sentinel : double.NaN;
            var dem = new OmsiGeoDem
            {
                Width = width,
                Height = height,
                CellWidth = dx,
                CellHeight = dy,
                HasGeoTransform = true,
                IsRealHeights = true,
                OriginX = x + (xCentred ? 0 : dx / 2),
                OriginY = y + (height - (yCentred ? 1 : 0.5)) * dy,
                Metres = new float[width * height]
            };
            if (OmsiCrs.TryFromPrjText(prjText, out var crs))
                dem.Crs = crs;
            for (var index = 0; index < dem.Metres.Length; index++)
            {
                if (token.IsEmpty || !double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    throw new InvalidDataException("The ASCII grid has missing or invalid elevation samples.");
                dem.Metres[index] = !Finite(value) || Math.Abs(value) >= 1e7 || value == noData ? float.NaN : (float)value;
                token = scanner.Next();
            }

            if (!token.IsEmpty)
                throw new InvalidDataException("The ASCII grid has more elevation samples than its dimensions.");
            dem.MeasureRange();
            return dem;
        }

        public double? SampleAtLatLon(double latitude, double longitude, OmsiCrsSpec crs)
        {
            if (!HasGeoTransform)
                return null;
            OmsiCrs.FromLatLon(crs, latitude, longitude, out var x, out var y);
            var fx = (x - OriginX) / CellWidth;
            var fy = (OriginY - y) / CellHeight;
            // Cover the actual raster footprint, extending the edge samples by half a cell only.
            if (!Finite(fx) || !Finite(fy) || fx < -0.5 || fy < -0.5 || fx > Width - 0.5 || fy > Height - 0.5)
                return null;
            fx = Math.Max(0, Math.Min(Width - 1, fx));
            fy = Math.Max(0, Math.Min(Height - 1, fy));
            var left = (int)Math.Floor(fx);
            var top = (int)Math.Floor(fy);
            var right = Math.Min(left + 1, Width - 1);
            var bottom = Math.Min(top + 1, Height - 1);
            var u = fx - left;
            var v = fy - top;
            double sum = 0, weight = 0;
            void Include(int column, int row, double w)
            {
                var value = Metres[row * Width + column];
                if (!float.IsNaN(value) && w > 0)
                {
                    sum += value * w;
                    weight += w;
                }
            }

            Include(left, top, (1 - u) * (1 - v));
            Include(right, top, u * (1 - v));
            Include(left, bottom, (1 - u) * v);
            Include(right, bottom, u * v);
            return weight > 0 ? sum / weight : (double? )null;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private void MeasureRange()
        {
            double low = double.PositiveInfinity, high = double.NegativeInfinity;
            foreach (var value in Metres)
                if (!float.IsNaN(value))
                {
                    low = Math.Min(low, value);
                    high = Math.Max(high, value);
                }

            Lowest = low <= high ? low : double.NaN;
            Highest = low <= high ? high : double.NaN;
        }

        // Scan the input once with one reusable token buffer: no whole-file string or per-row/sample arrays.
        private sealed class TokenReader
        {
            private readonly byte[] bytes;
            private int position;
            private char[] token = new char[128];
            public TokenReader(byte[] bytes)
            {
                this.bytes = bytes;
                if (bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf)
                    position = 3;
            }

            public ReadOnlySpan<char> Next()
            {
                while (position < bytes.Length && bytes[position] <= 32)
                    position++;
                var count = 0;
                while (position < bytes.Length && bytes[position] > 32)
                {
                    if (count >= 256)
                        throw new InvalidDataException("The ASCII grid contains an excessively long token.");
                    if (count == token.Length)
                        Array.Resize(ref token, token.Length * 2);
                    token[count++] = (char)bytes[position++];
                }

                return new ReadOnlySpan<char>(token, 0, count);
            }
        }
    }
}
