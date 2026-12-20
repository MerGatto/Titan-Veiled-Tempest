using TerrainSystem;
using UnityEngine;
using Xunit;

namespace TitanVT.GameTests;

/// Vein clusters the game seeds below or beside the world share the clamped key of the real cluster at the
/// edge and would take its place (see VeinClusterBounds): they must be skipped, every real one kept.
public class VeinClusterBoundsTests
{
    public VeinClusterBoundsTests() => VoxelConstants.SetWorldSizeOffset(4096);

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(-2048, 0, -2048, true)]     // the world's corner cluster
    [InlineData(2016, 4064, 2016, true)]    // the far corner
    [InlineData(0, -32, 0, false)]          // under the floor: would take the y 0-31 cluster's key
    [InlineData(0, -96, 0, false)]
    [InlineData(-2080, 0, 0, false)]
    [InlineData(0, 0, 2048, false)]
    [InlineData(0, 4096, 0, false)]
    public void Skips_only_clusters_outside_the_world(int x, int y, int z, bool inside) =>
        Assert.Equal(inside, VeinClusterBounds.InsideWorld(new Vector3Int(x, y, z)));

    /// The key the game files a cluster under: every cluster kept has one of its own.
    [Fact]
    public void Kept_clusters_have_distinct_keys()
    {
        var keys = new System.Collections.Generic.HashSet<Vector3Int>();
        for (int x = -2048 - 96; x < 2048 + 96; x += 32)
            for (int y = -96; y < 4096 + 96; y += 32)
            {
                var p = new Vector3Int(x, y, 0);
                if (VeinClusterBounds.InsideWorld(p)) Assert.True(keys.Add(VoxelTerrain.WorldToOctreeSpaceClamped(p) / 32), $"{p} shares a key");
            }
    }
}
