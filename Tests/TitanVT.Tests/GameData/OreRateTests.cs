using System.Xml.Linq;
using TitanVT.Tests.Shared;
using Xunit;

namespace TitanVT.Tests.GameData;

/// How often each ore is tried per vein cluster, as the game does it: 12 x OreDensity attempts,
/// each picking a vein of the set by Weight alone (MaxSize only bounds how far the picked vein
/// grows). So an ore's rate is OreDensity x (weight of its veins / sum of the set's weights). These
/// pin the multipliers documented in mineables.xml, so a change of weights without the matching
/// OreDensity fails here.
public class OreRateTests
{
  const double Tolerance = 0.01; // OreDensity is rounded to two decimals

  /// Europa's sets (vanilla Data/mineables.xml, Europa.xml).
  static readonly Dictionary<string, double> EuropaSurface = Rates(0.6, new()
  {
    ["Iron"] = 70,
    ["Ice"] = 20,
    ["Oxite"] = 60,
    ["Volatiles"] = 25,
    ["Copper"] = 40,
    ["Gold"] = 30,
    ["Coal"] = 60,
    ["Silicon"] = 40,
    ["Cobalt"] = 10,
    ["Silver"] = 10,
    ["Nitrice"] = 20,
    ["Nickel"] = 10,
    ["Lead"] = 10,
  });

  static readonly Dictionary<string, double> EuropaDeep = Rates(1.0, new()
  {
    ["Iron"] = 90,
    ["Uranium"] = 5,
    ["Ice"] = 20,
    ["Oxite"] = 60,
    ["Volatiles"] = 25,
    ["Copper"] = 40,
    ["Gold"] = 30,
    ["Coal"] = 60,
    ["Silicon"] = 40,
    ["Cobalt"] = 10,
    ["Silver"] = 10,
    ["Nitrice"] = 20,
    ["Nickel"] = 10,
    ["Lead"] = 10,
  });

  static Dictionary<string, double> Rates(double density, Dictionary<string, int> weights)
  {
    double sum = weights.Values.Sum();
    return weights.ToDictionary(kv => kv.Key, kv => density * kv.Value / sum);
  }

  /// Per-ore rate of a mod set: its veins from mineables.xml, its OreDensity from the world
  /// entry.
  static Dictionary<string, double> ModRates(string id)
  {
    var mineables = XDocument.Load(Repository.GameData("mineables.xml"));
    var world = XDocument.Load(Repository.WorldXml);
    var veins = mineables.Root!.Elements("OreVein")
      .ToDictionary(v => (string)v.Attribute("Id")!,
        v => ((string)v.Attribute("Type")!, (int)v.Attribute("Weight")!));

    var set = mineables.Root.Elements("Minables").Single(m => (string)m.Attribute("Id") == id);
    double density = (double)world.Descendants("Minables")
      .Single(m => (string)m.Attribute("Id") == id).Attribute("OreDensity")!;
    var weights = set.Elements("OreVein").Select(v => veins[(string)v.Attribute("Id")!])
      .GroupBy(v => v.Item1).ToDictionary(g => g.Key, g => g.Sum(v => v.Item2));
    return Rates(density, weights);
  }

  static void AssertMultipliers(Dictionary<string, double> rates,
    Dictionary<string, double> baseline, Dictionary<string, double> expected)
  {
    var wrong = new List<string>();
    foreach (var ore in baseline.Keys.Union(rates.Keys))
    {
      double want = expected.TryGetValue(ore, out var m) ? m : 1;
      double got = rates.GetValueOrDefault(ore) / baseline[ore];
      if (Math.Abs(got - want) > Tolerance * Math.Max(want, 1))
        wrong.Add($"{ore}: {got:0.000}x, want {want}x");
    }
    Assert.Empty(wrong);
  }

