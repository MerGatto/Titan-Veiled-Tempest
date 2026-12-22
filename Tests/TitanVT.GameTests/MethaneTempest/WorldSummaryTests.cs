using System.Collections.Generic;
using TitanVT.MethaneTempest;
using TitanVT.MethaneTempest.Patches;
using Xunit;

namespace TitanVT.GameTests.MethaneTempest;

/// The weather lines of the world selection.
public class WorldSummaryTests
{
  [Fact]
  public void ListsEachWeatherOnceAndTheDustStormForItsWarning()
  {
    var rain = new WeatherEvent { Id = WeatherConstants.TitanMethaneTempestId };
    var winds = new WeatherEvent { Id = WeatherConstants.TitanStrongWindsId };
    var dust = new WeatherEvent { Id = WeatherConstants.TitanDustStormId };
    var weighted = new List<WeatherEvent> { rain, rain, rain, rain, winds };

    var shown = NewWorldSummary_SetWorld_Patch.ForSummary(weighted, dust);

    Assert.Equal(new[] { rain, dust }, shown);
    Assert.Equal(5, weighted.Count);
  }
}
