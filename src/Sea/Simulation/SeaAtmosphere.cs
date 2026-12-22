using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using TitanVT.Shared;
using UnityEngine;

namespace TitanVT.Sea.Simulation
{
    /// The methane seas as real atmosphere, not just a surface. Outdoor cells below the sea level
    /// (SeaLevel) read a sea atmosphere instead of the planet's air: liquid methane with a thin
    /// pocket of nitrogen (MaxFill) at the sea pressure, at sea temperature. Pumping a cell out
    /// lets it refill from the sea, an endless reservoir. The game's own global-liquid checks
    /// (swimming, buoyancy, IsSubmerged, shorting cables, drains and vents) are pointed at the same
    /// level. On worlds without sea data, the sea atmosphere patches leave the game unchanged.
    public static class SeaAtmosphere
    {
        /// Real Titan seas are ~94 K, but the game's air here is 127-142 K, cooled to ~110 K in a
        /// Methane Tempest (weather.xml). The sea matches that storm air, so rain is no colder than
        /// the sea it falls into. At the sea's pressure (PressureKPa) the game's methane boils
        /// above ~126 K, so 110 K also leaves the sea, and what a drain lifts from it into a pipe,
        /// a wide margin before it boils.
        public const float SeaTemperature = 110f;

        /// A cell's liquid level is rounded up to tenths, so a few shared atmospheres serve every
        /// cell.
        internal const int Steps = 10;
        /// Liquid share of a fully submerged cell; the rest is a thin nitrogen pocket at the sea
        /// pressure (40 L of a full 8000 L cell). A cell with more room than that is unstable: the
        /// game pours each cell's liquid into the gas of the cell below, ignoring its pressure, and
        /// squeezes that gas to megapascals. Kept just over the game's minimum gas volume (10 L) so
        /// a full cell never counts as overfull and spills upward.
        internal const float MaxFill = 0.995f;
        /// The sea's pressure, the same everywhere in it, at every depth and at any time of day. A
        /// little above the most the planet's air reaches (~164.5 kPa: its gas, which the game
        /// keeps fixed, at the 142 K of the day; every weather event only cools it), so the sea
        /// always pushes back on the air above it. No weight of methane is added for depth: the
        /// shared sea cells (one per fill step) can't hold a pressure per depth, and local cells at
        /// a different pressure than the shared ones around them never match them, so the game
        /// never retires them. Checked against TitanVT.xml and weather.xml by the game tests.
        public const double PressureKPa = 170;

        // what an untouched sea cell reads, per fill step (Mode Global)
        static Atmosphere[] _readOnly;
        // what a local (Mode World) sea cell is filled with, per fill step
        static GasMixture[] _worldMix;

        /// True when the sea is built and its data belongs to the world that is loaded now.
        public static bool Enabled => _worldMix != null && SeaLevel.Active;

        /// Builds the shared sea atmospheres for the loaded world, or clears them if it has no sea.
        public static void Build()
        {
            _readOnly = null;
            _worldMix = null;
            if (!SeaLevel.Active) return;

            var pressure = Pressure;
            var temperature = new TemperatureKelvin(SeaTemperature);
            double worldScale = MoleHelper.GetInWorldVolumeMultiplier(
                Chemistry.GasType.LiquidMethane);
            var readOnly = new Atmosphere[Steps + 1];
            var worldMix = new GasMixture[Steps + 1];
            for (int s = 1; s <= Steps; s++)
            {
                float fill = MaxFill * s / Steps;
                var mix = Mix(fill, 1.0, AtmosphereHelper.AtmosphereMode.Global,
                    pressure, temperature);
                mix.SetReadOnly(true);
                readOnly[s] = new Atmosphere
                {
                    Volume = Chemistry.GridVolume,
                    GasMixture = mix,
                    Mode = AtmosphereHelper.AtmosphereMode.Global
                };
                worldMix[s] = Mix(fill, worldScale, AtmosphereHelper.AtmosphereMode.World,
                    pressure, temperature);
            }
            // On the main thread an atmosphere reports cached values (liquid volume always), and
            // nothing ticks these shared ones: fill their caches once from a worker thread, or the
            // tablet and anything else on the main thread sees no liquid and the cover gas spread
            // over the whole cell.
            System.Threading.Tasks.Task.Run(() =>
            {
                for (int s = 1; s <= Steps; s++) readOnly[s].UpdateCache();
            }).Wait();

            _intakeLitresPerTick = Chemistry.LiquidPipeVolume.ToDouble() / worldScale;

            // Publish only once everything is filled in: Enabled turns true here.
            _readOnly = readOnly;
            _worldMix = worldMix;
            ModLog.Info($"sea atmosphere: {SeaTemperature} K, N2 at {PressureKPa} kPa");
        }

