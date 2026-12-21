using Xunit;

namespace TitanVT.Tests;

/// The mod's sea geometry (SeaGrid.cs) on small hand-made files.
public class SeaGridTests
{
    /// Writes a sea data file the way Water.Save lays it out, independently of it.
    static MemoryStream File(int size, float originX, float originZ, float cell, float[] levels,
        IEnumerable<(int index, float[] ground)> blocks = null, string magic = "TVSEA", byte version = 2)
    {
        var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write(System.Text.Encoding.ASCII.GetBytes(magic));
            w.Write(version);
            w.Write(size);
            w.Write(originX);
            w.Write(originZ);
            w.Write(cell);
            foreach (float l in levels) w.Write(l);
            var list = (blocks ?? Array.Empty<(int, float[])>()).ToList();
            w.Write(list.Count);
            foreach (var (index, ground) in list)
            {
                w.Write(index);
                foreach (float g in ground) w.Write((ushort)Math.Round(g * 100));
            }
        }
        ms.Position = 0;
        return ms;
    }

    /// 3 x 3 vertices, 8 m apart from (100, 200). Cell (0, 0) corners: a = 10, b (x+1) = 12, c (z+1) = 14,
    /// d (x+1, z+1) = 20, not planar, so the two triangles differ. Ground 4 x 4 columns, cell (0, 0) only.
    static SeaGrid Sample(float b = 12, float[] ground = null)
    {
        float[] levels =
        {
            10, b, 12,
            14, 20, 20,
            14, 20, 20,
        };
        ground ??= Enumerable.Range(0, 16).Select(i => i * 0.5f).ToArray(); // 0, 0.5 .. 7.5
        return SeaGrid.Read(File(3, 100, 200, 8, levels, new[] { (0, ground) }));
    }

    [Fact]
    public void ReadsHeader()
    {
        var sea = Sample();
        Assert.Equal(3, sea.Size);
        Assert.Equal(100f, sea.OriginX);
        Assert.Equal(200f, sea.OriginZ);
        Assert.Equal(8f, sea.Cell);
        Assert.Equal(4, sea.Columns);
        Assert.Equal(1, sea.GroundBlocks);
        Assert.Equal(20f, sea.Vertex(1, 1));
        Assert.Equal(12f, sea.Vertex(2, 0));
    }

    [Theory]
    [InlineData(100, 200, 10)]            // vertex a
    [InlineData(108, 208, 20)]            // vertex d
    [InlineData(106, 202, 13.5)]          // t 0.75, s 0.25: lower triangle a, b, d: 10 + 2t + 8s
    [InlineData(102, 206, 14.5)]          // t 0.25, s 0.75: upper triangle a, c, d: 10 + 6t + 4s
    [InlineData(104, 204, 15)]            // on the diagonal both give 10 + 10t
    [InlineData(116, 216, 20)]            // far corner of the grid is still inside
    public void InterpolatesAlongTheMeshTriangles(float x, float z, float expected)
    {
        Assert.Equal(expected, Sample().At(x, z), 4);
    }

    [Theory]
    [InlineData(99.9f, 204)]
    [InlineData(104, 199.9f)]
    [InlineData(116.1f, 204)]
    [InlineData(104, 216.1f)]
    public void OutsideTheGridIsDry(float x, float z)
    {
        Assert.True(float.IsNaN(Sample().At(x, z)));
    }

    [Fact]
    public void ATriangleWithADryCornerIsDry()
    {
        var sea = Sample(b: float.NaN);
        Assert.True(float.IsNaN(sea.At(106, 202)));   // lower triangle uses b
        Assert.Equal(14.5f, sea.At(102, 206), 4);     // upper triangle does not
    }

    [Theory]
    [InlineData(100.5f, 200.5f, 0f)]      // column (0, 0)
    [InlineData(103, 201, 0.5f)]          // column (1, 0)
    [InlineData(101, 203, 2f)]            // column (0, 1)
    [InlineData(107.9f, 207.9f, 7.5f)]    // column (3, 3)
    public void GroundIsTheColumnUnderThePoint(float x, float z, float expected)
    {
        Assert.Equal(expected, Sample().Ground(x, z), 2);
    }

    [Fact]
    public void GroundIsUnknownWithoutABlock()
    {
        var sea = Sample();
        Assert.Equal(float.NegativeInfinity, sea.Ground(110, 202));   // cell (1, 0) has no block
        Assert.Equal(float.NegativeInfinity, sea.Ground(90, 202));    // off the grid
        Assert.Equal(float.NegativeInfinity, sea.Ground(116, 216));   // the last vertex row has no cells
    }

    [Fact]
    public void BankAtOrAboveTheLevelIsNotWet()
    {
        // Every column of cell (0, 0) at 30 m: the level runs over it, but it is ground.
        var sea = Sample(ground: Enumerable.Repeat(30f, 16).ToArray());
        float level = sea.At(102, 202);
        Assert.False(float.IsNaN(level));
        Assert.True(float.IsNaN(sea.WetAt(102, 202)));
        Assert.Equal(0f, sea.Depth(102, 30, 202));          // standing on the bank
        Assert.Equal(0f, sea.CellFill(102, 31, 202));       // the air over it
        Assert.Equal(0f, sea.CellFill(102, level + 1, 202)); // dug out, but above the level
    }

    [Fact]
    public void BankDugOutBelowTheLevelFloods()
    {
        // A pit mined into the bank below the level is sea, like ground dug out under the seabed.
        var sea = Sample(ground: Enumerable.Repeat(30f, 16).ToArray());
        float level = sea.At(102, 202);
        Assert.Equal(3f, sea.Depth(102, level - 3, 202), 4);
        Assert.Equal(1f, sea.CellFill(102, level - 4, 202));
        Assert.Equal(0.5f, sea.CellFill(102, level, 202), 4);
    }

    [Fact]
    public void DepthIsBelowTheSurfaceOnly()
    {
        var sea = Sample();
        float level = sea.At(101, 201);
        Assert.Equal(3f, sea.Depth(101, level - 3, 201), 4);
        Assert.Equal(0f, sea.Depth(101, level + 1, 201));
        Assert.Equal(0f, sea.Depth(90, -100, 201));   // off the sea
    }

    [Theory]
    [InlineData(float.NaN, 0, 5, 0)]      // no sea
    [InlineData(10, 10, 11, 0)]           // ground at the level: bank, the cell on it is dry
    [InlineData(10, 12, 11, 0)]           // ground over the level: bank, the cell it cuts is dry
    [InlineData(10, 12, 5, 1)]            // dug out under the bank, below the level: floods
    [InlineData(10, 12, 9.5f, 0.75f)]     // dug out under the bank, the level cuts it
    [InlineData(10, 0, 5, 1)]             // deep under the surface
    [InlineData(10, 0, 9.5f, 0.75f)]      // surface cuts the cell: 8.5 .. 10 of 8.5 .. 10.5
    [InlineData(10, 0, 11, 0)]            // cell above the surface
    [InlineData(10, 9, 9, 0.5f)]          // ground cuts the cell: liquid from 9 to 10
    [InlineData(10, 9, 7, 1)]             // cell wholly below the ground (dug out): fills from its bottom
    [InlineData(10, float.NegativeInfinity, 9.5f, 0.75f)]   // ground not known
    public void FillUnder(float level, float ground, float centreY, float expected)
    {
        Assert.Equal(expected, SeaGrid.FillUnder(level, ground, centreY), 4);
    }

    [Theory]
    [InlineData(-1f, 0)]
    [InlineData(0f, 0)]
    [InlineData(0.001f, 1)]
    [InlineData(0.05f, 1)]
    [InlineData(0.15f, 2)]
    [InlineData(0.55f, 6)]
    [InlineData(0.995f, 10)]
    [InlineData(1f, 10)]
    [InlineData(2f, 10)]
    public void StepOfRoundsTheFillUp(float fill, int expected)
    {
        Assert.Equal(expected, SeaGrid.StepOf(fill, 10));
    }

    [Fact]
    public void RejectsWhatIsNotASeaFile()
    {
        var levels = new float[9];
        Assert.Throws<InvalidDataException>(() => SeaGrid.Read(File(3, 0, 0, 8, levels, magic: "TVSEB")));
        Assert.Throws<InvalidDataException>(() => SeaGrid.Read(File(3, 0, 0, 8, levels, version: 1)));
        Assert.Throws<InvalidDataException>(() => SeaGrid.Read(File(1, 0, 0, 8, new float[1])));
        Assert.Throws<InvalidDataException>(() => SeaGrid.Read(File(3, 0, 0, 0, levels)));
        Assert.Throws<InvalidDataException>(() => SeaGrid.Read(File(3, 0, 0, float.NaN, levels)));

        var truncated = File(3, 0, 0, 8, levels);
        truncated.SetLength(truncated.Length - 2);
        Assert.Throws<EndOfStreamException>(() => SeaGrid.Read(truncated));
    }
    [Fact]
    public void MaxLevelInTakesTheHighestVertexAPointCanUse()
    {
        var sea = Sample();
        // A spot inside cell (0, 0) uses its four corners: 10, 12, 14, 20.
        Assert.Equal(20f, sea.MaxLevelIn(101, 201, 102, 202));
        // Every point of the rectangle reads at most that.
        for (float x = 100; x <= 116; x += 0.5f)
            for (float z = 200; z <= 216; z += 0.5f)
                Assert.True(sea.At(x, z) <= sea.MaxLevelIn(x - 0.1f, z - 0.1f, x + 0.1f, z + 0.1f));
    }

    [Fact]
    public void MaxLevelInIsNaNOffTheSea()
    {
        var sea = Sample();
        Assert.True(float.IsNaN(sea.MaxLevelIn(0, 0, 50, 50)));         // wholly outside the grid
        Assert.True(float.IsNaN(sea.MaxLevelIn(130, 230, 140, 240)));   // past the far corner
        float[] dry = Enumerable.Repeat(float.NaN, 9).ToArray();
        dry[8] = 5;                                                     // only vertex (2, 2) is wet
        var corner = SeaGrid.Read(File(3, 0, 0, 8, dry));
        Assert.True(float.IsNaN(corner.MaxLevelIn(0, 0, 7, 7)));        // cell (0, 0) never touches it
        Assert.Equal(5f, corner.MaxLevelIn(9, 9, 10, 10));
    }
}
