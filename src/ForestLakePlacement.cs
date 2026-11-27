using System;

namespace ForestRewrite
{
    [Serializable]
    public struct ForestLakePlacement
    {
        public bool custom;
        public float x, z;
        public int sizePercent;

        public const float DefaultX = 1040, DefaultZ = 1170;
        public const float BankBlendWidth = 24;
        public const float DefaultWidth = 147, DefaultLength = 84;
        public const int DefaultSizePercent = 100, MinimumSizePercent = 50, MaximumSizePercent = 200;

        // Clockwise shoreline in metres relative to the chosen center.
        static readonly float[,] shore = {
            { -72, -17 }, { -63, 13 }, { -36, 31 }, { -1, 40 }, { 38, 35 }, { 62, 21 },
            { 75, -2 }, { 63, -25 }, { 38, -40 }, { 3, -44 }, { -32, -38 }, { -55, -34 }
        };

        public static int ShoreCount => shore.GetLength(0);
        public static float ShoreX(int i) => shore[i, 0];
        public static float ShoreZ(int i) => shore[i, 1];
        public int GetSizePercent() => sizePercent == 0 ? DefaultSizePercent : sizePercent;
        public bool IsValid() => !custom || (Math.Abs(x) <= 65536 && Math.Abs(z) <= 65536 &&
            GetSizePercent() >= MinimumSizePercent && GetSizePercent() <= MaximumSizePercent);
    }
}
