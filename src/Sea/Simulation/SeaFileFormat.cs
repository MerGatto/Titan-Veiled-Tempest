namespace TitanVT.Sea.Simulation
{
    // Shared by the runtime reader and the offline terrain generator.
    public static class SeaFileFormat
    {
        public const string FileName = "titan_methane_sea.bin";
        public const string Magic = "TVSEA";
        public const byte Version = 2;
    }
}
