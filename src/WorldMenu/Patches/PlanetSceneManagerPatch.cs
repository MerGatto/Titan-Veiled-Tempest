using Assets.Scripts.UI;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Shared;
using UI;
using UnityEngine;

namespace TitanVT.WorldMenu.Patches
{
  /// <summary>
  /// Swaps the stock planets of our world's menu scene for <see cref="OrbitPreview"/>. Without
  /// the shader the scene from TitanVT.xml stays as it is.
  /// </summary>
  [HarmonyPatch(typeof(PlanetSceneManager), nameof(PlanetSceneManager.Create))]
  [UsedImplicitly]
  public static class PlanetSceneManager_Create_Patch
  {
    public static void Postfix(WorldSetting worldSetting, PlanetScene __result)
    {
      if (worldSetting.Id != TitanWorld.Id || __result == null || __result.Prefabs.Count == 0)
        return;
      if (!OrbitPreview.Add(__result.transform, __result.Prefabs[0].layer))
      {
        ModLog.Error("orbit preview shader unavailable, the menu shows the stock planets");
        return;
      }
      foreach (GameObject stock in __result.Prefabs)
        stock.SetActive(false);
      // The sun stands behind the camera now, so there is no flare to see.
      __result.PreviewScene.LensFlareIntensity = 0f;
    }
  }
}
