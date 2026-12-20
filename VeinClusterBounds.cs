using HarmonyLib;
using JetBrains.Annotations;
using TerrainSystem;
using UnityEngine;

namespace TitanVT
{
    /// Ore is seeded in 32 m vein clusters around the player, from 96 m below to 96 m above
    /// (VoxelTerrain.ClusterSeeding), and each cluster is keyed by its octree position clamped into the world.
    /// Near the bottom of the world the clusters below y = 0 therefore share the key of the real cluster at
    /// y 0-31. The first one seeded (the one 96 m down) takes the key, gets veins only out in the void, and the
    /// real cluster is never generated: ground whose surface lies under 32 m got no ore at all. Vanilla terrain
    /// never goes that low, but the floor of Kraken Mare does. The same goes for the world's sides.
    /// Clusters wholly outside the voxel world are skipped, so the key stays free for the real one.
    [HarmonyPatch(typeof(VeinCluster), nameof(VeinCluster.Generate))]
    [UsedImplicitly]
    public static class VeinCluster_Generate_Patch
    {
        public static bool Prefix(Vector3Int worldPosition) => VeinClusterBounds.InsideWorld(worldPosition);
    }

    public static class VeinClusterBounds
    {
        /// Whether a cluster's 32 m cube (worldPosition is its lower corner) lies at least partly inside the world.
        public static bool InsideWorld(Vector3Int worldPosition)
        {
            var o = worldPosition + VoxelConstants.OriginOffsetInt;
            int size = VoxelConstants.Size;
            return o.x > -32 && o.y > -32 && o.z > -32 && o.x < size && o.y < size && o.z < size;
        }
    }
}
