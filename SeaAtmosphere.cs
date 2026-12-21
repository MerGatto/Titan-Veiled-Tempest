using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Objects.Pipes;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine;

namespace TitanVT
{
    /// The methane seas as real atmosphere, not just a surface. Outdoor cells below the sea level
    /// (SeaLevel) read a sea atmosphere instead of the planet's air: liquid methane
    /// with a thin pocket of nitrogen (MaxFill) at the sea pressure, at sea temperature. Pumping a cell out lets it refill from
    /// the sea, an endless reservoir. The game's own global-liquid checks (swimming, buoyancy, IsSubmerged,
    /// shorting cables, drains and vents) are pointed at the same level.
    ///
    /// Every patch here does nothing unless Enabled: on worlds without sea data the game runs unchanged.
    public static class SeaAtmosphere
    {
        /// Real Titan seas are ~94 K, but the game's air here is 127-142 K, cooled to ~110 K in a Methane Tempest
        /// (weather.xml). The sea matches that storm air, so rain is no colder than the sea it falls into. At the
        /// surface (~147 kPa) the game's methane boils above ~123.7 K, so 110 K also leaves the sea, and what a
        /// drain lifts from it into a pipe, a wide margin before it boils. Deeper it only gets safer (hydrostatic
        /// pressure).
        public const float SeaTemperature = 110f;

        /// A cell's liquid level is rounded up to tenths, so a few shared atmospheres serve every cell.
        internal const int Steps = 10;
        /// Liquid share of a fully submerged cell; the rest is a thin nitrogen pocket at the sea pressure (40 L
        /// of a full 8000 L cell). A cell with more room than that is unstable: the game pours each cell's liquid
        /// into the gas of the cell below, ignoring its pressure, and squeezes that gas to megapascals. Kept just
        /// over the game's minimum gas volume (10 L) so a full cell never counts as overfull and spills upward.
        internal const float MaxFill = 0.995f;
        /// Cover-gas pressure if the planet's pressure can't be read.
        internal const double FallbackPressureKPa = 150;
        /// Weight of the methane above a submerged cell: ~450 kg/m³ at Titan's 1.35 m/s².
        internal const double HydrostaticKPaPerMetre = 0.45 * 1.35;

        static PressurekPa _ambient;
        static Atmosphere[] _readOnly;   // what an untouched sea cell reads, per fill step (Mode Global)
        static GasMixture[] _worldMix;   // what a local (Mode World) sea cell is filled with, per fill step

        /// True when the sea is built and its data belongs to the world that is loaded now.
        public static bool Enabled => _worldMix != null && SeaLevel.Active;

