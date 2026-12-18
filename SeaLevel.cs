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
    public static class SeaLevel
    {
        /// The sea data file, looked up like the game's own GameData paths (mods folder, enabled mods).
        const string WorldDirectory = "GameData/Worlds/TitanVT", FileName = "titan_methane_sea.bin";
        static WorldSetting _world;   // the world the data was loaded for
        static float[] _levels;       // z rows of x, NaN = dry
        static int _grid;
        static float _originX, _originZ, _cell;
        /// Lowest ground of each 2 m column under the liquid, per sea cell (index z * (grid - 1) + x): null where
        /// the file has none (version 1 files, cells with no level), and then the ground is not checked.
        static System.Collections.Generic.Dictionary<int, float[]> _ground;
        static int _columns;

        /// Bumped on every load, so the surface knows to rebuild.
        public static int Version { get; private set; }

        /// True when sea data is loaded for the world that is loaded now.
        public static bool Active => _levels != null && WorldSetting.Current != null && ReferenceEquals(WorldSetting.Current, _world);

        public static int Grid => _grid;
        public static float OriginX => _originX;
        public static float OriginZ => _originZ;
        public static float Cell => _cell;

        /// Level at vertex (x, z), NaN = dry.
        public static float Vertex(int x, int z) => _levels[z * _grid + x];

        /// Loads the sea for the current world, or clears it if the world has none.
        public static void Load()
        {
            var world = WorldSetting.Current;
            if (ReferenceEquals(world, _world) && _levels != null) return;
            _world = null;
            _levels = null;
            _ground = null;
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
                float[] levels;
                int grid;
                float ox, oz, cell;
                int columns;
                System.Collections.Generic.Dictionary<int, float[]> ground = null;
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (new string(r.ReadChars(5)) != "TVSEA") throw new InvalidDataException("not a sea data file");
                    int version = r.ReadByte();
                    if (version != 1 && version != 2) throw new InvalidDataException("sea data version " + version);
                    grid = r.ReadInt32();
                    if (grid < 2 || grid > 4096) throw new InvalidDataException("grid size " + grid);
                    ox = r.ReadSingle();
                    oz = r.ReadSingle();
                    cell = r.ReadSingle();
                    if (!(cell > 0)) throw new InvalidDataException("vertex spacing " + cell);
                    levels = new float[grid * grid];
                    for (int i = 0; i < levels.Length; i++) levels[i] = r.ReadSingle();
                    columns = Mathf.RoundToInt(cell / 2f);
                    if (version >= 2)
                    {
                        int count = r.ReadInt32();
                        ground = new System.Collections.Generic.Dictionary<int, float[]>(count);
                        for (int b = 0; b < count; b++)
                        {
                            int index = r.ReadInt32();
                            var block = new float[columns * columns];
                            for (int k = 0; k < block.Length; k++) block[k] = r.ReadUInt16() * 0.01f;
                            ground[index] = block;
                        }
                    }
                }

                _grid = grid;
                _originX = ox;
                _originZ = oz;
                _cell = cell;
                _ground = ground;
                _columns = columns;
                _levels = levels;
                _world = world;
                Version++;
                Debug.Log($"[TitanVT] sea data: {grid}x{grid} vertices, {cell} m apart, " +
                          (ground != null ? $"ground under {ground.Count} cells, " : "no ground data, ") + $"from {path}");
                // Spot checks: southern Kraken should read its sea level, dry ground NaN.
                foreach (var p in new[] { new Vector3(-430, 0, -600), new Vector3(-1020, 0, -120), new Vector3(0, 0, 0) })
                    Debug.Log($"[TitanVT] methane level at ({p.x}, {p.z}): {At(p)} m (NaN = dry)");
            }
            catch (Exception e)
            {
                Debug.LogError($"[TitanVT] could not read sea data {path}: {e.Message}");
            }
        }

        /// Liquid surface height (m) over a point, or NaN where there is no sea. Safe from worker threads.
        /// Cell (x, z) is split along its (x, z)-(x+1, z+1) diagonal, like the drawn mesh.
        public static float At(Vector3 position)
        {
            var levels = _levels;
            if (levels == null || !Active) return float.NaN;
            int grid = _grid;
            float u = (position.x - _originX) / _cell, v = (position.z - _originZ) / _cell;
            if (u < 0 || v < 0 || u > grid - 1 || v > grid - 1) return float.NaN;
            int x0 = Mathf.Min((int)u, grid - 2), z0 = Mathf.Min((int)v, grid - 2);
            float t = u - x0, s = v - z0;
            float a = levels[z0 * grid + x0], d = levels[(z0 + 1) * grid + x0 + 1];
            // NaN in any corner of the triangle makes the result NaN: no liquid there.
            if (s >= t)
            {
                float c = levels[(z0 + 1) * grid + x0];
                return a + (c - a) * s + (d - c) * t;
            }
            float b = levels[z0 * grid + x0 + 1];
            return a + (b - a) * t + (d - b) * s;
        }

        /// Lowest original ground (m) in the 2 m column over a point (the game's atmosphere cells), or -infinity if
        /// not known. Digging only lowers the ground, so ground at or above the sea level there means the column is
        /// bank, not sea: the level field runs flat for up to one vertex spacing onto the shore. Safe from worker threads.
        public static float Ground(Vector3 position)
        {
            var ground = _ground;
            if (ground == null || _levels == null) return float.NegativeInfinity;
            int grid = _grid, columns = _columns;
            float u = (position.x - _originX) / _cell, v = (position.z - _originZ) / _cell;
            if (u < 0 || v < 0 || u >= grid - 1 || v >= grid - 1) return float.NegativeInfinity;
            int x0 = (int)u, z0 = (int)v;
            if (!ground.TryGetValue(z0 * (grid - 1) + x0, out var block)) return float.NegativeInfinity;
            int cx = Mathf.Clamp((int)((u - x0) * columns), 0, columns - 1), cz = Mathf.Clamp((int)((v - z0) * columns), 0, columns - 1);
            return block[cz * columns + cx];
        }

        /// Liquid surface over a point where liquid can be (the ground of its column is under it), else NaN.
        public static float WetAt(Vector3 position)
        {
            float level = At(position);
            return float.IsNaN(level) || Ground(position) >= level ? float.NaN : level;
        }

        /// How far a point lies below the surface (m); 0 when above it or where there is no sea.
        public static float Depth(Vector3 position)
        {
            float level = WetAt(position);
            return float.IsNaN(level) ? 0f : Mathf.Max(0f, level - position.y);
        }

        public static bool IsUnder(Vector3 position) => Depth(position) > 0f;
    }
}
