using System.Xml.Linq;
using TitanVT.Sea.Simulation;
using TitanVT.Tests.Shared;
using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;
using Xunit;

namespace TitanVT.Tests.GameData;

/// The world as shipped in GameData: terrain chunks, sea data and the start locations, checked
/// against each other. These catch a regenerated terrain without a matching sea file (or the other
/// way round), a corrupt chunk, or a spawn that ended up under the liquid.
public class ShippedWorldTests : IClassFixture<ShippedWorldTests.World>
{
  public sealed class World
  {
    public readonly Voxel.DecodeStats Stats = new();
    public readonly float[,] Height;
    public readonly SeaGrid Sea;
    public readonly XDocument Xml;

    public World()
    {
      TestData.RequireLfs(Repository.World("Terrain", "Terrain0.dat"));
      Height = Voxel.Decode(Repository.World("Terrain"), Stats);
      Sea = TestData.ReadSea(Repository.World(SeaFileFormat.FileName));
      Xml = XDocument.Load(Repository.WorldXml);
    }

    /// Ground (m) at world (x, z), bilinear between the columns.
    public float GroundAt(float x, float z)
    {
      float u = Math.Clamp(x + TestData.Half, 0, TestData.N - 1.001f),
        v = Math.Clamp(z + TestData.Half, 0, TestData.N - 1.001f);
      int i = (int)u, j = (int)v;
      float t = u - i, s = v - j;
      return (Height[i, j] * (1 - t) + Height[i + 1, j] * t) * (1 - s)
        + (Height[i, j + 1] * (1 - t) + Height[i + 1, j + 1] * t) * s;
    }

    public IEnumerable<(string id, float x, float z)> StartLocations() =>
      Xml.Descendants("World").Elements("StartLocation").Select(s =>
      {
        var p = s.Element("Position");
        return ((string)s.Attribute("Id"), (float)p.Attribute("x"),
          (float)p.Attribute("y"));
      });
  }

  readonly World _w;
  public ShippedWorldTests(World world) => _w = world;

  [Fact]
  public void TerrainChunksAreAllThereAndIntact()
  {
    foreach (var (index, _, _) in Voxel.Chunks())
      Assert.True(File.Exists(Repository.World("Terrain", $"Terrain{index}.dat")),
        $"Terrain{index}.dat missing");
    Assert.Equal(0, _w.Stats.ChecksumMismatches);

    float min = float.MaxValue, max = float.MinValue;
    foreach (float h in _w.Height)
    {
      Assert.False(float.IsNaN(h), "a column without ground");
      min = MathF.Min(min, h);
      max = MathF.Max(max, h);
    }
    // The game never generates ore in the vein clusters at y 0-31 (their key is taken by
    // clusters under the world, see Generator.WorldLift): all ground stands a whole cluster
    // above that layer.
    Assert.True(min >= 40, $"lowest ground {min} m: no ore under 32 m");
    Assert.True(max < Voxel.ChunkSize, $"highest ground {max} m");
  }

  [Fact]
  public void SeaDataCoversTheMap()
  {
    var sea = _w.Sea;
    Assert.Equal(-TestData.Half, sea.OriginX);
    Assert.Equal(-TestData.Half, sea.OriginZ);
    Assert.Equal(TestData.N, (int)(sea.Size * sea.Cell));
    Assert.Equal(2f, sea.Cell / sea.Columns);

    int wet = 0;
    for (int z = 0; z < sea.Size; z++)
      for (int x = 0; x < sea.Size; x++)
      {
        float l = sea.Vertex(x, z);
        if (float.IsNaN(l)) continue;
        wet++;
        Assert.InRange(l, Water.MinHeight - 10, Water.MaxHeight);
      }
    Assert.True(wet > 1000, $"only {wet} wet vertices: the seas are gone");
    Assert.True(sea.GroundBlocks > 0);
  }

  /// The sea file stores the ground under the liquid; it must be the ground of the shipped
  /// terrain.
  [Fact]
  public void SeaGroundMatchesTheTerrain()
  {
    var sea = _w.Sea;
    int columns = 0;
    float worst = 0;
    string where = null;
    for (int cz = 0; cz < sea.Size - 1; cz++)
      for (int cx = 0; cx < sea.Size - 1; cx++)
      {
        if (!sea.HasGround(cz * (sea.Size - 1) + cx)) continue;
        for (int k = 0; k < sea.Columns * sea.Columns; k++)
        {
          // The 2 m column's samples: whole metres x0 .. x0 + 2, z0 .. z0 + 2 (clamped to
          // the map).
          int x0 = cx * (int)sea.Cell + k % sea.Columns * 2,
            z0 = cz * (int)sea.Cell + k / sea.Columns * 2;
          float min = float.MaxValue;
          for (int dz = 0; dz <= 2; dz++)
            for (int dx = 0; dx <= 2; dx++)
              min = MathF.Min(min, _w.Height[Math.Min(x0 + dx, TestData.N - 1),
                Math.Min(z0 + dz, TestData.N - 1)]);
          float stored = sea.Ground(x0 + 1 - TestData.Half, z0 + 1 - TestData.Half);
          float err = MathF.Abs(stored - min);
          if (err > worst)
          {
            worst = err;
            where = $"column at ({x0 - TestData.Half}, {z0 - TestData.Half}): " +
              $"sea file {stored} m, terrain {min} m";
          }
          columns++;
        }
      }
    Assert.True(columns > 0);
    // Centimetres in the file, and the chunks store heights to 4 m / 255.
    Assert.True(worst < 0.05f,
      $"sea data does not match the terrain (regenerate both): worst {where}");
  }

