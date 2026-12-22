namespace TitanVT.Tools.TerrainGen.Imaging;

/// Tileable detail texture set for the terrain's second group (sand, lakebeds, flats): dark
/// orange-brown sand with asymmetric wind ripples and scattered pale water-ice cobbles, as at the
/// Huygens landing site.
///
/// Writes sand_color (2048, sRGB), sand_normal (2048, 8-bit, OpenGL style: R = -dh/dx, G = -dh/dy
/// with y up), sand_height and sand_roughness (1024, gray). Heights and roughness stay at 1024
/// because the game packs both groups' displacement and roughness into one unmipped RGBA32 texture
/// at the largest input size.
public static class SandTextures
{
    const int Size = 2048;
    const int SmallSize = 1024;

    // Mean colour and ranges of the hand-tuned ground set this replaces, so the world XML values
    // still fit.
    static readonly (float r, float g, float b) SandColor = (0.66f, 0.39f, 0.215f);
    static readonly (float r, float g, float b) CobbleColor = (0.64f, 0.53f, 0.42f);
    const float HeightMid = 0.5f, HeightSpan = 0.13f;

    public static void Write(string textureDir, int seed)
    {
        var rng = new Random(seed);
        var noise = new PeriodicNoise(seed);
        var cobbles = Cobbles(rng, noise);

        var relief = new float[Size * Size];  // arbitrary units, for normals and the height map
        var albedo = new Image(Size, Size, 3);
        var rough = new float[Size * Size];

        Parallel.For(0, Size, py =>
        {
            for (int px = 0; px < Size; px++)
            {
                float u = (px + 0.5f) / Size, v = (py + 0.5f) / Size;

                // Wind ripples: whole wave counts across the tile so they wrap; a periodic warp
                // bends and splits crests.
                // ripple fields vs smoother flats
                float patch = Smoothstep(-0.35f, 0.35f, noise.Fbm(u, v, 3, 3));
                float warp = 0.55f * noise.Fbm(u, v, 4, 3) + 0.12f * noise.Fbm(u + 0.3f, v, 16, 2);
                float phase = 13 * u + 2 * v + warp;
                float t = phase - MathF.Floor(phase);
                float ripple = t < 0.72f ? t / 0.72f : (1 - t) / 0.28f;  // long stoss, short lee
                ripple = ripple * ripple * (3 - 2 * ripple);
                float ripAmp = 0.25f + 0.75f * patch;

                float broad = noise.Fbm(u, v, 2, 3);
                float grain = noise.Fbm(u, v, 256, 2);

                // Cobbles: smooth domes, more of them where the ripples fade out.
                float dome = 0, edge = 0, tone = 0;
                foreach (var c in cobbles.Near(u, v))
                {
                    float dx = Wrap(u - c.X) / c.R, dy = Wrap(v - c.Y) / c.R;
                    // slightly oblong, rotated
                    float a = c.Cos * dx + c.Sin * dy, b = (-c.Sin * dx + c.Cos * dy) * c.Aspect;
                    // lumpy outline
                    float th = MathF.Atan2(b, a), w = 1 + 0.16f * MathF.Sin(3 * th + c.Tone * 6)
                        + 0.08f * MathF.Sin(5 * th + c.Density * 9);
                    float d2 = (a * a + b * b) / (w * w);
                    if (d2 < 1)
                    {
                        // half buried: only the cap above the sand shows
                        float hgt = MathF.Max(0, MathF.Sqrt(1 - d2) - 0.3f) * c.R * 110;
                        if (hgt > dome) { dome = hgt; tone = c.Tone; }
                    }
                    // sand banked against it
                    else if (d2 < 1.8f) edge = MathF.Max(edge, 1 - (d2 - 1) / 0.8f);
                }

                int i = py * Size + px;
                relief[i] = ripAmp * ripple * 1.2f + 0.9f * broad + 0.10f * grain
                    + edge * edge * 0.35f + dome;

                // Colour: troughs collect darker grains, crests are a touch paler, faint mottling,
                // speckled grains.
                float spk = Hash(px, py, seed);
                float shade = 1 + 0.10f * (ripple - 0.5f) * ripAmp
                    + 0.05f * noise.Fbm(u + 0.7f, v, 6, 3)
                    + 0.05f * (spk - 0.5f) + 0.04f * grain;
                float warm = 1 + 0.04f * noise.Fbm(u, v + 0.4f, 5, 2);
                float r = SandColor.r * shade * warm, g = SandColor.g * shade,
                    b2 = SandColor.b * shade / warm;
                float ao = 1 - 0.18f * edge * edge;  // contact shadow
                r *= ao; g *= ao; b2 *= ao;
                float rgh = 0.78f + 0.06f * (0.5f - ripple) * ripAmp + 0.05f * (spk - 0.5f);
                if (dome > 0)
                {
                    // sand dusting at the rim
                    float k = 0.8f * Smoothstep(0, 0.5f, dome / (dome + 0.3f));
                    float ct = 0.85f + 0.3f * tone + 0.06f * grain;
                    r = Lerp(r, CobbleColor.r * ct, k);
                    g = Lerp(g, CobbleColor.g * ct, k); b2 = Lerp(b2, CobbleColor.b * ct, k);
                    rgh = Lerp(rgh, 0.55f, k);
                }
                albedo[px, py, 0] = r; albedo[px, py, 1] = g; albedo[px, py, 2] = b2;
                rough[i] = rgh;
            }
        });

        Png.Write(Path.Combine(textureDir, "sand_color.png"), albedo);
        Png.Write(Path.Combine(textureDir, "sand_normal.png"), Normals(relief));
        Png.Write(Path.Combine(textureDir, "sand_height.png"), Downsample(Normalize(relief)));
        Png.Write(Path.Combine(textureDir, "sand_roughness.png"), Downsample(rough));
    }

