using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Objects.Pipes;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Sea.Rendering;
using TitanVT.Sea.Simulation;
using UnityEngine;

namespace TitanVT.Sea.Patches
{
    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation),
        nameof(PlanetaryAtmosphereSimulation.CreateGlobalAtmosphere))]
    [UsedImplicitly]
    public static class PlanetaryAtmosphereSimulation_CreateGlobalAtmosphere_Patch
    {
        /// The sea data is read here too: at world load, before anything asks for the sea.
        public static void Postfix()
        {
            SeaLevel.Load();
            SeaAtmosphere.Build();
            SeaSurface.Ensure();
        }
    }

    /// Outdoor cells with no atmosphere of their own: under the sea they read the sea.
    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation),
        nameof(PlanetaryAtmosphereSimulation.ReadOnlyGlobal))]
    [UsedImplicitly]
    public static class PlanetaryAtmosphereSimulation_ReadOnlyGlobal_Patch
    {
        public static void Postfix(WorldGrid wGrid, ref Atmosphere __result)
        {
            var sea = SeaAtmosphere.ReadOnly(wGrid);
            if (sea != null) __result = sea;
        }
    }

    /// A local atmosphere created under the sea (a drain, vent or pump touching the outside) starts
    /// as sea. Not in a room (the Atmosphere constructor sets Room): a seabed room cell gets the
    /// planet's air, as the game's own clone gives it everywhere else, not the sea.
    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation),
        nameof(PlanetaryAtmosphereSimulation.CloneGlobalGasMix))]
    [UsedImplicitly]
    public static class PlanetaryAtmosphereSimulation_CloneGlobalGasMix_Patch
    {
        public static bool Prefix(Atmosphere targetAtmosphere)
        {
            if (targetAtmosphere.Room != null) return true;
            if (!SeaAtmosphere.TryGetWorldMix(targetAtmosphere.WorldGrid,
                targetAtmosphere.Volume, out var mix))
                return true;
            targetAtmosphere.GasMixture.Set(mix);
            // Neighbour cells are cloned mid-mix and may wait before their first tick: cache them
            // now (worker thread only; on the main thread the cache would read back its own stale
            // values).
            if (AtmosphereHelper.CanWriteAccess) targetAtmosphere.UpdateCache();
            return false;
        }
    }

    /// A local atmosphere under the sea drifts back to sea, not to the planet's air, and takes
    /// nothing from or gives nothing to the planet's budget: the sea refills whatever is pumped
    /// out.
    [HarmonyPatch(typeof(Atmosphere), TargetMethodName)]
    [UsedImplicitly]
    public static class Atmosphere_LerpToGlobalAtmosphere_Patch
    {
        private const string TargetMethodName = "LerpToGlobalAtmosphere";

        public static bool Prefix(Atmosphere __instance)
        {
            if (!SeaAtmosphere.TryGetWorldMix(__instance.WorldGrid, __instance.Volume,
                out var target))
                return true;
            float t = AtmosphereHelper.LerpRate();
            __instance.GasMixture.LerpGasses(ref target, t);
            __instance.GasMixture.LerpLiquids(ref target, t);
            return false;
        }
    }

    /// A floor drain under the open sea takes straight from the sea instead (see
    /// SeaAtmosphere.TryIntake).
    [HarmonyPatch(typeof(FloorDrain), nameof(FloorDrain.OnAtmosphericTick))]
    [UsedImplicitly]
    public static class FloorDrain_OnAtmosphericTick_Patch
    {
        public static bool Prefix(FloorDrain __instance) =>
            !(__instance.HasOpenGrid && SeaAtmosphere.TryIntake(__instance.Position,
                __instance.WorldGrid, __instance.PipeNetwork?.Atmosphere));
    }

    /// No liquid moves between two sea cells (see SeaAtmosphere.SeaToSea), nor from the sea into a
    /// cell whose gas is already at the sea's pressure (see SeaAtmosphere.SeaCanFill).
    [HarmonyPatch(typeof(AtmosphereHelper), nameof(AtmosphereHelper.DrainLiquids))]
    [UsedImplicitly]
    public static class AtmosphereHelper_DrainLiquids_Patch
    {
        public static bool Prefix(Atmosphere fromAtmos, Atmosphere toAtmos) =>
            fromAtmos == null || toAtmos == null
            || !SeaAtmosphere.SeaToSea(fromAtmos, toAtmos)
                && SeaAtmosphere.SeaCanFill(fromAtmos, toAtmos);
    }

    /// A local cell mixing with an untouched sea neighbour takes the sea's gas, not the planet's
    /// air. The game takes a global neighbour's share as a full cell of planet air
    /// (TakeGlobalMoles): ~1100 mol meant for 8000 L of gas. A sea cell's gas is a 40 L pocket, so
    /// every tick it was crammed with tens of mol more than it holds, up to ~1 MPa. It then never
    /// matched the sea (Atmosphere.IsCloseToGlobal): the game never retired it, and cloned its
    /// untouched neighbours, which did the same. Touched sea spread through the sea and stayed
    /// (13k+ cells). Air cells over and beside the sea took the same planet air from it, ~150 mol
    /// per tick per sea neighbour. What the mix gives back to such a neighbour goes to
    /// GiveToGlobal, which does nothing while the game keeps the planet's budget fixed
    /// (PlanetaryAtmosphereSimulation.IsGlobalInteraction is false): no patch needed there.
    [HarmonyPatch(typeof(Atmosphere), TargetMethodName)]
    [UsedImplicitly]
    public static class Atmosphere_TakeAtmospherePortion_Patch
    {
        private const string TargetMethodName = "TakeAtmospherePortion";

        /// The mix's pooled gas volume and gas, private in the game (checked by the game tests).
        internal const string MixVolumeField = "_totalMixInWorldVolume",
            MixGasField = "_totalMixInWorldGasMix";

        static readonly AccessTools.FieldRef<Atmosphere, VolumeLitres> MixVolume =
            AccessTools.FieldRefAccess<Atmosphere, VolumeLitres>(MixVolumeField);
        static readonly AccessTools.FieldRef<Atmosphere, GasMixture> MixGas =
            AccessTools.FieldRefAccess<Atmosphere, GasMixture>(MixGasField);

        public static bool Prefix(Atmosphere __instance, Atmosphere atmosphere, double takeScalar,
            VolumeLitres gasVolume)
        {
            if (!SeaAtmosphere.IsSeaReadOnly(atmosphere)) return true;
            MixVolume(__instance) += gasVolume;
            MixGas(__instance).Add(SeaAtmosphere.SeaGas(atmosphere, takeScalar));
            return false;
        }
    }

    /// A cell's wind pushes everything in it, the player included. It is written by the cell's own
    /// mix and also by every neighbour's (Atmosphere.CalculateDirectionVectorsMixInWorld adds to
    /// the neighbours' Direction), at any point in the tick, so damp every write: none when fully
    /// submerged, full at the surface (the game itself drops it in cells over 99 % liquid). None in
    /// the layer of air just over the sea either (see SeaAtmosphere.OverSea): whatever it gets is
    /// the sea's cold, not weather. Not on clients: they set the wind the server sends
    /// (AtmosphereHelper.ReadStatic) through this same setter, and the server has already damped
    /// it.
    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.Direction), MethodType.Setter)]
    [UsedImplicitly]
    public static class Atmosphere_Direction_Setter_Patch
    {
        public static void Prefix(Atmosphere __instance, ref Vector3 value)
        {
            if (Assets.Scripts.Networking.NetworkManager.IsClient) return;
            float fill = SeaAtmosphere.SeaCellFill(__instance);
            if (fill > 0f) value *= 1f - fill;
            else if (SeaAtmosphere.OverSea(__instance)) value = Vector3.zero;
        }
    }

    /// No boiling or condensing in the sea: its cells are held at the sea's state, and a phase
    /// change mid-tick (a drain just emptied the cell, the gas pocket briefly expands) would only
    /// make vapour, clouds and a pressure kick. Clearing Condensation also stops the fog effect
    /// (AtmosphericFog reads it). The same for the layer of cells just over the sea, chilled by it:
    /// no methane mist hanging over the surface.
    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.StateChange))]
    [UsedImplicitly]
    public static class Atmosphere_StateChange_Patch
    {
        public static bool Prefix(Atmosphere __instance)
        {
            if (SeaAtmosphere.SeaCellFill(__instance) <= 0f && !SeaAtmosphere.OverSea(__instance))
                return true;
            __instance.Condensation = false;
            return false;
        }
    }

    /// Keeps the game from drawing sea cells as liquid boxes (see SeaAtmosphere.HideSeaLiquid).
    [HarmonyPatch(typeof(AtmosphericsManager),
        nameof(AtmosphericsManager.CalculateLiquidAtmospheres))]
    [UsedImplicitly]
    public static class AtmosphericsManager_CalculateLiquidAtmospheres_Patch
    {
        public static void Postfix() =>
            SeaAtmosphere.HideSeaLiquid(AtmosphericsManager.LiquidAtmospheres);
    }

    /// The sea's state at the end of every atmospherics tick (see SeaAtmosphere.Settle).
    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.UpdateCache))]
    [UsedImplicitly]
    public static class Atmosphere_UpdateCache_Patch
    {
        public static void Prefix(Atmosphere __instance) => SeaAtmosphere.Settle(__instance);
    }

    /// The game's planet-wide liquid (terraforming), used for swimming, buoyancy, IsSubmerged,
    /// shorting and the underwater view: answer from the sea level, outside rooms. The game's own
    /// flat render of that liquid stays off (GlobalAtmosphereLiquid.IsRendered); the sea draws
    /// itself (SeaSurface).
    [HarmonyPatch(typeof(GlobalAtmosphereLiquid),
        nameof(GlobalAtmosphereLiquid.IsUnderGlobalLiquid))]
    [UsedImplicitly]
    public static class GlobalAtmosphereLiquid_IsUnderGlobalLiquid_Patch
    {
        public static bool Prefix(Vector3 pos, ref bool __result)
        {
            if (!SeaAtmosphere.IsUnder(pos)) return true;
            __result = !SeaAtmosphere.InRoom(pos);
            return false;
        }
    }

    /// How full of the planet-wide liquid a cell is. Items use it for the height they float up to
    /// (DynamicThing buoyancy, once IsUnderGlobalLiquid says they are in it): answer with the sea
    /// cell's fill, and none in a room cell: a seabed room holds only its own liquid, which the
    /// game reads from the room's atmosphere. The game's flat liquid render also calls it, but that
    /// stays off.
    [HarmonyPatch(typeof(GlobalAtmosphereLiquid),
        nameof(GlobalAtmosphereLiquid.GetWorldGridLiquidVolumeRatio))]
    [UsedImplicitly]
    public static class GlobalAtmosphereLiquid_GetWorldGridLiquidVolumeRatio_Patch
    {
        public static bool Prefix(WorldGrid wgrid, ref float __result)
        {
            float fill = SeaAtmosphere.CellFill(wgrid);
            if (fill <= 0f) return true;
            __result = RoomController.World?.GetRoom(wgrid) != null ? 0f : fill;
            return false;
        }
    }
}
