using Assets.Scripts;
using Assets.Scripts.Objects;
using Assets.Scripts.Objects.Structures;
using HarmonyLib;
using JetBrains.Annotations;
using TerrainSystem;
using TitanVT.Sea.Simulation;
using UnityEngine;

namespace TitanVT.Sea.Patches
{
    // Both local edits and the client's VoxelChangeEvent call this after changing density.
    [HarmonyPatch(typeof(VoxelTerrain), nameof(VoxelTerrain.ApplyVoxelWorldEffects))]
    [UsedImplicitly]
    internal static class VoxelTerrain_ApplyVoxelWorldEffects_Patch
    {
        public static void Postfix(Vector3 worldVoxelPosition) =>
            SeaMining.Changed(worldVoxelPosition);
    }

    [HarmonyPatch(typeof(VoxelTerrain), TargetMethodName)]
    [UsedImplicitly]
    internal static class VoxelTerrain_Update_Patch
    {
        private const string TargetMethodName = "Update";

        public static void Postfix() => SeaMining.Update();
    }

    [HarmonyPatch(typeof(VoxelTerrain), nameof(VoxelTerrain.ClearAll))]
    [UsedImplicitly]
    internal static class VoxelTerrain_ClearAll_Patch
    {
        public static void Prefix() => SeaMining.Clear();
    }

    // Called after placement, build-state changes and removal, including frame and wall checks.
    [HarmonyPatch(typeof(Structure), TargetMethodName)]
    [UsedImplicitly]
    internal static class Structure_WorldChangeChecks_Patch
    {
        private const string TargetMethodName = "WorldChangeChecks";

        public static void Postfix() => SeaMining.StructureChanged();
    }

    // Operating a door changes CanAirPass without changing the construction stage.
    [HarmonyPatch(typeof(GridController), nameof(GridController.UpdateAirState))]
    [UsedImplicitly]
    internal static class GridController_UpdateAirState_Patch
    {
        public static void Postfix(Structure structure)
        {
            if (structure is Door door) SeaMining.DoorChanged(door);
        }
    }
}
