namespace TitanVT.MethaneTempest
{
    public static class WeatherConstants
    {
        public const string TitanMethaneTempestId = "TitanMethaneTempest";
        public const string TitanDustStormId = "TitanDustStorm";
        public const string TitanStrongWindsId = "TitanStrongWinds";

        // Only Methane Tempests before this day: new players meet the dust storm after a week, like
        // vanilla's quiet start.
        public const int RainOnlyDays = 7;

        // Private fields of PlanetaryAtmosphereSimulation the mod reads by name (checked by
        // Tests/TitanVT.GameTests).
        public const string GlobalGasMixField = "_globalGasMix",
            LiquidCloudsField = "_liquidClouds",
            IceCloudsField = "_iceClouds", IceCapsField = "_iceCaps";
    }
}
