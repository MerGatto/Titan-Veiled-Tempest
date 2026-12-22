using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    /// The carved courses of all channels, head to mouth: one per gorge, one per braid thread.
    static List<Course> Courses(Noise n)
    {
        var list = new List<Course>();
        for (int g = 0; g < Channels.Length; g++)
        {
            var ch = Channels[g];
            if (ch.Braids == 0)
                // One gorge: flat bed, steep walls.
                list.Add(new Course(Meander(n, ch.Points, ch.Depth * 3.1f, 45), ch.Depth,
                    ch.HalfWidth, 0.45f, ch.Liquid, g, ch.Into, ch.Sea));
            else
                // Braided: interlacing threads that split and rejoin (in a broad valley, see
                // RasterizeChannels).
                for (int b = 0; b < ch.Braids; b++)
                    list.Add(new Course(Meander(n, ch.Points, 11.3f * (b + 1), 60), ch.Depth,
                        ch.HalfWidth, 0.35f, ch.Liquid));
        }
        return list;
    }

    static float[,] RasterizeChannels(Noise n)
    {
        var carve = new float[N, N];
        var valley = new float[N, N];
        foreach (var c in Courses(n)) Stamp(carve, c.Pts, c.Depth, c.HalfWidth, c.Wall);
        foreach (var ch in Channels)
            if (ch.Braids > 0) Stamp(valley, Meander(n, ch.Points, 77, 20), 4, 110, 0.0f);
        for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
                carve[x, z] += valley[x, z];
        return carve;
    }

    static float BasinAt(Noise n, float wx, float wz)
    {
        BaseHeight(n, wx, wz, out _, out float basin);
        return basin;
    }

    /// Rivers are drowned canyons, like the real Vid Flumina: liquid flat at the level of what they
    /// flow into (their sea, or the main river at a confluence, which is the same sea), filling the
    /// gorge upstream as far as its floor can be cut to the river's depth under that level by at
    /// most RiverMaxCut. A flat surface has no slope for the liquid to run down or spill sideways
    /// from. The canyon ends in a headwall below the dry gorge, like a fjord (the slope limit that
    /// runs next keeps it from being sheer).
    const float RiverMaxCut = 60;

    static List<River> GradeBeds(float[,] h, List<Course> courses)
    {
        var rivers = new List<River>();
        foreach (var c in courses)
        {
            if (c.Liquid <= 0 || c.Pts.Count < 2) continue;
            int count = c.Pts.Count;
            var nat = c.Pts.Select(p => BedAt(h, p)).ToArray();

            float level = c.Sea;
            if (c.Into >= 0)
            {
                var main = rivers.FirstOrDefault(r => r.Course.Channel == c.Into);
                int at = main == null ? -1 : Nearest(main.Course.Pts, c.Pts[^1]);
                if (main == null || at < main.Head)
                {
                    Log($"river of channel {c.Channel}: joins a dry stretch, left dry");
                    continue;
                }
                level = main.Level;
            }

            // The canyon: from the mouth up while the floor can be cut down to the river's bed.
            var bed = new float[count];
            Array.Fill(bed, float.NaN);
            float floor = level - c.Liquid;
            int head = count;
            while (head > 0 && nat[head - 1] - floor <= RiverMaxCut) { head--; bed[head] = floor; }
            if (count - head < 2)
            {
                Log($"river of channel {c.Channel}: no room for a canyon, left dry");
                continue;
            }
            float most = 0;
            CutRiver(h, c, nat, bed);
            rivers.Add(new River(c, head, level));
            for (int i = head; i < count; i++) most = MathF.Max(most, nat[i] - bed[i]);
            float length = 0;
            for (int i = head; i + 1 < count; i++)
                length += Dist(c.Pts[i].x, c.Pts[i].z, c.Pts[i + 1].x, c.Pts[i + 1].z);
            Log($"river of channel {c.Channel}: flat at {level:F0} m for {length:F0} m, " +
                $"head at ({c.Pts[head].x:F0}, {c.Pts[head].z:F0}), " +
                $"bed cut up to {most:F1} m");
        }
        return rivers;
    }

    static int Nearest(List<(float x, float z)> pts, (float x, float z) p)
    {
        int best = 0;
        for (int i = 1; i < pts.Count; i++)
            if (Dist(pts[i].x, pts[i].z, p.x, p.z) < Dist(pts[best].x, pts[best].z, p.x, p.z))
                best = i;
        return best;
    }

    /// Cuts a course's floor down to bedAt (per point; NaN = leave it): each pixel takes the cut of
    /// the nearest point of the course (interpolated along its segment) with the channel's
    /// cross-section, and the flat floor is set to the bed exactly. Hollows below it are left. The
    /// cut only ever lowers ground, so a tributary cuts freely into its main river's gorge where
    /// they meet.
    static void CutRiver(float[,] h, Course c, float[] nat, float[] bedAt)
    {
        var near = new float[N, N];
        var cut = new float[N, N];
        var bed = new float[N, N];
        var flat = new float[N, N];
        for (int x = 0; x < N; x++) for (int z = 0; z < N; z++) near[x, z] = float.MaxValue;
        for (int i = 0; i + 1 < c.Pts.Count; i++)
        {
            if (float.IsNaN(bedAt[i]) || float.IsNaN(bedAt[i + 1])) continue;
            float b0 = bedAt[i], b1 = bedAt[i + 1];
            float c0 = MathF.Max(0, nat[i] - b0), c1 = MathF.Max(0, nat[i + 1] - b1);
            float hw = c.HalfWidth * (0.7f + 0.5f * i / c.Pts.Count);
            var a = c.Pts[i];
            var b = c.Pts[i + 1];
            float vx = b.x - a.x, vz = b.z - a.z, len2 = MathF.Max(1e-6f, vx * vx + vz * vz);
            int x0 = (int)(MathF.Min(a.x, b.x) - hw) + Half,
                x1 = (int)(MathF.Max(a.x, b.x) + hw) + Half;
            int z0 = (int)(MathF.Min(a.z, b.z) - hw) + Half,
                z1 = (int)(MathF.Max(a.z, b.z) + hw) + Half;
            for (int x = Math.Max(0, x0); x <= Math.Min(N - 1, x1); x++)
                for (int z = Math.Max(0, z0); z <= Math.Min(N - 1, z1); z++)
                {
                    float d = SegmentDist(x - Half, z - Half, a, b);
                    if (d >= hw || d >= near[x, z]) continue;
                    near[x, z] = d;
                    float t = Math.Clamp(((x - Half - a.x) * vx + (z - Half - a.z) * vz) / len2,
                        0, 1), r = d / hw;
                    cut[x, z] = (c0 + (c1 - c0) * t) * Smoothstep(1.0f, c.Wall, r);
                    bed[x, z] = b0 + (b1 - b0) * t;
                    flat[x, z] = Smoothstep(c.Wall + 0.15f, c.Wall, r);
                }
        }
        for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
            {
                if (near[x, z] == float.MaxValue) continue;
                float v = h[x, z] - cut[x, z];
                h[x, z] = Lerp(v, MathF.Min(v, bed[x, z]), flat[x, z]);
            }
    }

    /// The liquid along each river: flat, filling the floor and a little up the walls.
    static List<Water.RiverPoint> RiverPoints(List<River> rivers)
    {
        var list = new List<Water.RiverPoint>();
        foreach (var rv in rivers)
        {
            var c = rv.Course;
            for (int i = rv.Head; i < c.Pts.Count; i++)
            {
                float hw = c.HalfWidth * (0.7f + 0.5f * i / c.Pts.Count) * (c.Wall + 0.3f);
                list.Add(new Water.RiverPoint(c.Pts[i].x, c.Pts[i].z, rv.Level, hw));
            }
        }
        return list;
    }

    /// Bed height under a course point: the lowest ground within 3 m.
    static float BedAt(float[,] h, (float x, float z) p)
    {
        float m = float.MaxValue;
        for (int dx = -3; dx <= 3; dx++)
            for (int dz = -3; dz <= 3; dz++)
            {
                int x = Math.Clamp((int)p.x + dx + Half, 0, N - 1),
                    z = Math.Clamp((int)p.z + dz + Half, 0, N - 1);
                m = MathF.Min(m, h[x, z]);
            }
        return m;
    }

    /// Resamples a course every 8 m and meanders it sideways; the ends stay put so joins connect.
    static List<(float x, float z)> Meander(Noise n, (float x, float z)[] points, float key,
        float amplitude)
    {
        var pts = new List<(float x, float z)>();
        float total = 0;
        for (int i = 0; i + 1 < points.Length; i++)
            total += Dist(points[i].x, points[i].z, points[i + 1].x, points[i + 1].z);
        float s = 0;
        for (int i = 0; i + 1 < points.Length; i++)
        {
            var (ax, az) = points[i];
            var (bx, bz) = points[i + 1];
            float len = Dist(ax, az, bx, bz);
            float nx = -(bz - az) / len, nz = (bx - ax) / len;
            for (float t = 0; t < len; t += 8, s += 8)
            {
                float fade = Smoothstep(0, 150, s) * Smoothstep(0, 150, total - s);
                float off = fade * (amplitude * n.Perlin(s / 260f, key)
                    + 12 * n.Perlin(s / 70f, key + 0.5f));
                pts.Add((ax + (bx - ax) * t / len + nx * off, az + (bz - az) * t / len + nz * off));
            }
        }
        pts.Add(points[^1]);
        return pts;
    }

    /// Carves a polyline into target (max-combined). wall: 0 = rounded V, larger = flatter bed and
    /// steeper walls.
    static void Stamp(float[,] target, List<(float x, float z)> pts, float depth,
        float halfWidth, float wall)
    {
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            float k = (float)i / pts.Count;
            float hw = halfWidth * (0.7f + 0.5f * k);
            // gorges deepen downstream from their heads
            float head = 0.25f + 0.75f * Smoothstep(0, 0.2f, k);
            var a = pts[i];
            var b = pts[i + 1];
            int x0 = (int)(MathF.Min(a.x, b.x) - hw) + Half,
                x1 = (int)(MathF.Max(a.x, b.x) + hw) + Half;
            int z0 = (int)(MathF.Min(a.z, b.z) - hw) + Half,
                z1 = (int)(MathF.Max(a.z, b.z) + hw) + Half;
            for (int x = Math.Max(0, x0); x <= Math.Min(N - 1, x1); x++)
                for (int z = Math.Max(0, z0); z <= Math.Min(N - 1, z1); z++)
                {
                    float d = SegmentDist(x - Half, z - Half, a, b);
                    float v = depth * head * Smoothstep(1.0f, wall, d / hw);
                    if (v > target[x, z]) target[x, z] = v;
                }
        }
    }
}
