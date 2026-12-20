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
        public const string TitanStrongWindsId = "TitanStrongWinds";

        // Only Methane Tempests before this day: new players meet the dust storm after a week, like vanilla's quiet start.
        public const int RainOnlyDays = 7;

        // Private fields of PlanetaryAtmosphereSimulation the mod reads by name (checked by Tests/TitanVT.GameTests).
        public const string GlobalGasMixField = "_globalGasMix", LiquidCloudsField = "_liquidClouds",
            IceCloudsField = "_iceClouds", IceCapsField = "_iceCaps";
    }

    /// Patches StopWeatherEventServer, not the static StopCurrentWeatherEvent every caller goes through: that is
    /// a one-line wrapper small enough for the JIT to inline into its callers, which would then bypass the patch.
    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.StopWeatherEventServer))]
    [UsedImplicitly]
    public static class WeatherManager_StopWeatherEventServer_Patch
    {
        private static readonly int StrongWindsHash = Animator.StringToHash(Const.TitanStrongWindsId);
        private static readonly int DustStormHash = Animator.StringToHash(Const.TitanDustStormId);

        // A storm comes as a chain: Strong Winds warn of it, the dust storm is its gust front, and its rain
        // follows at once. So the end of the winds starts the dust storm, and the end of the dust storm starts
        // a Methane Tempest, each with no warning. Every way an event ends (its time running out, the
        // `storm stop` command, the game's own cloud follow-ups) comes through here, by way of
        // StopCurrentWeatherEvent. The event is cleared
        // inside the call, so the prefix notes which one follows (null: none).
        public static void Prefix(out string __state)
        {
            __state = null;
            if (WorldManager.CurrentWorldId != Const.TitanVTId || !GameManager.RunSimulation || !WeatherManager.IsWeatherEventRunning)
                return;
            int ending = WeatherManager.CurrentWeatherEvent?.IdHash ?? 0;
            if (ending == StrongWindsHash)
                __state = Const.TitanDustStormId;
            else if (ending == DustStormHash)
                __state = Const.TitanMethaneTempestId;
        }

        public static void Postfix(string __state)
        {
            // Clients reach this every frame once the storm time is up, until the server's stop arrives;
            // the stop itself only happens where the simulation runs.
            if (WorldManager.CurrentWorldId == Const.TitanVTId && GameManager.RunSimulation)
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

                // The next link of the storm chain follows at once.
                WeatherEvent next = __state != null ? DataCollection.Get<WeatherEvent>(Animator.StringToHash(__state)) : null;
                if (next != null && !WeatherManager.IsWeatherEventRunning)
                {
                    ConsoleWindow.Print($"Storm chain: {__state} follows");
                    // One storm blowing on: the next link keeps the wind's direction (the game would roll a new one).
                    WeatherManager_GetStormDirection_Patch.Carried = WeatherManager.StormDirectionVector;
                    try
                    {
                        WeatherManager.ImmediatelyActivateWeatherEvent(next);
                    }
                    finally
                    {
                        WeatherManager_GetStormDirection_Patch.Carried = null;
                    }
                }
            }
        }
    }

    /// Clients learn the weather only from the server's delta state: running or not, and which event. The game
    /// applies an event's look (storm volume, density fade, fog distances) only when running turns on, so the
    /// storm chain, which swaps the event while it keeps running, would leave clients with the first link's look
    /// for the whole storm (the dust storm drawn as Strong Winds' thin haze). When the event changes while
    /// running, stop and start it locally the way the server did.
    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.DeserialiseDeltaState))]
    [UsedImplicitly]
    public static class WeatherManager_DeserialiseDeltaState_Patch
    {
        // IsWeatherEventRunning's setter is private; it turns the effects off and on.
        internal static readonly MethodInfo RunningSetter = typeof(WeatherManager)
            .GetProperty(nameof(WeatherManager.IsWeatherEventRunning), BindingFlags.Public | BindingFlags.Static)
            ?.GetSetMethod(true);

        /// The running event's hash before the update, 0 if none was running.
        public static void Prefix(out int __state)
        {
            __state = WeatherManager.IsWeatherEventRunning ? WeatherManager.CurrentWeatherEvent?.IdHash ?? 0 : 0;
        }

        public static void Postfix(int __state)
        {
            if (__state == 0 || WorldManager.CurrentWorldId != Const.TitanVTId || RunningSetter == null)
                return;
            int now = WeatherManager.IsWeatherEventRunning ? WeatherManager.CurrentWeatherEvent?.IdHash ?? 0 : 0;
            if (now == 0 || now == __state)
                return;
            RunningSetter.Invoke(null, new object[] { false });
            RunningSetter.Invoke(null, new object[] { true });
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
        // Set by the storm chain while it starts its next link: the direction the wind already blows from.
        internal static Vector3? Carried;

        private static readonly int MethaneTempestHash = Animator.StringToHash(Const.TitanMethaneTempestId);

        public static void Postfix(ref Vector3 __result)
        {
            if (WorldManager.CurrentWorldId != Const.TitanVTId)
                return;
            if (Carried is Vector3 carried)
            {
                // Only the compass direction carries over; the rain adds its own downward slant below.
                var flat = new Vector3(carried.x, 0f, carried.z);
                if (flat.sqrMagnitude > 1e-6f)
                    __result = flat.normalized;
            }
            if (WeatherManager.CurrentWeatherEvent?.IdHash == MethaneTempestHash)
                __result = new Vector3(__result.x, -0.6f, __result.z ).normalized;
        }
    }
}
