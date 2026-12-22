using HarmonyLib;
using JetBrains.Annotations;

namespace TitanVT.Orbit
{
  /// <summary>
  /// The New World menu's "Orbits Sol every ..." line. The game reads its time scale as days per
  /// day there, but it is degrees of the player body's own orbit per real second, which made
  /// Titan's year 10 hours. The sky itself moves correctly: Titan circles Saturn once per game
  /// day, and Saturn takes 10759 / 15.945 = 675 of those to circle Sol, 9.4 days of play.
  /// </summary>
  [HarmonyPatch(typeof(RotatingCelestialBody),
    nameof(RotatingCelestialBody.GetSiderealYearLength))]
  [UsedImplicitly]
  public static class RotatingCelestialBody_GetSiderealYearLength_Patch
  {
    private const string TitanBodyId = "Titan";

    public static void Postfix(RotatingCelestialBody __instance, ref TimeLength __result)
    {
      if (__instance.Id != TitanBodyId) return;
      double timeScale = __instance.Simulation.TimeScale;
      if (timeScale <= 0) return;   // the orbit debugger can stop time
      __result = new TimeLength(YearSeconds(__instance, timeScale));
    }

    /// Real seconds until the body, or the planet it circles, has gone once around the sun.
    internal static double YearSeconds(CelestialBody body, double timeScale)
    {
      var planet = body;
      while (planet.OrbitingBody is CelestialBody parent) planet = parent;
      return 360.0 / timeScale * (planet.Orbit.Period / body.Orbit.Period);
    }
  }
}
