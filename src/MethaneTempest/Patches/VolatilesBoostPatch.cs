using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using HarmonyLib;
using JetBrains.Annotations;
using TitanVT.Shared;
using UnityEngine;
using Weather;

namespace TitanVT.MethaneTempest.Patches
{
    /// <summary>
    /// "Pressure-holding" methane tempest: while TitanMethaneTempest cools the planet, Volatiles
    /// are fed into the global atmosphere so the outdoor pressure stays at its no-rain value minus
    /// a small storm-front dip. The game condenses gas by total pressure, so the cooled air sits
    /// right at the condensation point and keeps raining Volatiles into the clouds while the boost
    /// tops the gas up again.
    ///
    /// Outside the rain, the total Volatiles (gas, liquid, clouds, ice caps) go back to the world's
    /// starting amount. The planet's pressure therefore never rises above normal, which keeps the
    /// night temperature (127 K) above the condensation point (about 123.7 K at 147 kPa).
    /// </summary>
    [HarmonyPatch(typeof(PlanetaryAtmosphereSimulation),
        nameof(PlanetaryAtmosphereSimulation.TickPlanetarySimulation))]
    [UsedImplicitly]
    public static class PlanetaryAtmosphereSimulation_TickPlanetarySimulation_Patch
    {
        // Pressure dip below the no-rain pressure while it rains, in kPa.
        private const double RainPressureDipKPa = 8.0;

        // Safety cap on all Volatiles on the planet during rain, as a multiple of the starting
        // amount.
        private const double MaxVolatilesMultiplier = 10.0;

        private static readonly int MethaneTempestHash = Animator.StringToHash(
            WeatherConstants.TitanMethaneTempestId);

        // Log the planet's state every this many ticks while it rains (a tick is about 0.5 s).
        private const int LogEveryTicks = 20;

        private static GlobalAtmosphereData _baseData;
        private static double _baseVolatiles;

        private static int _logTick;
        private static double _rainedOutSinceLog;

        // Planetary reservoirs that hold methane besides the global gas mix. They are private in
        // the game.
        private static readonly System.Reflection.FieldInfo[] ReservoirInfos =
        {
            AccessTools.Field(typeof(PlanetaryAtmosphereSimulation),
                WeatherConstants.LiquidCloudsField),
            AccessTools.Field(typeof(PlanetaryAtmosphereSimulation),
                WeatherConstants.IceCloudsField),
            AccessTools.Field(typeof(PlanetaryAtmosphereSimulation), WeatherConstants.IceCapsField)
        };

        private static readonly Chemistry.GasType[] VolatileTypes = { Chemistry.GasType.Methane,
            Chemistry.GasType.LiquidMethane };

        public static void Prefix()
        {
            if (WorldManager.CurrentWorldId != TitanWorld.Id)
                return;

            GlobalGasMix global = PlanetaryAtmosphereSimulation.GetGlobalGasMix();
            GlobalAtmosphereData data = WorldSetting.Current?.Data?.GlobalAtmosphereData;
            if (global == null || data == null)
                return;

            if (!ReferenceEquals(data, _baseData))
            {
                // The world's starting amount, in the same units as the live global mix.
                _baseVolatiles = TotalVolatiles(GlobalGasMix.Create(data));
                _baseData = data;
            }
            if (_baseVolatiles <= 0.0)
                return;

            // Order matters for trimming: outdoor gas first, then liquid on the ground, then clouds
            // and caps.
            var reservoirs = new GlobalGasMix[1 + ReservoirInfos.Length];
            reservoirs[0] = global;
            for (int i = 0; i < ReservoirInfos.Length; i++)
                reservoirs[i + 1] = ReservoirInfos[i]?.GetValue(null) as GlobalGasMix;

            double total = 0.0;
            foreach (GlobalGasMix mix in reservoirs)
                total += TotalVolatiles(mix);

            // Vanilla stores condensation heat forever and only gives it back when the liquid
            // evaporates. The boost replaces condensed gas and the cleanup deletes the extra
            // liquid, so that heat would pile up rain after rain (+18 K in a test save). Keep it at
            // zero on this world; this also repairs saves that already carry it. Without the boost,
            // dust-storm condensation and the evaporation afterwards roughly cancel out anyway.
            PlanetaryAtmosphereSimulation.LatentEnergyOffset = MoleEnergy.Zero;

            WeatherEvent rain = MethaneTempest();
            if (rain != null)
            {
                // Rain-out: what condensed into the clouds last tick falls out of the atmosphere.
                // Without this the clouds filled up to the safety cap within minutes, the boost
                // stopped, and the remaining gas condensed away (pressure fell about 30 kPa).
                double rainedOut = RainOut(reservoirs);
                total -= rainedOut;
                _rainedOutSinceLog += rainedOut;
                HoldPressure(global, data, rain, total);
                if (++_logTick % LogEveryTicks == 0)
                    LogState(global, data, reservoirs);
            }
            else if (total > _baseVolatiles)
            {
                Remove(reservoirs, total - _baseVolatiles);
            }
        }

        public static void Postfix()
        {
            if (WorldManager.CurrentWorldId != TitanWorld.Id)
                return;
            // Undo the heat this tick's condensation added, then refresh the cached temperatures.
            PlanetaryAtmosphereSimulation.LatentEnergyOffset = MoleEnergy.Zero;
            PlanetaryAtmosphereSimulation.CacheTemperatureCurveOffsets();
        }

