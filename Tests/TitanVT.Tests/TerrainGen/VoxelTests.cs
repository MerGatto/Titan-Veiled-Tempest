using TitanVT.Tools.TerrainGen.Terrain;
using Xunit;

namespace TitanVT.Tests.TerrainGen;

/// The terrain chunk format (Terrain{i}.dat) the generator writes for the game.
public class VoxelTests
{
    [Fact]
    public void ChunksTileTheGroundLayerOnce()
    {
        var chunks = Voxel.Chunks().ToList();
        Assert.Equal(16, chunks.Count);
        Assert.Equal(16, chunks.Select(c => c.index).Distinct().Count());
        var corners = chunks.Select(c => (c.x0, c.z0)).OrderBy(c => c).ToList();
        var expected = (from x in new[] { 0, 1024, 2048, 3072 }
            from z in new[] { 0, 1024, 2048, 3072 } select (x, z)).OrderBy(c => c).ToList();
        Assert.Equal(expected, corners);
        // The file names the game loads: c1 * 8 + c2 at y = 0.
        Assert.Equal(new[] { 0, 1, 4, 5, 8, 9, 12, 13, 32, 33, 36, 37, 40, 41, 44, 45 },
            chunks.Select(c => c.index).OrderBy(i => i));
    }

    [Fact]
    public void EncodeThenDecodeKeepsTheHeights()
    {
        var height = TestData.Terrain((x, z) => 40
            + 15 * MathF.Sin(x / 97f) * MathF.Cos(z / 61f) + x / 400f);
        var types = new byte[TestData.N, TestData.N];
        for (int x = 0; x < TestData.N; x++)
            for (int z = 0; z < TestData.N; z++)
                types[x, z] = x < TestData.Half ? Voxel.SurfaceType : Voxel.TypeCrust;

        using var dir = new TestData.TempDir();
        Voxel.Encode(height, types, dir.Path);
        Assert.Equal(16, Directory.GetFiles(dir.Path, "Terrain*.dat").Length);

        var stats = new Voxel.DecodeStats();
        var decoded = Voxel.Decode(dir.Path, stats);

        Assert.Equal(0, stats.ChecksumMismatches);
        float worst = 0;
        for (int x = 0; x < TestData.N; x++)
            for (int z = 0; z < TestData.N; z++)
            {
                Assert.False(float.IsNaN(decoded[x, z]), $"column ({x}, {z}) lost its ground");
                worst = MathF.Max(worst, MathF.Abs(decoded[x, z] - height[x, z]));
            }
        // One density step of the top voxel is 4 m / 255.
        Assert.True(worst < 0.02f, $"height error up to {worst} m");

        Assert.True(stats.LeafTypes[Voxel.SurfaceType] > 0);
        Assert.True(stats.LeafTypes[Voxel.TypeCrust] > 0);
        Assert.True(stats.LeafTypes[Voxel.FillType] > 0);
    }

    [Fact]
    public void EncodeReplacesOldChunks()
    {
        using var dir = new TestData.TempDir();
        File.WriteAllText(dir.File("Terrain99.dat"), "stale");
        Voxel.Encode(TestData.Terrain((x, z) => 20), null, dir.Path);
        Assert.False(File.Exists(dir.File("Terrain99.dat")));

        var stats = new Voxel.DecodeStats();
        var decoded = Voxel.Decode(dir.Path, stats);
        Assert.Equal(0, stats.ChecksumMismatches);
        Assert.InRange(decoded[100, 100], 19.98f, 20.02f);
        Assert.InRange(decoded[4000, 17], 19.98f, 20.02f);
    }
}
