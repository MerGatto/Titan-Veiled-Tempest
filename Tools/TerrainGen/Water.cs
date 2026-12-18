namespace TerrainGen;

/// Liquid methane: one height field over the whole map, 256 x 256 vertices 16 m apart, read by the mod's
/// SeaLevel (sea data file) and drawn by its SeaSurface wherever a vertex is wet. Dry vertices count as the
/// minimum (0 m), far below any ground, so the shore slopes down under the bank.
public static class Water
{
    /// Highest level a body may reach, and the level a dry vertex counts as between vertices.
    public const int MinHeight = 0, MaxHeight = 255;
    const int Grid = 256, Cell = Voxel.WorldSize / Grid, Half = Voxel.WorldSize / 2;

    /// MaxLevel: the intended level; lower only if the liquid would otherwise spill past a MustStayDry point.
    public sealed record Body(string Name, float SeedX, float SeedZ, (float x, float z)[] MustStayDry, int MaxLevel = MaxHeight - 1);

    /// Vertex levels (NaN = dry). Each body floods from its seed at the highest whole-metre level that
    /// keeps every MustStayDry point dry, so the liquid stops at the lowest sill instead of spilling.
    public static float[,] Fill(float[,] h, IEnumerable<Body> bodies, Action<string> log)
    {
        // Lowest ground in each vertex's 16 m block: a vertex is wet when any of its block is below the level.
        var low = new float[Grid, Grid];
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
            {
                float m = float.MaxValue;
                for (int dx = -Cell / 2; dx < Cell / 2; dx++)
                    for (int dz = -Cell / 2; dz < Cell / 2; dz++)
                    {
                        int x = Math.Clamp(j * Cell + dx, 0, Voxel.WorldSize - 1), z = Math.Clamp(i * Cell + dz, 0, Voxel.WorldSize - 1);
                        m = MathF.Min(m, h[x, z]);
                    }
                low[j, i] = m;
            }

        var level = new float[Grid, Grid];
        for (int i = 0; i < Grid; i++) for (int j = 0; j < Grid; j++) level[j, i] = float.NaN;

        foreach (var b in bodies)
        {
            var seed = ToVertex(b.SeedX, b.SeedZ);
            float bottom = low[seed.j, seed.i];
            bool[,] best = null;
            int bestLevel = 0;
            for (int l = (int)MathF.Ceiling(bottom) + 1; l <= b.MaxLevel; l++)
            {
                var wet = Flood(low, seed, l);
                if (wet == null) { log($"water: {b.Name} spills off the map at {l} m"); break; }
                int leak = Array.FindIndex(b.MustStayDry, p => { var v = ToVertex(p.x, p.z); return wet[v.j, v.i]; });
                if (leak >= 0) { log($"water: {b.Name} would reach {b.MustStayDry[leak]} at {l} m"); break; }
                best = wet; bestLevel = l;
            }
            if (best == null) { log($"water: {b.Name} found no level"); continue; }
            int count = 0;
            for (int i = 0; i < Grid; i++)
                for (int j = 0; j < Grid; j++)
                    if (best[j, i]) { level[j, i] = bestLevel; count++; }
            log($"water: {b.Name} level {bestLevel} m (floor {bottom:F1} m, {count * Cell * Cell / 1e6f:F2} km2)");
        }

        // Carry each level two vertices past the shore, so the cells along the shore stay flat under
        // the bank instead of sagging toward the dry minimum where the liquid is still visible.
        for (int pass = 0; pass < 2; pass++)
        {
            var grown = (float[,])level.Clone();
            for (int i = 0; i < Grid; i++)
                for (int j = 0; j < Grid; j++)
                {
                    if (!float.IsNaN(level[j, i])) continue;
                    float m = float.NaN;
                    for (int di = -1; di <= 1; di++)
                        for (int dj = -1; dj <= 1; dj++)
                        {
                            int a = j + dj, c = i + di;
                            if (a < 0 || c < 0 || a >= Grid || c >= Grid || float.IsNaN(level[a, c])) continue;
                            m = float.IsNaN(m) ? level[a, c] : MathF.Max(m, level[a, c]);
                        }
                    grown[j, i] = m;
                }
            level = grown;
        }
        return level;
    }

    static bool[,] Flood(float[,] low, (int j, int i) seed, float l)
    {
        var wet = new bool[Grid, Grid];
        var stack = new Stack<(int j, int i)>();
        stack.Push(seed);
        wet[seed.j, seed.i] = true;
        while (stack.Count > 0)
        {
            var (j, i) = stack.Pop();
            if (j == 0 || i == 0 || j == Grid - 1 || i == Grid - 1) return null; // spilled off the map
            foreach (var (a, c) in new[] { (j + 1, i), (j - 1, i), (j, i + 1), (j, i - 1) })
                if (!wet[a, c] && low[a, c] < l) { wet[a, c] = true; stack.Push((a, c)); }
        }
        return wet;
    }

    static (int j, int i) ToVertex(float wx, float wz) =>
        (Math.Clamp((int)MathF.Round((wx + Half) / Cell), 0, Grid - 1), Math.Clamp((int)MathF.Round((wz + Half) / Cell), 0, Grid - 1));

    /// The sea data file the mod reads (SeaLevel.Load), little-endian: "TVSEA" + version byte 1, int32 grid size,
    /// float32 x and z of vertex (0, 0) and the vertex spacing (m), then grid x grid float32 levels, z rows of
    /// x, NaN = dry.
    public static void Save(float[,] level, string path)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write("TVSEA"u8);
        w.Write((byte)1);
        w.Write(Grid);
        w.Write((float)-Half);
        w.Write((float)-Half);
        w.Write((float)Cell);
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
                w.Write(level[j, i]);
    }

    /// The surface the mod will draw, at full resolution: bilinear between vertices, dry = MinHeight.
    public static float SurfaceAt(float[,] level, float wx, float wz)
    {
        float u = (wx + Half) / Cell, v = (wz + Half) / Cell;
        int j = Math.Clamp((int)u, 0, Grid - 1), i = Math.Clamp((int)v, 0, Grid - 1);
        int j1 = Math.Min(j + 1, Grid - 1), i1 = Math.Min(i + 1, Grid - 1);
        float t = u - j, s = v - i;
        float L(int a, int c) => float.IsNaN(level[a, c]) ? MinHeight : level[a, c];
        float top = L(j, i) + (L(j1, i) - L(j, i)) * t, bot = L(j, i1) + (L(j1, i1) - L(j, i1)) * t;
        return top + (bot - top) * s;
    }
}
