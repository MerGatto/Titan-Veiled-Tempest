using TitanVT.Tools.TerrainGen.Imaging;
using Xunit;

namespace TitanVT.Tests.TerrainGen;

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
        for (int i = 0; i < img.Data.Length; i++)
            Assert.True(MathF.Abs(img.Data[i] - back.Data[i]) <= step,
                $"sample {i}: {img.Data[i]} read back as {back.Data[i]}");
    }
}
