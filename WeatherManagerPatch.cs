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
        public const string TitanDustStormId = "TitanDustStorm";

        // Only Methane Tempests before this day: new players meet the dust storm after a week, like vanilla's quiet start.
        public const int RainOnlyDays = 7;

        // Private fields of PlanetaryAtmosphereSimulation the mod reads by name (checked by Tests/TitanVT.GameTests).
        public const string GlobalGasMixField = "_globalGasMix", LiquidCloudsField = "_liquidClouds",
            IceCloudsField = "_iceClouds", IceCapsField = "_iceCaps";
    }

    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.StopCurrentWeatherEvent))]
    [UsedImplicitly]
    public static class WeatherManager_StopCurrentWeatherEvent_Patch
    {
        private static readonly int DustStormHash = Animator.StringToHash(Const.TitanDustStormId);

        // The dust storm is the storm's gust front: its rain follows at once, so the end of the dust storm
        // starts a Methane Tempest with no warning. Every way an event ends (its time running out, the
        // `storm stop` command, the game's own cloud follow-ups) comes through here. The event is cleared
        // inside the call, so the prefix notes which one it was.
        public static void Prefix(out bool __state)
        {
            __state = WorldManager.CurrentWorldId == Const.TitanVTId
                      && GameManager.RunSimulation
                      && WeatherManager.IsWeatherEventRunning
                      && WeatherManager.CurrentWeatherEvent?.IdHash == DustStormHash;
        }

        public static void Postfix(bool __state)
        {
            if (WorldManager.CurrentWorldId == Const.TitanVTId)
            {
                ConsoleWindow.Print("Clearing Liquid Clouds");
                Type type = typeof(PlanetaryAtmosphereSimulation);

                FieldInfo info = type.GetField(Const.GlobalGasMixField, BindingFlags.NonPublic | BindingFlags.Static);
                var globalGasMix = (GlobalGasMix)info.GetValue(null);

                // Clear LiquidClouds
                info = type.GetField(Const.LiquidCloudsField, BindingFlags.NonPublic | BindingFlags.Static);
                var liquidClouds = (GlobalGasMix)info.GetValue(null);
                globalGasMix.Add(liquidClouds, AtmosphereHelper.MatterState.All);
                liquidClouds.ClearQuantities(AtmosphereHelper.MatterState.All);

                // Clear IceClouds
                info = type.GetField(Const.IceCloudsField, BindingFlags.NonPublic | BindingFlags.Static);
                var iceClouds = (GlobalGasMix)info.GetValue(null);
                globalGasMix.Add(iceClouds, AtmosphereHelper.MatterState.All);
                iceClouds.ClearQuantities(AtmosphereHelper.MatterState.All);

                // A dust storm's rain follows at once.
                WeatherEvent tempest = DataCollection.Get<WeatherEvent>(Animator.StringToHash(Const.TitanMethaneTempestId));
                if (__state && !WeatherManager.IsWeatherEventRunning && tempest != null)
                {
                    ConsoleWindow.Print("Dust storm passed: Methane Tempest follows");
                    WeatherManager.ImmediatelyActivateWeatherEvent(tempest);
                }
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
            if (WorldManager.CurrentWorldId == Const.TitanVTId && WorldManager.DaysPast < Const.RainOnlyDays)
            {
                Debug.Log($"Forcing Storm to TitanMethaneTempest in first {Const.RainOnlyDays} days");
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
