using Assets.Scripts;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Sea.Rendering;
using Weather;

namespace TitanVT.Sea.Patches
{
    /// The storm haze is a full-screen pass drawn after everything else, the underwater tint
    /// included, so under the sea it painted the storm over the murk. The game switches it on every
    /// frame outside rooms (WeatherManager.ManagerUpdate); switch it off again while the camera is
    /// under the sea.
    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.ManagerUpdate))]
    [UsedImplicitly]
    public static class WeatherManager_ManagerUpdate_UnderwaterPatch
    {
        /// Read by name (checked by Tests/TitanVT.GameTests).
        internal const string PostEffectField = "stormPostEffect";
        static readonly AccessTools.FieldRef<WeatherManager, StormPostEffect> PostEffect =
            AccessTools.FieldRefAccess<WeatherManager, StormPostEffect>(PostEffectField);

        public static void Postfix(WeatherManager __instance)
        {
            if (GameManager.IsBatchMode) return;
            var haze = PostEffect(__instance);
            if (haze != null && haze.enabled
                && MethaneTint.Submerged(CameraController.CameraPosition))
                haze.enabled = false;
        }
    }
}
