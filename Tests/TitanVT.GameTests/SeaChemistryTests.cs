using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Assets.Scripts.Atmospherics;
using Xunit;

namespace TitanVT.GameTests;

/// The sea as the game's own chemistry sees it (MoleHelper, IdealGas, GasMixture.StateChange,
/// Atmosphere.LiquidPressureOffset): if a game update moves the methane curve or the liquid rules, these say
/// whether the sea still holds.
public class SeaChemistryTests
{
    static double SeaKPa => SeaAtmosphere.PressureKPa;

    static double BoilingPoint(double kPa) => MoleHelper.EvaporationTemperature(Chemistry.GasType.Methane, new PressurekPa(kPa)).ToDouble();

    static TemperatureKelvin Sea => new(SeaAtmosphere.SeaTemperature);

    /// What the game's phase change makes of a mix in one tick (nothing = no boiling or condensing).
    static double PhaseChangeMoles(GasMixture mix, PressurekPa pressure, VolumeLitres gasVolume)
    {
        var made = mix.StateChange(AtmosphereHelper.MatterState.All, pressure, gasVolume);
        return made.GetTotalMolesGassesAndLiquids.ToDouble();
    }

    [Fact]
    public void SeaIsBelowTheBoilingPoint()
    {
        double kPa = SeaKPa;
        // A few kelvin of margin, so what a drain lifts into a warmer pipe does not flash to gas at once.
        Assert.True(BoilingPoint(kPa) - SeaAtmosphere.SeaTemperature >= 3,
            $"methane boils at {BoilingPoint(kPa):F1} K at {kPa} kPa; the sea is {SeaAtmosphere.SeaTemperature} K");
    }

    [Fact]
    public void SeaIsAboveTheFreezingPoint()
    {
        Assert.True(SeaAtmosphere.SeaTemperature > Chemistry.TRIPLE_POINT_TEMPERATURE_METHANE_K.ToDouble() + 3,
            $"methane freezes at {Chemistry.TRIPLE_POINT_TEMPERATURE_METHANE_K.ToDouble():F1} K");
    }