        /// Builds the shared sea atmospheres for the loaded world, or clears them if it has no sea.
        public static void Build()
        {
            _readOnly = null;
            _worldMix = null;
            if (!SeaLevel.Active) return;

            var ambient = _ambient = AmbientPressure();
            var temperature = new TemperatureKelvin(SeaTemperature);
            double worldScale = MoleHelper.GetInWorldVolumeMultiplier(Chemistry.GasType.LiquidMethane);
            var readOnly = new Atmosphere[Steps + 1];
            var worldMix = new GasMixture[Steps + 1];
            for (int s = 1; s <= Steps; s++)
            {
                float fill = MaxFill * s / Steps;
                var mix = Mix(fill, 1.0, AtmosphereHelper.AtmosphereMode.Global, ambient, temperature);
                mix.SetReadOnly(true);
                readOnly[s] = new Atmosphere
                {
                    Volume = Chemistry.GridVolume,
                    GasMixture = mix,
                    Mode = AtmosphereHelper.AtmosphereMode.Global
                };
                worldMix[s] = Mix(fill, worldScale, AtmosphereHelper.AtmosphereMode.World, ambient, temperature);
            }
            // On the main thread an atmosphere reports cached values (liquid volume always), and nothing ticks
            // these shared ones: fill their caches once from a worker thread, or the tablet and anything else
            // on the main thread sees no liquid and the cover gas spread over the whole cell.
            System.Threading.Tasks.Task.Run(() =>
            {
                for (int s = 1; s <= Steps; s++) readOnly[s].UpdateCache();
            }).Wait();

            _intakeLitresPerTick = Chemistry.LiquidPipeVolume.ToDouble() / worldScale;

            // Publish only once everything is filled in: Enabled turns true here.
            _readOnly = readOnly;
            _worldMix = worldMix;
            Debug.Log($"[TitanVT] sea atmosphere: {SeaTemperature} K, N2 at {ambient.ToDouble():F1} kPa");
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
        internal static GasMixture Mix(float fill, double liquidScale, AtmosphereHelper.AtmosphereMode mode, PressurekPa pressure, TemperatureKelvin temperature)
        {
            double grid = Chemistry.GridVolume.ToDouble();
            var liquid = IdealGas.Quantity(new VolumeLitres(grid * fill / liquidScale), Mole.MolarVolume(Chemistry.GasType.LiquidMethane));
            var gasVolume = new VolumeLitres(Math.Max(grid * (1 - fill), Atmosphere.GetMinimumGasVolume(mode).ToDouble()));
            var nitrogen = IdealGas.Quantity(pressure, gasVolume, temperature);
            return SeaMatter(liquid, nitrogen);
        }

        /// Liquid methane and nitrogen at the sea's temperature.
        internal static GasMixture SeaMatter(MoleQuantity liquidMethane, MoleQuantity nitrogen)
        {
            var mix = GasMixtureHelper.Create();
            mix.LiquidMethane = new Mole(Chemistry.GasType.LiquidMethane, liquidMethane, MoleEnergy.Zero);
            mix.Nitrogen = new Mole(Chemistry.GasType.Nitrogen, nitrogen, MoleEnergy.Zero);
            mix.TotalEnergy = new MoleEnergy(mix.HeatCapacity, new TemperatureKelvin(SeaTemperature));
            return mix;
        }

        /// Liquid share of the 2 m cell centred at `centre`, 0..1 (see SeaGrid.FillUnder).
        static float Fill(Vector3 centre) => SeaLevel.CellFill(centre);

        /// An outdoor cell just over the sea (its bottom less than one cell above the surface) that is not itself
        /// a sea cell. Once something (digging, a drain) makes local cells there, they trade gas and heat with the
        /// colder sea every tick and never match the planet's air again: the game then keeps them forever, spreads
        /// new ones along the surface, and draws their pressure differences as endless wind and condensing fog.
        public static bool OverSea(Atmosphere atmosphere)
        {
            if (!Enabled || atmosphere == null || atmosphere.Mode != AtmosphereHelper.AtmosphereMode.World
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

        /// Which shared sea atmosphere (1..Steps) a cell with this liquid share uses; 0 = none.
        static int StepOf(float fill) => SeaGrid.StepOf(fill, Steps);

        static int Step(WorldGrid grid) =>
            !Enabled || grid == WorldGrid.INVALID ? 0 : StepOf(Fill(grid.Value.ToVector3()));

        public static Atmosphere ReadOnly(WorldGrid grid)
        {
            var readOnly = _readOnly;   // once: Build clears it while worker threads may be reading
            if (readOnly == null) return null;
            int s = Step(grid);
            return s == 0 ? null : readOnly[s];
        }

        /// A fresh copy of the sea for a local atmosphere of `volume` at `grid`, or false if `grid` is dry.
        public static bool TryGetWorldMix(WorldGrid grid, VolumeLitres volume, out GasMixture mix)
        {
            var worldMix = _worldMix;   // once: Build clears it while worker threads may be reading
            int s = worldMix == null ? 0 : Step(grid);
            if (s == 0)
            {
                mix = default;
                return false;
            }
            mix = worldMix[s];   // struct: a copy
            mix.Scale((volume / Chemistry.GridVolume).ToDouble());
            return true;
        }

        public static bool IsUnder(Vector3 position) => Enabled && SeaLevel.IsUnder(position);

        /// How far above a point the room check also looks (m).
        const float FloorNudge = 0.01f;

        /// Whether a point is inside a room. Things resting on a floor (items, a player's feet) have their position
        /// on the floor surface, the boundary between the room cell and the floor's cell below; the game rounds a
        /// boundary point to either cell, and the floor's cell is never part of the room. So also check just above.
        public static bool InRoom(Vector3 position)
        {
            var rooms = RoomController.World;
            return rooms != null && (rooms.GetRoom(position) != null || rooms.GetRoom(position + Vector3.up * FloorNudge) != null);
        }

        /// Liquid share of the cell at `grid`, 0 where it is dry; geometry only (no room check).
        public static float CellFill(WorldGrid grid) => Enabled ? Fill(grid.Value.ToVector3()) : 0f;

        /// The game draws the liquid of every outdoor cell with an atmosphere of its own as a box (plus flow
        /// particles), from this list. Sea cells get one wherever something touched them, as patchy boxes that
        /// bob with each tick's flow: drop them, the sea surface and underwater tint draw the sea. Liquid above
        /// the sea and in rooms (a flooded seabed room) still draws the game's way. The list is only for drawing.
        public static void HideSeaLiquid(List<Atmosphere> liquidAtmospheres)
        {
            if (!Enabled) return;
            lock (liquidAtmospheres)
                liquidAtmospheres.RemoveAll(a => a != null && a.Room == null && Fill(a.WorldGrid.Value.ToVector3()) > 0f);
        }

        /// Pressure in the sea at a point: the air above plus the weight of the methane over it.
        public static PressurekPa PressureAt(Vector3 position) =>
            new PressurekPa(_ambient.ToDouble() + HydrostaticKPaPerMetre * SeaLevel.Depth(position));

        /// Liquid a floor drain takes in per tick, in pipe litres: what the game's drain takes from the world
        /// (Chemistry.LiquidPipeVolume world litres), in the pipe's measure.
        static double _intakeLitresPerTick;

        /// A floor drain under the open sea is an intake straight from the sea. It never touches the cells around
        /// it, so it makes no local atmospheres, picks up nothing from the air above and can't drain the sea.
        /// Each tick it tops the pipe up with sea liquid and holds the pipe's gas at the sea pressure at its depth,
        /// as an open pipe in the sea would. Returns false where it isn't one (dry ground, inside a room): there
        /// the game's own drain runs.
        /// `grid` is the cell the drain works on (its WorldGrid, from its CenterPosition): its Position lies on the
        /// floor surface and can fall in the cell below, outside the room it drains.
        public static bool TryIntake(Vector3 position, WorldGrid grid, Atmosphere pipe)
        {
            if (pipe == null || !IsUnder(position) || RoomController.World?.GetRoom(grid) != null) return false;
            double pressure = PressureAt(position).ToDouble();

            // Liquid, up to the share at which the game reads the sea pressure in the pipe.
            double share = IntakeLiquidShare(pressure);
            double litres = Math.Min(_intakeLitresPerTick, share * pipe.Volume.ToDouble() - pipe.TotalVolumeLiquids.ToDouble());
            if (litres > 0)
            {
                var liquid = IdealGas.Quantity(new VolumeLitres(litres), Mole.MolarVolume(Chemistry.GasType.LiquidMethane));
                pipe.Add(SeaMatter(liquid, MoleQuantity.Zero));
            }

            // Gas: the sea's nitrogen up to the sea pressure; anything above it goes back into the sea.
            double have = pipe.GasMixture.GetTotalMolesGasses.ToDouble();
            double want = IdealGas.Quantity(new PressurekPa(pressure), pipe.GetGasVolume(), pipe.Temperature).ToDouble();
            if (have > want) pipe.GasMixture.Scale(want / have, AtmosphereHelper.MatterState.Gas);
            else if (want > have) pipe.Add(SeaMatter(MoleQuantity.Zero, new MoleQuantity(want - have)));
            return true;
        }

        /// Liquid share of a pipe at which the game reads `pressureKPa` from its liquid:
        /// 10 / (1 - share) - 10 kPa (Atmosphere.LiquidPressureOffset).
        internal static double IntakeLiquidShare(double pressureKPa) => 1 - 10 / (pressureKPa + 10);

        /// Liquid share of an outdoor cell in the sea (0 = not a sea cell). Cells with structures in them (a drain,
        /// pipes, frames) are still open to the sea and count; rooms never do: a flooded seabed room keeps its own
        /// atmosphere.
        public static float SeaCellFill(Atmosphere atmosphere)
        {
            if (!Enabled || atmosphere == null || atmosphere.Mode != AtmosphereHelper.AtmosphereMode.World
                || atmosphere.Room != null) return 0f;
            return Fill(atmosphere.WorldGrid.Value.ToVector3());
        }

        /// Whether an atmosphere is sea: a local sea cell, or one of the shared ones untouched sea cells read
        /// (slot 0 of _readOnly is unused, hence > 0).
        public static bool IsSea(Atmosphere atmosphere) =>
            SeaCellFill(atmosphere) > 0f || IsSeaReadOnly(atmosphere);

        /// Whether an atmosphere is one of the shared ones untouched sea cells read.
        public static bool IsSeaReadOnly(Atmosphere atmosphere) =>
            atmosphere != null && atmosphere.Mode == AtmosphereHelper.AtmosphereMode.Global && Enabled
            && _readOnly is Atmosphere[] readOnly && Array.IndexOf(readOnly, atmosphere) > 0;

        /// `share` of the gas an untouched sea cell holds: its nitrogen pocket, at the sea's temperature.
        public static GasMixture SeaGas(Atmosphere readOnly, double share) =>
            SeaMatter(MoleQuantity.Zero, readOnly.GasMixture.Nitrogen.Quantity * share);

        /// Whether liquid would move from one sea cell to another. The game moves liquid between neighbouring
        /// cells every tick (down into the cell below, and level with the cells beside), but Settle already sets
        /// every sea cell's liquid: there is nothing for the game to move there, and what it moves only squeezes
        /// the receiving cell's gas. Liquid between the sea and anything else (rain, a tunnel, a pipe) still moves.
        public static bool SeaToSea(Atmosphere from, Atmosphere to) => SeaCellFill(from) > 0f && SeaCellFill(to) > 0f;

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
            var worldMix = _worldMix;   // once: Build clears it while worker threads may be reading
            float fill = worldMix == null ? 0f : SeaCellFill(atmosphere);
            if (fill <= 0f)
            {
                if (OverSea(atmosphere)) SettleOver(atmosphere);
                return;
            }
            var centre = atmosphere.WorldGrid.Value.ToVector3();

            var target = worldMix[StepOf(fill)];   // struct: a copy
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

        /// How far a local sea cell's liquid may be off the sea's and still count as sea, as a share of the sea's.
        /// Refilling at RefillPerTick, an emptied cell is back within this in ~16 ticks.
        const double SettledLiquidShare = 0.01;

        /// Whether a local sea cell is back to the sea, so the game can retire it (Atmosphere.IsCloseToGlobal);
        /// null for any other atmosphere, which the game judges itself. The game compares a cell's gas with the
        /// shared sea cell it would read, but those hold the nitrogen at the surface pressure for every depth,
        /// while Settle holds a local cell's at the sea pressure for its depth: deeper than ~40 m the difference
        /// alone kept the cell (and the neighbours it then cloned) alive for good. Nor would comparing at the
        /// depth's pressure do: each tick the cell first mixes with its untouched neighbours at the surface
        /// pressure, which pulls it short of its own by a share of the depth's. Settle sets the gas, the
        /// temperature and any stray liquid every tick, so all that tells a local sea cell from the sea is how
        /// much of the sea's liquid it holds (a drain, or a tunnel under the seabed, still pulling it out).
        public static bool? CloseToSea(Atmosphere atmosphere)
        {
            var worldMix = _worldMix;   // once: Build clears it while worker threads may be reading
            float fill = worldMix == null ? 0f : SeaCellFill(atmosphere);
            if (fill <= 0f) return null;
            var target = worldMix[StepOf(fill)];   // struct: a copy
            target.Scale((atmosphere.Volume / Chemistry.GridVolume).ToDouble());
            double want = target.GetTotalMolesLiquids.ToDouble();
            double have = atmosphere.GasMixture.GetTotalMolesLiquids.ToDouble();
            return Math.Abs(have - want) <= SettledLiquidShare * want;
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
    /// Not in a room (the Atmosphere constructor sets Room): a seabed room cell gets the planet's air, as the
    /// game's own clone gives it everywhere else, not the sea.
    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation), nameof(PlanetaryAtmosphereSimulation.CloneGlobalGasMix))]
    [UsedImplicitly]
    public static class PlanetaryAtmosphereSimulation_CloneGlobalGasMix_Patch
    {
        public static bool Prefix(Atmosphere targetAtmosphere)
        {
            if (targetAtmosphere.Room != null) return true;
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

    /// A floor drain under the open sea takes straight from the sea instead (see SeaAtmosphere.TryIntake).
    [HarmonyPatch(typeof(FloorDrain), nameof(FloorDrain.OnAtmosphericTick))]
    [UsedImplicitly]
    public static class FloorDrain_OnAtmosphericTick_Patch
    {
        public static bool Prefix(FloorDrain __instance) =>
            !(__instance.HasOpenGrid && SeaAtmosphere.TryIntake(__instance.Position, __instance.WorldGrid, __instance.PipeNetwork?.Atmosphere));
    }

    /// No liquid moves between two sea cells (see SeaAtmosphere.SeaToSea).
    [HarmonyPatch(typeof(AtmosphereHelper), nameof(AtmosphereHelper.DrainLiquids))]
    [UsedImplicitly]
    public static class AtmosphereHelper_DrainLiquids_Patch
    {
        public static bool Prefix(Atmosphere fromAtmos, Atmosphere toAtmos) => !SeaAtmosphere.SeaToSea(fromAtmos, toAtmos);
    }

    /// A local cell mixing with an untouched sea neighbour takes the sea's gas, not the planet's air. The game takes
    /// a global neighbour's share as a full cell of planet air (TakeGlobalMoles): ~1100 mol meant for 8000 L of gas.
    /// A sea cell's gas is a 40 L pocket, so every tick it was crammed with tens of mol more than it holds, up to
    /// ~1 MPa. It then never matched the sea (Atmosphere.IsCloseToGlobal, now judged by SeaAtmosphere.CloseToSea): the
    /// game never retired it, and cloned its untouched neighbours, which did the same. Touched sea spread through the sea and stayed (13k+ cells).
    /// Air cells over and beside the sea took the same planet air from it, ~150 mol per tick per sea neighbour.
    /// What the mix gives back to such a neighbour goes to GiveToGlobal, which does nothing while the game keeps
    /// the planet's budget fixed (PlanetaryAtmosphereSimulation.IsGlobalInteraction is false): no patch needed there.
    [HarmonyPatch(typeof(Atmosphere), "TakeAtmospherePortion")]
    [UsedImplicitly]
    public static class Atmosphere_TakeAtmospherePortion_Patch
    {
        /// The mix's pooled gas volume and gas, private in the game (checked by the game tests).
        internal const string MixVolumeField = "_totalMixInWorldVolume", MixGasField = "_totalMixInWorldGasMix";

        static readonly AccessTools.FieldRef<Atmosphere, VolumeLitres> MixVolume =
            AccessTools.FieldRefAccess<Atmosphere, VolumeLitres>(MixVolumeField);
        static readonly AccessTools.FieldRef<Atmosphere, GasMixture> MixGas =
            AccessTools.FieldRefAccess<Atmosphere, GasMixture>(MixGasField);

        public static bool Prefix(Atmosphere __instance, Atmosphere atmosphere, double takeScalar, VolumeLitres gasVolume)
        {
            if (!SeaAtmosphere.IsSeaReadOnly(atmosphere)) return true;
            MixVolume(__instance) += gasVolume;
            MixGas(__instance).Add(SeaAtmosphere.SeaGas(atmosphere, takeScalar));
            return false;
        }
    }

    /// A local sea cell counts as the sea once its liquid is back (see SeaAtmosphere.CloseToSea). The game asks
    /// this to retire a cell (Atmosphere.IsLive) and, before mixing, whether to clone its untouched neighbours.
    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.IsCloseToGlobal))]
    [UsedImplicitly]
    public static class Atmosphere_IsCloseToGlobal_Patch
    {
        public static bool Prefix(Atmosphere __instance, ref bool __result)
        {
            if (!(SeaAtmosphere.CloseToSea(__instance) is bool close)) return true;
            __result = close;
            return false;
        }
    }

