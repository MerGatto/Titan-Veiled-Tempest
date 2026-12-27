using System.Xml.Linq;
using TitanVT.Shared;
using TitanVT.Tests.Shared;
using TitanVT.Tools.TerrainGen.Imaging;
using Xunit;

namespace TitanVT.Tests.GameData;

/// GameData's XML: well formed, and its cross references resolve (language keys, regions, textures,
/// minables, start conditions).
public class GameDataTests
{
  static XDocument Load(params string[] parts) => XDocument.Load(Repository.GameData(parts));

  static XDocument WorldXml => XDocument.Load(Repository.WorldXml);

  public static IEnumerable<object[]> XmlFiles() =>
    Directory.GetFiles(Repository.GameData(), "*.xml", SearchOption.AllDirectories)
      .Concat(Directory.GetFiles(Path.Combine(Repository.Root, "About"), "*.xml",
        SearchOption.AllDirectories))
      .Select(f => new object[] { Path.GetRelativePath(Repository.Root, f) });

  [Theory]
  [MemberData(nameof(XmlFiles))]
  public void XmlIsWellFormed(string file)
  {
    XDocument.Load(Path.Combine(Repository.Root, file));
  }

  /// The mod's own text keys (those naming TitanVT) are all in the language file; the rest are
  /// the game's.
  [Fact]
  public void LanguageKeysExist()
  {
    var keys = Load("Language", "english.xml").Descendants("Key")
      .Select(k => k.Value.Trim()).ToHashSet();
    var used = new[] { WorldXml, Load("startconditions.xml") }
      .SelectMany(d => d.Descendants().Attributes("Key"))
      .Select(a => a.Value)
      .Where(k => k.Contains(TitanWorld.Id))
      .Distinct()
      .ToList();
    Assert.NotEmpty(used);
    Assert.Empty(used.Where(k => !keys.Contains(k)));
  }

  /// The game replaces the Mie colours by its own pale ramp when their alpha keys are missing, and
  /// makes the haze over the ground white when it has no colour. Both turned the horizon white.
  /// Haze nearer than the normal distances (default 1000) fades to grey, terrain and all.
  [Fact]
  public void HazeColoursAreSet()
  {
    var haze = WorldXml.Descendants("AtmosphericScatteringData").Single();
    foreach (string ramp in new[] { "Rayleigh", "Mie" })
    {
      Assert.NotEmpty(haze.Elements(ramp + "ColorRampColorKey").Elements());
      Assert.NotEmpty(haze.Elements(ramp + "ColorRampAlphaKey").Elements());
    }
    Assert.NotNull(haze.Element("HeightRayleighColor"));
    Assert.InRange((double)haze.Element("WorldNormalDistance")!, 0.1, 50);
    Assert.InRange((double)haze.Element("HeightNormalDistance")!, 0.1, 50);
  }

  /// The mod's own files (GameData/...); other paths are the game's
  /// (Textures/saturn_diffuse.png).
  [Fact]
  public void GameDataPathsExist()
  {
    var paths = WorldXml.Descendants().Attributes("Path").Select(a => a.Value)
      .Where(p => p.StartsWith("GameData/")).Distinct().ToList();
    Assert.NotEmpty(paths);
    Assert.Empty(paths.Where(p => !File.Exists(Path.Combine(Repository.Root, p))
      && !Directory.Exists(Path.Combine(Repository.Root, p))));
  }

  /// The game reads these without a null check, even when they are 0: a missing DamageMultiplier
  /// breaks the Lander's tooltip, and a missing MovementSpeedMultiplier breaks walking in the
  /// event (and a suit takes it as 0, so you cannot move at all).
  [Fact]
  public void WeatherEventsSetDamageAndMovement()
  {
    var events = Load("weather.xml").Descendants("WeatherEvent").ToList();
    Assert.NotEmpty(events);
    foreach (var tag in new[] { "DamageMultiplier", "MovementSpeedMultiplier" })
      Assert.Empty(events.Where(e => e.Element(tag)?.Attribute("Value") == null)
        .Select(e => (string)e.Attribute("Id")));
  }

  [Fact]
  public void ReferencedRegionsAreDefined()
  {
    var world = WorldXml;
    var defined = world.Descendants("RegionSet").Elements("Region")
      .Select(r => (string)r.Attribute("Id")).ToHashSet();
    var used = world.Descendants("Region").Where(r => r.Parent?.Name != "RegionSet")
      .Select(r => (string)r.Attribute("Id")).Distinct().ToList();
    Assert.NotEmpty(used);
    Assert.Empty(used.Where(id => !defined.Contains(id)));
  }

