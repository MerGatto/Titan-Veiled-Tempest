using System;
using System.Collections.Generic;
using System.IO;

namespace TitanVT
{
    /// The sea data file and the geometry over it, with no game or Unity types, so Tests/ can compile it and check
    /// it against what Tools/TerrainGen writes. SeaLevel holds the loaded one; see Water.Save for the format.
    /// Only plain System calls (no Math.Clamp and such): the game runs this on Unity's Mono.
    public sealed class SeaGrid
    {
        public const string Magic = "TVSEA";
        public const int FormatVersion = 2;

        /// Vertices per side, x and z of vertex (0, 0), and the vertex spacing (m).
        public readonly int Size;
        public readonly float OriginX, OriginZ, Cell;
        /// Ground columns per cell side (the game's 2 m atmosphere cells).
        public readonly int Columns;
        readonly float[] _levels;                  // z rows of x, NaN = dry
        /// Lowest ground of each 2 m column under the liquid, per sea cell (index z * (Size - 1) + x). Cells with
        /// no level have no entry, and there the ground is not checked.
        readonly Dictionary<int, float[]> _ground;

        SeaGrid(int size, float originX, float originZ, float cell, float[] levels, int columns, Dictionary<int, float[]> ground)
        {
            Size = size;
            OriginX = originX;
            OriginZ = originZ;
            Cell = cell;
            _levels = levels;
            Columns = columns;
            _ground = ground;
        }

        public int GroundBlocks => _ground.Count;

        public bool HasGround(int cell) => _ground.ContainsKey(cell);

        /// Reads a sea data file; throws InvalidDataException (or EndOfStreamException) if it is not one.
        public static SeaGrid Read(Stream stream)
        {
            using (var r = new BinaryReader(stream))
            {
                if (new string(r.ReadChars(Magic.Length)) != Magic) throw new InvalidDataException("not a sea data file");
                int version = r.ReadByte();
                if (version != FormatVersion) throw new InvalidDataException("sea data version " + version);
                int size = r.ReadInt32();
                if (size < 2 || size > 4096) throw new InvalidDataException("grid size " + size);
                float ox = r.ReadSingle();
                float oz = r.ReadSingle();
                float cell = r.ReadSingle();
                if (!(cell > 0)) throw new InvalidDataException("vertex spacing " + cell);
                var levels = new float[size * size];
                for (int i = 0; i < levels.Length; i++) levels[i] = r.ReadSingle();
                int columns = (int)Math.Round(cell / 2f);
                int count = r.ReadInt32();
                var ground = new Dictionary<int, float[]>(count);
                for (int b = 0; b < count; b++)
                {
                    int index = r.ReadInt32();
                    var block = new float[columns * columns];
                    for (int k = 0; k < block.Length; k++) block[k] = r.ReadUInt16() * 0.01f;
                    ground[index] = block;
                }
                return new SeaGrid(size, ox, oz, cell, levels, columns, ground);
            }
        }

        /// Level at vertex (x, z), NaN = dry.
        public float Vertex(int x, int z) => _levels[z * Size + x];

        /// Liquid surface height (m) over world (x, z), or NaN where there is no sea. Cell (x, z) is split along
        /// its (x, z)-(x+1, z+1) diagonal, like the drawn mesh, and NaN in any corner of a triangle makes it dry.
        public float At(float x, float z)
        {
            int grid = Size;
            float u = (x - OriginX) / Cell, v = (z - OriginZ) / Cell;
            if (u < 0 || v < 0 || u > grid - 1 || v > grid - 1) return float.NaN;
            int x0 = Math.Min((int)u, grid - 2), z0 = Math.Min((int)v, grid - 2);
            float t = u - x0, s = v - z0;
            float a = _levels[z0 * grid + x0], d = _levels[(z0 + 1) * grid + x0 + 1];
            if (s >= t)
            {
                float c = _levels[(z0 + 1) * grid + x0];
                return a + (c - a) * s + (d - c) * t;
            }
            float b = _levels[z0 * grid + x0 + 1];
            return a + (b - a) * t + (d - b) * s;
        }