  [Fact]
  public void SurfaceMatchesEuropaMultipliers() =>
    AssertMultipliers(ModRates("TitanVTMinablesSurface"), EuropaSurface, new()
    {
      ["Iron"] = 1.4,
      ["Copper"] = 1.4,
      ["Gold"] = 1.4,
      ["Coal"] = 1.4,
      ["Silicon"] = 1.4,
      ["Cobalt"] = 1.4,
      ["Silver"] = 1.4,
      ["Nickel"] = 1.4,
      ["Lead"] = 1.4,
      ["Ice"] = 6.2,
      ["Volatiles"] = 1.6,
      ["Nitrice"] = 1.2,
      ["Oxite"] = 0,
    });

  [Fact]
  public void DeepMatchesEuropaMultipliers() =>
    AssertMultipliers(ModRates("TitanVTMinables"), EuropaDeep, new()
    {
      ["Iron"] = 1.6,
      ["Copper"] = 1.6,
      ["Gold"] = 1.6,
      ["Coal"] = 1.6,
      ["Silicon"] = 1.6,
      ["Cobalt"] = 1.6,
      ["Silver"] = 1.6,
      ["Nickel"] = 1.6,
      ["Lead"] = 1.6,
      ["Ice"] = 6.5,
      ["Volatiles"] = 1.6,
      ["Nitrice"] = 1.25,
      ["Oxite"] = 0,
      ["Uranium"] = 0,
    });

  /// Ore units per vein attempt: the mean number of voxels a vein grows to in solid rock (simulated
  /// from the game's Vein.Branch) times its mean drop.
  static readonly Dictionary<string, double> SurfaceIceUnits = new()
  {
    ["Ice"] = 30.0 * 7,
    ["Oxite"] = 35.1 * 7,
    ["Volatiles"] = 40.0 * 7,
    ["Nitrice"] = 30.0 * 7,
  };

  static readonly Dictionary<string, double> DeepIceUnits = new()
  {
    ["Ice"] = 39.8 * 7,
    ["Oxite"] = 36.4 * 7,
    ["Volatiles"] = 55.0 * 7,
    ["Nitrice"] = 59.9 * 7,
  };

  static double IceAmount(Dictionary<string, double> rates, Dictionary<string, double> units) =>
    units.Sum(kv => rates.GetValueOrDefault(kv.Key) * kv.Value);

  /// The ices as a group match the ores' multiplier, though their mix is Titan's own.
  [Fact]
  public void IcesTogetherMatchTheOres()
  {
    double surface = IceAmount(ModRates("TitanVTMinablesSurface"), SurfaceIceUnits)
      / IceAmount(EuropaSurface, SurfaceIceUnits);
    double deep = IceAmount(ModRates("TitanVTMinables"), DeepIceUnits)
      / IceAmount(EuropaDeep, DeepIceUnits);
    Assert.InRange(surface, 1.38, 1.42);
    Assert.InRange(deep, 1.58, 1.62);
  }

  /// Deposits against the planet-wide surface set; ores not listed keep its rate exactly.
  public static IEnumerable<object[]> Deposits() => new[]
  {
    new object[] { "TitanVTMinablesSeaFloor",
      "Volatiles=5 Gold=0 Silver=0 Lead=0 Cobalt=0 Nickel=0" },
    new object[] { "TitanVTMinablesShore", "Volatiles=6.25 Ice=2.58 Lead=1.43" },
    new object[] { "TitanVTMinablesRiverBed",
      "Ice=3.87 Iron=2.86 Gold=2.86 Silver=2.86 Coal=0 Nitrice=0" },
    new object[] { "TitanVTMinablesDelta", "Silicon=5.71 Ice=2.58 Iron=2.14 Gold=1.43" },
    new object[] { "TitanVTMinablesNitrogenVents", "Nitrice=5 Volatiles=2.5" },
  };

  [Theory]
  [MemberData(nameof(Deposits))]
  public void DepositMatchesItsMultipliers(string id, string multipliers) =>
    AssertMultipliers(ModRates(id), ModRates("TitanVTMinablesSurface"),
      multipliers.Split(' ').Select(p => p.Split('=')).ToDictionary(p => p[0],
        p => double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture)));
}
