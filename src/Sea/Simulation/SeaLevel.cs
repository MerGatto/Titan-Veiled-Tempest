using System;
using System.IO;
using Assets.Scripts;
using ThingImport;
using TitanVT.Shared;
using UnityEngine;

namespace TitanVT.Sea.Simulation
{
    /// Where the liquid methane is: the one place the rest of the mod asks. The data is a height
    /// field written by Tools/TerrainGen (Water.Save): grid x grid vertex levels, NaN where there
    /// is none. Between vertices the surface follows triangles with a level at all three corners.
    /// SeaSurface subdivides these near the camera for visual waves. Swimming and atmosphere cells
    /// always use the undisturbed level here. SeaFlood adds connected mining edits to that original
    /// sea.
    public static class SeaLevel
    {
        /// The sea data file, looked up like the game's own GameData paths (mods folder, enabled
        /// mods).
        const string WorldDirectory = "GameData/Worlds/" + TitanWorld.Id;
        static WorldSetting _world;   // the world the data was loaded for
        static SeaGrid _sea;
        internal static SeaGrid GridData => _sea;
        internal static volatile SeaFlood Flood;

        /// Bumped on every load, so the surface knows to rebuild.
        public static int Version { get; private set; }

        /// True when sea data is loaded for the world that is loaded now.
        public static bool Active =>
            _sea != null && WorldSetting.Current != null
                && ReferenceEquals(WorldSetting.Current, _world);

        public static int Grid => _sea?.Size ?? 0;
        public static float OriginX => _sea?.OriginX ?? 0f;
        public static float OriginZ => _sea?.OriginZ ?? 0f;
        public static float Cell => _sea?.Cell ?? 0f;

        /// Level at vertex (x, z), NaN = dry.
        public static float Vertex(int x, int z) => _sea.Vertex(x, z);

        /// Loads the sea for the current world, or clears it if the world has none.
        public static void Load()
        {
            var world = WorldSetting.Current;
            if (ReferenceEquals(world, _world) && _sea != null) return;
            SeaMining.Clear();
            _world = null;
            _sea = null;
            Version++;
            if (world == null || WorldManager.CurrentWorldId != TitanWorld.Id) return;

            var path = StreamingAssetLoader.GetExistingDirectory(WorldDirectory, out var dir)
                ? Path.Combine(dir, SeaFileFormat.FileName)
                : null;
            if (!File.Exists(path))
            {
                ModLog.Warning($"no sea data ({WorldDirectory}/{SeaFileFormat.FileName}), " +
                    "Titan has no methane seas");
                return;
            }
            try
            {
                var sea = SeaGrid.Read(File.OpenRead(path));
                _sea = sea;
                _world = world;
                Version++;
                ModLog.Info(
                    $"sea data: {sea.Size}x{sea.Size} vertices, {sea.Cell} m apart, from {path}");
            }
            catch (Exception e)
            {
                ModLog.Error($"could not read sea data {path}: {e.Message}");
            }
        }

        /// Drawn surface height (m), including the buried margin and edits that reach the
        /// waterline.
        public static float At(Vector3 position)
        {
            var sea = _sea;
            if (sea == null || !Active) return float.NaN;
            var flood = Flood;
            return flood != null && flood.Surface(position, out float level)
                ? level
                : sea.At(position.x, position.z);
        }

        /// Highest surface (m) over a world-space box's x/z footprint, or NaN where there is no sea
        /// (see SeaGrid.MaxLevelIn).
        public static float MaxLevelIn(Bounds bounds)
        {
            var sea = _sea;
            if (sea == null || !Active) return float.NaN;
            Vector3 min = bounds.min, max = bounds.max;
            float level = sea.MaxLevelIn(min.x, min.z, max.x, max.z);
            return Flood?.MaxLevelIn(min, max, level) ?? level;
        }

        /// Lowest original ground (m) in the 2 m column over a point (the game's atmosphere cells),
        /// or -infinity if not known (see SeaGrid.Ground). Safe from worker threads.
        public static float Ground(Vector3 position)
        {
            var sea = _sea;
            return sea == null ? float.NegativeInfinity : sea.Ground(position.x, position.z);
        }

        /// Open water at the surface, or the source level while submerged in a connected tunnel.
        public static float WetAt(Vector3 position)
        {
            var sea = _sea;
            if (sea == null || !Active) return float.NaN;
            var flood = Flood;
            if (flood == null)
                return position.y < sea.Ground(position.x, position.z)
                    ? float.NaN
                    : sea.WetAt(position.x, position.z);
            float depth = flood.Depth(position, sea.Depth(position.x, position.y, position.z));
            if (depth > 0) return position.y + depth;
            if (!flood.Surface(position, out float level))
                level = sea.WetAt(position.x, position.z);
            return position.y >= level ? level : float.NaN;
        }

        /// How far a point lies below the surface (m); 0 when above it or where there is no sea
        /// (see SeaGrid.Depth).
        public static float Depth(Vector3 position)
        {
            var sea = _sea;
            if (sea == null || !Active) return 0f;
            float original = sea.Depth(position.x, position.y, position.z);
            return Flood?.Depth(position, original) ?? original;
        }

        public static bool IsUnder(Vector3 position) => Depth(position) > 0f;

        /// Liquid share of the 2 m cell centred at `centre`, 0..1 (see SeaGrid.FillUnder). Safe
        /// from worker threads.
        public static float CellFill(Vector3 centre)
        {
            var sea = _sea;
            if (sea == null || !Active) return 0f;
            return CellFill(sea, Flood, centre);
        }

        internal static float CellFill(SeaGrid sea, SeaFlood flood, Vector3 centre)
        {
            float original = sea.CellFill(centre.x, centre.y, centre.z);
            return flood?.CellFill(centre, original) ?? original;
        }
    }
}