        /// One 2 m cell's worth of sea: `fill` of the cell is liquid as the atmosphere will count
        /// it (World cells scale liquid volume by `liquidScale`), the rest nitrogen at `pressure`.
        internal static GasMixture Mix(float fill, double liquidScale,
            AtmosphereHelper.AtmosphereMode mode, PressurekPa pressure,
            TemperatureKelvin temperature)
        {
            double grid = Chemistry.GridVolume.ToDouble();
            var liquid = IdealGas.Quantity(new VolumeLitres(grid * fill / liquidScale),
                Mole.MolarVolume(Chemistry.GasType.LiquidMethane));
            var nitrogen = IdealGas.Quantity(pressure,
                GasRoom(fill, Chemistry.GridVolume, mode), temperature);
            return SeaMatter(liquid, nitrogen);
        }

        /// The gas room the game gives a cell of `volume` that is `fill` liquid: what the liquid
        /// leaves, but never less than its minimum gas volume (Atmosphere.GetGasVolume; 10 L in a
        /// world cell).
        internal static VolumeLitres GasRoom(float fill, VolumeLitres volume,
            AtmosphereHelper.AtmosphereMode mode) =>
            new VolumeLitres(Math.Max(volume.ToDouble() * (1 - fill),
                Atmosphere.GetMinimumGasVolume(mode).ToDouble()));

        /// The sea for a local (World) atmosphere of `volume`, from `full`, the world mix of fill
        /// step `step` for a whole 2 m cell: its liquid scaled to the volume, and nitrogen at the
        /// sea pressure in the gas room the game gives that volume. Scaling the whole mix instead
        /// gives a cell smaller than the grid (cut by the terrain) its share of the full cell's 40
        /// L pocket, under the game's 10 L minimum: a full 1000 L cell got nitrogen for 5 L spread
        /// over 10 L, half the sea pressure, and stayed too far from the shared sea cells around it
        /// for the game to retire it.
        internal static GasMixture WorldMix(GasMixture full, int step, VolumeLitres volume)
        {
            var liquid = full.LiquidMethane.Quantity * (volume / Chemistry.GridVolume).ToDouble();
            var room = GasRoom(MaxFill * step / Steps, volume,
                AtmosphereHelper.AtmosphereMode.World);
            return SeaMatter(liquid,
                IdealGas.Quantity(Pressure, room, new TemperatureKelvin(SeaTemperature)));
        }

        /// Liquid methane and nitrogen at the sea's temperature.
        internal static GasMixture SeaMatter(MoleQuantity liquidMethane, MoleQuantity nitrogen)
        {
            var mix = GasMixtureHelper.Create();
            mix.LiquidMethane = new Mole(Chemistry.GasType.LiquidMethane, liquidMethane,
                MoleEnergy.Zero);
            mix.Nitrogen = new Mole(Chemistry.GasType.Nitrogen, nitrogen, MoleEnergy.Zero);
            mix.TotalEnergy = new MoleEnergy(mix.HeatCapacity,
                new TemperatureKelvin(SeaTemperature));
            return mix;
        }

        /// Liquid share of the 2 m cell centred at `centre`, 0..1 (see SeaGrid.FillUnder).
        static float Fill(Vector3 centre) => SeaLevel.CellFill(centre);

