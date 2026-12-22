using System;
using System.Linq;
using BepInEx;
using HarmonyLib;
using TitanVT.MethaneTempest.Rain;
using TitanVT.Sea.Rendering;
using UnityEngine;

namespace TitanVT
{
    [BepInPlugin("648f5c3d-8e5e-4563-b5ed-d38b24528485", "Titan: Veiled Tempest", "1.0.0")]
    internal sealed class TitanPlugin : BaseUnityPlugin
    {
        void Awake()
        {
            Harmony harmony = new Harmony("648f5c3d-8e5e-4563-b5ed-d38b24528485");
            PatchEach(harmony);

            RainEffect.Create(new SeaRainSurface());
            Debug.Log("TitanVeiledTempest Loaded!");
        }

        /// Applies the patch classes one by one: Harmony's PatchAll stops at the first class that fails (a game
        /// update renamed its target), leaving every later one and the rest of Awake undone. Here a broken patch
        /// costs only its own feature, and the log names it.
        static void PatchEach(Harmony harmony)
        {
            int failed = 0;
            // The plugin and both features currently share a DLL. Scan each assembly once even if they split.
            var assemblies = new[] { typeof(TitanPlugin).Assembly, typeof(SeaRainSurface).Assembly, typeof(RainEffect).Assembly };
            foreach (Type type in assemblies.Distinct().SelectMany(AccessTools.GetTypesFromAssembly))
            {
                if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0)
                    continue;
                try
                {
                    harmony.CreateClassProcessor(type).Patch();
                }
                catch (Exception e)
                {
                    failed++;
                    Debug.LogError($"[TitanVT] patch {type.Name} failed, its feature is off: {e}");
                }
            }
            if (failed > 0)
                Debug.LogError($"[TitanVT] {failed} patch(es) failed to apply; see the errors above");
        }
    }
}
