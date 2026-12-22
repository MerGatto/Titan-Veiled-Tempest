using System.Xml.Linq;
using TitanVT.Sea.Simulation;
using TitanVT.Shared;
using TitanVT.Tests.Shared;
using TitanVT.Tools.VanillaPackage;
using Xunit;

namespace TitanVT.Tests.GameData;

/// The plugin-free package (Tools/VanillaPackage): complete on its own, and nothing in it collides
/// with the main mod, since both can be installed at once.
public class VanillaPackageTests : IClassFixture<VanillaPackageTests.Package>
{
  public sealed class Package : IDisposable
  {
    readonly TestData.TempDir _dir = new();
    public string Root => _dir.File("package");
    public Package() => Packager.Build(Repository.Root, Root);
    public void Dispose() => _dir.Dispose();
  }

  readonly string _root;
  string GameData => Path.Combine(_root, "GameData");
  string World => Path.Combine(GameData, "Worlds", Packager.WorldId);
  XDocument WorldXml => XDocument.Load(Path.Combine(World, Packager.WorldId + ".xml"));

  public VanillaPackageTests(Package package) => _root = package.Root;

  static List<string> Files(string dir) =>
    Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
      .Select(f => Path.GetRelativePath(dir, f)).ToList();

  static List<XDocument> Xml(string dir) =>
    Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories)
      .Select(f => XDocument.Load(f)).ToList();

  static HashSet<string> Keys(string gameData) =>
    XDocument.Load(Path.Combine(gameData, "Language", "english.xml")).Descendants("Key")
      .Select(k => k.Value.Trim()).ToHashSet();

  [Fact]
  public void NeedsNoPlugin()
  {
    var files = Files(_root);
    Assert.DoesNotContain(files, f => Path.GetExtension(f) is ".dll" or ".pdb" or ".info");
    Assert.DoesNotContain(files, f => Path.GetFileName(f) is "Bepinex" or SeaFileFormat.FileName);
    var about = XDocument.Load(Path.Combine(_root, "About", "About.xml")).Root;
    Assert.Equal(Packager.ModId, (string)about.Element("ModID"));
    Assert.DoesNotContain(about.Descendants("Tag"), t => t.Value == "StationeersLaunchPad");
    var main = XDocument.Load(Path.Combine(Repository.Root, "About", "About.xml")).Root;
    foreach (string id in new[] { "ModID", "Name", "WorkshopHandle" })
      Assert.NotEqual((string)main.Element(id), (string)about.Element(id));
    foreach (string image in new[] { "Preview.png", "thumb.png" })
      Assert.NotEqual(File.ReadAllBytes(Path.Combine(Repository.Root, "About", image)),
        File.ReadAllBytes(Path.Combine(_root, "About", image)));
  }

  /// IDs both mods use must be the game's. The mod's own all name Titan (only the moon itself is
  /// plain "Titan"), and so must everything it defines at the top level of a file.
  [Fact]
  public void SharesNoIdsWithTheMainMod()
  {
    static HashSet<string> Ids(IEnumerable<XElement> elements) => elements
      .Attributes("Id").Select(a => a.Value).ToHashSet();
    var main = Xml(Repository.GameData());
    var package = Xml(GameData);
    var shared = Ids(main.SelectMany(d => d.Descendants()));
    shared.IntersectWith(Ids(package.SelectMany(d => d.Descendants())));
    Assert.Contains("Titan", shared);
    Assert.DoesNotContain(shared, id => id.Contains("Titan") && id != "Titan");

    var defined = Ids(main.SelectMany(d => d.Root.Elements()));
    Assert.NotEmpty(defined);
    defined.IntersectWith(Ids(package.SelectMany(d => d.Root.Elements())));
    Assert.Empty(defined);
  }

  [Fact]
  public void SharesNoTextKeysWithTheMainMod()
  {
    var keys = Keys(GameData);
    Assert.Equal(Keys(Repository.GameData()).Count, keys.Count);
    Assert.Empty(keys.Intersect(Keys(Repository.GameData())));
    var used = Xml(GameData).SelectMany(d => d.Descendants().Attributes("Key"))
      .Select(a => a.Value).Where(k => k.Contains(TitanWorld.Id)).Distinct().ToList();
    Assert.NotEmpty(used);
    Assert.Empty(used.Except(keys));
  }

  /// The game looks a path up in every mod and takes the first match. (It reads the XML files of
  /// each mod by folder, so those may share a name.)
  [Fact]
  public void SharesNoFilePathsWithTheMainMod()
  {
    static IEnumerable<string> Assets(string dir) =>
      Files(dir).Where(f => Path.GetExtension(f) is not (".xml" or ".remove"));
    Assert.Empty(Assets(GameData).Intersect(Assets(Repository.GameData())));

    var paths = WorldXml.Descendants().Attributes("Path").Select(a => a.Value)
      .Where(p => p.StartsWith("GameData/")).Distinct().ToList();
    Assert.NotEmpty(paths);
    Assert.Empty(paths.Where(p => !Path.Exists(Path.Combine(_root, p))));
    Assert.Empty(paths.Where(p => Path.Exists(Path.Combine(Repository.Root, p))));
  }

  [Fact]
  public void HasTheMainModsTerrain()
  {
    string main = Repository.World("Terrain"), copy = Path.Combine(World, "Terrain");
    Assert.Equal(Files(main).Order(), Files(copy).Order());
    foreach (string file in Files(main))
      Assert.True(File.ReadAllBytes(Path.Combine(main, file))
        .AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(copy, file))), file);
  }

  /// Every event of weather.xml can happen (the main mod's plugin starts the dust storm, here it
  /// has to be in the list), with the values the game reads without a null check. Entries are
  /// picked evenly, so the repeated tempest is the common event. Strong Winds only announce the
  /// main mod's dust storm, so there are none here.
  [Fact]
  public void TempestsAreMoreCommonThanDustStorms()
  {
    var events = XDocument.Load(Path.Combine(GameData, "weather.xml"))
      .Descendants("WeatherEvent").ToList();
    var listed = WorldXml.Descendants("WeatherEvent").Select(e => (string)e.Attribute("Id"))
      .CountBy(id => id).ToDictionary();
    Assert.Equal(events.Select(e => (string)e.Attribute("Id")).Order(), listed.Keys.Order());
    Assert.Equal(2, listed.Count);
    Assert.True(listed[Packager.WorldId + "MethaneTempest"]
      > listed[Packager.WorldId + "DustStorm"]);
    foreach (var tag in new[] { "DamageMultiplier", "MovementSpeedMultiplier" })
      Assert.All(events, e => Assert.NotNull(e.Element(tag)?.Attribute("Value")));
  }

  [Fact]
  public void TextOverridesApply()
  {
    string Text(string key) =>
      XDocument.Load(Path.Combine(GameData, "Language", "english.xml")).Descendants("Record")
        .Single(r => r.Element("Key").Value.Trim() == key).Element("Value").Value;
    Assert.Equal("Titan: Veiled Tempest (Vanilla)", Text("NewWorldArea" + Packager.WorldId));
    Assert.Contains("dried up", Text("NewWorldDescription" + Packager.WorldId));
  }

  [Fact]
  public void OnlyReplacesItsOwnFolder()
  {
    using var dir = new TestData.TempDir();
    File.WriteAllText(dir.File("save.txt"), "keep me");
    Assert.Throws<InvalidOperationException>(() => Packager.Build(Repository.Root, dir.Path));
    Assert.True(File.Exists(dir.File("save.txt")));
  }
}
