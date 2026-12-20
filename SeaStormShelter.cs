using Assets.Scripts.Objects;
using HarmonyLib;
using JetBrains.Annotations;
using Objects;
using Objects.Electrical;
using System;
using UnityEngine;

namespace TitanVT
{
    /// The game decides what a storm reaches by "outside a room, below storm height" and never asks about
    /// liquid, so on the seabed a dust storm pushed and slowed the player, wore down loose items, the lander,
    /// solar panels and radiators, drove wind turbines and lit solar panels as on open ground. Anything wholly
    /// under the sea is sheltered here the way a room shelters it.
    ///
    /// Positions come from the things' cached fields (Position, Rotation, Bounds), not their transforms: some of
    /// these checks run on worker threads.
    public static class SeaStormShelter
    {
        /// Top of a thing's bounds: a thing is under the sea only when all of it is, so a player wading
        /// waist-deep still feels the storm.
        static Vector3 Top(Thing thing) => thing.CenterPosition + Vector3.up * thing.Bounds.extents.y;

        public static bool Submerged(Thing thing) => (object)thing != null && SeaAtmosphere.IsUnder(Top(thing));
    }

    /// Storm push (DynamicThing.OnThreadUpdate), storm slowdown (MovementController) and the storm on the
    /// helmet visor all ask this; the game answers "not in a room".
    [HarmonyPatch(typeof(DynamicThing), nameof(DynamicThing.CanBeExposedToStorm))]
    [UsedImplicitly]
    public static class DynamicThing_CanBeExposedToStorm_Patch
    {
        public static void Postfix(DynamicThing __instance, ref bool __result)
        {
            if (__result && SeaStormShelter.Submerged(__instance.RootParent ?? __instance)) __result = false;
        }
    }

    /// Storm damage to loose items and the lander (WeatherManager.DamageDynamicItems).
    [HarmonyPatch(typeof(DynamicThing), nameof(DynamicThing.CanBeWeathered))]
    [UsedImplicitly]
    public static class DynamicThing_CanBeWeathered_Patch
    {
        public static void Postfix(DynamicThing __instance, ref bool __result)
        {
            if (__result && SeaStormShelter.Submerged(__instance)) __result = false;
        }
    }

    /// Storm damage to solar panels and radiators (SolarRadiators): only where they are exposed to the planet's
    /// air, and the sea's cells read as the planet's shared atmosphere.
    [HarmonyPatch(typeof(Structure), nameof(Structure.IsExposedToGlobal))]
    [UsedImplicitly]
    public static class Structure_IsExposedToGlobal_Patch
    {
        public static void Postfix(Structure __instance, ref bool __result)
        {
            if (__result && SeaStormShelter.Submerged(__instance)) __result = false;
        }
    }

    /// A wind turbine wholly under the sea has no air to catch: no power, storm or not.
    [HarmonyPatch(typeof(WindTurbineGenerator), nameof(WindTurbineGenerator.CalculateGenerationRate))]
    [UsedImplicitly]
    public static class WindTurbineGenerator_CalculateGenerationRate_Patch
    {
        public static void Postfix(WindTurbineGenerator __instance, ref float __result)
        {
            if (__result > 0f && SeaStormShelter.Submerged(__instance)) __result = 0f;
        }
    }

    /// The sun ray of a solar panel finds no collider on the sea surface: a panel under the sea saw full sun.
    [HarmonyPatch(typeof(SolarPanelArm), nameof(SolarPanelArm.CalculateSolarEfficiency))]
    [UsedImplicitly]
    public static class SolarPanelArm_CalculateSolarEfficiency_Patch
    {
        public static void Postfix(SolarPanelArm __instance, ref float __result)
        {
            if (__result > 0f && __instance.Cells != null && SeaAtmosphere.IsUnder(__instance.Cells.position)) __result = 0f;
        }
    }
    /// The same for a rotatable radiator: its sun rays find no collider on the sea surface either, so one wholly
    /// under the sea kept its full solar heating. Its visibility and heating are only recalculated on the frames
    /// the method reports true.
    [HarmonyPatch(typeof(RadiatorRotatable), nameof(RadiatorRotatable.CalculateSolarEfficiency))]
    [UsedImplicitly]
    public static class RadiatorRotatable_CalculateSolarEfficiency_Patch
    {
        // Both properties have private setters (checked by Tests/TitanVT.GameTests).
        internal static readonly Action<RadiatorRotatable, float> SolarVisibilitySetter = Setter(nameof(RadiatorRotatable.SolarVisibility));
        internal static readonly Action<RadiatorRotatable, float> HeatingEfficiencySetter = Setter(nameof(RadiatorRotatable.HeatingEfficiency));

        static Action<RadiatorRotatable, float> Setter(string property)
        {
            var setter = AccessTools.PropertySetter(typeof(RadiatorRotatable), property);
            if (setter != null)
                return AccessTools.MethodDelegate<Action<RadiatorRotatable, float>>(setter);
            Debug.LogWarning($"[TitanVT] submerged radiators: no setter for RadiatorRotatable.{property}");
            return null;
        }

        public static void Postfix(RadiatorRotatable __instance, bool __result)
        {
            if (!__result || !SeaStormShelter.Submerged(__instance)) return;
            SolarVisibilitySetter?.Invoke(__instance, 0f);
            HeatingEfficiencySetter?.Invoke(__instance, 0f);
        }
    }
}
