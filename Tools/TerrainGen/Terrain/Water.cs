using System.Text;
using TitanVT.Sea.Simulation;

namespace TitanVT.Tools.TerrainGen.Terrain;

/// Liquid methane: one height field over the whole map, 512 x 512 vertices 8 m apart (fine enough
/// for rivers), read by the mod's SeaLevel (sea data file) and drawn by its SeaSurface as the
/// triangles whose three vertices all have a level (NaN = none). Rings of edge vertices just under
/// the ground keep the edge of the surface out of sight.
public static class Water
{
    /// Highest level a body may reach, and the level a dry vertex counts as between vertices.
    public const int MinHeight = 0, MaxHeight = 255;
    const int Grid = 512, Cell = Voxel.WorldSize / Grid, Half = Voxel.WorldSize / 2;

    /// MaxLevel: the intended level; lower only if the liquid would otherwise spill past a
    /// MustStayDry point. MaxRadius: for a lake in a pit or pan, the liquid may not reach farther
    /// than this from the seed, so it stops just under the lowest point of the rim. MinDepth: a
    /// body shallower than this is left out (a puddle).
    public sealed record Body(string Name, float SeedX, float SeedZ,
        (float x, float z)[] MustStayDry, int MaxLevel = MaxHeight - 1,
        float MaxRadius = float.PositiveInfinity, float MinDepth = 0);

    /// A point on a river's course: its liquid surface there and how far to either side the liquid
    /// may reach.
    public sealed record RiverPoint(float X, float Z, float Level, float HalfWidth);

