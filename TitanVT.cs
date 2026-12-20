using BepInEx;
using System;
using HarmonyLib;
using UnityEngine;

namespace TitanVT
{
    [BepInPlugin("f1c1eb09-9b98-4370-9fcb-6d48d1700974", "Titan: Veiled Tempest", "1.0.0")]
    class TitanVT : BaseUnityPlugin
    {
        void Awake()
        {
            Harmony harmony = new Harmony("f1c1eb09-9b98-4370-9fcb-6d48d1700974");
            PatchEach(harmony);

            var rainObject = new GameObject("TitanVT_RainEffect");
            DontDestroyOnLoad(rainObject);
            rainObject.AddComponent<RainEffect>();
            rainObject.AddComponent<RainSound>();
            Debug.Log("TitanVeiledTempest Loaded!");
        }

        /// Applies the patch classes one by one: Harmony's PatchAll stops at the first class that fails (a game
        /// update renamed its target), leaving every later one and the rest of Awake undone. Here a broken patch
        /// costs only its own feature, and the log names it.
        static void PatchEach(Harmony harmony)
        {
            int failed = 0;
            foreach (Type type in AccessTools.GetTypesFromAssembly(typeof(TitanVT).Assembly))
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