        private static void LogState(GlobalGasMix global, GlobalAtmosphereData data,
            GlobalGasMix[] reservoirs)
        {
            // Per 8000 L grid cell, the same scale the world XML and the analyzer use.
            double perCell = (Chemistry.GridVolume / global.Volume).ToDouble();
            double temp = global.GetGlobalGasMixTemperature(data).ToDouble();
            var pressure = new PressurekPa(global.TotalQuantityGas(), new TemperatureKelvin(temp),
                global.VolumeForGas());
            double condenseBelow = MoleHelper.EvaporationTemperature(Chemistry.GasType.Methane,
                pressure).ToDouble()
                + GlobalGasMix.GlobalTemperatureStateChangeOffset.ToDouble();
            double clouds = 0.0;
            for (int i = 1; i < reservoirs.Length; i++)
                clouds += TotalVolatiles(reservoirs[i]);
            string line =
                $"Rain: T={temp:F1} K, condenses below {condenseBelow:F1} K, " +
                $"P={pressure.ToDouble():F1} kPa, " +
                $"Volatiles gas={global.Get(Chemistry.GasType.Methane).ToDouble() * perCell:F1}, " +
                $"liquid={global.Get(Chemistry.GasType.LiquidMethane).ToDouble() * perCell:F1}, " +
                $"clouds/caps={clouds * perCell:F1}, " +
                $"rained out={_rainedOutSinceLog * perCell:F1} mol per cell, " +
                $"latent={PlanetaryAtmosphereSimulation.LatentOffset.ToDouble():F2} K";
            ModLog.Info(line);
            _rainedOutSinceLog = 0.0;
        }

        /// <summary>
        /// Sets the global methane gas so the gas pressure equals the pressure the world would have
        /// without the rain's cooling, minus the dip. Removing only touches the gas, so the
        /// condensed rain stays in the clouds until the event ends.
        /// </summary>
        private static void HoldPressure(GlobalGasMix global, GlobalAtmosphereData data,
            WeatherEvent rain, double totalVolatiles)
        {
            float solarAngle = Vector3.Angle(Vector3.up, OrbitalSimulation.WorldSunVector);
            double tempNow = global.GetGlobalGasMixTemperature(data).ToDouble();
            double tempNoRain = tempNow - rain.TemperatureOffset.GetOffset(solarAngle);
            if (tempNow <= 0.0 || tempNoRain <= 0.0)
                return;

            double methaneGas = global.Get(Chemistry.GasType.Methane).ToDouble();
            double otherGas = global.TotalQuantityGas().ToDouble() - methaneGas;

            // Normal pressure: today's non-Volatiles gas plus the starting Volatiles (all gas), at
            // the no-rain temperature.
            double normalMoles = otherGas + _baseVolatiles;
            VolumeLitres volume = global.VolumeForGas();
            double normalKPa = new PressurekPa(new MoleQuantity(normalMoles),
                new TemperatureKelvin(tempNoRain), volume).ToDouble();
            if (normalKPa <= RainPressureDipKPa)
                return;

            // Same volume, so moles scale with pressure / temperature.
            double targetKPa = normalKPa - RainPressureDipKPa;
            double targetMoles = normalMoles * (targetKPa / normalKPa) * (tempNoRain / tempNow);
            double targetMethaneGas = System.Math.Max(0.0, targetMoles - otherGas);

            double delta = targetMethaneGas - methaneGas;
            if (delta > 0.0)
            {
                // Never feed more than the safety cap allows across all reservoirs.
                delta = System.Math.Min(delta, _baseVolatiles * MaxVolatilesMultiplier
                    - totalVolatiles);
                if (delta <= 0.0)
                    return;
            }
            if (delta != 0.0)
                global.Set(new MoleQuantity(methaneGas + delta), Chemistry.GasType.Methane);
        }

        /// <summary>Removes all Volatiles from the liquid and ice clouds. Returns the amount
        /// removed.</summary>
        private static double RainOut(GlobalGasMix[] reservoirs)
        {
            double removed = 0.0;
            // Index 1 and 2 are the liquid and ice clouds; the ice caps (3) stay as they are.
            for (int i = 1; i <= 2 && i < reservoirs.Length; i++)
            {
                GlobalGasMix clouds = reservoirs[i];
                if (clouds == null)
                    continue;
                foreach (Chemistry.GasType type in VolatileTypes)
                {
                    removed += clouds.Get(type).ToDouble();
                    clouds.Set(MoleQuantity.Zero, type);
                }
            }
            return removed;
        }

        private static void Remove(GlobalGasMix[] reservoirs, double remove)
        {
            foreach (GlobalGasMix mix in reservoirs)
            {
                if (mix == null)
                    continue;
                foreach (Chemistry.GasType type in VolatileTypes)
                {
                    if (remove <= 0.0)
                        return;
                    double have = mix.Get(type).ToDouble();
                    double take = System.Math.Min(have, remove);
                    if (take <= 0.0)
                        continue;
                    mix.Set(new MoleQuantity(have - take), type);
                    remove -= take;
                }
            }
        }

        private static double TotalVolatiles(GlobalGasMix mix)
        {
            if (mix == null)
                return 0.0;
            double sum = 0.0;
            foreach (Chemistry.GasType type in VolatileTypes)
                sum += mix.Get(type).ToDouble();
            return sum;
        }

        private static WeatherEvent MethaneTempest()
        {
            if (!WeatherManager.IsWeatherEventRunning)
                return null;
            WeatherEvent weatherEvent = WeatherManager.CurrentWeatherEvent;
            return weatherEvent != null && weatherEvent.IdHash == MethaneTempestHash
                ? weatherEvent
                : null;
        }
    }
}