    /// Vertex levels (NaN = dry). Each body floods from its seed at the highest whole-metre level
    /// that keeps every MustStayDry point dry, so the liquid stops at the lowest sill instead of
    /// spilling. Rivers: each vertex near a course that has ground under the river's surface takes
    /// that surface (the highest where courses or a sea meet), except within 60 m of a MustStayDry
    /// point.
    public static float[,] Fill(float[,] h, IEnumerable<Body> bodies,
        IEnumerable<RiverPoint> rivers,
        (float x, float z)[] riversStayDry, Action<string> log)
    {
        // Lowest ground in each vertex's block (one cell across): a vertex next to the liquid is
        // wet when any of its block is below the level, so the surface reaches the shore. The
        // liquid spreads only through vertices whose middle (core) is below it, so it cannot leak
        // between two pits whose rims fall inside one block.
        var low = new float[Grid, Grid];
        var core = new float[Grid, Grid];
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
            {
                float m = float.MaxValue, c = float.MaxValue;
                for (int dx = -Cell / 2; dx < Cell / 2; dx++)
                    for (int dz = -Cell / 2; dz < Cell / 2; dz++)
                    {
                        int x = Math.Clamp(j * Cell + dx, 0, Voxel.WorldSize - 1),
                            z = Math.Clamp(i * Cell + dz, 0, Voxel.WorldSize - 1);
                        m = MathF.Min(m, h[x, z]);
                        if (Math.Abs(dx) <= Cell / 4 && Math.Abs(dz) <= Cell / 4)
                            c = MathF.Min(c, h[x, z]);
                    }
                low[j, i] = m;
                core[j, i] = c;
            }

        var level = new float[Grid, Grid];
        for (int i = 0; i < Grid; i++) for (int j = 0; j < Grid; j++) level[j, i] = float.NaN;

        foreach (var b in bodies)
        {
            var seed = ToVertex(b.SeedX, b.SeedZ);
            if (!float.IsNaN(level[seed.j, seed.i])) continue; // already under an earlier body
            float bottom = core[seed.j, seed.i];
            bool[,] best = null;
            int bestLevel = 0;
            for (int l = (int)MathF.Ceiling(bottom) + 1; l <= b.MaxLevel; l++)
            {
                var wet = Flood(core, low, seed, l);
                if (wet == null) { log($"water: {b.Name} spills off the map at {l} m"); break; }
                int leak = Array.FindIndex(b.MustStayDry, p =>
                {
                    var v = ToVertex(p.x, p.z);
                    return wet[v.j, v.i];
                });
                if (leak >= 0)
                {
                    log($"water: {b.Name} would reach {b.MustStayDry[leak]} at {l} m");
                    break;
                }
                if (Reach(wet, seed) * Cell > b.MaxRadius)
                {
                    log($"water: {b.Name} would top its rim at {l} m " +
                        $"(seed floor {bottom:F1} m, " +
                        $"reach {Reach(wet, seed) * Cell:F0} m)");
                    break;
                }
                best = wet; bestLevel = l;
            }
            if (best == null) { log($"water: {b.Name} found no level"); continue; }
            int count = 0;
            float floor = float.MaxValue;
            for (int i = 0; i < Grid; i++)
                for (int j = 0; j < Grid; j++)
                    if (best[j, i]) { count++; floor = MathF.Min(floor, low[j, i]); }
            if (bestLevel - floor < b.MinDepth)
            {
                log($"water: {b.Name} is only {bestLevel - floor:F1} m deep, left dry");
                continue;
            }
            for (int i = 0; i < Grid; i++)
                for (int j = 0; j < Grid; j++)
                    if (best[j, i]) level[j, i] = bestLevel;
            log($"water: {b.Name} level {bestLevel} m " +
                $"(deepest {bestLevel - floor:F1} m, " +
                $"{count * Cell * Cell / 1e6f:F2} km2)");
        }

        // Each vertex near rivers takes the level of the nearest river point that has ground under
        // it (where two rivers overlap at a confluence, each side keeps its own river's level
        // instead of the higher one spilling over), and over a sea the higher of the two.
        int riverVertices = 0;
        var river = new float[Grid, Grid];
        var nearest = new float[Grid, Grid];
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
            {
                river[j, i] = float.NaN;
                nearest[j, i] = float.MaxValue;
            }
        foreach (var r in rivers)
        {
            if (riversStayDry.Any(p => MathF.Abs(p.x - r.X) < 60 && MathF.Abs(p.z - r.Z) < 60))
                continue;
            var (cj, ci) = ToVertex(r.X, r.Z);
            int span = (int)MathF.Ceiling(r.HalfWidth / Cell) + 1;
            for (int i = Math.Max(0, ci - span); i <= Math.Min(Grid - 1, ci + span); i++)
                for (int j = Math.Max(0, cj - span); j <= Math.Min(Grid - 1, cj + span); j++)
                {
                    float dx = j * Cell - Half - r.X, dz = i * Cell - Half - r.Z,
                        d2 = dx * dx + dz * dz;
                    if (d2 > Sq(r.HalfWidth + Cell / 2) || low[j, i] >= r.Level
                        || d2 >= nearest[j, i])
                        continue;
                    nearest[j, i] = d2;
                    river[j, i] = r.Level;
                }
        }
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
            {
                if (float.IsNaN(river[j, i])) continue;
                if (float.IsNaN(level[j, i])) riverVertices++;
                level[j, i] = float.IsNaN(level[j, i])
                    ? river[j, i]
                    : MathF.Max(level[j, i], river[j, i]);
            }
        if (riverVertices > 0)
            log($"water: rivers cover {riverVertices * Cell * Cell / 1e6f:F2} km2");

        // Edge rings: the game draws only triangles whose three vertices all have a level, so the
        // surface ends at the outermost ring. Two rings of vertices around the liquid take the
        // level of their highest wet neighbour, but no more than 1 m under the lowest ground of
        // their own block: under a bank the surface stays flat, and where the ground beside the
        // liquid is lower (a perched lake, a river above a slope) it dips just under the ground.
        // Either way the edge of the drawn surface is always under the terrain.
        for (int pass = 0; pass < 2; pass++)
        {
            var ring = (float[,])level.Clone();
            for (int i = 0; i < Grid; i++)
                for (int j = 0; j < Grid; j++)
                {
                    if (!float.IsNaN(level[j, i])) continue;
                    float m = float.NaN;
                    for (int di = -1; di <= 1; di++)
                        for (int dj = -1; dj <= 1; dj++)
                        {
                            int a = j + dj, c = i + di;
                            if (a < 0 || c < 0 || a >= Grid || c >= Grid
                                || float.IsNaN(level[a, c]))
                                continue;
                            m = float.IsNaN(m) ? level[a, c] : MathF.Max(m, level[a, c]);
                        }
                    if (!float.IsNaN(m)) ring[j, i] = MathF.Min(m, low[j, i] - 1);
                }
            level = ring;
        }
        return level;
    }

