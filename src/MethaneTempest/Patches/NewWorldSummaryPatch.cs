using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Shared;

namespace TitanVT.MethaneTempest.Patches
{
  /// The world selection prints one line per WeatherEvent entry of the world. Titan repeats the
  /// Methane Tempest to make it likelier, and lists only the Strong Winds that lead into a dust
  /// storm. While the summary is built, show it each kind once, with the dust storm in place of
  /// its warning. The weighted list is back in place before anything else reads it.
  [HarmonyPatch(typeof(NewWorldSummary), nameof(NewWorldSummary.SetWorld))]
  [UsedImplicitly]
  public static class NewWorldSummary_SetWorld_Patch
  {
    public static void Prefix(WorldSetting worldSetting, out List<WeatherEvent> __state)
    {
      __state = null;
      var data = worldSetting?.Data;
      if (data?.WeatherEvents == null || data.Id != TitanWorld.Id)
        return;
      DataCollection.TryGet(WeatherConstants.TitanDustStormId, out WeatherEvent dustStorm);
      __state = data.WeatherEvents;
      data.WeatherEvents = ForSummary(__state, dustStorm);
    }

    // A finalizer runs even if the summary throws, so the weighted list always comes back.
    public static Exception Finalizer(
      WorldSetting worldSetting, List<WeatherEvent> __state, Exception __exception)
    {
      if (__state != null)
        worldSetting.Data.WeatherEvents = __state;
      return __exception;
    }

    public static List<WeatherEvent> ForSummary(
      List<WeatherEvent> weighted, WeatherEvent dustStorm)
    {
      return weighted
        .Where(e => e != null)
        .Select(e => e.Id == WeatherConstants.TitanStrongWindsId ? dustStorm ?? e : e)
        .GroupBy(e => e.Id)
        .Select(g => g.First())
        .ToList();
    }
  }
}
