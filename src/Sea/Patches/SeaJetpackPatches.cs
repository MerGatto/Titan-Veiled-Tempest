using Assets.Scripts.Atmospherics;
using Assets.Scripts.Objects.Items;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Sea.Simulation;
using UnityEngine;

namespace TitanVT.Sea.Patches
{
    /// The gas jetpack's propellant check subtracts the outside atmosphere's total moles, scaled to
    /// the canister's volume, as back-pressure. Total moles include liquids, and a sea cell holds
    /// ~200,000 mol of liquid methane, so underwater every canister reads as empty. Liquids add no
    /// pressure in the game's chemistry (the low/critical warnings already use pressure), so in the
    /// sea count only the outside gas; everywhere else (rooms, puddles, other worlds) the game's
    /// own check runs. The electric jetpack overrides HasPropellent and is not affected.
    [HarmonyPatch(typeof(Jetpack), nameof(Jetpack.HasPropellent), MethodType.Getter)]
    [UsedImplicitly]
    public static class Jetpack_HasPropellent_Patch
    {
        public static bool Prefix(Jetpack __instance, ref bool __result)
        {
            var outside = __instance.WorldAtmosphere;
            if (!SeaAtmosphere.IsSea(outside)) return true;
            if (__instance.PropellentSlot == null
                || !__instance.PropellentSlot.Contains<GasCanister>(out var canister)
                || canister.InternalAtmosphere == null)
            {
                __result = false;
                return false;
            }
            var inside = canister.InternalAtmosphere;
            var backPressure = new MoleQuantity(outside.TotalMolesGases.ToDouble()
                * inside.Volume.ToDouble() / outside.Volume.ToDouble());
            __result = inside.GasMixture.GetTotalMolesGassesAndLiquids
                - backPressure >= __instance.MolesToUse * __instance.OutputSetting;
            return false;
        }
    }

    /// The jetpack loses thrust with height over what is under it: a sphere cast down to terrain
    /// and structures, and the world's lava height. The sea surface has no collider and is not
    /// lava, so over the sea the jetpack measured from the seabed: it faded out over deep water,
    /// even below the surface. Count the sea surface as ground too (0 m while submerged), with the
    /// game's own falloff.
    [HarmonyPatch(typeof(Jetpack), nameof(Jetpack.CalculateHeightEfficiency))]
    [UsedImplicitly]
    public static class Jetpack_CalculateHeightEfficiency_Patch
    {
        /// Read by name (checked by Tests/TitanVT.GameTests).
        internal const string HeightEfficiencyField = "_heightEfficiency";
        static readonly AccessTools.FieldRef<Jetpack, float> HeightEfficiency =
            AccessTools.FieldRefAccess<Jetpack, float>(HeightEfficiencyField);

        public static void Postfix(Jetpack __instance)
        {
            var human = __instance.ParentHuman;
            if (!SeaAtmosphere.Enabled || (object)human == null || human.Room != null) return;
            var centre = human.CenterPosition;
            float level = SeaLevel.WetAt(centre);
            if (float.IsNaN(level)) return;
            // As the game's: full up to MaximumHeight (plus the body's height) over the ground,
            // none at twice that.
            float range = __instance.MaximumHeight + Mathf.Max(human.YHeight, 0f);
            float above = Mathf.Max(centre.y - level, 0f);
            float efficiency = Mathf.Clamp01(Mathf.Lerp(1f, 0f, (above - range) / range));
            ref float current = ref HeightEfficiency(__instance);
            if (efficiency > current) current = efficiency;
        }
    }
}