    /// A cell's wind pushes everything in it, the player included. It is written by the cell's own mix and also
    /// by every neighbour's (Atmosphere.CalculateDirectionVectorsMixInWorld adds to the neighbours' Direction),
    /// at any point in the tick, so damp every write: none when fully submerged, full at the surface (the game
    /// itself drops it in cells over 99 % liquid). None in the layer of air just over the sea either (see
    /// SeaAtmosphere.OverSea): whatever it gets is the sea's cold, not weather.
    /// Not on clients: they set the wind the server sends (AtmosphereHelper.ReadStatic) through this same
    /// setter, and the server has already damped it.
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

    /// Keeps the game from drawing sea cells as liquid boxes (see SeaAtmosphere.HideSeaLiquid).
    [HarmonyPatch(typeof(AtmosphericsManager), nameof(AtmosphericsManager.CalculateLiquidAtmospheres))]
    [UsedImplicitly]
    public static class AtmosphericsManager_CalculateLiquidAtmospheres_Patch
    {
        public static void Postfix() => SeaAtmosphere.HideSeaLiquid(AtmosphericsManager.LiquidAtmospheres);
    }

    /// The sea's state at the end of every atmospherics tick (see SeaAtmosphere.Settle).
    [HarmonyPatch(typeof(Atmosphere), nameof(Atmosphere.UpdateCache))]
    [UsedImplicitly]
    public static class Atmosphere_UpdateCache_Patch
    {
        public static void Prefix(Atmosphere __instance) => SeaAtmosphere.Settle(__instance);
    }

    /// The game's planet-wide liquid (terraforming), used for swimming, buoyancy, IsSubmerged, shorting and the
    /// underwater view: answer from the sea level, outside rooms. The game's own flat render of that liquid stays
    /// off (GlobalAtmosphereLiquid.IsRendered); the sea draws itself (SeaSurface).
    [HarmonyPatch(typeof(GlobalAtmosphereLiquid), nameof(GlobalAtmosphereLiquid.IsUnderGlobalLiquid))]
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
    /// (DynamicThing buoyancy, once IsUnderGlobalLiquid says they are in it): answer with the sea cell's fill,
    /// and none in a room cell: a seabed room holds only its own liquid, which the game reads from the room's
    /// atmosphere. The game's flat liquid render also calls it, but that stays off.
    [HarmonyPatch(typeof(GlobalAtmosphereLiquid), nameof(GlobalAtmosphereLiquid.GetWorldGridLiquidVolumeRatio))]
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
