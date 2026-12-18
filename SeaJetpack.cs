using Assets.Scripts.Atmospherics;
using Assets.Scripts.Objects.Items;
using HarmonyLib;
using JetBrains.Annotations;

namespace TitanVT
{
    /// The gas jetpack's propellant check subtracts the outside atmosphere's total moles, scaled to the
    /// canister's volume, as back-pressure. Total moles include liquids, and a sea cell holds ~200,000 mol of
    /// liquid methane, so underwater every canister reads as empty. Liquids add no pressure in the game's
    /// chemistry (the low/critical warnings already use pressure), so in the sea count only the outside gas;
    /// everywhere else (rooms, puddles, other worlds) the game's own check runs.
    /// The electric jetpack overrides HasPropellent and is not affected.
    [HarmonyPatch(typeof(Jetpack), nameof(Jetpack.HasPropellent), MethodType.Getter)]
    [UsedImplicitly]
    public static class Jetpack_HasPropellent_Patch
    {
        public static bool Prefix(Jetpack __instance, ref bool __result)
        {
            var outside = __instance.WorldAtmosphere;
            if (!SeaAtmosphere.IsSea(outside)) return true;
            if (__instance.PropellentSlot == null || !__instance.PropellentSlot.Contains<GasCanister>(out var canister)
                || canister.InternalAtmosphere == null)
            {
                __result = false;
                return false;
            }
            var inside = canister.InternalAtmosphere;
            var backPressure = new MoleQuantity(outside.TotalMolesGases.ToDouble() * inside.Volume.ToDouble() / outside.Volume.ToDouble());
            __result = inside.GasMixture.GetTotalMolesGassesAndLiquids - backPressure >= __instance.MolesToUse * __instance.OutputSetting;
            return false;
        }
    }
}
