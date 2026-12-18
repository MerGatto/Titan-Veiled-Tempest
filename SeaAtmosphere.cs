using System;
using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Objects.Pipes;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine;

namespace TitanVT
{
    /// Prototype: the methane seas as real atmosphere, not just a surface. Outdoor cells below the sea level
    /// (SeaLevel) read a sea atmosphere instead of the planet's air: liquid methane
    /// with nitrogen gas (MaxFill) at the sea pressure, at sea temperature. Pumping a cell out lets it refill from
    /// the sea, an endless reservoir. The game's own global-liquid checks (swimming, buoyancy, IsSubmerged,
    /// shorting cables, drains and vents) are pointed at the same level.
    public static class SeaAtmosphere
    {
        /// Real Titan seas are ~94 K. Colder than the air (127-142 K), so the methane stays liquid at modest
        /// cover-gas pressure: the game's methane boils above ~25 kPa at 95 K, above ~200 kPa at 127 K.
        public const float SeaTemperature = 95f;

        /// A cell's liquid level is rounded up to tenths, so a few shared atmospheres serve every cell.
        const int Steps = 10;
        /// Liquid share of a fully submerged cell; the rest is nitrogen gas. Titan's seas hold ~10-20 % dissolved
        /// nitrogen, but the game has no solubility and its liquid nitrogen boils above ~82 K at Titan's pressure
        /// (while methane freezes below 81.5 K), so the sea's nitrogen is carried as gas mixed through every cell.
        const float MaxFill = 0.85f;
        /// Cover-gas pressure if the planet's pressure can't be read.
        const double FallbackPressureKPa = 150;
        /// Weight of the methane above a submerged cell: ~450 kg/m³ at Titan's 1.35 m/s².
        const double HydrostaticKPaPerMetre = 0.45 * 1.35;

        static PressurekPa _ambient;

        static bool _built;
        static WorldSetting _world;   // the world the sea was built for

        /// Built for the world that is loaded now: never carried over to another world.
        static bool Live => _built && ReferenceEquals(WorldSetting.Current, _world);
        static Atmosphere[] _readOnly;   // what an untouched sea cell reads, per fill step (Mode Global)
        static GasMixture[] _worldMix;   // what a local (Mode World) sea cell is filled with, per fill step

        public static bool Enabled => Live;

        public static void Build()
        {
            _built = false;
            _world = null;
            _readOnly = null;
            _worldMix = null;
            if (!SeaLevel.Active) return;

            var ambient = _ambient = AmbientPressure();
            var temperature = new TemperatureKelvin(SeaTemperature);
            double worldScale = MoleHelper.GetInWorldVolumeMultiplier(Chemistry.GasType.LiquidMethane);
            _readOnly = new Atmosphere[Steps + 1];
            _worldMix = new GasMixture[Steps + 1];
            for (int s = 1; s <= Steps; s++)
            {
                float fill = MaxFill * s / Steps;
                var mix = Mix(fill, 1.0, AtmosphereHelper.AtmosphereMode.Global, ambient, temperature);
                mix.SetReadOnly(true);
                _readOnly[s] = new Atmosphere
                {
                    Volume = Chemistry.GridVolume,
                    GasMixture = mix,
                    Mode = AtmosphereHelper.AtmosphereMode.Global
                };
                _worldMix[s] = Mix(fill, worldScale, AtmosphereHelper.AtmosphereMode.World, ambient, temperature);
            }
            // On the main thread an atmosphere reports cached values (liquid volume always), and nothing ticks
            // these shared ones: fill their caches once from a worker thread, or the tablet and anything else
            // on the main thread sees no liquid and the cover gas spread over the whole cell.
            var shared = _readOnly;
            System.Threading.Tasks.Task.Run(() =>
            {
                for (int s = 1; s <= Steps; s++) shared[s].UpdateCache();
            }).Wait();
            _world = WorldSetting.Current;
            _built = true;

            var full = _worldMix[Steps];
            Debug.Log($"[TitanVT] sea atmosphere: {SeaTemperature} K, N2 at {ambient.ToDouble():F1} kPa, " +
                      $"{full.LiquidMethane.Quantity.ToDouble():F0} mol liquid methane + {full.Nitrogen.Quantity.ToDouble():F1} mol N2 per full cell " +
                      $"(in-world liquid scale {worldScale:F2}), methane boils above " +
                      $"{MoleHelper.EvaporationPressure(Chemistry.GasType.LiquidMethane, temperature).ToDouble():F1} kPa; " +
                      $"shared full cell as the main thread sees it: {shared[Steps].TotalVolumeLiquids.ToDouble():F0} L liquid, " +
                      $"{shared[Steps].PressureGassesAndLiquids.ToDouble():F1} kPa");
        }

