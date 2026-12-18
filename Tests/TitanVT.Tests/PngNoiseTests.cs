using TerrainGen;
using Xunit;

namespace TitanVT.Tests;

public class PngTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    public void WriteThenReadKeepsThePixels(int channels, bool sixteenBit)
    {
        var img = new Image(37, 21, channels);
        var rng = new Random(3);
        for (int i = 0; i < img.Data.Length; i++) img.Data[i] = (float)rng.NextDouble();

        using var dir = new TestData.TempDir();
        string path = dir.File("t.png");
        Png.Write(path, img, sixteenBit);
        var back = Png.Read(path);

        Assert.Equal(img.Width, back.Width);
        Assert.Equal(img.Height, back.Height);
        Assert.Equal(channels, back.Channels);
        float step = sixteenBit ? 1f / 65535 : 1f / 255;
        for (int i = 0; i < img.Data.Length; i++) Assert.True(MathF.Abs(img.Data[i] - back.Data[i]) <= step, $"sample {i}: {img.Data[i]} read back as {back.Data[i]}");
    }
}

/// The generator's noise. Its values decide the whole map: if one of these changes, the terrain changes,
/// and the shipped GameData must be regenerated (TerrainGen generate) along with updating these values.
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
