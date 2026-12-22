using TitanVT.Sea.Simulation;
using TitanVT.Tools.TerrainGen.Terrain;
using Xunit;

namespace TitanVT.Tests.Sea;

/// Tools/TerrainGen writes the sea data (Water.Save) and the mod reads it (SeaGrid): both sides
/// must agree on the file and on the surface, or what the mod treats as liquid is not what is
/// drawn.
public class SeaFileContractTests : IClassFixture<SeaFileContractTests.Saved>
{
    const int Grid = 512, Cell = 8;

    /// A wavy terrain and a few lakes of varying level with dry gaps, saved once for all tests
    /// here.
    public sealed class Saved : IDisposable
    {
        readonly TestData.TempDir _dir = new();
        public readonly float[,] Height, Level;
        public readonly SeaGrid Sea;

        public Saved()
        {
            Height = TestData.Terrain((x, z) => 20
                + 5 * MathF.Sin(x / 37f) * MathF.Cos(z / 23f) + 0.001f * x);
            Level = new float[Grid, Grid];
            for (int i = 0; i < Grid; i++)
                for (int j = 0; j < Grid; j++)
                {
                    float wx = j * Cell - 2048, wz = i * Cell - 2048;
                    bool wet = MathF.Sin(wx / 300f) + MathF.Cos(wz / 210f) > 0.6f;
                    Level[j, i] = wet
                        ? 18 + 3 * MathF.Sin(wx / 50f) + 2 * MathF.Cos(wz / 70f)
                        : float.NaN;
                }
            string path = _dir.File("sea.bin");
            Water.Save(Level, Height, path);
            Sea = TestData.ReadSea(path);
        }

        public void Dispose() => _dir.Dispose();
    }

    readonly Saved _s;
    public SeaFileContractTests(Saved saved) => _s = saved;

    [Fact]
    public void HeaderDescribesTheMap()
    {
        Assert.Equal(Grid, _s.Sea.Size);
        Assert.Equal(-2048f, _s.Sea.OriginX);
        Assert.Equal(-2048f, _s.Sea.OriginZ);
        Assert.Equal((float)Cell, _s.Sea.Cell);
        Assert.Equal(Water.Columns, _s.Sea.Columns);
    }

    [Fact]
    public void VertexLevelsSurviveTheFile()
    {
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
            {
                float expected = _s.Level[j, i], actual = _s.Sea.Vertex(j, i);
                if (float.IsNaN(expected))
                    Assert.True(float.IsNaN(actual), $"vertex ({j}, {i}) should be dry");
                else Assert.Equal(expected, actual);
            }
    }

    /// Water.SurfaceAt is what the generator checks the drawn surface with (dry there reads as
    /// MinHeight).
    [Fact]
    public void ModSurfaceMatchesTheGenerators()
    {
        var rng = new Random(7);
        int wet = 0;
        for (int n = 0; n < 200_000; n++)
        {
            float x = -2048 + (float)rng.NextDouble() * (Grid - 1) * Cell,
                z = -2048 + (float)rng.NextDouble() * (Grid - 1) * Cell;
            float mod = _s.Sea.At(x, z), generator = Water.SurfaceAt(_s.Level, x, z);
            if (float.IsNaN(mod)) Assert.Equal(Water.MinHeight, generator);
            else { wet++; Assert.Equal(generator, mod, 3); }
        }
        Assert.True(wet > 10_000, $"too few wet samples ({wet}) to mean anything");
    }

    /// One ground block for every cell with a level at a corner, and none elsewhere.
    [Fact]
    public void GroundBlocksCoverTheCellsWithLiquid()
    {
        int expected = 0;
        for (int i = 0; i < Grid - 1; i++)
            for (int j = 0; j < Grid - 1; j++)
            {
                bool any = !float.IsNaN(_s.Level[j, i]) || !float.IsNaN(_s.Level[j + 1, i])
                    || !float.IsNaN(_s.Level[j, i + 1]) || !float.IsNaN(_s.Level[j + 1, i + 1]);
                if (any) expected++;
                Assert.Equal(any, _s.Sea.HasGround(i * (Grid - 1) + j));
            }
        Assert.Equal(expected, _s.Sea.GroundBlocks);
    }

    /// The ground of a point's 2 m column is the lowest whole-metre sample of that column, edges
    /// included, rounded down to the centimetre.
    [Fact]
    public void GroundIsTheLowestSampleOfTheColumn()
    {
        var rng = new Random(11);
        int checkedPoints = 0;
        for (int n = 0; n < 200_000; n++)
        {
            float x = -2048 + (float)rng.NextDouble() * (Grid - 1) * Cell,
                z = -2048 + (float)rng.NextDouble() * (Grid - 1) * Cell;
            float ground = _s.Sea.Ground(x, z);
            if (float.IsNegativeInfinity(ground)) continue;
            int x0 = (int)MathF.Floor((x + 2048) / 2) * 2,
                z0 = (int)MathF.Floor((z + 2048) / 2) * 2;
            float min = float.MaxValue;
            for (int dx = 0; dx <= 2; dx++)
                for (int dz = 0; dz <= 2; dz++)
                    min = MathF.Min(min, _s.Height[Math.Min(x0 + dx, TestData.N - 1),
                        Math.Min(z0 + dz, TestData.N - 1)]);
            Assert.InRange(ground, min - 0.0101f, min + 0.0001f);
            checkedPoints++;
        }
        Assert.True(checkedPoints > 10_000, $"too few points with ground ({checkedPoints})");
    }
}