        static PressurekPa AmbientPressure()
        {
            try
            {
                var air = PlanetaryAtmosphereSimulation.ReadOnlyGlobal(new WorldGrid(Vector3.zero));
                if (air != null)
                {
                    var p = IdealGas.Pressure(air.GasMixture.GetTotalMolesGasses, air.GasMixture.Temperature, air.Volume).ToDouble();
                    if (p > 1 && !double.IsNaN(p) && !double.IsInfinity(p)) return new PressurekPa(p);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[TitanVT] could not read the planet's pressure: " + e.Message);
            }
            return new PressurekPa(FallbackPressureKPa);
        }

        /// One 2 m cell's worth of sea: `fill` of the cell is liquid as the atmosphere will count it
        /// (World cells scale liquid volume by `liquidScale`), the rest nitrogen at `pressure`.
        static GasMixture Mix(float fill, double liquidScale, AtmosphereHelper.AtmosphereMode mode, PressurekPa pressure, TemperatureKelvin temperature)
        {
            double grid = Chemistry.GridVolume.ToDouble();
            var liquid = IdealGas.Quantity(new VolumeLitres(grid * fill / liquidScale), Mole.MolarVolume(Chemistry.GasType.LiquidMethane));
            var gasVolume = new VolumeLitres(Math.Max(grid * (1 - fill), Atmosphere.GetMinimumGasVolume(mode).ToDouble()));
            var nitrogen = IdealGas.Quantity(pressure, gasVolume, temperature);

            var mix = GasMixtureHelper.Create();
            mix.LiquidMethane = new Mole(Chemistry.GasType.LiquidMethane, liquid, MoleEnergy.Zero);
            mix.Nitrogen = new Mole(Chemistry.GasType.Nitrogen, nitrogen, MoleEnergy.Zero);
            mix.TotalEnergy = new MoleEnergy(mix.HeatCapacity, temperature);
            return mix;
        }

        /// Liquid share of the 2 m cell centred at `centre`, 0..1. None where the column's ground is at or above
        /// the level (the bank the level field reaches onto); in a cell the original ground cuts through, only the
        /// part above the ground counts. A cell wholly below the original ground was dug out and fills from the bottom.
        static float Fill(Vector3 centre)
        {
            float level = SeaLevel.At(centre);
            if (float.IsNaN(level)) return 0f;
            float ground = SeaLevel.Ground(centre);
            if (ground >= level) return 0f;
            float bottom = centre.y - 1f;
            if (centre.y + 1f > ground) bottom = Mathf.Max(bottom, ground);
            return Mathf.Clamp01((level - bottom) * 0.5f);
        }

        /// An outdoor cell just over the sea (its bottom less than one cell above the surface) that is not itself
        /// a sea cell. Once something (digging, a drain) makes local cells there, they trade gas and heat with the
        /// 95 K sea every tick and never match the planet's air again: the game then keeps them forever, spreads
        /// new ones along the surface, and draws their pressure differences as endless wind and condensing fog.
        public static bool OverSea(Atmosphere atmosphere)
        {
            if (!Live || atmosphere == null || atmosphere.Mode != AtmosphereHelper.AtmosphereMode.World
                || atmosphere.Room != null) return false;
            var centre = atmosphere.WorldGrid.Value.ToVector3();
            float level = SeaLevel.WetAt(centre);
            return !float.IsNaN(level) && Fill(centre) <= 0f && centre.y - 1f < level + 2f;
        }

        /// Share of the way back to the planet's air the layer over the sea goes per atmospherics tick. Enough to
        /// outpace what the sea pulls in (a sixth or so of the difference per tick, from one of up to six
        /// neighbours), so the cell ends close enough to the planet's air for the game to retire it; gentle enough
        /// that a vent or heater right over the water still has some effect.
        const float AirRecoveryPerTick = 0.5f;

        /// The air over the sea drifts back to the planet's air (gases and temperature), undoing what the sea's
        /// cold and nitrogen push into it, so the game retires the cell like any other. Liquid in it (rain,
        /// condensate) is left to fall into the sea.
        static void SettleOver(Atmosphere atmosphere)
        {
            var air = PlanetaryAtmosphereSimulation.ReadOnlyGlobal(atmosphere.WorldGrid);
            var global = PlanetaryAtmosphereSimulation.GetGlobalGasMix();
            if (air == null || global == null || !(global.Volume.ToDouble() > 0)) return;
            // The copy carries no energy: take the temperature first, then set it back after the lerp.
            double from = atmosphere.GasMixture.Temperature.ToDouble(), to = air.GasMixture.Temperature.ToDouble();
            var target = PlanetaryAtmosphereSimulation.GetGlobalGasMixCopy(AtmosphereHelper.MatterState.Gas);
            target.Scale((atmosphere.Volume / global.Volume).ToDouble());
            atmosphere.GasMixture.LerpGasses(ref target, AirRecoveryPerTick);
            double temperature = double.IsNaN(from) || from <= 0 ? to : from + (to - from) * AirRecoveryPerTick;
            atmosphere.GasMixture.TotalEnergy = new MoleEnergy(atmosphere.GasMixture.HeatCapacity, new TemperatureKelvin(temperature));
        }

        static int Step(WorldGrid grid)
        {
            if (!Live || grid == WorldGrid.INVALID) return 0;
            float fill = Fill(grid.Value.ToVector3());
            return fill <= 0f ? 0 : Mathf.Clamp(Mathf.CeilToInt(fill * Steps), 1, Steps);
        }

        public static Atmosphere ReadOnly(WorldGrid grid)
        {
            int s = Step(grid);
            return s == 0 ? null : _readOnly[s];
        }

        /// A fresh copy of the sea for a local atmosphere of `volume` at `grid`, or false if `grid` is dry.
        public static bool TryGetWorldMix(WorldGrid grid, VolumeLitres volume, out GasMixture mix)
        {
            int s = Step(grid);
            if (s == 0)
            {
                mix = default;
                return false;
            }
            mix = _worldMix[s];   // struct: a copy
            mix.Scale((volume / Chemistry.GridVolume).ToDouble());
            return true;
        }

        public static bool IsUnder(Vector3 position) => Live && SeaLevel.IsUnder(position);

        public static float CellFill(WorldGrid grid) => Live ? Fill(grid.Value.ToVector3()) : 0f;

        /// The game draws the liquid of every outdoor cell with an atmosphere of its own as a box (plus flow
        /// particles), from this list. Sea cells get one wherever something touched them, as patchy boxes that
        /// bob with each tick's flow: drop them, the sea surface and underwater tint draw the sea. Liquid above
        /// the sea and in rooms (a flooded seabed room) still draws the game's way. The list is only for drawing.
        public static void HideSeaLiquid(System.Collections.Generic.List<Atmosphere> liquidAtmospheres)
        {
            if (!Live) return;
            lock (liquidAtmospheres)
                liquidAtmospheres.RemoveAll(a => a != null && a.Room == null && Fill(a.WorldGrid.Value.ToVector3()) > 0f);
        }

        /// Pressure in the sea at a point: the air above plus the weight of the methane over it.
        public static PressurekPa PressureAt(Vector3 position) =>
            new PressurekPa(_ambient.ToDouble() + HydrostaticKPaPerMetre * SeaLevel.Depth(position));

        [ThreadStatic] static double _intakePressure;   // kPa while a floor drain under the sea ticks, else 0

        /// The game's floor drain moves liquid into its pipe every tick until the pipe is brim-full (12 MPa by the
        /// game's liquid pressure curve): fine for a puddle that runs dry, not for an endless sea. Under the sea it
        /// works as an open intake instead: it fills the pipe only up to the sea pressure at its depth.
        public static void BeginIntake(Vector3 position) =>
            _intakePressure = Live && SeaLevel.IsUnder(position) ? PressureAt(position).ToDouble() : 0;

        public static void EndIntake() => _intakePressure = 0;

        public static void CapIntake(Atmosphere from, Atmosphere to, ref VolumeLitres maxVolumeToMove)
        {
            if (_intakePressure <= 0 || from == null || to == null) return;
            if (to.PressureGasses.ToDouble() >= _intakePressure)
            {
                maxVolumeToMove = VolumeLitres.Zero;
                return;
            }
            // Liquid share at which the game reads this pressure in a pipe: 10 / (1 - share) - 10 kPa
            // (Atmosphere.LiquidPressureOffset).
            double share = 1 - 10 / (_intakePressure + 10);
            double room = share * to.Volume.ToDouble() - to.TotalVolumeLiquids.ToDouble();
            double scale = from.LiquidWorldVolumeScale / to.LiquidWorldVolumeScale;
            maxVolumeToMove = new VolumeLitres(Math.Max(0, Math.Min(maxVolumeToMove.ToDouble(), room * scale)));
        }

        /// Liquid share of an outdoor cell in the sea (0 = not a sea cell). Cells with structures in them (a drain,
        /// pipes, frames) are still open to the sea and count; rooms never do: a flooded seabed room keeps its own
        /// atmosphere.
        public static float SeaCellFill(Atmosphere atmosphere)
        {
            if (!Live || atmosphere == null || atmosphere.Mode != AtmosphereHelper.AtmosphereMode.World
                || atmosphere.Room != null) return 0f;
            return Fill(atmosphere.WorldGrid.Value.ToVector3());
        }

        /// Share of the missing liquid a sea cell gets back per atmospherics tick.
        const float RefillPerTick = 0.25f;

        /// Last step of every atmospherics tick for an outdoor cell in the sea (CacheDataTask → UpdateCache,
        /// after mixing, devices and phase changes). The sea is authoritative there: the cell's gas is a pocket
        /// of a few hundred litres, and anything left to the simulation (a drain emptying the cell, liquid
        /// boiling into the pocket, the refill squeezing that vapour back) swings it by hundreds of kPa and
        /// flings whatever is nearby. So:
        /// - gas: the nitrogen at the sea pressure for this depth, filling whatever room the liquid
        ///   leaves; vapour and stray gases are taken back into the sea, and the pocket never drops low enough
        ///   for the methane to boil;
        /// - temperature: the sea's; the sea is an endless heat sink;
        /// - liquid: refills toward the sea level at RefillPerTick, so drains still pull it out;
        /// - wind: see the Direction setter patch.
        public static void Settle(Atmosphere atmosphere)
        {
            if (!AtmosphereHelper.CanWriteAccess || Assets.Scripts.Networking.NetworkManager.IsClient) return;
            float fill = SeaCellFill(atmosphere);
            if (fill <= 0f)
            {
                if (OverSea(atmosphere)) SettleOver(atmosphere);
                return;
            }
            var centre = atmosphere.WorldGrid.Value.ToVector3();

            int step = Mathf.Clamp(Mathf.CeilToInt(fill * Steps), 1, Steps);
            var target = _worldMix[step];   // struct: a copy
            target.Scale((atmosphere.Volume / Chemistry.GridVolume).ToDouble());
            atmosphere.GasMixture.LerpLiquids(ref target, RefillPerTick);

            var temperature = new TemperatureKelvin(SeaTemperature);
            double have = target.GetTotalMolesGasses.ToDouble();
            if (have > 0)
            {
                var want = IdealGas.Quantity(PressureAt(centre), atmosphere.GetGasVolume(), temperature);
                target.Scale(want.ToDouble() / have, AtmosphereHelper.MatterState.Gas);
                atmosphere.GasMixture.LerpGasses(ref target, 1f);
            }
            atmosphere.GasMixture.TotalEnergy = new MoleEnergy(atmosphere.GasMixture.HeatCapacity, temperature);
        }
    }

    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation), nameof(PlanetaryAtmosphereSimulation.CreateGlobalAtmosphere))]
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
    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation), nameof(PlanetaryAtmosphereSimulation.ReadOnlyGlobal))]
    [UsedImplicitly]
    public static class PlanetaryAtmosphereSimulation_ReadOnlyGlobal_Patch
    {
        public static void Postfix(WorldGrid wGrid, ref Atmosphere __result)
        {
            var sea = SeaAtmosphere.ReadOnly(wGrid);
            if (sea != null) __result = sea;
        }
    }

    /// A local atmosphere created under the sea (a drain, vent or pump touching the outside) starts as sea.
    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation), nameof(PlanetaryAtmosphereSimulation.CloneGlobalGasMix))]
    [UsedImplicitly]
    public static class PlanetaryAtmosphereSimulation_CloneGlobalGasMix_Patch
    {
        public static bool Prefix(Atmosphere targetAtmosphere)
        {
            if (!SeaAtmosphere.TryGetWorldMix(targetAtmosphere.WorldGrid, targetAtmosphere.Volume, out var mix)) return true;
            targetAtmosphere.GasMixture.Set(mix);
            // Neighbour cells are cloned mid-mix and may wait before their first tick: cache them now (worker
            // thread only; on the main thread the cache would read back its own stale values).
            if (AtmosphereHelper.CanWriteAccess) targetAtmosphere.UpdateCache();
            return false;
        }
    }

    /// A local atmosphere under the sea drifts back to sea, not to the planet's air, and takes nothing from or
    /// gives nothing to the planet's budget: the sea refills whatever is pumped out.
    [HarmonyPatch(typeof(Atmosphere), "LerpToGlobalAtmosphere")]
    [UsedImplicitly]
    public static class Atmosphere_LerpToGlobalAtmosphere_Patch
    {
        public static bool Prefix(Atmosphere __instance)
        {
            if (!SeaAtmosphere.TryGetWorldMix(__instance.WorldGrid, __instance.Volume, out var target)) return true;
            float t = AtmosphereHelper.LerpRate();
            __instance.GasMixture.LerpGasses(ref target, t);
            __instance.GasMixture.LerpLiquids(ref target, t);
            return false;
        }
    }

    [HarmonyPatch(typeof(FloorDrain), nameof(FloorDrain.OnAtmosphericTick))]
    [UsedImplicitly]
    public static class FloorDrain_OnAtmosphericTick_Patch
    {
        public static void Prefix(FloorDrain __instance) => SeaAtmosphere.BeginIntake(__instance.Position);

        // A finalizer runs even if the tick throws, so the cap never leaks to other liquid moves on this thread.
        public static void Finalizer() => SeaAtmosphere.EndIntake();
    }

    [HarmonyPatch(typeof(AtmosphereHelper), nameof(AtmosphereHelper.DrainLiquids))]
    [UsedImplicitly]
    public static class AtmosphereHelper_DrainLiquids_Patch
    {
        public static void Prefix(Atmosphere fromAtmos, Atmosphere toAtmos, ref VolumeLitres maxVolumeToMove) =>
            SeaAtmosphere.CapIntake(fromAtmos, toAtmos, ref maxVolumeToMove);
    }

    /// A cell's wind pushes everything in it, the player included. It is written by the cell's own mix and also
    /// by every neighbour's (Atmosphere.CalculateDirectionVectorsMixInWorld adds to the neighbours' Direction),
    /// at any point in the tick, so damp every write: none when fully submerged, full at the surface (the game
    /// itself drops it in cells over 99 % liquid). None in the layer of air just over the sea either (see
    /// SeaAtmosphere.OverSea): whatever it gets is the sea's cold, not weather.
    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.Direction), MethodType.Setter)]
    [UsedImplicitly]
    public static class Atmosphere_Direction_Setter_Patch
    {
        public static void Prefix(Atmosphere __instance, ref Vector3 value)
        {
            float fill = SeaAtmosphere.SeaCellFill(__instance);
            if (fill > 0f) value *= 1f - fill;
            else if (SeaAtmosphere.OverSea(__instance)) value = Vector3.zero;
        }
    }

    /// No boiling or condensing in the sea: its cells are held at the sea's state, and a phase change mid-tick
    /// (a drain just emptied the cell, the gas pocket briefly expands) would only make vapour, clouds and a
    /// pressure kick. Clearing Condensation also stops the fog effect (AtmosphericFog reads it). The same for the
    /// layer of cells just over the sea, chilled by it: no methane mist hanging over the surface.
    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.StateChange))]
    [UsedImplicitly]
    public static class Atmosphere_StateChange_Patch
    {
        public static bool Prefix(Atmosphere __instance)
        {
            if (SeaAtmosphere.SeaCellFill(__instance) <= 0f && !SeaAtmosphere.OverSea(__instance)) return true;
            __instance.Condensation = false;
            return false;
        }
    }

    /// The sea's state at the end of every atmospherics tick (see SeaAtmosphere.Settle).
    [HarmonyPatch(typeof(AtmosphericsManager), nameof(AtmosphericsManager.CalculateLiquidAtmospheres))]
    [UsedImplicitly]
    public static class AtmosphericsManager_CalculateLiquidAtmospheres_Patch
    {
        public static void Postfix() => SeaAtmosphere.HideSeaLiquid(AtmosphericsManager.LiquidAtmospheres);
    }

    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.UpdateCache))]
    [UsedImplicitly]
    public static class Atmosphere_UpdateCache_Patch
    {
        public static void Prefix(Atmosphere __instance) => SeaAtmosphere.Settle(__instance);
    }

    /// The game's planet-wide liquid (terraforming), used for swimming, buoyancy, IsSubmerged, shorting and the
    /// underwater view: answer from the sea level. Its flat render stays off (GlobalAtmosphereLiquid.IsRendered).
    [HarmonyPatch(typeof(GlobalAtmosphereLiquid), nameof(GlobalAtmosphereLiquid.IsUnderGlobalLiquid))]
    [UsedImplicitly]
    public static class GlobalAtmosphereLiquid_IsUnderGlobalLiquid_Patch
    {
        public static bool Prefix(Vector3 pos, ref bool __result)
        {
            if (!SeaAtmosphere.IsUnder(pos)) return true;
            __result = RoomController.World?.GetRoom(pos) == null;
            return false;
        }
    }

    [HarmonyPatch(typeof(GlobalAtmosphereLiquid), nameof(GlobalAtmosphereLiquid.GetWorldGridLiquidVolumeRatio))]
    [UsedImplicitly]
    public static class GlobalAtmosphereLiquid_GetWorldGridLiquidVolumeRatio_Patch
    {
        public static bool Prefix(WorldGrid wgrid, ref float __result)
        {
            float fill = SeaAtmosphere.CellFill(wgrid);
            if (fill <= 0f) return true;
            __result = fill;
            return false;
        }
    }
}
