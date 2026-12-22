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

    /// The vanilla veins the mod's sets use by id, and Europa's sets (vanilla Data/mineables.xml,
    /// Europa.xml).
    static readonly Dictionary<string, (string Type, int Weight)> VanillaVeins = new()
    {
        ["GoldSurface"] = ("Gold", 30), ["SilverSurface"] = ("Silver", 10),
        ["LeadSurface"] = ("Lead", 10),
        ["DefaultGoldVein"] = ("Gold", 30), ["DefaultSilverVein"] = ("Silver", 10),
        ["DefaultLeadVein"] = ("Lead", 10),
    };

    static readonly Dictionary<string, double> EuropaSurface = Rates(0.6, new()
    {
        ["Iron"] = 70, ["Ice"] = 20, ["Oxite"] = 60, ["Volatiles"] = 25, ["Copper"] = 40,
        ["Gold"] = 30, ["Coal"] = 60,
        ["Silicon"] = 40, ["Cobalt"] = 10, ["Silver"] = 10, ["Nitrice"] = 20,
        ["Nickel"] = 10, ["Lead"] = 10,
    });

    static readonly Dictionary<string, double> EuropaDeep = Rates(1.0, new()
    {
        ["Iron"] = 90, ["Uranium"] = 5, ["Ice"] = 20, ["Oxite"] = 60, ["Volatiles"] = 25,
        ["Copper"] = 40, ["Gold"] = 30,
        ["Coal"] = 60, ["Silicon"] = 40, ["Cobalt"] = 10, ["Silver"] = 10, ["Nitrice"] = 20,
        ["Nickel"] = 10, ["Lead"] = 10,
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
        foreach (var kv in VanillaVeins) veins.TryAdd(kv.Key, kv.Value);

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
            ["Ice"] = 8, ["Coal"] = 133.0 / 60, ["Volatiles"] = 2, ["Iron"] = 160.0 / 70,
                ["Copper"] = 2, ["Silicon"] = 2,
        ["Nickel"] = 2, ["Cobalt"] = 2, ["Nitrice"] = 1.5, ["Oxite"] = 0,
        });

    [Fact]
    public void DeepMatchesEuropaMultipliers() =>
        AssertMultipliers(ModRates("TitanVTMinables"), EuropaDeep, new()
        {
            ["Ice"] = 8, ["Coal"] = 3.5, ["Volatiles"] = 2, ["Iron"] = 200.0 / 90, ["Copper"] = 2,
                ["Silicon"] = 2,
        ["Nickel"] = 2, ["Cobalt"] = 2, ["Nitrice"] = 1.5, ["Oxite"] = 0, ["Uranium"] = 0,
        });

    /// Deposits against the planet-wide surface set; ores not listed keep its rate exactly.
    public static IEnumerable<object[]> Deposits() => new[]
    {
        new object[] { "TitanVTMinablesSeaFloor",
            "Volatiles=4 Gold=0 Silver=0 Lead=0 Cobalt=0 Nickel=0" },
        new object[] { "TitanVTMinablesShore", "Volatiles=5 Ice=2 Lead=2" },
        new object[] { "TitanVTMinablesRiverBed",
            "Ice=3 Iron=1.75 Gold=4 Silver=4 Coal=0 Nitrice=0" },
        new object[] { "TitanVTMinablesDelta", "Silicon=4 Ice=2 Iron=1.3125 Gold=2" },
        new object[] { "TitanVTMinablesNitrogenVents", "Nitrice=4 Volatiles=2" },
    };

    [Theory]
    [MemberData(nameof(Deposits))]
    public void DepositMatchesItsMultipliers(string id, string multipliers) =>
        AssertMultipliers(ModRates(id), ModRates("TitanVTMinablesSurface"),
            multipliers.Split(' ').Select(p => p.Split('=')).ToDictionary(p => p[0],
                p => double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture)));
}
