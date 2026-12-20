namespace TerrainGen;

/// Seeded 2D gradient noise with fBm, ridged and cellular variants. Inputs are in noise units
/// (divide world metres by a feature size before calling).
public sealed class Noise
{
    readonly int[] _perm = new int[512];
    readonly int _seed;

    public Noise(int seed)
    {
        _seed = seed;
        var p = Enumerable.Range(0, 256).ToArray();
        var rng = new Random(seed);
        for (int i = 255; i > 0; i--) { int j = rng.Next(i + 1); (p[i], p[j]) = (p[j], p[i]); }
        for (int i = 0; i < 512; i++) _perm[i] = p[i & 255];
    }

    static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    static float Grad(int h, float x, float y)
    {
        // 8 gradient directions
        switch (h & 7)
        {
            case 0: return x + y;
            case 1: return -x + y;
            case 2: return x - y;
            case 3: return -x - y;
            case 4: return x * 1.41421f;
            case 5: return -x * 1.41421f;
            case 6: return y * 1.41421f;
            default: return -y * 1.41421f;
        }
    }

    /// Perlin noise, roughly -1..1.
    public float Perlin(float x, float y)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float xf = x - xi, yf = y - yi;
        xi &= 255; yi &= 255;
        float u = Fade(xf), v = Fade(yf);
        int aa = _perm[_perm[xi] + yi], ab = _perm[_perm[xi] + yi + 1];
        int ba = _perm[_perm[xi + 1] + yi], bb = _perm[_perm[xi + 1] + yi + 1];
        float x1 = Lerp(Grad(aa, xf, yf), Grad(ba, xf - 1, yf), u);
        float x2 = Lerp(Grad(ab, xf, yf - 1), Grad(bb, xf - 1, yf - 1), u);
        return Lerp(x1, x2, v) * 0.7071f;
    }

    public float Fbm(float x, float y, int octaves, float lacunarity = 2.03f, float gain = 0.5f)
    {
        float sum = 0, amp = 1, norm = 0;
        for (int i = 0; i < octaves; i++)
        {
            sum += Perlin(x + i * 17.3f, y - i * 11.7f) * amp;
            norm += amp;
            amp *= gain;
            x *= lacunarity; y *= lacunarity;
        }
        return sum / norm;
    }

    /// Ridged multifractal, 0..1, sharp crests.
    public float Ridged(float x, float y, int octaves, float lacunarity = 2.07f, float gain = 0.5f)
    {
        float sum = 0, amp = 1, norm = 0, weight = 1;
        for (int i = 0; i < octaves; i++)
        {
            float n = 1 - MathF.Abs(Perlin(x + i * 31.1f, y + i * 7.9f) * 1.4f);
            n = Math.Clamp(n, 0, 1);
            n *= n;
            n *= weight;
            weight = Math.Clamp(n * 1.6f, 0, 1);
            sum += n * amp;
            norm += amp;
            amp *= gain;
            x *= lacunarity; y *= lacunarity;
        }
        return sum / norm;
    }

    /// Cellular noise: distance to nearest and second nearest jittered cell point.
    public (float f1, float f2, int id) Worley(float x, float y)
    {
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        float f1 = float.MaxValue, f2 = float.MaxValue;
        int id = 0;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int gx = cx + dx, gy = cy + dy;
                uint h = Hash(gx, gy);
                float px = gx + (h & 0xFFFF) / 65535f;
                float py = gy + (h >> 16) / 65535f;
                float d = MathF.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
                if (d < f1) { f2 = f1; f1 = d; id = (int)(h & 0x7FFFFFFF); }
                else if (d < f2) f2 = d;
            }
        return (f1, f2, id);
    }

    /// Cellular edges: distance to the nearest border between two cells (in cell units), the id of the cell the
    /// point is in, and the id of the cell across that border.
    public (float d, int id, int across) WorleyEdge(float x, float y)
    {
        int cx = (int)MathF.Floor(x), cy = (int)MathF.Floor(y);
        float mx = 0, my = 0, md = float.MaxValue;
        int mgx = 0, mgy = 0, id = 0;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                int gx = cx + dx, gy = cy + dy;
                uint h = Hash(gx, gy);
                float rx = gx + (h & 0xFFFF) / 65535f - x, ry = gy + (h >> 16) / 65535f - y;
                float d = rx * rx + ry * ry;
                if (d < md) { md = d; mx = rx; my = ry; mgx = gx; mgy = gy; id = (int)(h & 0x7FFFFFFF); }
            }
        float best = float.MaxValue;
        int across = id;
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
            {
                int gx = mgx + dx, gy = mgy + dy;
                if (gx == mgx && gy == mgy) continue;
                uint h = Hash(gx, gy);
                float rx = gx + (h & 0xFFFF) / 65535f - x, ry = gy + (h >> 16) / 65535f - y;
                float ex = rx - mx, ey = ry - my, el = MathF.Sqrt(ex * ex + ey * ey);
                if (el < 1e-6f) continue;
                // Distance to the bisector between the nearest point and this one.
                float d = ((mx + rx) * 0.5f * ex + (my + ry) * 0.5f * ey) / el;
                if (d < best) { best = d; across = (int)(h & 0x7FFFFFFF); }
            }
        return (best, id, across);
    }

    uint Hash(int x, int y)
    {
        unchecked
        {
            uint h = (uint)(x * 374761393 + y * 668265263 + _seed * 144665);
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }
    }

    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    public static float Smoothstep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3 - 2 * t);
    }
}