    static float Sq(float v) => v * v;

    /// Where the drawn surface shows as a steep sheet: liquid above the ground (visible) at a point
    /// where the surface slopes more than 1:2 (a curtain where it falls toward a dry vertex, or a
    /// step between two levels). Scans the terrain at 1 m and logs the worst spots, one per 120 m.
    public static int Exposed(float[,] h, float[,] level, Action<string> log)
    {
        var hits = new System.Collections.Concurrent.ConcurrentBag<(float x, float z, float s,
            float lv, float g)>();
        Parallel.For(1, Voxel.WorldSize - 1, x =>
        {
            for (int z = 1; z < Voxel.WorldSize - 1; z++)
            {
                float wx = x - Half, wz = z - Half;
                float s0 = SurfaceAt(level, wx, wz);
                if (s0 < 1 || s0 <= h[x, z] + 0.2f) continue;
                float gx = (SurfaceAt(level, wx + 1, wz) - SurfaceAt(level, wx - 1, wz)) / 2;
                float gz = (SurfaceAt(level, wx, wz + 1) - SurfaceAt(level, wx, wz - 1)) / 2;
                float slope = MathF.Sqrt(gx * gx + gz * gz);
                if (slope > 0.5f) hits.Add((wx, wz, slope, s0, h[x, z]));
            }
        });
        var shown = new List<(float x, float z)>();
        foreach (var e in hits.OrderByDescending(e => (e.lv - e.g) * e.s))
        {
            if (shown.Any(p => MathF.Abs(p.x - e.x) < 120 && MathF.Abs(p.z - e.z) < 120)) continue;
            shown.Add((e.x, e.z));
            if (shown.Count <= 15)
                log($"water: steep visible surface at ({e.x}, {e.z}): " +
                    $"slope {e.s:F1}, liquid {e.lv:F1} m over ground {e.g:F1} m");
        }
        log($"water: {hits.Count} m2 of steep visible surface");
        return hits.Count;
    }

    /// Farthest wet vertex from the seed, in vertices.
    static float Reach(bool[,] wet, (int j, int i) seed)
    {
        float r = 0;
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
                if (wet[j, i])
                    r = MathF.Max(r,
                        MathF.Sqrt((j - seed.j) * (j - seed.j) + (i - seed.i) * (i - seed.i)));
        return r;
    }

    static bool[,] Flood(float[,] core, float[,] low, (int j, int i) seed, float l)
    {
        var wet = new bool[Grid, Grid];
        var spread = new bool[Grid, Grid];
        var stack = new Stack<(int j, int i)>();
        stack.Push(seed);
        wet[seed.j, seed.i] = spread[seed.j, seed.i] = true;
        while (stack.Count > 0)
        {
            var (j, i) = stack.Pop();
            // spilled off the map
            if (j == 0 || i == 0 || j == Grid - 1 || i == Grid - 1) return null;
            foreach (var (a, c) in new[] { (j + 1, i), (j - 1, i), (j, i + 1), (j, i - 1) })
            {
                if (spread[a, c]) continue;
                if (core[a, c] < l) { wet[a, c] = spread[a, c] = true; stack.Push((a, c)); }
                // shore vertex: wet, but the liquid goes no further
                else if (low[a, c] < l) wet[a, c] = true;
            }
        }
        return wet;
    }

