using System;

namespace OmsiMapEditor.Core
{
    /// <summary>An inclusive square of tiles around the view center, or an unrestricted window.</summary>
    public readonly struct TileVisibilityWindow : IEquatable<TileVisibilityWindow>
    {
        public static readonly TileVisibilityWindow Unlimited = default;

        private TileVisibilityWindow(int centerTileX, int centerTileY, int radiusTiles)
        {
            CenterTileX = centerTileX;
            CenterTileY = centerTileY;
            RadiusTiles = radiusTiles;
        }

        public bool IsLimited => RadiusTiles > 0;

        public int CenterTileX { get; }

        public int CenterTileY { get; }

        public int RadiusTiles { get; }

        /// <summary>Uses a map-relative center in metres and returns Unlimited for unusable input.</summary>
        public static TileVisibilityWindow FromView(double mapCenterX, double mapCenterY, double originX, double originY,
            double tileSize, int radiusTiles, bool apply)
        {
            if (!apply || radiusTiles <= 0 || !IsValidTileSize(tileSize))
            {
                return Unlimited;
            }

            double centerTileX = FloorToTile(mapCenterX, originX, tileSize);
            double centerTileY = FloorToTile(mapCenterY, originY, tileSize);
            if (!(centerTileX >= int.MinValue && centerTileX <= int.MaxValue &&
                  centerTileY >= int.MinValue && centerTileY <= int.MaxValue))
            {
                return Unlimited;
            }

            return new TileVisibilityWindow((int)centerTileX, (int)centerTileY, radiusTiles);
        }

        private static double FloorToTile(double mapCenter, double origin, double tileSize)
        {
            double tile = Math.Floor((mapCenter + origin) / tileSize);

            // Compare in map-relative space so rounding in the world-space calculation
            // cannot move a point across a boundary shared with TryGetBounds.
            if (mapCenter < MapBoundary(tile, origin, tileSize))
            {
                return tile - 1;
            }
            if (mapCenter >= MapBoundary(tile + 1, origin, tileSize))
            {
                return tile + 1;
            }
            return tile;
        }

        public bool ContainsTile(int tileX, int tileY)
        {
            return !IsLimited ||
                   (Math.Abs((long)tileX - CenterTileX) <= RadiusTiles &&
                    Math.Abs((long)tileY - CenterTileY) <= RadiusTiles);
        }

        /// <summary>Returns the map-relative metre bounds, up to the outer edge of each last tile.</summary>
        public bool TryGetBounds(double originX, double originY, double tileSize,
            out double minX, out double minY, out double maxX, out double maxY)
        {
            if (IsLimited && IsValidTileSize(tileSize))
            {
                minX = MapBoundary((double)CenterTileX - RadiusTiles, originX, tileSize);
                minY = MapBoundary((double)CenterTileY - RadiusTiles, originY, tileSize);
                maxX = MapBoundary((double)CenterTileX + RadiusTiles + 1, originX, tileSize);
                maxY = MapBoundary((double)CenterTileY + RadiusTiles + 1, originY, tileSize);
                if (double.IsFinite(minX) && double.IsFinite(minY) && double.IsFinite(maxX) && double.IsFinite(maxY) &&
                    minX < maxX && minY < maxY)
                {
                    return true;
                }
            }

            minX = minY = maxX = maxY = 0.0;
            return false;
        }

        private static bool IsValidTileSize(double tileSize) => tileSize > 0.0 && double.IsFinite(tileSize);

        private static double MapBoundary(double tile, double origin, double tileSize) => tile * tileSize - origin;

        public bool Equals(TileVisibilityWindow other)
        {
            return CenterTileX == other.CenterTileX && CenterTileY == other.CenterTileY && RadiusTiles == other.RadiusTiles;
        }

        public override bool Equals(object obj) => obj is TileVisibilityWindow other && Equals(other);

        public override int GetHashCode() => unchecked((CenterTileX * 31 + CenterTileY) * 31 + RadiusTiles);

        public static bool operator ==(TileVisibilityWindow left, TileVisibilityWindow right) => left.Equals(right);

        public static bool operator !=(TileVisibilityWindow left, TileVisibilityWindow right) => !left.Equals(right);
    }
}