        /// An outdoor cell just over the sea (its bottom less than one cell above the surface) that
        /// is not itself a sea cell. Once something (digging, a drain) makes local cells there,
        /// they trade gas and heat with the colder sea every tick and never match the planet's air
        /// again: the game then keeps them forever, spreads new ones along the surface, and draws
        /// their pressure differences as endless wind and condensing fog.
        public static bool OverSea(Atmosphere atmosphere)
        {
            if (!Enabled || atmosphere == null
                || atmosphere.Mode != AtmosphereHelper.AtmosphereMode.World
                || atmosphere.Room != null) return false;
            var centre = atmosphere.WorldGrid.Value.ToVector3();
            // A 1 m channel can run through the half of the 2 m cell that misses its centre.
            if (SeaLevel.Flood?.Above(centre) == true) return Fill(centre) <= 0f;
            float level = SeaLevel.At(centre);
            return centre.y - 1f >= level && centre.y - 1f < level + 2f
                && Fill(centre + Vector3.down * 2f) > 0f;
        }

        /// Share of the way back to the planet's air the layer over the sea goes per atmospherics
        /// tick. Enough to outpace what the sea pulls in (a sixth or so of the difference per tick,
        /// from one of up to six neighbours), so the cell ends close enough to the planet's air for
        /// the game to retire it; gentle enough that a vent or heater right over the water still
        /// has some effect.
        const float AirRecoveryPerTick = 0.5f;