  /// Each region of a region set has a colour of its own, and its texture paints it somewhere.
  [Fact]
  public void RegionsArePaintedInTheirTextures()
  {
    var missing = new List<string>();
    foreach (var set in WorldXml.Descendants("RegionSet")
      .Where(s => s.Element("Texture") != null))
    {
      var regions = set.Elements("Region").Select(r => ((string)r.Attribute("Id"),
        ((int)r.Attribute("R"), (int)r.Attribute("G"), (int)r.Attribute("B")))).ToList();
      Assert.Equal(regions.Count, regions.Select(r => r.Item2).Distinct().Count());

      string texture = Path.Combine(Repository.Root,
        (string)set.Element("Texture").Attribute("Path"));
      TestData.RequireLfs(texture);
      var img = Png.Read(texture);
      var colours = new HashSet<(int, int, int)>();
      for (int y = 0; y < img.Height; y++)
        for (int x = 0; x < img.Width; x++)
          colours.Add((B(img[x, y, 0]), B(img[x, y, 1]), B(img[x, y, 2])));
      missing.AddRange(regions.Where(r => !colours.Contains(r.Item2))
        .Select(r => $"{set.Attribute("Id")}/{r.Item1}"));
    }
    Assert.Empty(missing);
  }

  static int B(float v) => (int)MathF.Round(v * 255);

  /// The world's Minables entries carry the OreDensity; their veins come from mineables.xml with
  /// the same id.
  [Fact]
  public void WorldMinablesHaveVeins()
  {
    var veins = Load("mineables.xml").Descendants("Minables")
      .Where(m => m.Elements("OreVein").Any())
      .Select(m => (string)m.Attribute("Id")).ToHashSet();
    var world = WorldXml.Descendants("Minables")
      .Select(m => (string)m.Attribute("Id")).ToList();
    Assert.NotEmpty(world);
    Assert.Empty(world.Where(id => !veins.Contains(id)));
  }

  [Fact]
  public void WorldStartConditionsAreDefined()
  {
    var defined = Load("startconditions.xml").Descendants("StartCondition")
      .Select(s => (string)s.Attribute("Id")).ToHashSet();
    var own = WorldXml.Descendants("StartCondition").Select(s => (string)s.Attribute("Id"))
      .Where(id => id.StartsWith(TitanWorld.Id)).ToList();
    Assert.NotEmpty(own);
    Assert.Empty(own.Where(id => !defined.Contains(id)));
  }

  /// The round robin start sends players to every start of the world, and only to those: the game
  /// looks each one up without a null check.
  [Fact]
  public void RoundRobinCoversEveryStart()
  {
    static List<string> Ids(IEnumerable<XElement> starts) =>
      starts.Select(s => (string)s.Attribute("Id")).Order().ToList();
    var world = WorldXml.Descendants("World").Single();
    Assert.Equal(Ids(world.Elements("StartLocation")),
      Ids(world.Elements("RandomStartLocation").Single().Elements("StartLocation")));
  }

  /// The Community starts bring what Default and Brutal do, but to every new player, so nobody
  /// is without supplies at a start of their own.
  [Theory]
  [InlineData("Default")]
  [InlineData("Brutal")]
  public void CommunityStartsSupplyEveryPlayer(string start)
  {
    List<string> Spawns(string id) => Load("startconditions.xml").Descendants("StartCondition")
      .Single(s => (string)s.Attribute("Id") == TitanWorld.Id + id).Elements("Spawn")
      .Select(s => $"{s.Attribute("Id").Value} {s.Attribute("Event").Value}").ToList();
    Assert.Equal(Spawns(start).Select(s => s.Replace("NewWorld", "NewPlayer")),
      Spawns(start + "Community"));
    Assert.Contains(WorldXml.Descendants("StartCondition"),
      s => (string)s.Attribute("Id") == TitanWorld.Id + start + "Community");
  }

  [Fact]
  public void TitanIsHomeOnTheRocketMap()
  {
    var id = (string)WorldXml.Descendants("SpaceMap").Single().Attribute("Id");
    var map = Load("rocketlocations.xml").Root.Elements("SpaceMap")
      .Single(m => (string)m.Attribute("Id") == id);
    var entry = map.Element("Entry");
    Assert.Equal("Titan Orbit", (string)entry.Element("Name").Attribute("Value"));
    Assert.True((bool)entry.Attribute("IsCharted"));
    Assert.True((bool)map.Element("LowOrbitHub").Attribute("IsCharted"));
    Assert.NotNull(entry.Element("SurfaceScan"));
    Assert.Equal("DeliveryPayload", (string)entry.Element("Deploy").Attribute("Type"));
    Assert.Contains(map.Elements("Node"), n => (string)n.Element("Name")
      .Attribute("Value") == "Mimas");
    Assert.DoesNotContain(map.Descendants("Name"),
      n => (string)n.Attribute("Value") == "Titian");
  }
}
