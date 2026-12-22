using TitanVT.Tools.TerrainGen.Terrain;
using Xunit;

namespace TitanVT.Tests.TerrainGen;

/// The generator's noise. Its values decide the whole map: if one of these changes, the terrain
/// changes, and the shipped GameData must be regenerated (TerrainGen generate) along with updating
/// these values.
public class NoiseTests
{
    [Fact]
    public void SameSeedSameNoise()
    {
        var a = new Noise(1337);
        var b = new Noise(1337);
        var c = new Noise(1338);
        bool differs = false;
        for (int i = 0; i < 1000; i++)
        {
            float x = i * 0.37f - 50, y = i * 0.13f + 7;
            Assert.Equal(a.Fbm(x, y, 5), b.Fbm(x, y, 5));
            Assert.Equal(a.Worley(x, y), b.Worley(x, y));
            differs |= a.Perlin(x, y) != c.Perlin(x, y);
        }
        Assert.True(differs);
    }

    [Fact]
    public void StaysInRange()
    {
        var n = new Noise(1337);
        for (int i = 0; i < 20000; i++)
        {
            float x = (i % 200) * 0.173f - 17, y = (i / 200) * 0.191f + 3;
            Assert.InRange(n.Perlin(x, y), -1f, 1f);
            Assert.InRange(n.Ridged(x, y, 4), 0f, 1f);
            var (f1, f2, _) = n.Worley(x, y);
            Assert.True(f1 <= f2);
        }
    }

    [Theory]
    [InlineData(0.5f, 0.25f, 0.10766425f)]
    [InlineData(12.3f, -4.56f, 0.0539385565f)]
    [InlineData(-77.7f, 31.4f, -0.0352290384f)]
    public void PinnedValues(float x, float y, float expected)
    {
        var n = new Noise(1337);
        Assert.Equal(expected, n.Fbm(x, y, 6), 5);
    }

    [Fact]
    public void PinnedCells()
    {
        var (f1, f2, id) = new Noise(1337).Worley(3.7f, -8.2f);
        Assert.Equal(0.18400897f, f1, 5);
        Assert.Equal(0.44583952f, f2, 5);
        Assert.Equal(1610647599, id);
    }
}