    /// Normals from the relief, scaled on the 90th percentile slope so ripples (not cobble edges)
    /// set the strength.
    static Image Normals(float[] h)
    {
        var gx = new float[Size * Size];
        var gy = new float[Size * Size];
        Parallel.For(0, Size, y =>
        {
            for (int x = 0; x < Size; x++)
            {
                int xa = (x + Size - 1) % Size, xb = (x + 1) % Size, ya = (y + Size - 1) % Size,
                    yb = (y + 1) % Size;
                gx[y * Size + x] = (h[y * Size + xb] - h[y * Size + xa]) * 0.5f;
                // image y runs down; G points up
                gy[y * Size + x] = (h[ya * Size + x] - h[yb * Size + x]) * 0.5f;
            }
        });
        var mags = new float[Size * Size];
        for (int i = 0; i < mags.Length; i++) mags[i] = MathF.Sqrt(gx[i] * gx[i] + gy[i] * gy[i]);
        Array.Sort(mags);
        float scale = 0.45f / MathF.Max(mags[(int)(mags.Length * 0.90f)], 1e-6f);

        var img = new Image(Size, Size, 3);
        Parallel.For(0, Size, y =>
        {
            for (int x = 0; x < Size; x++)
            {
                int i = y * Size + x;
                float nx = -gx[i] * scale, ny = -gy[i] * scale,
                    len = MathF.Sqrt(nx * nx + ny * ny + 1);
                img[x, y, 0] = nx / len * 0.5f + 0.5f;
                img[x, y, 1] = ny / len * 0.5f + 0.5f;
                img[x, y, 2] = 1 / len * 0.5f + 0.5f;
            }
        });
        return img;
    }

    /// Relief to the ground set's 0.5 +- 0.065 height range (1st..99.5th percentile).
    static float[] Normalize(float[] h)
    {
        var sorted = (float[])h.Clone();
        Array.Sort(sorted);
        float lo = sorted[(int)(sorted.Length * 0.01f)], hi = sorted[(int)(sorted.Length * 0.995f)];
        var o = new float[h.Length];
        for (int i = 0; i < h.Length; i++)
            o[i] = HeightMid + HeightSpan * (Math.Clamp((h[i] - lo) / (hi - lo), 0, 1) - 0.5f);
        return o;
    }

    static Image Downsample(float[] src)
    {
        var img = new Image(SmallSize, SmallSize, 1);
        int f = Size / SmallSize;
        for (int y = 0; y < SmallSize; y++)
            for (int x = 0; x < SmallSize; x++)
            {
                float s = 0;
                for (int j = 0; j < f; j++)
                    for (int i = 0; i < f; i++) s += src[(y * f + j) * Size + x * f + i];
                img[x, y, 0] = s / (f * f);
            }
        return img;
    }

    // ------------------------------------------------------------------ cobbles