        /// Highest surface (m) anywhere over the world rectangle (minX..maxX, minZ..maxZ), or NaN where it has
        /// no sea. At never reads higher there: it only blends the levels of the vertices around a point, and
        /// this looks at every vertex any point of the rectangle uses.
        public float MaxLevelIn(float minX, float minZ, float maxX, float maxZ)
        {
            int last = Size - 1;
            int x0 = Clamp((int)Math.Floor((minX - OriginX) / Cell), 0, last), x1 = Clamp((int)Math.Ceiling((maxX - OriginX) / Cell), 0, last);
            int z0 = Clamp((int)Math.Floor((minZ - OriginZ) / Cell), 0, last), z1 = Clamp((int)Math.Ceiling((maxZ - OriginZ) / Cell), 0, last);
            if (maxX < OriginX || maxZ < OriginZ || minX > OriginX + last * Cell || minZ > OriginZ + last * Cell) return float.NaN;
            float max = float.NaN;
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    float level = _levels[z * Size + x];
                    if (!float.IsNaN(level) && !(level <= max)) max = level;
                }
            return max;
        }

        /// Lowest original ground (m) in the 2 m column over world (x, z), or -infinity if not known. Digging only
        /// lowers the ground, so ground at or above the sea level there means the column is bank: the level field
        /// runs flat for up to one vertex spacing onto the shore. Anything under the level in such a column is
        /// below its original ground, so it is rock or was dug out next to the sea, and then floods.
        public float Ground(float x, float z)
        {
            int grid = Size, columns = Columns;
            float u = (x - OriginX) / Cell, v = (z - OriginZ) / Cell;
            if (u < 0 || v < 0 || u >= grid - 1 || v >= grid - 1) return float.NegativeInfinity;
            int x0 = (int)u, z0 = (int)v;
            if (!_ground.TryGetValue(z0 * (grid - 1) + x0, out var block)) return float.NegativeInfinity;
            int cx = Clamp((int)((u - x0) * columns), 0, columns - 1), cz = Clamp((int)((v - z0) * columns), 0, columns - 1);
            return block[cz * columns + cx];
        }

        /// Liquid surface over world (x, z) where the original ground of its column is under it, else NaN: where the
        /// sea's surface lies open (a dug-out bank floods too, but under its own ground; see Depth).
        public float WetAt(float x, float z)
        {
            float level = At(x, z);
            return float.IsNaN(level) || Ground(x, z) >= level ? float.NaN : level;
        }

        /// How far a point lies below the surface (m); 0 when above it or where there is no sea. Under the bank the
        /// level field reaches onto, a point below the level is in ground dug out next to the sea: it is under too.
        public float Depth(float x, float y, float z)
        {
            float level = At(x, z);
            return float.IsNaN(level) ? 0f : Math.Max(0f, level - y);
        }

        /// Liquid share of the 2 m cell centred at `centreY`, 0..1, under a surface at `level` (NaN = none) over
        /// ground at `ground`. In a cell the original ground cuts through, only the part above the ground counts, so
        /// the bank the level field reaches onto (ground at or above the level) stays dry. A cell wholly below the
        /// original ground was dug out and fills from the bottom, under the bank too: a pit mined into the shore
        /// below the level is sea, held at the sea's pressure like the rest. Counted dry, it was fed from the sea
        /// without end, filled past its volume and squeezed its gas to tens of MPa.
        public static float FillUnder(float level, float ground, float centreY)
        {
            if (float.IsNaN(level)) return 0f;
            float bottom = centreY - 1f;
            if (centreY + 1f > ground) bottom = Math.Max(bottom, ground);
            float fill = (level - bottom) * 0.5f;
            return fill < 0f ? 0f : fill > 1f ? 1f : fill;
        }

        /// Liquid share of the 2 m cell centred at world (x, y, z); see FillUnder.
        public float CellFill(float x, float y, float z)
        {
            float level = At(x, z);
            return float.IsNaN(level) ? 0f : FillUnder(level, Ground(x, z), y);   // skips the ground lookup off the sea
        }

        /// Which of `steps` shared sea atmospheres (1..steps) a cell with this liquid share uses; 0 = none.
        public static int StepOf(float fill, int steps) => fill <= 0f ? 0 : Clamp((int)Math.Ceiling(fill * steps), 1, steps);

        static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
    }
}
