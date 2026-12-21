using System;
using System.IO;
using Assets.Scripts;
using ThingImport;
using UnityEngine;

namespace TitanVT
{
    /// Where the liquid methane is: the one place the rest of the mod asks. The data is a height field written by
    /// Tools/TerrainGen (Water.Save): grid x grid vertex levels, NaN where there is none. Between vertices the
    /// surface is made of the same triangles SeaSurface draws, and only where all three corners have a level, so
    /// what the mod treats as liquid is exactly what is drawn. The edge vertices lie just under the ground.
    /// The file and its geometry are SeaGrid; this holds the one for the loaded world.
    public static class SeaLevel
    {
        /// The sea data file, looked up like the game's own GameData paths (mods folder, enabled mods).
        const string WorldDirectory = "GameData/Worlds/TitanVT", FileName = "titan_methane_sea.bin";
        static WorldSetting _world;   // the world the data was loaded for
        static SeaGrid _sea;

        /// Bumped on every load, so the surface knows to rebuild.
        public static int Version { get; private set; }

        /// True when sea data is loaded for the world that is loaded now.
        public static bool Active => _sea != null && WorldSetting.Current != null && ReferenceEquals(WorldSetting.Current, _world);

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
            _world = null;
            _sea = null;
            Version++;
            if (world == null || WorldManager.CurrentWorldId != Const.TitanVTId) return;

            if (!StreamingAssetLoader.GetExistingDirectory(WorldDirectory, out var dir) || !File.Exists(Path.Combine(dir, FileName)))
            {
                Debug.LogWarning($"[TitanVT] no sea data ({WorldDirectory}/{FileName}), Titan has no methane seas");
                return;
            }
            var path = Path.Combine(dir, FileName);
            try
            {
                var sea = SeaGrid.Read(File.OpenRead(path));
                _sea = sea;
                _world = world;
                Version++;
                Debug.Log($"[TitanVT] sea data: {sea.Size}x{sea.Size} vertices, {sea.Cell} m apart, from {path}");
            }
            catch (Exception e)
            {
                Debug.LogError($"[TitanVT] could not read sea data {path}: {e.Message}");
            }
        }

        /// Liquid surface height (m) over a point, or NaN where there is no sea. Safe from worker threads.
        public static float At(Vector3 position)
        {
            var sea = _sea;
            return sea == null || !Active ? float.NaN : sea.At(position.x, position.z);
        }

        /// Highest surface (m) over a world-space box's x/z footprint, or NaN where there is no sea (see SeaGrid.MaxLevelIn).
        public static float MaxLevelIn(Bounds bounds)
        {
            var sea = _sea;
            if (sea == null || !Active) return float.NaN;
            Vector3 min = bounds.min, max = bounds.max;
            return sea.MaxLevelIn(min.x, min.z, max.x, max.z);
        }

        /// Lowest original ground (m) in the 2 m column over a point (the game's atmosphere cells), or -infinity if
        /// not known (see SeaGrid.Ground). Safe from worker threads.
        public static float Ground(Vector3 position)
        {
            var sea = _sea;
            return sea == null ? float.NegativeInfinity : sea.Ground(position.x, position.z);
        }

        /// Liquid surface over a point where the original ground of its column is under it, else NaN (see SeaGrid.WetAt).
        public static float WetAt(Vector3 position)
        {
            float level = At(position);
            return float.IsNaN(level) || Ground(position) >= level ? float.NaN : level;
        }

        /// How far a point lies below the surface (m); 0 when above it or where there is no sea (see SeaGrid.Depth).
        public static float Depth(Vector3 position)
        {
            var sea = _sea;
            return sea == null || !Active ? 0f : sea.Depth(position.x, position.y, position.z);
        }

        public static bool IsUnder(Vector3 position) => Depth(position) > 0f;

        /// Liquid share of the 2 m cell centred at `centre`, 0..1 (see SeaGrid.FillUnder). Safe from worker threads.
        public static float CellFill(Vector3 centre)
        {
            var sea = _sea;
            return sea == null || !Active ? 0f : sea.CellFill(centre.x, centre.y, centre.z);
        }
    }
}
