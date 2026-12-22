using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using System.Xml.Serialization;
using TitanVT.Orbit;
using TitanVT.Tests.Shared;
using Xunit;

namespace TitanVT.GameTests.Orbit;

/// The year shown in the New World menu against the game's own orbits: in that time the
/// simulation must carry Saturn once around the sun.
public class SolarYearTests
{
  const double DaySeconds = 1200;
  const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Instance;

  static CelestialBodyTemplate Template(string id)
  {
    string directory = typeof(SolarYearTests).Assembly
      .GetCustomAttributes<AssemblyMetadataAttribute>()
      .Single(a => a.Key == "StationeersDirectory").Value;
    var element = XDocument.Load(Path.Combine(directory, "rocketstation_Data",
        "StreamingAssets", "Data", "celestialbodies.xml"))
      .Descendants("CelestialBody").Single(e => (string)e.Attribute("Id") == id);
    using var reader = element.CreateReader();
    return (CelestialBodyTemplate)new XmlSerializer(typeof(CelestialBodyTemplate))
      .Deserialize(reader);
  }

  static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

  static T Body<T>(OrbitalSimulation simulation, string id, Celestial around)
    where T : CelestialBody
  {
    var body = Blank<T>();
    var template = Template(id);
    typeof(CelestialBody).GetField("_bodyTemplate", Hidden).SetValue(body, template);
    body.Simulation = simulation;
    body.Orbit = new global::Orbit(template.OrbitData);
    body.OrbitingBody = around;
    body.Bodies = new List<CelestialBody>();
    return body;
  }

  static double Anomaly(CelestialBody body) =>
    (double)typeof(CelestialBody).GetField("_trueAnomaly", Hidden).GetValue(body);

  [Fact]
  public void SaturnCirclesTheSunOnceInTheYearShown()
  {
    // Their constructors hash the id in native Unity code, so the objects are filled by hand.
    var simulation = Blank<OrbitalSimulation>();
    var saturn = Body<CelestialBody>(simulation, "Saturn", Blank<Celestial>());
    var titan = Body<RotatingCelestialBody>(simulation, "Titan", saturn);
    titan.TidallyLocked = true;
    titan._baseRotationSpeed = new TidalLocking().GetSpeed(Template("Titan"));
    simulation.PlayerBody = titan;
    simulation.DayLengthSeconds = (int)DaySeconds;
    double timeScale = OrbitalSimulation.CalculateTimeScale(simulation);

    double year = RotatingCelestialBody_GetSiderealYearLength_Patch.YearSeconds(titan, timeScale);

    saturn.Set(0);
    double start = Anomaly(saturn);
    saturn.Set(year * timeScale);
    Assert.Equal(360, Anomaly(saturn) - start, 6);
    Assert.Equal(10759 / 15.945, year / DaySeconds, 6);
  }
}