    /// The world's coldest air (night, TitanVT.xml) stays above where the planet's methane condenses, so it
    /// rains only when the storm cools the planet (VolatilesBoost).
    [Fact]
    public void NightAirIsAboveTheCondensationPoint()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "TitanVT.sln"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar));
        var xml = XDocument.Load(Path.Combine(root, "GameData", "Worlds", "TitanVT", "TitanVT.xml"));
        double night = xml.Descendants("GlobalAtmosphere").Elements("Temperature").Elements("Key").Min(k => (double)k.Attribute("Value"));
        double condensation = BoilingPoint(WeatherTemperatureTests.AirKPa);
        Assert.True(night > condensation + 2, $"night air {night} K, methane condenses at {condensation:F1} K");
    }

    /// Every shared sea atmosphere, as SeaAtmosphere.Build makes it for a Global (untouched) sea cell.
    public static IEnumerable<object[]> Steps() => Enumerable.Range(1, SeaAtmosphere.Steps).Select(s => new object[] { s });

    [Theory]
    [MemberData(nameof(Steps))]
    public void SeaCellIsLiquidUnderItsCoverGas(int step)
    {
        var ambient = SeaAtmosphere.Pressure;
        float fill = SeaAtmosphere.MaxFill * step / SeaAtmosphere.Steps;
        var mix = SeaAtmosphere.Mix(fill, 1.0, AtmosphereHelper.AtmosphereMode.Global, ambient, Sea);
        var cell = new Atmosphere { Volume = Chemistry.GridVolume, GasMixture = mix, Mode = AtmosphereHelper.AtmosphereMode.Global };

        double grid = Chemistry.GridVolume.ToDouble();
        Assert.Equal(fill * grid, cell.TotalVolumeLiquids.ToDouble(), 1);
        Assert.Equal(ambient.ToDouble(), cell.PressureGasses.ToDouble(), 1);
        Assert.Equal(SeaAtmosphere.SeaTemperature, cell.Temperature.ToDouble(), 2);
        Assert.Equal(0.0, PhaseChangeMoles(mix, cell.PressureGasses, cell.GetGasVolume()), 6);
    }

    /// Every fill step in local (World) cells of a whole grid cell and of cells the terrain cuts smaller, where
    /// the full cell's gas share falls under the game's 10 L minimum gas room.
    public static IEnumerable<object[]> LocalCells() =>
        from litres in new[] { 1000.0, 2000.0, 8000.0 }
        from step in Enumerable.Range(1, SeaAtmosphere.Steps)
        select new object[] { litres, step };

    /// A local sea cell, as SeaAtmosphere.TryGetWorldMix fills it (and Settle and the drift back to sea aim it),
    /// holds the sea pressure whatever its volume: otherwise it never matches the shared sea cells and the game
    /// never retires it.
    [Theory]
    [MemberData(nameof(LocalCells))]
    public void LocalSeaCellHoldsTheSeaPressure(double litres, int step)
    {
        Game.InitializeChemistry();
        float fill = SeaAtmosphere.MaxFill * step / SeaAtmosphere.Steps;
        double worldScale = MoleHelper.GetInWorldVolumeMultiplier(Chemistry.GasType.LiquidMethane);
        var full = SeaAtmosphere.Mix(fill, worldScale, AtmosphereHelper.AtmosphereMode.World, SeaAtmosphere.Pressure, Sea);
        var volume = new VolumeLitres(litres);
        var cell = new Atmosphere
        {
            Volume = volume,
            GasMixture = SeaAtmosphere.WorldMix(full, step, volume),
            Mode = AtmosphereHelper.AtmosphereMode.World
        };

        Assert.Equal(fill * litres, cell.TotalVolumeLiquids.ToDouble(), 1);
        Assert.Equal(SeaKPa, cell.PressureGasses.ToDouble(), 1);
        Assert.Equal(SeaAtmosphere.SeaTemperature, cell.Temperature.ToDouble(), 2);
        Assert.Equal(0.0, PhaseChangeMoles(cell.GasMixture, cell.PressureGasses, cell.GetGasVolume()), 6);
    }

    /// A full cell leaves the game's minimum gas room in a world cell, or the game counts it overfull and
    /// spills the excess upward.
    [Fact]
    public void FullCellLeavesTheMinimumGasVolume()
    {
        double room = (1 - SeaAtmosphere.MaxFill) * Chemistry.GridVolume.ToDouble();
        double minimum = Atmosphere.GetMinimumGasVolume(AtmosphereHelper.AtmosphereMode.World).ToDouble();
        Assert.True(room > minimum, $"{room:F1} L of gas room, the game needs {minimum:F1} L");
    }

    /// A pipe a floor drain filled (SeaAtmosphere.TryIntake): liquid up to IntakeLiquidShare and the sea's
    /// nitrogen at the sea pressure. The game must read that pressure from it, and its methane must not boil.
    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    public void DrainPipeHoldsTheSeaPressureWithoutBoiling(double litres)
    {
        double pressure = SeaKPa;
        var pipe = DrainPipe(pressure, litres, Sea);

        Assert.Equal(pressure, pipe.LiquidPressureOffset.ToDouble(), 3);
        Assert.Equal(pressure, pipe.PressureGasses.ToDouble(), 3);

        double liquid = pipe.GasMixture.LiquidMethane.Quantity.ToDouble();
        pipe.StateChange();
        Assert.Equal(liquid, pipe.GasMixture.LiquidMethane.Quantity.ToDouble(), 6);
        Assert.Equal(0.0, pipe.GasMixture.Methane.Quantity.ToDouble(), 6);
    }

    /// The check above can fail: the same pipe a few kelvin over the boiling point does boil.
    [Fact]
    public void DrainPipeOverTheBoilingPointBoils()
    {
        var pipe = DrainPipe(SeaKPa, 100, new TemperatureKelvin(BoilingPoint(SeaKPa) + 5));
        double liquid = pipe.GasMixture.LiquidMethane.Quantity.ToDouble();
        pipe.StateChange();
        Assert.True(pipe.GasMixture.LiquidMethane.Quantity.ToDouble() < liquid);
        Assert.True(pipe.GasMixture.Methane.Quantity.ToDouble() > 0);
    }

    static Atmosphere DrainPipe(double pressure, double litres, TemperatureKelvin temperature)
    {
        var pipe = new Atmosphere { Volume = new VolumeLitres(litres), Mode = AtmosphereHelper.AtmosphereMode.Network };
        double share = SeaAtmosphere.IntakeLiquidShare(pressure);
        var liquid = IdealGas.Quantity(new VolumeLitres(share * litres), Mole.MolarVolume(Chemistry.GasType.LiquidMethane));
        pipe.Add(At(SeaAtmosphere.SeaMatter(liquid, MoleQuantity.Zero), temperature));
        var nitrogen = IdealGas.Quantity(new PressurekPa(pressure), pipe.GetGasVolume(), temperature);
        pipe.Add(At(SeaAtmosphere.SeaMatter(MoleQuantity.Zero, nitrogen), temperature));
        return pipe;
    }

    static GasMixture At(GasMixture mix, TemperatureKelvin temperature)
    {
        mix.TotalEnergy = new MoleEnergy(mix.HeatCapacity, temperature);
        return mix;
    }
}
