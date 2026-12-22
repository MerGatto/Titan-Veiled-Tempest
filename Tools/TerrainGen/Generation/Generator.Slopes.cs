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
    return Grow(faces);
  }

  /// Grows the steeper allowance a few cells, so a riser at the face's edge is not cut back by
  /// its plain neighbour.
  static float[,] Grow(float[,] faces)
  {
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

  /// The slope limit where walls are weathered (wear, 0..1): 55 degrees elsewhere, there anything
  /// from a slumped 40 to 57, changing every few tens of metres. Under one constant limit
  /// LimitSlope planes a wall into flat facets with ruled edges.
  static float[,] Talus(Noise n, float[,] wear)
  {
    var s = new float[N, N];
    Parallel.For(0, N, x =>
    {
      for (int z = 0; z < N; z++)
      {
        float deg = 55;
        if (wear[x, z] > 0)
        {
          float wx = x - Half, wz = z - Half;
          float v = n.Fbm(wx / 34f + 19, wz / 34f - 44, 3);
          deg = Lerp(55, Lerp(40, 57, Smoothstep(-0.45f, 0.3f, v)), wear[x, z]);
        }
        s[x, z] = MathF.Tan(deg * MathF.PI / 180f);
      }
    });
    return s;
  }

  /// Weathers the steep walls where near > 0: gullies and buttresses that run straight down the
  /// face, whichever way it looks, and beds of rock that come and go along it. Each point takes
  /// its noise from the foot and the brink of the wall below and above it, so a gully keeps its
  /// place all the way down. Returns where the next LimitSlope must allow steeper rock, as
  /// RockFaces does.
  static float[,] GulliedFaces(Noise n, float[,] h, float[,] near)
  {
    var src = Blur(Blur(Blur(h)));
    var faces = new float[N, N];
    float limit = MathF.Tan(55 * MathF.PI / 180f);
    (float x, float z) Grad(float x, float z)
    {
      int i = Math.Clamp((int)x, 1, N - 3), j = Math.Clamp((int)z, 1, N - 3);
      float a = Math.Clamp(x - i, 0, 1), b = Math.Clamp(z - j, 0, 1);
      float Dx(int p, int q) => (src[p + 1, q] - src[p - 1, q]) * 0.5f;
      float Dz(int p, int q) => (src[p, q + 1] - src[p, q - 1]) * 0.5f;
      return (Lerp(Lerp(Dx(i, j), Dx(i + 1, j), a), Lerp(Dx(i, j + 1), Dx(i + 1, j + 1), a), b),
        Lerp(Lerp(Dz(i, j), Dz(i + 1, j), a), Lerp(Dz(i, j + 1), Dz(i + 1, j + 1), a), b));
    }
    // Follows the slope to the end of the steep ground: dir -1 down, +1 up.
    (float x, float z, float len) Trace(float x, float z, int dir)
    {
      const float Step = 1.5f;
      float len = 0;
      for (int k = 0; k < 50; k++)
      {
        var (gx, gz) = Grad(x, z);
        float g = MathF.Sqrt(gx * gx + gz * gz);
        if (g < 0.4f * limit) break;
        x += dir * Step * gx / g; z += dir * Step * gz / g; len += Step;
      }
      return (x - Half, z - Half, len);
    }
    float Cut(float x, float z, float k) =>
      n.Perlin(x / 15f + k, z / 15f - 2 * k) + 0.45f * n.Perlin(x / 6f - k, z / 6f + k);
    Parallel.For(1, N - 1, x =>
    {
      for (int z = 1; z < N - 1; z++)
      {
        if (near[x, z] <= 0) continue;
        var (gx, gz) = Grad(x, z);
        float w = near[x, z] * Smoothstep(0.45f * limit, 0.8f * limit,
          MathF.Sqrt(gx * gx + gz * gz));
        if (w <= 0) continue;
        faces[x, z] = w;
        var foot = Trace(x, z, -1);
        var brink = Trace(x, z, 1);
        float wx = x - Half, wz = z - Half;
        float size = Smoothstep(2, 20, foot.len + brink.len); // low walls get small gullies
        float up = foot.len / MathF.Max(1, foot.len + brink.len);
        float c = 0.7f * (Cut(foot.x, foot.z, 7) + Cut(brink.x, brink.z, 23));
        float gully = 5.5f * Smoothstep(0.05f, 0.75f, c) * Smoothstep(0f, 0.35f, up)
          - 2.2f * Smoothstep(0.1f, 0.8f, -c) * Smoothstep(1f, 0.7f, up);
        float bedH = 4.5f + 2.5f * n.Fbm(wx / 60f + 31, wz / 60f - 17, 2);
        float q = h[x, z] / bedH + 0.7f * n.Fbm(wx / 30f - 8, wz / 30f + 12, 3);
        float fq = q - MathF.Floor(q);
        float beds = bedH * (Smoothstep(0.35f, 0.95f, fq) - fq)
          * Smoothstep(-0.2f, 0.25f, n.Perlin(wx / 27f + 50, wz / 27f + 3));
        float rough = 2.4f * n.Fbm(wx / 9f - 4, wz / 9f + 9, 3);
        h[x, z] += w * size * (beds + rough - gully);
      }
    });
    return Grow(faces);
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
  /// run in forward and backward sweeps until nothing changes. maxSlope is per cell; limits
  /// (optional): a steeper limit per cell, where it is over maxSlope.
  static void LimitSlope(float[,] h, float[,] maxSlope, float[,] limits = null)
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
            ? maxSlope[x, z]
            : MathF.Max(maxSlope[x, z], limits[x, z]), d2 = d1 * r2;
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
            ? maxSlope[x, z]
            : MathF.Max(maxSlope[x, z], limits[x, z]), d2 = d1 * r2;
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
