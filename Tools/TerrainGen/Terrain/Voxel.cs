using System.IO.Compression;

namespace TitanVT.Tools.TerrainGen.Terrain;

/// Reads and writes Stationeers terrain chunks (Terrain{i}.dat).
///
/// Format (from TerrainSystem.VoxelOctree.Serialize in Assembly-CSharp): a 4096 world is an octree
/// of depth 12, cut at depth 2 into 64 sub-octrees of 1024^3. Only the 16 at y = 0 are written.
/// Each file is gzip of: int32 sub-tree depth (10), the nodes in pre-order, int32 checksum. A node
/// is a flag byte (bit0 = leaf, bit1 = modified); a leaf adds density and VoxelNodeType bytes; an
/// inner node is followed by its 8 children, child index = x | y << 1 | z << 2.
///
/// File index i = c1 * 8 + c2, with c1 / c2 the child indices at depth 1 / 2.
public static class Voxel
{
    public const int WorldSize = 4096;
    public const int ChunkSize = 1024;
    public const int ChunkDepth = 10;

    // VoxelNodeType flags
    public const byte TypeNone = 0, TypeCrust = 1, TypeDirt = 2, TypeMacro = 4;
    public const byte SurfaceType = TypeCrust | TypeMacro; // importer default without a crust map
    public const byte FillType = TypeDirt;                // importer default fill type
    public const int SurfaceBand = 6;  // voxels written per column by the importer

    public static IEnumerable<(int index, int x0, int z0)> Chunks()
    {
        for (int c1 = 0; c1 < 8; c1++)
        {
            if ((c1 & 2) != 0) continue;
            for (int c2 = 0; c2 < 8; c2++)
            {
                if ((c2 & 2) != 0) continue;
                int x0 = (c1 & 1) * 2048 + (c2 & 1) * 1024;
                int z0 = ((c1 >> 2) & 1) * 2048 + ((c2 >> 2) & 1) * 1024;
                yield return (c1 * 8 + c2, x0, z0);
            }
        }
    }

    // ----------------------------------------------------------------- decode

    public sealed class DecodeStats
    {
        public long Leaves, Inner, Unmodified;
        public readonly long[] LeafTypes = new long[256];
        public long CompressedBytes, RawBytes;
        /// Chunk files whose stored checksum differs from the one recomputed from their nodes.
        public int ChecksumMismatches;
    }

    /// Returns surface height per column (octree x, z), in world metres; NaN where there is no
    /// ground.
    public static float[,] Decode(string terrainDir, DecodeStats stats)
    {
        var height = new float[WorldSize, WorldSize];
        var topY = new int[WorldSize, WorldSize];
        var topD = new byte[WorldSize, WorldSize];
        for (int x = 0; x < WorldSize; x++) for (int z = 0; z < WorldSize; z++) topY[x, z] = -1;

        foreach (var (index, x0, z0) in Chunks())
        {
            string path = Path.Combine(terrainDir, $"Terrain{index}.dat");
            if (!File.Exists(path)) continue;
            stats.CompressedBytes += new FileInfo(path).Length;
            byte[] data;
            using (var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress))
            using (var ms = new MemoryStream()) { gz.CopyTo(ms); data = ms.ToArray(); }
            stats.RawBytes += data.Length;
            int depth = BitConverter.ToInt32(data, 0);
            if (depth != ChunkDepth) throw new InvalidDataException($"{path}: depth {depth}");
            int pos = 4;
            ReadNode(data, ref pos, x0, 0, z0, ChunkSize, topY, topD, stats);
            int stored = BitConverter.ToInt32(data, pos);
            int computed = Checksum(data, 4, pos);
            if (stored != computed)
            {
                stats.ChecksumMismatches++;
                Console.WriteLine($"  {path}: checksum stored {stored} computed {computed}");
            }
        }