        /// The air over the sea drifts back to the planet's air (gases and temperature), undoing
        /// what the sea's cold and nitrogen push into it, so the game retires the cell like any
        /// other. Liquid in it (rain, condensate) is left to fall into the sea.
        static void SettleOver(Atmosphere atmosphere)
        {
            var air = PlanetaryAtmosphereSimulation.ReadOnlyGlobal(atmosphere.WorldGrid);
            var global = PlanetaryAtmosphereSimulation.GetGlobalGasMix();
            if (air == null || global == null || !(global.Volume.ToDouble() > 0)) return;
            // The copy carries no energy: take the temperature first, then set it back after the
            // lerp.
            double from = atmosphere.GasMixture.Temperature.ToDouble(),
                to = air.GasMixture.Temperature.ToDouble();
            var target = PlanetaryAtmosphereSimulation.GetGlobalGasMixCopy(
                AtmosphereHelper.MatterState.Gas);
            target.Scale((atmosphere.Volume / global.Volume).ToDouble());
            atmosphere.GasMixture.LerpGasses(ref target, AirRecoveryPerTick);
            double temperature = double.IsNaN(from) || from <= 0
                ? to
                : from + (to - from) * AirRecoveryPerTick;
            atmosphere.GasMixture.TotalEnergy = new MoleEnergy(atmosphere.GasMixture.HeatCapacity,
                new TemperatureKelvin(temperature));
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

        /// A fresh copy of the sea for a local atmosphere of `volume` at `grid`, or false if `grid`
        /// is dry.
        public static bool TryGetWorldMix(WorldGrid grid, VolumeLitres volume, out GasMixture mix)
        {
            var worldMix = _worldMix;   // once: Build clears it while worker threads may be reading
            int s = worldMix == null ? 0 : Step(grid);
            if (s == 0)
            {
                mix = default;
                return false;
            }
            mix = WorldMix(worldMix[s], s, volume);
            return true;
        }

        public static bool IsUnder(Vector3 position) => Enabled && SeaLevel.IsUnder(position);

        /// How far above a point the room check also looks (m).
        const float FloorNudge = 0.01f;

        /// Whether a point is inside a room. Things resting on a floor (items, a player's feet)
        /// have their position on the floor surface, the boundary between the room cell and the
        /// floor's cell below; the game rounds a boundary point to either cell, and the floor's
        /// cell is never part of the room. So also check just above.
        public static bool InRoom(Vector3 position)
        {
            var rooms = RoomController.World;
            return rooms != null && (rooms.GetRoom(position) != null
                || rooms.GetRoom(position + Vector3.up * FloorNudge) != null);
        }

        /// Liquid share of the cell at `grid`, 0 where it is dry; geometry only (no room check).
        public static float CellFill(WorldGrid grid) => Enabled ? Fill(grid.Value.ToVector3()) : 0f;

        /// The game draws the liquid of every outdoor cell with an atmosphere of its own as a box
        /// (plus flow particles), from this list. Sea cells get one wherever something touched
        /// them, as patchy boxes that bob with each tick's flow: drop them, the sea surface and
        /// underwater tint draw the sea. Liquid above the sea and in rooms (a flooded seabed room)
        /// still draws the game's way. The list is only for drawing.
        public static void HideSeaLiquid(List<Atmosphere> liquidAtmospheres)
        {
            if (!Enabled) return;
            lock (liquidAtmospheres)
                liquidAtmospheres.RemoveAll(a => a != null && a.Room == null
                    && Fill(a.WorldGrid.Value.ToVector3()) > 0f);
        }

        /// Pressure in the sea (PressureKPa).
        public static PressurekPa Pressure => new PressurekPa(PressureKPa);

        /// Liquid a floor drain takes in per tick, in pipe litres: what the game's drain takes from
        /// the world (Chemistry.LiquidPipeVolume world litres), in the pipe's measure.
        static double _intakeLitresPerTick;

        /// A floor drain under the open sea is an intake straight from the sea. It never touches
        /// the cells around it, so it makes no local atmospheres, picks up nothing from the air
        /// above and can't drain the sea. Each tick it tops the pipe up with sea liquid and holds
        /// the pipe's gas at the sea pressure, as an open pipe in the sea would. Returns false
        /// where it isn't one (dry ground, inside a room): there the game's own drain runs. `grid`
        /// is the cell the drain works on (its WorldGrid, from its CenterPosition): its Position
        /// lies on the floor surface and can fall in the cell below, outside the room it drains.
        public static bool TryIntake(Vector3 position, WorldGrid grid, Atmosphere pipe)
        {
            if (pipe == null || !IsUnder(position) || RoomController.World?.GetRoom(grid) != null)
                return false;
            double pressure = Pressure.ToDouble();

            // Liquid, up to the share at which the game reads the sea pressure in the pipe.
            double share = IntakeLiquidShare(pressure);
            double litres = Math.Min(_intakeLitresPerTick,
                share * pipe.Volume.ToDouble() - pipe.TotalVolumeLiquids.ToDouble());
            if (litres > 0)
            {
                var liquid = IdealGas.Quantity(new VolumeLitres(litres),
                    Mole.MolarVolume(Chemistry.GasType.LiquidMethane));
                pipe.Add(SeaMatter(liquid, MoleQuantity.Zero));
            }

            // Gas: the sea's nitrogen up to the sea pressure; anything above it goes back into the
            // sea.
            double have = pipe.GasMixture.GetTotalMolesGasses.ToDouble();
            double want = IdealGas.Quantity(new PressurekPa(pressure), pipe.GetGasVolume(),
                pipe.Temperature).ToDouble();
            if (have > want) pipe.GasMixture.Scale(want / have, AtmosphereHelper.MatterState.Gas);
            else if (want > have)
                pipe.Add(SeaMatter(MoleQuantity.Zero, new MoleQuantity(want - have)));
            return true;
        }

        /// Liquid share of a pipe at which the game reads `pressureKPa` from its liquid:
        /// 10 / (1 - share) - 10 kPa (Atmosphere.LiquidPressureOffset).
        internal static double IntakeLiquidShare(double pressureKPa) => 1 - 10 / (pressureKPa + 10);

        /// Liquid share of an outdoor cell in the sea (0 = not a sea cell). Cells with structures
        /// in them (a drain, pipes, frames) are still open to the sea and count; rooms never do: a
        /// flooded seabed room keeps its own atmosphere.
        public static float SeaCellFill(Atmosphere atmosphere)
        {
            if (!Enabled || atmosphere == null
                || atmosphere.Mode != AtmosphereHelper.AtmosphereMode.World
                || atmosphere.Room != null) return 0f;
            return Fill(atmosphere.WorldGrid.Value.ToVector3());
        }

        /// Whether an atmosphere is sea: a local sea cell, or one of the shared ones untouched sea
        /// cells read (slot 0 of _readOnly is unused, hence > 0).
        public static bool IsSea(Atmosphere atmosphere) =>
            SeaCellFill(atmosphere) > 0f || IsSeaReadOnly(atmosphere);

        /// Whether an atmosphere is one of the shared ones untouched sea cells read.
        public static bool IsSeaReadOnly(Atmosphere atmosphere) =>
            atmosphere != null && atmosphere.Mode == AtmosphereHelper.AtmosphereMode.Global
                && Enabled
            && _readOnly is Atmosphere[] readOnly && Array.IndexOf(readOnly, atmosphere) > 0;

        /// `share` of the gas an untouched sea cell holds: its nitrogen pocket, at the sea's
        /// temperature.
        public static GasMixture SeaGas(Atmosphere readOnly, double share) =>
            SeaMatter(MoleQuantity.Zero, readOnly.GasMixture.Nitrogen.Quantity * share);

        /// Whether liquid would move from one sea cell to another. The game moves liquid between
        /// neighbouring cells every tick (down into the cell below, and level with the cells
        /// beside), but Settle already sets every sea cell's liquid: there is nothing for the game
        /// to move there, and what it moves only squeezes the receiving cell's gas. Liquid between
        /// the sea and anything else (rain, a tunnel, a pipe) still moves.
        public static bool SeaToSea(Atmosphere from, Atmosphere to) =>
            SeaCellFill(from) > 0f && SeaCellFill(to) > 0f;

        /// Whether the sea may pour liquid into `to`, a cell that is not sea (a tunnel or room
        /// opening onto it). The game moves liquid into a cell whatever its pressure, squeezing the
        /// gas there into what room is left, and the sea refills every tick: a dead end below the
        /// level filled until its gas sat at tens of MPa. The sea pushes only as hard as its own
        /// pressure, so it stops once the gas it has to squeeze is at the sea's.
        public static bool SeaCanFill(Atmosphere from, Atmosphere to) =>
            SeaCellFill(from) <= 0f || SeaCellFill(to) > 0f || to.PressureGasses < Pressure;

        /// Share of the missing liquid a sea cell gets back per atmospherics tick.
        const float RefillPerTick = 0.25f;

        /// Last step of every atmospherics tick for an outdoor cell in the sea (CacheDataTask →
        /// UpdateCache, after mixing, devices and phase changes). The sea is authoritative there:
        /// the cell's gas is a pocket of a few hundred litres, and anything left to the simulation
        /// (a drain emptying the cell, liquid boiling into the pocket, the refill squeezing that
        /// vapour back) swings it by hundreds of kPa and flings whatever is nearby. So:
        /// - gas: the nitrogen at the sea pressure, filling whatever room the liquid
        ///   leaves; vapour and stray gases are taken back into the sea, and the pocket never drops
        ///   low enough for the methane to boil;
        /// - temperature: the sea's; the sea is an endless heat sink;
        /// - liquid: refills toward the sea level at RefillPerTick, so drains still pull it out;
        /// - wind: see the Direction setter patch.
        public static void Settle(Atmosphere atmosphere)
        {
            if (!AtmosphereHelper.CanWriteAccess
                || Assets.Scripts.Networking.NetworkManager.IsClient)
                return;
            var worldMix = _worldMix;   // once: Build clears it while worker threads may be reading
            float fill = worldMix == null ? 0f : SeaCellFill(atmosphere);
            if (fill <= 0f)
            {
                if (OverSea(atmosphere)) SettleOver(atmosphere);
                return;
            }
            int step = StepOf(fill);
            var target = WorldMix(worldMix[step], step, atmosphere.Volume);
            atmosphere.GasMixture.LerpLiquids(ref target, RefillPerTick);

            var temperature = new TemperatureKelvin(SeaTemperature);
            double have = target.GetTotalMolesGasses.ToDouble();
            if (have > 0)
            {
                var want = IdealGas.Quantity(Pressure, atmosphere.GetGasVolume(), temperature);
                target.Scale(want.ToDouble() / have, AtmosphereHelper.MatterState.Gas);
                atmosphere.GasMixture.LerpGasses(ref target, 1f);
            }
            atmosphere.GasMixture.TotalEnergy = new MoleEnergy(
                atmosphere.GasMixture.HeatCapacity, temperature);
        }
    }
}
