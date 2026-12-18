using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Inventory;
using Assets.Scripts.Sound;
using Assets.Scripts.Util;
using HarmonyLib;
using JetBrains.Annotations;
using SimpleSpritePacker;
using Sound;
using StormVolumes;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using Weather;

namespace TitanVT
{
    public static class Const
    {
        public const string TitanVTId = "TitanVT";
        public const string TitanMethaneTempestId = "TitanMethaneTempest";
    }

    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.StopCurrentWeatherEvent))]
    [UsedImplicitly]
    public static class WeatherManager_StopCurrentWeatherEvent_Patch
    {
        public static void Postfix()
        {
            if (WorldManager.CurrentWorldId == Const.TitanVTId)
            {
                ConsoleWindow.Print("Clearing Liquid Clouds");
                Type type = typeof(PlanetaryAtmosphereSimulation);

                FieldInfo info = type.GetField("_globalGasMix", BindingFlags.NonPublic | BindingFlags.Static);
                var globalGasMix = (GlobalGasMix)info.GetValue(null);

                // Clear LiquidClouds
                info = type.GetField("_liquidClouds", BindingFlags.NonPublic | BindingFlags.Static);
                var liquidClouds = (GlobalGasMix)info.GetValue(null);
                globalGasMix.Add(liquidClouds, AtmosphereHelper.MatterState.All);
                liquidClouds.ClearQuantities(AtmosphereHelper.MatterState.All);

                // Clear IceClouds
                info = type.GetField("_iceClouds", BindingFlags.NonPublic | BindingFlags.Static);
                var iceClouds = (GlobalGasMix)info.GetValue(null);
                globalGasMix.Add(iceClouds, AtmosphereHelper.MatterState.All);
                iceClouds.ClearQuantities(AtmosphereHelper.MatterState.All);
            }
        }
    }

    [HarmonyPatch(typeof(WeatherManager), "HasWorldStartCooldownPastInDays")]
    public static class WeatherManager_HasWorldStartCooldownPastInDays_Patch
    {
        public static bool Prefix(ref bool __result)
        {
            if (WorldManager.CurrentWorldId == Const.TitanVTId)
            {
                __result = WorldManager.DaysPast > 3;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.GetNextWeatherEvent))]
    [UsedImplicitly]
    public static class WeatherManager_GetNextWeatherEvent_Patch
    {
        public static void Postfix(ref WeatherEvent __result)
        {
            if (WorldManager.CurrentWorldId == Const.TitanVTId && WorldManager.DaysPast < 5)
            {
                Debug.Log("Forcing Storm to TitanMethaneTempest in first 5 days");
                __result = DataCollection.Get<WeatherEvent>(Animator.StringToHash(Const.TitanMethaneTempestId));
            }
        }
    }

    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.GetStormDirection))]
    [UsedImplicitly]
    public static class WeatherManager_GetStormDirection_Patch
    {
        public static void Postfix(ref Vector3 __result)
        {
            if (WeatherManager.CurrentWeatherEvent.IdHash == Animator.StringToHash(Const.TitanMethaneTempestId))
            {
                Debug.Log("Forcing Storm direction down for TitanMethaneTempest");
                __result = new Vector3(__result.x, -0.6f, __result.z ).normalized;
            }
        }
    }
}