        for (int x = 0; x < WorldSize; x++)
            for (int z = 0; z < WorldSize; z++)
            {
                int y = topY[x, z];
                if (y < 0) { height[x, z] = float.NaN; continue; }
                // Importer: density = clamp(0.5 + (h - (y + 0.5)) * 0.25) for the top voxel, so
                // invert it.
                float v = topD[x, z] / 255f;
                height[x, z] = v >= 1f ? y + 1f : y + 0.5f + (v - 0.5f) * 4f;
            }
        return height;
    }

    static void ReadNode(byte[] d, ref int pos, int x, int y, int z, int size, int[,] topY,
        byte[,] topD, DecodeStats s)
    {
        byte flag = d[pos++];
        if ((flag & 2) == 0) s.Unmodified++;
        if ((flag & 1) != 0)
        {
            byte density = d[pos++], type = d[pos++];
            s.Leaves++;
            s.LeafTypes[type]++;
            if (density == 0) return;
            int top = y + size - 1;
            for (int ix = x; ix < x + size; ix++)
                for (int iz = z; iz < z + size; iz++)
                    if (top > topY[ix, iz]) { topY[ix, iz] = top; topD[ix, iz] = density; }
            return;
        }
        s.Inner++;
        int h = size / 2;
        for (int i = 0; i < 8; i++)
            ReadNode(d, ref pos, x + (i & 1) * h, y + ((i >> 1) & 1) * h, z + ((i >> 2) & 1) * h,
                h, topY, topD, s);
    }

    /// Same checksum as VoxelOctree.SerializeNode, recomputed from the serialized node bytes.
    static int Checksum(byte[] d, int start, int end)
    {
        int checksum = 0, pos = start;
        ChecksumNode(d, ref pos, ref checksum);
        if (pos != end) throw new InvalidDataException("node stream length mismatch");
        return checksum;
    }

    static void ChecksumNode(byte[] d, ref int pos, ref int checksum)
    {
        unchecked
        {
            byte flag = d[pos++];
            checksum = (checksum ^ flag) * 257;
            if ((flag & 1) != 0)
            {
                checksum = (checksum ^ d[pos++]) * 257;
                checksum = (int)(((uint)checksum ^ d[pos++]) * 257);
                return;
            }
            for (int i = 0; i < 8; i++)
            {
                checksum = (checksum ^ i) * 257;
                ChecksumNode(d, ref pos, ref checksum);
            }
        }
    }

    // ----------------------------------------------------------------- encode

    /// Writes the 16 chunk files for a surface height field (octree x, z; world metres),
    /// reproducing what the game's heightmap importer plus fill pass produce, with identical
    /// sibling leaves collapsed. surfaceType gives the VoxelNodeType of each column's surface band
    /// (null = importer default), the same thing the importer's crust type map selects.
    public static void Encode(float[,] height, byte[,] surfaceType, string terrainDir)
    {
        Directory.CreateDirectory(terrainDir);
        foreach (var f in Directory.GetFiles(terrainDir, "Terrain*.dat")) File.Delete(f);

        // Per column: top voxel and lowest band voxel. Pyramids of max(top) and min(bandLow) let
        // whole nodes be classified as air or solid without visiting their voxels.
        var top = new int[WorldSize * WorldSize];
        var low = new int[WorldSize * WorldSize];
        for (int x = 0; x < WorldSize; x++)
            for (int z = 0; z < WorldSize; z++)
            {
                float h = height[x, z];
                int t = (int)MathF.Ceiling(h);
                int band = Math.Min(t - 1, SurfaceBand);
                top[z * WorldSize + x] = t;
                low[z * WorldSize + x] = t - band + 1;
            }
        var maxTop = BuildPyramid(top, true);
        var minLow = BuildPyramid(low, false);

        Parallel.ForEach(Chunks(), chunk =>
        {
            var enc = new ChunkEncoder(height, surfaceType, maxTop, minLow);
            enc.Buffer.AddRange(BitConverter.GetBytes(ChunkDepth));
            enc.Write(chunk.x0, 0, chunk.z0, ChunkSize);
            byte[] nodes = enc.Buffer.ToArray();
            int checksum = Checksum(nodes, 4, nodes.Length);
            string path = Path.Combine(terrainDir, $"Terrain{chunk.index}.dat");
            using var fs = File.Create(path);
            using var gz = new GZipStream(fs, CompressionLevel.Optimal);
            gz.Write(nodes);
            gz.Write(BitConverter.GetBytes(checksum));
        });
    }

    /// Level k holds the max/min over blocks of 2^k x 2^k columns.
    static int[][] BuildPyramid(int[] level0, bool max)
    {
        var levels = new List<int[]> { level0 };
        int n = WorldSize;
        while (n > 1)
        {
            int m = n / 2;
            var prev = levels[^1];
            var next = new int[m * m];
            for (int z = 0; z < m; z++)
                for (int x = 0; x < m; x++)
                {
                    int a = prev[(2 * z) * n + 2 * x], b = prev[(2 * z) * n + 2 * x + 1];
                    int c = prev[(2 * z + 1) * n + 2 * x], d = prev[(2 * z + 1) * n + 2 * x + 1];
                    next[z * m + x] = max
                        ? Math.Max(Math.Max(a, b), Math.Max(c, d))
                        : Math.Min(Math.Min(a, b), Math.Min(c, d));
                }
            levels.Add(next);
            n = m;
        }
        return levels.ToArray();
    }

    sealed class ChunkEncoder
    {
        public readonly List<byte> Buffer = new(1 << 24);
        readonly float[,] _height;
        readonly byte[,] _surfaceType;
        readonly int[][] _maxTop, _minLow;

        public ChunkEncoder(float[,] height, byte[,] surfaceType, int[][] maxTop, int[][] minLow)
        {
            _height = height; _surfaceType = surfaceType; _maxTop = maxTop; _minLow = minLow;
        }

        /// Writes the node; returns the leaf value (density << 8 | type) if it ended up a leaf,
        /// else -1.
        public int Write(int x, int y, int z, int size)
        {
            int level = System.Numerics.BitOperations.Log2((uint)size);
            int n = WorldSize >> level;
            int maxTop = _maxTop[level][(z >> level) * n + (x >> level)];
            int minLow = _minLow[level][(z >> level) * n + (x >> level)];

            if (y > maxTop) return Leaf(0, TypeNone);
            if (y + size - 1 < minLow) return Leaf(255, FillType);
            if (size == 1) { var (d, t) = Sample(x, y, z); return Leaf(d, t); }

            int start = Buffer.Count;
            Buffer.Add(2);
            int h = size / 2, first = -2;
            bool uniform = true;
            for (int i = 0; i < 8; i++)
            {
                int v = Write(x + (i & 1) * h, y + ((i >> 1) & 1) * h, z + ((i >> 2) & 1) * h, h);
                if (i == 0) first = v;
                if (v < 0 || v != first) uniform = false;
            }
            if (!uniform) return -1;
            Buffer.RemoveRange(start, Buffer.Count - start);
            return Leaf((byte)(first >> 8), (byte)first);
        }

        int Leaf(byte density, byte type)
        {
            Buffer.Add(3);
            Buffer.Add(density);
            Buffer.Add(type);
            return density << 8 | type;
        }

        (byte, byte) Sample(int x, int y, int z)
        {
            float h = _height[x, z];
            int t = (int)MathF.Ceiling(h);
            int band = Math.Min(t - 1, SurfaceBand);
            if (y > t) return (0, TypeNone);
            if (y <= t - band) return (255, FillType);
            float v = Math.Clamp(0.5f + (h - (y + 0.5f)) * 0.25f, 0f, 1f);
            byte d = (byte)(v * 255f);
            return d == 0 ? ((byte)0, TypeNone) : (d, _surfaceType?[x, z] ?? SurfaceType);
        }
    }
}