    sealed record Cobble(float X, float Y, float R, float Cos, float Sin, float Aspect,
        float Tone, float Density);

    sealed class CobbleGrid
    {
        public const int Cells = 48;
        public readonly List<Cobble>[] Cell = new List<Cobble>[Cells * Cells];

        public IEnumerable<Cobble> Near(float u, float v)
        {
            int cx = (int)(u * Cells), cy = (int)(v * Cells);
            for (int j = -1; j <= 1; j++)
                for (int i = -1; i <= 1; i++)
                {
                    var list = Cell[((cy + j + Cells) % Cells) * Cells + (cx + i + Cells) % Cells];
                    for (int k = 0; k < list.Count; k++) yield return list[k];
                }
        }
    }

    static CobbleGrid Cobbles(Random rng, PeriodicNoise noise)
    {
        var g = new CobbleGrid();
        for (int i = 0; i < g.Cell.Length; i++) g.Cell[i] = new List<Cobble>();
        const int count = 650;
        for (int n = 0; n < count; n++)
        {
            float x = rng.NextSingle(), y = rng.NextSingle();
            // mostly small, a few larger (radius in tile units; a cell is 1/48)
            float r = 0.0025f + 0.0075f * MathF.Pow(rng.NextSingle(), 2.5f);
            float ang = rng.NextSingle() * MathF.PI;
            // fewer of them inside the ripple fields (same field noise as the ripples)
            float patch = Smoothstep(-0.35f, 0.35f, noise.Fbm(x, y, 3, 3));
            if (rng.NextSingle() > 1.1f - 0.8f * patch) continue;
            var c = new Cobble(x, y, r, MathF.Cos(ang), MathF.Sin(ang), 1 + 0.5f * rng.NextSingle(),
                rng.NextSingle(), rng.NextSingle());
            g.Cell[(int)(y * CobbleGrid.Cells) * CobbleGrid.Cells
                + (int)(x * CobbleGrid.Cells)].Add(c);
        }
        return g;
    }

    // ------------------------------------------------------------------ helpers

    static float Wrap(float d) => d - MathF.Round(d);
    static float Lerp(float a, float b, float t) => a + (b - a) * t;
    static float Smoothstep(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    static float Hash(int x, int y, int seed)
    {
        uint h = (uint)(x * 374761393 + y * 668265263 + seed * 144665);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / (float)0x1000000;
    }

    /// Gradient noise that tiles over the unit square: lattice period = frequency.
    sealed class PeriodicNoise
    {
        readonly int[] _perm = new int[512];

        public PeriodicNoise(int seed)
        {
            var p = Enumerable.Range(0, 256).ToArray();
            var rng = new Random(seed ^ 0x5A17);
            for (int i = 255; i > 0; i--) { int j = rng.Next(i + 1); (p[i], p[j]) = (p[j], p[i]); }
            for (int i = 0; i < 512; i++) _perm[i] = p[i & 255];
        }

        float Grad(int ix, int iy, float x, float y)
        {
            float a = _perm[_perm[ix & 255] + (iy & 255)] * (MathF.PI * 2 / 256);
            return MathF.Cos(a) * x + MathF.Sin(a) * y;
        }

        static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

        /// Roughly -1..1; (u, v) in tile units, period = lattice cells per tile.
        public float Perlin(float u, float v, int period)
        {
            float x = u * period, y = v * period;
            int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
            float fx = x - x0, fy = y - y0;
            int xa = Mod(x0, period), xb = Mod(x0 + 1, period), ya = Mod(y0, period),
                yb = Mod(y0 + 1, period);
            float n00 = Grad(xa, ya, fx, fy), n10 = Grad(xb, ya, fx - 1, fy);
            float n01 = Grad(xa, yb, fx, fy - 1), n11 = Grad(xb, yb, fx - 1, fy - 1);
            float sx = Fade(fx), sy = Fade(fy);
            return 1.41f * Lerp(Lerp(n00, n10, sx), Lerp(n01, n11, sx), sy);
        }

        public float Fbm(float u, float v, int period, int octaves)
        {
            float sum = 0, amp = 1, norm = 0;
            for (int o = 0; o < octaves; o++)
            {
                sum += amp * Perlin(u, v, period);
                norm += amp; amp *= 0.5f; period *= 2;
            }
            return sum / norm;
        }

        static int Mod(int a, int m) => ((a % m) + m) % m;
    }
}
