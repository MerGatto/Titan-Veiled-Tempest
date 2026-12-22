using TitanVT.Tools.TerrainGen.Terrain;
using Xunit;

namespace TitanVT.Tests.TerrainGen;

/// Water.Fill on a synthetic basin: a 10 m floor inside a 30 m rim with a notch down to 20 m on the
/// east side, open flat ground at 0 m outside.
public class WaterFillTests : IClassFixture<WaterFillTests.Basin>
{
    public sealed class Basin
    {
        public readonly float[,] Height = TestData.Terrain(Ground);

        static float Ground(float x, float z)
        {
            float r = MathF.Sqrt(x * x + z * z);
            float h = r < 200
                ? 10
                : r < 300
                    ? 10 + (r - 200) / 100 * 20
                    : r < 340 ? 30 : r < 400 ? 30 * (400 - r) / 60 : 0;
            if (x > 150 && MathF.Abs(z) < 40) h = MathF.Min(h, 20);   // the notch
            // a mound inside, flat-topped at 15 m
            if ((x - 100) * (x - 100) + z * z < 30 * 30) h = 15;
            return h;
        }
    }

    readonly Basin _b;
    readonly List<string> _log = new();
    public WaterFillTests(Basin basin) => _b = basin;

    float[,] Fill(Water.Body body) =>
        Fill(new[] { body }, Array.Empty<Water.RiverPoint>(), Array.Empty<(float, float)>());

    float[,] Fill(Water.Body[] bodies, Water.RiverPoint[] rivers,
        (float x, float z)[] riversStayDry) =>
        Water.Fill(_b.Height, bodies, rivers, riversStayDry, _log.Add);

    static float LevelAt(float[,] level, float wx, float wz) =>
        level[(int)((wx + 2048) / 8), (int)((wz + 2048) / 8)];

    [Fact]
    public void FillsToTheLowestSill()
    {
        var level = Fill(new Water.Body("lake", 0, 0, Array.Empty<(float, float)>()));
        Assert.Equal(20f, LevelAt(level, 0, 0));
        Assert.Equal(20f, LevelAt(level, -160, 0));
        Assert.True(float.IsNaN(LevelAt(level, 600, 0)),
            "the liquid must not spill out through the notch");
        Assert.True(float.IsNaN(LevelAt(level, 0, 600)));
        Assert.Contains(_log, l => l.Contains("lake spills off the map at 21 m"));
    }

    [Fact]
    public void StopsBelowAPointThatMustStayDry()
    {
        var level = Fill(new Water.Body("lake", 0, 0, new[] { (100f, 0f) }));
        Assert.Equal(15f, LevelAt(level, 0, 0));
        // The mound's own vertex may carry an edge level, but under its ground: never drawn over
        // it.
        Assert.True(Water.SurfaceAt(level, 100, 0) < 15f);
    }

    [Fact]
    public void MaxLevelCapsTheBody()
    {
        var level = Fill(new Water.Body("lake", 0, 0, Array.Empty<(float, float)>(), MaxLevel: 13));
        Assert.Equal(13f, LevelAt(level, 0, 0));
    }

    [Fact]
    public void LeavesAShallowBodyDry()
    {
        var level = Fill(new Water.Body("lake", 0, 0, Array.Empty<(float, float)>(), MinDepth: 50));
        foreach (float l in level) Assert.True(float.IsNaN(l));
        Assert.Contains(_log, l => l.Contains("left dry"));
    }

    /// The game draws only triangles with a level at all three corners, so the outermost vertices
    /// with a level are the edge of the drawn surface: they must lie under the ground there.
    [Fact]
    public void EdgeOfTheSurfaceIsUnderTheGround()
    {
        var level = Fill(new Water.Body("lake", 0, 0, Array.Empty<(float, float)>()));
        int edges = 0;
        for (int i = 1; i < 511; i++)
            for (int j = 1; j < 511; j++)
            {
                if (float.IsNaN(level[j, i])) continue;
                bool edge = false;
                for (int di = -1; di <= 1; di++)
                    for (int dj = -1; dj <= 1; dj++)
                        edge |= float.IsNaN(level[j + dj, i + di]);
                if (!edge) continue;
                edges++;
                Assert.True(level[j, i] < _b.Height[j * 8, i * 8],
                    $"edge vertex ({j}, {i}) at {level[j, i]} m " +
                    $"over ground {_b.Height[j * 8, i * 8]} m");
            }
        Assert.True(edges > 100);
    }

    [Fact]
    public void RiversTakeTheirLevelWhereTheGroundIsUnderIt()
    {
        // A river along z = 600 over open flat ground at 0 m: no ground under a level of -2, so it
        // stays dry; a river at level 5 covers it, except within 60 m of the stay-dry point.
        var points = Enumerable.Range(0, 200)
            .Select(k => new Water.RiverPoint(-600 + k * 4, 600, 5, 6)).ToArray();
        var low = points.Select(p => p with { Level = -2 }).ToArray();

        Assert.All(Fill(Array.Empty<Water.Body>(), low,
            Array.Empty<(float, float)>()).Cast<float>(), l => Assert.True(float.IsNaN(l)));

        var level = Fill(Array.Empty<Water.Body>(), points, new[] { (-200f, 600f) });
        Assert.Equal(5f, LevelAt(level, 0, 600));
        Assert.True(float.IsNaN(LevelAt(level, -200, 600)), "river near a stay-dry point");
        Assert.True(float.IsNaN(LevelAt(level, 0, 680)), "beyond the river's width");
    }
}
