namespace ForestRewrite
{
    internal static class CrowdPolicy
    {
        internal const int EnemiesPerChunk = 4;
        internal const int CreaturesPerChunk = 2;
        internal const int EnemiesPerNeighborhood = 10;
        internal const int CreaturesPerNeighborhood = 5;
        internal const int GoteraPerChunk = 1;
        internal const int GoteraPerNeighborhood = 3;
        internal const int DefaultEnemyRegionLimit = 24;
        internal const int MaxEnemiesPerChunk = 12;
        internal const int MaxEnemiesPerRegion = 144;
        internal const int MaxEnemiesPerNeighborhood = 48;
        internal const float GoteraSpacingMeters = 28;
        internal const int ActiveRegionRadius = 3;

        internal static bool Neighbor(int ax, int az, int bx, int bz) =>
            WithinRadius(ax, az, bx, bz, 1);

        internal static bool SameActiveRegion(int ax, int az, int bx, int bz) =>
            WithinRadius(ax, az, bx, bz, ActiveRegionRadius);

        static bool WithinRadius(int ax, int az, int bx, int bz, int radius) =>
            System.Math.Abs((long)ax - bx) <= radius && System.Math.Abs((long)az - bz) <= radius;

        internal static bool HasRoom(int kind, int local, int nearby, int chunkLimit, int localGotera, int nearbyGotera, bool gotera) =>
            HasRoomWithGoteraLimit(kind, local, nearby, chunkLimit, localGotera, nearbyGotera, gotera, GoteraPerChunk);

        internal static bool HasRoomWithGoteraLimit(int kind, int local, int nearby, int chunkLimit, int localGotera, int nearbyGotera,
            bool gotera, int localGoteraLimit, int enemyNeighborhood = EnemiesPerNeighborhood,
            int goteraNeighborhood = GoteraPerNeighborhood) =>
            local < chunkLimit && nearby < (kind == 1 ? enemyNeighborhood : CreaturesPerNeighborhood) &&
            (!gotera || (localGotera < localGoteraLimit && nearbyGotera < goteraNeighborhood));

        internal static bool TooClose(float dx, float dz, bool goteraPair, float goteraSpacing = GoteraSpacingMeters)
        {
            float spacing = goteraPair ? goteraSpacing : 18;
            return dx * dx + dz * dz < spacing * spacing;
        }

        internal static bool OccupiesSpawnPoint(float dx, float dy, float dz, bool goteraPair)
        {
            float spacing = goteraPair ? 4.5f : 3f;
            return System.Math.Abs(dy) < 3.5f && dx * dx + dz * dz < spacing * spacing;
        }
    }
}
