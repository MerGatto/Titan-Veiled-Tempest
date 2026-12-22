using Assets.Scripts;
using Assets.Scripts.Sound;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Shared;
using UnityEngine;
using Weather;

namespace TitanVT.MethaneTempest.Patches
{
    /// <summary>
    /// Strong Winds play the game's storm loop (WindSound="true"), which runs at full volume
    /// whatever the event's wind strength, so the warning would sound like the dust storm itself.
    /// While Strong Winds blow, the loop and its sheltered twin play quieter. This uses the
    /// sources' effect volume, a factor of its own that the game resets whenever the loop starts,
    /// so it never fights the game's fade between outside and sheltered; the dust storm that
    /// follows plays at full volume again.
    /// </summary>
    [HarmonyPatch(typeof(AtmosphericAudioHandler), ManageWindAudioMethod)]
    [UsedImplicitly]
    public static class AtmosphericAudioHandler_ManageWindAudio_Patch
    {
        internal const string ManageWindAudioMethod = "ManageWindAudio";
        internal const string StormField = "_storm", StormShelteredField = "_stormSheltered";

        // Storm loop volume during Strong Winds, against 1 for the dust storm.
        private const float StrongWindsVolume = 0.4f;

        private static readonly int StrongWindsHash = Animator.StringToHash(
            WeatherConstants.TitanStrongWindsId);

        private static readonly AccessTools.FieldRef<AtmosphericAudioHandler, StaticAudioSource>
            Storm = AccessTools.FieldRefAccess<AtmosphericAudioHandler, StaticAudioSource>(
                StormField);
        private static readonly AccessTools.FieldRef<AtmosphericAudioHandler, StaticAudioSource>
            StormSheltered = AccessTools.FieldRefAccess<AtmosphericAudioHandler, StaticAudioSource>(
                StormShelteredField);

        public static void Postfix(AtmosphericAudioHandler __instance)
        {
            if (WorldManager.CurrentWorldId != TitanWorld.Id || !__instance.PlayWeatherSounds)
                return;
            float volume = WeatherManager.CurrentWeatherEvent?.IdHash == StrongWindsHash
                ? StrongWindsVolume
                : 1f;
            Storm(__instance)?.GameAudioSource?.SetEffectVolumeMultiplier(volume);
            StormSheltered(__instance)?.GameAudioSource?.SetEffectVolumeMultiplier(volume);
        }
    }
}
