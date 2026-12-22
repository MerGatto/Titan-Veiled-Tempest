using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using System.Xml.Serialization;
using Assets.Scripts.Atmospherics;
using TitanVT.MethaneTempest;
using TitanVT.Sea.Simulation;
using TitanVT.Tests.Shared;
using Xunit;

namespace TitanVT.GameTests.MethaneTempest;

/// Every weather event in weather.xml against the game's phase curves. The planet's air is the
/// world's temperature curve (TitanVT.xml, over the sun's angle) plus the running event's offset,
/// read and applied by the game's own GlobalTemperatureFloatOffset. No event may freeze the methane
/// or liquefy the nitrogen; dry events must keep the air above where methane condenses (a dust
/// storm at -60 K once did all three), and the methane tempest must actually reach it, or it never
/// rains.
public class WeatherTemperatureTests
{
  /// The planet's pressure is ~147.8 kPa at night; a little higher raises every phase point a
  /// little, so it is the stricter one to test the dry events with.
  static readonly PressurekPa Surface = new(150);

  static double Evaporates(Chemistry.GasType gas) =>
    MoleHelper.EvaporationTemperature(gas, Surface).ToDouble();

  static readonly XDocument Weather = XDocument.Load(Repository.GameData("weather.xml"));
  static readonly XDocument World = XDocument.Load(Repository.WorldXml);

  /// The plugin-free TitanVTV's events, over the same world.
  static readonly XDocument VanillaWeather = XDocument.Load(
    System.IO.Path.Combine(Repository.Root, "Vanilla", "GameData", "weather.xml"));

  public static IEnumerable<object[]> VanillaEvents() => VanillaWeather
    .Descendants("WeatherEvent").Select(e => new object[] { (string)e.Attribute("Id") });

  public static IEnumerable<object[]> Events() =>
    Weather.Descendants("WeatherEvent").Select(e => new object[] { (string)e.Attribute("Id") });

  /// The event's TemperatureOffset as the game reads it (XmlSerializer on the game's own type).
  static GlobalTemperatureFloatOffset Offset(string id)
  {
    var element = Weather.Descendants("WeatherEvent")
      .Concat(VanillaWeather.Descendants("WeatherEvent"))
      .Single(e => (string)e.Attribute("Id") == id).Element("TemperatureOffset");
    Assert.True(element != null,
      $"{id} has no TemperatureOffset (a TemperatureOffsetCurve is not checked here)");
    var serializer = new XmlSerializer(typeof(GlobalTemperatureFloatOffset),
      new XmlRootAttribute("TemperatureOffset"));
    using var reader = element.CreateReader();
    return (GlobalTemperatureFloatOffset)serializer.Deserialize(reader);
  }

  /// The air over a full day, sun angle 0 (noon) to 180 degrees, with the event running.
  static IEnumerable<(float angle, double kelvin)> Day(string id)
  {
    var curve = new Curve(World.Descendants("GlobalAtmosphere")
      .Elements("Temperature").Single());
    var offset = Offset(id);
    for (float angle = 0; angle <= 180; angle += 0.5f)
      yield return (angle, curve.Evaluate(angle) + offset.GetOffset(angle));
  }

  [Fact]
  public void FindsTheEvents()
  {
    var ids = Events().Select(e => (string)e[0]).ToList();
    Assert.Contains(WeatherConstants.TitanMethaneTempestId, ids);
    Assert.True(ids.Count >= 2);
  }

  [Theory]
  [MemberData(nameof(Events))]
  public void NothingFreezesOrLiquefiesTheNitrogen(string id)
  {
    double methaneFreezes = Chemistry.TRIPLE_POINT_TEMPERATURE_METHANE_K.ToDouble();
    double nitrogenCondenses = Evaporates(Chemistry.GasType.Nitrogen);
    var (angle, coldest) = Day(id).MinBy(p => p.kelvin);
    Assert.True(coldest > methaneFreezes + 2,
      $"{id}: {coldest:F1} K at sun angle {angle}, methane freezes at {methaneFreezes:F1} K");
    Assert.True(coldest > nitrogenCondenses + 2,
      $"{id}: {coldest:F1} K at sun angle {angle}, " +
      $"nitrogen condenses at {nitrogenCondenses:F1} K");
  }

  [Theory]
  [MemberData(nameof(Events))]
  public void DryEventsDoNotRainMethane(string id)
  {
    if (id == WeatherConstants.TitanMethaneTempestId) return;   // the one that is meant to
    double condenses = Evaporates(Chemistry.GasType.Methane);
    var (angle, coldest) = Day(id).MinBy(p => p.kelvin);
    Assert.True(coldest > condenses + 1,
      $"{id}: {coldest:F1} K at sun angle {angle}, methane condenses at {condenses:F1} K");
  }

  /// Without the plugin nothing holds the pressure up while methane condenses, so none may.
  [Theory]
  [MemberData(nameof(VanillaEvents))]
  public void VanillaEventsDoNotRainMethane(string id) => DryEventsDoNotRainMethane(id);

