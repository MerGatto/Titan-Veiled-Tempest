using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    /// Gives the steep walls where near > 0 (the Vid gorges, Sotra Patera) a rock face instead of
    /// the smooth plane LimitSlope leaves at 55 degrees: beds of rock a few metres thick, each a
    /// riser over a ledge (the beds dip and pinch out), chutes running down the face and ribs
    /// between them. The beds step the plane up and down about itself, so their risers come out at
    /// about 67 degrees: returns where the next LimitSlope must allow that (0..1).
    static float[,] RockFaces(Noise n, float[,] h, float[,] near, float bedBase, float bedVary)
    {
        var src = (float[,])h.Clone();
        var faces = new float[N, N];
        float limit = MathF.Tan(55 * MathF.PI / 180f);
        Parallel.For(1, N - 1, x =>
        {
            for (int z = 1; z < N - 1; z++)
            {
                if (near[x, z] <= 0) continue;
                float gx = (src[x + 1, z] - src[x - 1, z]) * 0.5f,
                    gz = (src[x, z + 1] - src[x, z - 1]) * 0.5f;
                float w = near[x, z] * Smoothstep(0.55f * limit, 0.9f * limit,
                    MathF.Sqrt(gx * gx + gz * gz));
                if (w <= 0) continue;
                faces[x, z] = w;
                float wx = x - Half, wz = z - Half, v = src[x, z];
                float bedH = bedBase + bedVary * n.Fbm(wx / 90f + 31, wz / 90f - 17, 2);
                float q = v / bedH + 0.6f * n.Fbm(wx / 35f - 8, wz / 35f + 12, 2);
                float fq = q - MathF.Floor(q);
                float beds = bedH * (Smoothstep(0.4f, 0.95f, fq) - fq);
                float chute = 4 * Smoothstep(0.1f, 0f,
                    MathF.Abs(n.Perlin(wx / 28f + 3, wz / 28f - 5)));
                float rib = 1.8f * (n.Ridged(wx / 11f - 4, wz / 11f + 9, 2) - 0.5f);
                h[x, z] = v + w * (beds + rib - chute);
            }
        });
        // Grow the allowance a few cells, so a riser at the face's edge is not cut back by its
        // plain neighbour.
        var grown = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                float m = 0;
                for (int dx = -2; dx <= 2; dx++)
                    for (int dz = -2; dz <= 2; dz++)
                    {
                        int xx = x + dx, zz = z + dz;
                        if (xx >= 0 && xx < N && zz >= 0 && zz < N) m = MathF.Max(m, faces[xx, zz]);
                    }
                grown[x, z] = m;
            }
        });
        return grown;
    }

    /// Per-cell slope limits from a 0..1 weight: the full slope where the weight is 1, none (0)
    /// where it is 0.
    static float[,] Slopes(float[,] weight, float slope)
    {
        var s = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++) s[x, z] = weight[x, z] * slope;
        });
        return s;
    }

    /// Lowers every cell to at most (neighbour + maxSlope * distance): a chamfer distance transform
    /// run in forward and backward sweeps until nothing changes. limits (optional): a steeper limit
    /// per cell, where it is over maxSlope.
    static void LimitSlope(float[,] h, float maxSlope, float[,] limits = null)
    {
        float r2 = MathF.Sqrt(2);
        for (int iter = 0; iter < 20; iter++)
        {
            long changed = 0;
            for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                {
                    float v = h[x, z], m = v;
                    float d1 = limits == null
                        ? maxSlope
                        : MathF.Max(maxSlope, limits[x, z]), d2 = d1 * r2;
                    if (x > 0) m = MathF.Min(m, h[x - 1, z] + d1);
                    if (z > 0) m = MathF.Min(m, h[x, z - 1] + d1);
                    if (x > 0 && z > 0) m = MathF.Min(m, h[x - 1, z - 1] + d2);
                    if (x > 0 && z < N - 1) m = MathF.Min(m, h[x - 1, z + 1] + d2);
                    if (m < v) { h[x, z] = m; changed++; }
                }
            for (int x = N - 1; x >= 0; x--)
                for (int z = N - 1; z >= 0; z--)
                {
                    float v = h[x, z], m = v;
                    float d1 = limits == null
                        ? maxSlope
                        : MathF.Max(maxSlope, limits[x, z]), d2 = d1 * r2;
                    if (x < N - 1) m = MathF.Min(m, h[x + 1, z] + d1);
                    if (z < N - 1) m = MathF.Min(m, h[x, z + 1] + d1);
                    if (x < N - 1 && z < N - 1) m = MathF.Min(m, h[x + 1, z + 1] + d2);
                    if (x < N - 1 && z > 0) m = MathF.Min(m, h[x + 1, z - 1] + d2);
                    if (m < v) { h[x, z] = m; changed++; }
                }
            Log($"  pass {iter + 1}: {changed} cells lowered");
            if (changed == 0) break;
        }
    }

    static float[,] Blur(float[,] src)
    {
        var dst = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                float sum = 0; int cnt = 0;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        int ix = x + dx, iz = z + dz;
                        if (ix < 0 || iz < 0 || ix >= N || iz >= N) continue;
                        sum += src[ix, iz]; cnt++;
                    }
                dst[x, z] = sum / cnt;
            }
        });
        return dst;
    }

    static void Stats(float[,] h)
    {
        float min = float.MaxValue, max = float.MinValue;
        foreach (float v in h) { min = MathF.Min(min, v); max = MathF.Max(max, v); }
        Log($"height range {min:F1} .. {max:F1} m");
        if (min < 8)
            throw new InvalidOperationException("terrain dips below the importer minimum of 8 m");
    }

    /// Slope as the surface classes (detail set and colormap) see it. In the Belet dune field it
    /// counts for less, so dune flanks stay sand and only the steepest megadune faces turn rocky;
    /// sand elsewhere (dry seabeds) keeps its rocky terrace scarps. Capped by sand so a sea or
    /// island drawn over the dunes wins.
    static float SurfaceSlope(Noise n, float[,] h, float[,] sand, int x, int z)
    {
        float wx = x - Half, wz = z - Half;
        float wpx = wx + 140 * n.Fbm(wx / 900f, wz / 900f, 3);
        float wpz = wz + 140 * n.Fbm(wx / 900f + 50, wz / 900f - 30, 3);
        float dune = MathF.Min(sand[x, z], DuneCover(n, wpx, wpz));
        return Slope(h, x, z) * (1 - 0.6f * dune);
    }

    static float Slope(float[,] h, int x, int z)
    {
        int x0 = Math.Max(0, x - 1), x1 = Math.Min(N - 1, x + 1), z0 = Math.Max(0, z - 1),
            z1 = Math.Min(N - 1, z + 1);
        float dx = (h[x1, z] - h[x0, z]) / (x1 - x0), dz = (h[x, z1] - h[x, z0]) / (z1 - z0);
        return MathF.Sqrt(dx * dx + dz * dz);
    }
}
