using TitanVT.Sea.Simulation;
using TitanVT.Tools.TerrainGen.Terrain;

namespace TitanVT.Tests;

/// Helpers for terrain fixtures and shipped world files.
static class TestData
{
    public const int N = Voxel.WorldSize, Half = N / 2;

    /// A height field (octree x, z; world x = x - 2048) from a function of world (x, z).
    public static float[,] Terrain(Func<float, float, float> height)
    {
        var h = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++) h[x, z] = height(x - Half, z - Half);
        });
        return h;
    }

    /// Shipped .png and .dat files are in Git LFS: without `git lfs pull` they are small pointer
    /// files.
    public static void RequireLfs(string path)
    {
        using var s = File.OpenRead(path);
        var head = new byte[24];
        int n = s.Read(head, 0, head.Length);
        if (System.Text.Encoding.ASCII.GetString(head, 0, n).StartsWith("version https://git-lfs"))
            throw new InvalidOperationException(
                $"{path} is a Git LFS pointer, not the file: run git lfs pull");
    }

    public static SeaGrid ReadSea(string path)
    {
        using var s = File.OpenRead(path);
        return SeaGrid.Read(s);
    }

    /// A fresh scratch directory under the system temp folder, deleted on dispose.
    public sealed class TempDir : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "TitanVT.Tests", Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public string File(string name) => System.IO.Path.Combine(Path, name);
        public void Dispose()
        {
            try { Directory.Delete(Path, true); } catch (IOException) { }
        }
    }
}
