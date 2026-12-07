using System;
using System.Text.RegularExpressions;

namespace OmsiMapEditor.OMSI
{
    public enum OmsiCrsKind
    {
        Wgs84,
        WebMercator,
        Hk1980,
        UtmNorth,
        UtmSouth
    }

    public struct OmsiCrsSpec
    {
        public OmsiCrsKind Kind;
        public int UtmZone;
        public int EpsgCode;
        public double DefaultVerticalOffsetMetres;
    }

    public static class OmsiCrs
    {
        public const double HkpdToMslOffset = -1.30;
        private const double Degrees = Math.PI / 180.0;
        private const double WgsAxis = 6378137.0;
        private const double WgsFlattening = 1.0 / 298.257223563;
        private const double HkAxis = 6378388.0;
        private const double HkFlattening = 1.0 / 297.0;
        private const double HkLatitude = 22.312133333333334;
        private const double HkLongitude = 114.17855555555555;
        public static bool TryFromEpsg(int epsg, out OmsiCrsSpec spec)
        {
            spec = new OmsiCrsSpec
            {
                EpsgCode = epsg
            };
            switch (epsg)
            {
                case 4326:
                    spec.Kind = OmsiCrsKind.Wgs84;
                    return true;
                case 3857:
                    spec.Kind = OmsiCrsKind.WebMercator;
                    return true;
                case 2326:
                    spec.Kind = OmsiCrsKind.Hk1980;
                    spec.DefaultVerticalOffsetMetres = HkpdToMslOffset;
                    return true;
            }

            if (epsg >= 32601 && epsg <= 32660 || epsg >= 32701 && epsg <= 32760)
            {
                spec.Kind = epsg < 32700 ? OmsiCrsKind.UtmNorth : OmsiCrsKind.UtmSouth;
                spec.UtmZone = epsg % 100;
                return true;
            }

            spec = default;
            return false;
        }