    static (int j, int i) ToVertex(float wx, float wz) =>
        (Math.Clamp((int)MathF.Round((wx + Half) / Cell), 0, Grid - 1),
            Math.Clamp((int)MathF.Round((wz + Half) / Cell), 0, Grid - 1));

    /// Ground columns per sea cell side: the game's atmosphere cells are 2 m across.
    public const int Columns = Cell / 2;

    /// The sea data file the mod reads (SeaLevel.Load), little-endian: "TVSEA" + version byte 2,
    /// int32 grid size, float32 x and z of vertex (0, 0) and the vertex spacing (m), then grid x
    /// grid float32 levels, z rows of x, NaN = dry. Then the ground under the liquid, so the mod
    /// can tell a bank above the level from the sea: int32 block count, then per block int32 cell
    /// index (z * (grid - 1) + x) and Columns x Columns uint16, z rows of x, the lowest ground (cm)
    /// of each 2 m column of that cell. One block for every cell with a level at a corner.
    public static void Save(float[,] level, float[,] h, string path)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(Encoding.ASCII.GetBytes(SeaFileFormat.Magic));
        w.Write(SeaFileFormat.Version);
        w.Write(Grid);
        w.Write((float)-Half);
        w.Write((float)-Half);
        w.Write((float)Cell);
        for (int i = 0; i < Grid; i++)
            for (int j = 0; j < Grid; j++)
                w.Write(level[j, i]);

        var cells = new List<int>();
        for (int i = 0; i < Grid - 1; i++)
            for (int j = 0; j < Grid - 1; j++)
                if (!float.IsNaN(level[j, i]) || !float.IsNaN(level[j + 1, i])
                    || !float.IsNaN(level[j, i + 1]) || !float.IsNaN(level[j + 1, i + 1]))
                    cells.Add(i * (Grid - 1) + j);
        w.Write(cells.Count);
        foreach (int c in cells)
        {
            w.Write(c);
            int x0 = c % (Grid - 1) * Cell, z0 = c / (Grid - 1) * Cell;
            for (int cz = 0; cz < Columns; cz++)
                for (int cx = 0; cx < Columns; cx++)
                {
                    // Heights are samples at whole metres: the column's samples and those on its
                    // far edges.
                    float m = float.MaxValue;
                    for (int dz = 0; dz <= 2; dz++)
                        for (int dx = 0; dx <= 2; dx++)
                            m = MathF.Min(m, h[Math.Min(x0 + cx * 2 + dx, Voxel.WorldSize - 1),
                                Math.Min(z0 + cz * 2 + dz, Voxel.WorldSize - 1)]);
                    w.Write((ushort)Math.Clamp((int)MathF.Floor(m * 100), 0, ushort.MaxValue));
                }
        }
    }

    /// The surface the mod will draw, at full resolution: the mesh's triangles, (x, z), (x, z+1),
    /// (x+1, z+1) and (x, z), (x+1, z+1), (x+1, z); a triangle with a vertex that has no level is
    /// not drawn (MinHeight).
    public static float SurfaceAt(float[,] level, float wx, float wz)
    {
        float u = (wx + Half) / Cell, v = (wz + Half) / Cell;
        int j = Math.Clamp((int)u, 0, Grid - 2), i = Math.Clamp((int)v, 0, Grid - 2);
        float t = u - j, s = v - i;
        float a = level[j, i], d = level[j + 1, i + 1];
        float r = s >= t ? a + (level[j, i + 1] - a) * s + (d - level[j, i + 1]) * t
                         : a + (level[j + 1, i] - a) * t + (d - level[j + 1, i]) * s;
        return float.IsNaN(r) ? MinHeight : r;
    }
}