  [Fact]
  public void LiquidSitsOverItsGround()
  {
    // Where the mod says there is liquid, the terrain is under it (allowing for the column
    // minimum the sea file keeps, which can be lower than the ground at the exact point).
    var rng = new Random(5);
    int wet = 0;
    for (int n = 0; n < 300_000; n++)
    {
      float x = -2040 + (float)rng.NextDouble() * 4080,
        z = -2040 + (float)rng.NextDouble() * 4080;
      float level = _w.Sea.WetAt(x, z);
      if (float.IsNaN(level)) continue;
      wet++;
      Assert.True(_w.Sea.Ground(x, z) < level);
    }
    Assert.True(wet > 1000);
  }

  static readonly (int x, int z, int r)[] WinnipegLakes =
  {
    (-120, 280, 85), (-245, 360, 50), (-10, 375, 46), (-160, 150, 42), (30, 220, 36),
  };
  static readonly (int x, int z, int r)[] WinnipegDryPits =
  {
    (-290, 220, 34), (-60, 450, 30), (-140, 70, 28),
  };

  [Fact]
  public void TheSmallestWinnipegPitsAreDry()
  {
    foreach (var p in WinnipegDryPits)
      for (int x = -p.r; x <= p.r; x++)
        for (int z = -p.r; z <= p.r; z++)
          if (x * x + z * z <= p.r * p.r)
            Assert.True(float.IsNaN(_w.Sea.WetAt(p.x + x, p.z + z)),
              $"liquid at ({p.x + x}, {p.z + z})");
  }

  /// The rims between the Winnipeg pits are too thin to hide a step between two lake levels.
  [Fact]
  public void WinnipegLakesShareOneLevel()
  {
    float level = _w.Sea.WetAt(WinnipegLakes[0].x, WinnipegLakes[0].z);
    Assert.False(float.IsNaN(level), "the largest pit is dry");
    Assert.All(WinnipegLakes, p => Assert.Equal(level, _w.Sea.WetAt(p.x, p.z)));
  }

  /// A tunnel out of a lake that came out on ground under its level would spill without end.
  [Fact]
  public void WinnipegLakesLieUnderThePlainAroundThem()
  {
    float level = _w.Sea.WetAt(WinnipegLakes[0].x, WinnipegLakes[0].z);
    var lake = new HashSet<(int x, int z)>();
    var open = new Stack<(int x, int z)>(WinnipegLakes.Select(p => (p.x, p.z)));
    while (open.Count > 0)
    {
      var (x, z) = open.Pop();
      if (_w.Height[x + TestData.Half, z + TestData.Half] >= level || !lake.Add((x, z))) continue;
      Assert.True(lake.Count < 40_000, "the lakes run out over the plain");
      foreach (var q in new[] { (x + 1, z), (x - 1, z), (x, z + 1), (x, z - 1) }) open.Push(q);
    }
    foreach (var p in WinnipegLakes.Concat(WinnipegDryPits))
      for (int x = p.x - p.r - 60; x <= p.x + p.r + 60; x++)
        for (int z = p.z - p.r - 60; z <= p.z + p.r + 60; z++)
        {
          if (MathF.Sqrt((x - p.x) * (x - p.x) + (z - p.z) * (z - p.z)) > p.r + 60) continue;
          float ground = _w.Height[x + TestData.Half, z + TestData.Half];
          // Nooks a step from the shore are part of it.
          Assert.True(ground >= level || lake.Contains((x, z))
            || Enumerable.Range(0, 49).Any(k => lake.Contains((x + k % 7 - 3, z + k / 7 - 3))),
            $"ground at {ground:F1} m under the lakes' {level} m at ({x}, {z})");
        }
  }

  [Fact]
  public void NoSteepLiquidSurfaceShows()
  {
    var sea = _w.Sea;
    var level = new float[sea.Size, sea.Size];
    for (int z = 0; z < sea.Size; z++)
      for (int x = 0; x < sea.Size; x++) level[x, z] = sea.Vertex(x, z);
    var log = new List<string>();
    int steep = Water.Exposed(_w.Height, level, log.Add);
    Assert.True(steep == 0, string.Join("\n", log));
  }

  [Fact]
  public void StartLocationsAreOnDryGroundInsideThePlayArea()
  {
    var mission = Png.Read(Repository.World("Textures", "4KMissionArea.png"));
    var starts = _w.StartLocations().ToList();
    Assert.NotEmpty(starts);
    foreach (var (id, x, z) in starts)
    {
      // The spawn and the ground around it, out to a lander's footprint.
      for (float dx = -12; dx <= 12; dx += 3)
        for (float dz = -12; dz <= 12; dz += 3)
        {
          float level = _w.Sea.WetAt(x + dx, z + dz),
            ground = _w.GroundAt(x + dx, z + dz);
          Assert.True(float.IsNaN(level) || level <= ground,
            $"{id}: liquid at {level:F1} m over ground {ground:F1} m " +
            $"at ({x + dx}, {z + dz})");
        }

      // Region maps are north-up: top row is +z.
      int px = (int)((x + TestData.Half) / TestData.N * mission.Width);
      int py = (int)((1 - (z + TestData.Half) / TestData.N) * mission.Height);
      var rgb = (Byte(mission[px, py, 0]), Byte(mission[px, py, 1]),
        Byte(mission[px, py, 2]));
      Assert.True(rgb == (0, 255, 0),
        $"{id} at ({x}, {z}) is not in the valid play area (mission map {rgb})");
    }
  }

  static int Byte(float v) => (int)MathF.Round(v * 255);
}