  /// The world's coldest air (night, TitanVT.xml) stays above where the planet's methane
  /// condenses, so it rains only when the storm cools the planet (VolatilesBoost).
  [Fact]
  public void NightAirIsAboveTheCondensationPoint()
  {
    double night = World.Descendants("GlobalAtmosphere").Elements("Temperature").Elements("Key")
      .Min(k => (double)k.Attribute("Value"));
    double condensation = Evaporates(Chemistry.GasType.Methane);
    Assert.True(night > condensation + 2,
      $"night air {night} K, methane condenses at {condensation:F1} K");
  }

  [Fact]
  public void MethaneTempestRains()
  {
    double condenses = Evaporates(Chemistry.GasType.Methane);
    double coldest = Day(WeatherConstants.TitanMethaneTempestId).Min(p => p.kelvin);
    Assert.True(coldest < condenses, $"the tempest only cools the air to {coldest:F1} K; " +
      $"methane condenses at {condenses:F1} K");
  }

  /// The sea's pressure stays above the planet's air all day, whatever the weather: the air's gas
  /// (the world's GlobalAtmosphere, a cell's worth, which the game keeps fixed) at its warmest,
  /// with no event (offset 0) or any of them.
  [Fact]
  public void SeaPressureIsAboveTheWarmestAir()
  {
    double moles = World.Descendants("GlobalAtmosphere").Elements("Gas").Elements("Gas")
      .Sum(g => (double)g.Attribute("Quantity"));
    var curve = new Curve(World.Descendants("GlobalAtmosphere")
      .Elements("Temperature").Single());
    double warmest = Events().Select(e => Day((string)e[0]).Max(p => p.kelvin))
      .Append(Enumerable.Range(0, 361).Max(i => (double)curve.Evaluate(i * 0.5f))).Max();
    double air = IdealGas.Pressure(new MoleQuantity(moles), new TemperatureKelvin(warmest),
      Chemistry.GridVolume).ToDouble();
    Assert.True(SeaAtmosphere.PressureKPa > air + 3,
      $"the air reaches {air:F1} kPa at {warmest:F1} K; " +
      $"the sea is at {SeaAtmosphere.PressureKPa} kPa");
  }

  /// The curve model below against what the world's comments and weather.xml assume (142 K at
  /// noon, 127 K from 150 degrees on), so a curve it cannot follow shows up here first.
  [Fact]
  public void CurveModelMatchesTheWorldsKeys()
  {
    var curve = new Curve(World.Descendants("GlobalAtmosphere")
      .Elements("Temperature").Single());
    Assert.Equal(142, curve.Evaluate(0), 3);
    Assert.Equal(127, curve.Evaluate(150), 3);
    Assert.Equal(127, curve.Evaluate(180), 3);
    for (float a = 0; a < 150; a += 1)
      Assert.True(curve.Evaluate(a + 1) <= curve.Evaluate(a) + 1e-6, $"not falling at {a}");
  }

  /// Unity's AnimationCurve (native, so not callable here) for the keys AnimCurveKey writes:
  /// cubic Bezier segments, each tangent handle reaching a weight's share of the segment (1/3
  /// when that side is not weighted), clamped outside the keys.
  sealed class Curve
  {
    readonly List<(double time, double value, double inTangent, double outTangent,
      double inWeight, double outWeight)> _keys;

    public Curve(XElement temperature)
    {
      _keys = temperature.Elements("Key").Select(k =>
      {
        string mode = (string)k.Attribute("WeightedMode") ?? "None";
        double third = 1.0 / 3;
        bool weightIn = mode is "In" or "Both", weightOut = mode is "Out" or "Both";
        return ((double)k.Attribute("Time"), (double)k.Attribute("Value"),
          (double?)k.Attribute("InTangent") ?? 0, (double?)k.Attribute("OutTangent") ?? 0,
          weightIn ? (double?)k.Attribute("InWeight") ?? third : third,
          weightOut ? (double?)k.Attribute("OutWeight") ?? third : third);
      }).OrderBy(k => k.Item1).ToList();
      Assert.NotEmpty(_keys);
    }

    public double Evaluate(double time)
    {
      if (time <= _keys[0].time) return _keys[0].value;
      if (time >= _keys[^1].time) return _keys[^1].value;
      int i = _keys.FindLastIndex(k => k.time <= time);
      var a = _keys[i];
      var b = _keys[i + 1];
      double dt = b.time - a.time;
      double x1 = a.time + a.outWeight * dt, y1 = a.value + a.outTangent * a.outWeight * dt;
      double x2 = b.time - b.inWeight * dt, y2 = b.value - b.inTangent * b.inWeight * dt;
      // Solve x(s) = time (x rises monotonically for weights in 0..1), then take y(s).
      double lo = 0, hi = 1;
      for (int n = 0; n < 60; n++)
      {
        double s = (lo + hi) / 2;
        if (Bezier(a.time, x1, x2, b.time, s) < time) lo = s; else hi = s;
      }
      return Bezier(a.value, y1, y2, b.value, (lo + hi) / 2);
    }

    static double Bezier(double p0, double p1, double p2, double p3, double s)
    {
      double u = 1 - s;
      return u * u * u * p0 + 3 * u * u * s * p1 + 3 * u * s * s * p2 + s * s * s * p3;
    }
  }
}
