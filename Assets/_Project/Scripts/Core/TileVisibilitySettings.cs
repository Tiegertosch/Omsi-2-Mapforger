using System;

namespace OmsiMapEditor.Core
{
    public static class TileVisibilitySettings
    {
        public const int DefaultRadiusTiles = 7;
        public const int UnlimitedRadius = 0;
        public const string RadiusKey = "Mapforge.VisibilityRadiusTiles";
        public const string LimitTopDownKey = "Mapforge.VisibilityLimitTopDown";

        public static readonly int[] AllowedRadii = { 3, 5, DefaultRadiusTiles, 10, 15, UnlimitedRadius };

        public static int NormalizeRadius(int radius)
        {
            return Array.IndexOf(AllowedRadii, radius) >= 0 ? radius : DefaultRadiusTiles;
        }
    }
}