        public static bool TryFromPrjText(string prjText, out OmsiCrsSpec spec)
        {
            spec = default;
            if (string.IsNullOrWhiteSpace(prjText))
                return false;
            var text = prjText.ToUpperInvariant();
            // Projected WKT embeds a geographic CRS: never mistake its EPSG:4326 for the outer CRS.
            var authorities = Regex.Matches(text, @"(?:AUTHORITY|ID)\s*\[\s*""EPSG""\s*,\s*""?(\d+)""?\s*\]");
            if (authorities.Count > 0)
            {
                var code = int.Parse(authorities[authorities.Count - 1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (code != 4326 || !Regex.IsMatch(text, @"\b(?:PROJCS|PROJCRS)\s*\["))
                    return TryFromEpsg(code, out spec);
            }

            var epsg = Regex.Match(text, @"\bEPSG\s*:\s*(\d+)\b");
            if (epsg.Success)
                return TryFromEpsg(int.Parse(epsg.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), out spec);
            if (text.Contains("HONG_KONG_1980") || text.Contains("HONG KONG 1980"))
                return TryFromEpsg(2326, out spec);
            var utm = Regex.Match(text, @"UTM[_\s]*(?:ZONE[_\s]*)?(\d{1,2})[_\s]*([NS])\b");
            if (utm.Success && (text.Contains("WGS") || text.Contains("WGS_1984")))
                return TryFromEpsg((utm.Groups[2].Value == "N" ? 32600 : 32700) + int.Parse(utm.Groups[1].Value), out spec);
            if (text.Contains("PSEUDO-MERCATOR") || text.Contains("MERCATOR_AUXILIARY_SPHERE") || text.Contains("WEB_MERCATOR"))
                return TryFromEpsg(3857, out spec);
            if (Regex.IsMatch(text, @"\b(?:PROJCS|PROJCRS)\s*\["))
                return false;
            return (text.Contains("WGS_1984") || text.Contains("WGS 84") || text.Contains("WGS84")) && TryFromEpsg(4326, out spec);
        }

        public static void FromLatLon(OmsiCrsSpec crs, double latitude, double longitude, out double easting, out double northing)
        {
            if (!Finite(latitude) || !Finite(longitude) || Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180)
                throw new ArgumentOutOfRangeException(nameof(latitude), "Coordinates must be finite WGS84 degrees.");
            switch (crs.Kind)
            {
                case OmsiCrsKind.Wgs84:
                    easting = longitude;
                    northing = latitude;
                    return;
                case OmsiCrsKind.WebMercator:
                    easting = WgsAxis * longitude * Degrees;
                    northing = WgsAxis * Math.Log(Math.Tan(Math.PI / 4 + Math.Max(-85.05112878, Math.Min(85.05112878, latitude)) * Degrees / 2));
                    return;
                case OmsiCrsKind.Hk1980:
                    Cartesian(latitude, longitude, WgsAxis, WgsFlattening, out var x, out var y, out var z);
                    Helmert(ref x, ref y, ref z, true);
                    var hk = Geographic(x, y, z, HkAxis, HkFlattening);
                    Project(hk.Latitude, hk.Longitude, HkAxis, HkFlattening, HkLongitude, 1, out easting, out northing);
                    Project(HkLatitude, HkLongitude, HkAxis, HkFlattening, HkLongitude, 1, out _, out var origin);
                    easting += 836694.05;
                    northing += 819069.80 - origin;
                    return;
                case OmsiCrsKind.UtmNorth:
                case OmsiCrsKind.UtmSouth:
                    CheckZone(crs.UtmZone);
                    Project(latitude, longitude, WgsAxis, WgsFlattening, -183 + 6 * crs.UtmZone, 0.9996, out easting, out northing);
                    easting += 500000;
                    if (crs.Kind == OmsiCrsKind.UtmSouth)
                        northing += 10000000;
                    return;
                default:
                    throw new ArgumentOutOfRangeException(nameof(crs));
            }
        }

        public static OmsiLatLon ToLatLon(OmsiCrsSpec crs, double easting, double northing)
        {
            if (!Finite(easting) || !Finite(northing))
                throw new ArgumentOutOfRangeException(nameof(easting));
            switch (crs.Kind)
            {
                case OmsiCrsKind.Wgs84:
                    return new OmsiLatLon(northing, easting);
                case OmsiCrsKind.WebMercator:
                    return new OmsiLatLon((2 * Math.Atan(Math.Exp(northing / WgsAxis)) - Math.PI / 2) / Degrees, easting / WgsAxis / Degrees);
                case OmsiCrsKind.Hk1980:
                    Project(HkLatitude, HkLongitude, HkAxis, HkFlattening, HkLongitude, 1, out _, out var origin);
                    var hk = Unproject(easting - 836694.05, northing - 819069.80 + origin, HkAxis, HkFlattening, HkLongitude, 1);
                    Cartesian(hk.Latitude, hk.Longitude, HkAxis, HkFlattening, out var x, out var y, out var z);
                    Helmert(ref x, ref y, ref z, false);
                    var result = Geographic(x, y, z, WgsAxis, WgsFlattening);
                    // Both public operations are horizontal (height unspecified). Invert the actual 2D
                    // forward operation so discarding ellipsoidal height does not spoil the round trip.
                    for (var pass = 0; pass < 3; pass++)
                    {
                        FromLatLon(crs, result.Latitude, result.Longitude, out var ex, out var ny);
                        result.Latitude += (northing - ny) / 110700;
                        result.Longitude += (easting - ex) / (111320 * Math.Cos(result.Latitude * Degrees));
                    }

                    return result;
                case OmsiCrsKind.UtmNorth:
                case OmsiCrsKind.UtmSouth:
                    CheckZone(crs.UtmZone);
                    return Unproject(easting - 500000, northing - (crs.Kind == OmsiCrsKind.UtmSouth ? 10000000 : 0), WgsAxis, WgsFlattening, -183 + 6 * crs.UtmZone, 0.9996);
                default:
                    throw new ArgumentOutOfRangeException(nameof(crs));
            }
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static void CheckZone(int zone)
        {
            if (zone < 1 || zone > 60)
                throw new ArgumentOutOfRangeException(nameof(zone));
        }

        // Krueger's transverse Mercator series through n^6 (nanometre truncation within UTM zones).
        private static double[] Coefficients(double f, out double radius, double axis)
        {
            var n = f / (2 - f);
            var n2 = n * n;
            var n3 = n2 * n;
            var n4 = n2 * n2;
            var n5 = n4 * n;
            var n6 = n3 * n3;
            radius = axis / (1 + n) * (1 + n2 / 4 + n4 / 64 + n6 / 256);
            return new[]
            {
                n / 2 - 2 * n2 / 3 + 5 * n3 / 16 + 41 * n4 / 180 - 127 * n5 / 288 + 7891 * n6 / 37800,
                13 * n2 / 48 - 3 * n3 / 5 + 557 * n4 / 1440 + 281 * n5 / 630 - 1983433 * n6 / 1935360,
                61 * n3 / 240 - 103 * n4 / 140 + 15061 * n5 / 26880 + 167603 * n6 / 181440,
                49561 * n4 / 161280 - 179 * n5 / 168 + 6601661 * n6 / 7257600,
                34729 * n5 / 80640 - 3418889 * n6 / 1995840,
                212378941 * n6 / 319334400
            };
        }

        private static double Asinh(double x) => Math.Log(x + Math.Sqrt(x * x + 1));
        private static double Atanh(double x) => 0.5 * Math.Log((1 + x) / (1 - x));
        private static void Project(double latitude, double longitude, double axis, double f, double central, double scale, out double east, out double north)
        {
            var alpha = Coefficients(f, out var radius, axis);
            var e = Math.Sqrt(f * (2 - f));
            var phi = latitude * Degrees;
            var lambda = (longitude - central) * Degrees;
            var tau = Math.Tan(phi);
            var sigma = Math.Sinh(e * Atanh(e * tau / Math.Sqrt(1 + tau * tau)));
            var t = tau * Math.Sqrt(1 + sigma * sigma) - sigma * Math.Sqrt(1 + tau * tau);
            var xi = Math.Atan2(t, Math.Cos(lambda));
            var eta = Asinh(Math.Sin(lambda) / Math.Sqrt(t * t + Math.Cos(lambda) * Math.Cos(lambda)));
            var correctedXi = xi;
            var correctedEta = eta;
            for (var j = 1; j <= 6; j++)
            {
                correctedXi += alpha[j - 1] * Math.Sin(2 * j * xi) * Math.Cosh(2 * j * eta);
                correctedEta += alpha[j - 1] * Math.Cos(2 * j * xi) * Math.Sinh(2 * j * eta);
            }

            east = scale * radius * correctedEta;
            north = scale * radius * correctedXi;
        }

        private static OmsiLatLon Unproject(double east, double north, double axis, double f, double central, double scale)
        {
            var alpha = Coefficients(f, out var radius, axis);
            var xi = north / (scale * radius);
            var eta = east / (scale * radius);
            var baseXi = xi;
            var baseEta = eta;
            // Fixed point inverse of the same rapidly convergent series avoids a separate beta table.
            for (var pass = 0; pass < 8; pass++)
            {
                var dx = 0.0;
                var dy = 0.0;
                for (var j = 1; j <= 6; j++)
                {
                    dx += alpha[j - 1] * Math.Sin(2 * j * baseXi) * Math.Cosh(2 * j * baseEta);
                    dy += alpha[j - 1] * Math.Cos(2 * j * baseXi) * Math.Sinh(2 * j * baseEta);
                }

                baseXi = xi - dx;
                baseEta = eta - dy;
            }

            var conformal = Math.Atan2(Math.Sin(baseXi), Math.Sqrt(Math.Sinh(baseEta) * Math.Sinh(baseEta) + Math.Cos(baseXi) * Math.Cos(baseXi)));
            var e = Math.Sqrt(f * (2 - f));
            var psi = Asinh(Math.Tan(conformal));
            var phi = conformal;
            for (var pass = 0; pass < 8; pass++)
                phi = Math.Atan(Math.Sinh(psi + e * Atanh(e * Math.Sin(phi))));
            return new OmsiLatLon(phi / Degrees, central + Math.Atan2(Math.Sinh(baseEta), Math.Cos(baseXi)) / Degrees);
        }

        private static void Cartesian(double latitude, double longitude, double axis, double f, out double x, out double y, out double z)
        {
            var phi = latitude * Degrees;
            var lambda = longitude * Degrees;
            var e2 = f * (2 - f);
            var radius = axis / Math.Sqrt(1 - e2 * Math.Sin(phi) * Math.Sin(phi));
            x = radius * Math.Cos(phi) * Math.Cos(lambda);
            y = radius * Math.Cos(phi) * Math.Sin(lambda);
            z = radius * (1 - e2) * Math.Sin(phi);
        }

        private static OmsiLatLon Geographic(double x, double y, double z, double axis, double f)
        {
            var p = Math.Sqrt(x * x + y * y);
            var e2 = f * (2 - f);
            var phi = Math.Atan2(z, p * (1 - e2));
            for (var pass = 0; pass < 10; pass++)
            {
                var radius = axis / Math.Sqrt(1 - e2 * Math.Sin(phi) * Math.Sin(phi));
                phi = Math.Atan2(z + e2 * radius * Math.Sin(phi), p);
            }

            return new OmsiLatLon(phi / Degrees, Math.Atan2(y, x) / Degrees);
        }

        private static void Helmert(ref double x, ref double y, ref double z, bool inverse)
        {
            // EPSG:1825 (LandsD 2002), position-vector equivalent of EPSG's coordinate-frame
            // convention. Verified against /usr/share/proj/proj.db and native PROJ; see tests.
            var rx = 0.067753 * Degrees / 3600;
            var ry = -2.243648 * Degrees / 3600;
            var rz = -1.158828 * Degrees / 3600;
            const double scale = 1 - 1.094246e-6;
            if (inverse)
            {
                var a = (x + 162.619) / scale;
                var b = (y + 276.959) / scale;
                var c = (z + 161.764) / scale;
                var determinant = 1 + rx * rx + ry * ry + rz * rz;
                x = ((1 + rx * rx) * a + (rz + rx * ry) * b + (rx * rz - ry) * c) / determinant;
                y = ((rx * ry - rz) * a + (1 + ry * ry) * b + (rx + ry * rz) * c) / determinant;
                z = ((ry + rx * rz) * a + (ry * rz - rx) * b + (1 + rz * rz) * c) / determinant;
            }
            else
            {
                var a = x;
                var b = y;
                var c = z;
                x = -162.619 + scale * (a - rz * b + ry * c);
                y = -276.959 + scale * (rz * a + b - rx * c);
                z = -161.764 + scale * (-ry * a + rx * b + c);
            }
        }
    }
}
