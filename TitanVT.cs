using BepInEx;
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
            harmony.PatchAll();

            var rainObject = new GameObject("TitanVT_RainEffect");
            DontDestroyOnLoad(rainObject);
            rainObject.AddComponent<RainEffect>();
            rainObject.AddComponent<RainSound>();
            Debug.Log("TitanVeiledTempest Loaded!");
        }
    }
}