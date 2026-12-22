using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    /// Surface band node type per column: Dirt (GroupOne, the rock detail set) on slopes, Crust
    /// (GroupTwo, the sand set) on sand, lakebeds, slush flows and open ground, both in between.
    /// That is the vanilla pairing: the mesh packer turns Crust into vertex colour z = 0 and Dirt
    /// into z = 1, and the shader draws z = 0 with GroupTwo, so Europa's and Mars's flat ground is
    /// Crust (snow, Mars detail) and their cliffs are Dirt (ChunkyRock, DarkPointyRock). Macro is
    /// always set so the macro textures apply. Ground under liquid always has Crust as well: the
    /// game gives a 32 m vein cluster its surface ore sets (Surface Value="true", the sea floor and
    /// river bed deposits among them) only where some voxel in it has the Crust flag, so a rocky
    /// sea floor of Dirt alone would get no surface ore.
    static byte[,] SurfaceTypes(Noise n, float[,] h, float[,] sand, float[,] water)
    {
        var t = new byte[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                float wx = x - Half, wz = z - Half;
                // Slush flows are smooth ice like the sand set; only their steep fronts and ridges
                // stay rock.
                float rock = SurfaceSlope(n, h, sand, x, z) * 1.6f
                    + 0.35f * n.Fbm(wx / 250f, wz / 250f, 3) - sand[x, z] * 0.8f
                    - SlushCover(n, wx, wz) * 0.6f;
                t[x, z] = rock > 0.55f ? (byte)(Voxel.TypeDirt | Voxel.TypeMacro)
                    : rock > 0.25f ? (byte)(Voxel.TypeCrust | Voxel.TypeDirt | Voxel.TypeMacro)
                    : (byte)(Voxel.TypeCrust | Voxel.TypeMacro);
                if (Water.SurfaceAt(water, wx, wz) - h[x, z] > 0.3f) t[x, z] |= Voxel.TypeCrust;
            }
        });
        return t;
    }

    static Image Minimap(float[,] h)
    {
        const int size = 512;
        int step = N / size;
        float min = float.MaxValue, max = float.MinValue;
        foreach (float v in h) { min = MathF.Min(min, v); max = MathF.Max(max, v); }
        var img = new Image(size, size, 4);
        var light = Normalize(-1, 1, 1.2f); // from the north-west
        for (int py = 0; py < size; py++)
            for (int px = 0; px < size; px++)
            {
                int x = px * step + step / 2, z = (size - 1 - py) * step + step / 2;
                int xa = Math.Max(0, x - step), xb = Math.Min(N - 1, x + step);
                int za = Math.Max(0, z - step), zb = Math.Min(N - 1, z + step);
                float dx = (h[xb, z] - h[xa, z]) / (xb - xa),
                    dz = (h[x, zb] - h[x, za]) / (zb - za);
                var nrm = Normalize(-dx * 2.5f, -dz * 2.5f, 1);
                float shade = Math.Clamp(nrm.x * light.x + nrm.y * light.y + nrm.z * light.z, 0, 1);
                float elev = (h[x, z] - min) / (max - min);
                float v = Math.Clamp(0.25f + 0.6f * shade + 0.2f * elev, 0, 1);
                img[px, py, 0] = v;
                img[px, py, 1] = v * 0.93f;
                img[px, py, 2] = v * 0.82f;
                img[px, py, 3] = 1;
            }
        return img;
    }

    /// Macro albedo, 1 m per pixel, in the same dark 0..0.125 range as the tuned Europa-based map:
    /// brighter on sand and lakebeds, darker on rock. Each terrain class gets a hue around that
    /// brightness: warm grey rock, tan plains, darker red-brown dune sand, pale yellowish evaporite
    /// on lakebeds, pale grey ice on the cryovolcanic slush flows. Dithered, because the whole map
    /// only spans 32 of the 256 levels.
    static Image Colormap(Noise n, float[,] h, float[,] sand)
    {
        const int size = 4096;
        int step = N / size;
        var img = new Image(size, size, 3);
        Parallel.For(0, size, py =>
        {
            for (int px = 0; px < size; px++)
            {
                int x = px * step, z = (size - 1 - py) * step;
                float wx = x - Half, wz = z - Half;
                float flat = 1 - Smoothstep(0.15f, 0.8f, SurfaceSlope(n, h, sand, x, z));
                float v = 0.035f + 0.09f * Math.Clamp(0.5f * flat + 0.6f * sand[x, z], 0, 1);
                v += 0.008f * n.Fbm(wx / 120f, wz / 120f, 3);

                BaseHeight(n, wx, wz, out _, out float basin, out float land);
                basin *= 1 - land; // islands are coloured as upland, not seabed
                float dune = Math.Clamp(sand[x, z] - basin, 0, 1);
                float rock = 1 - flat;
                // class weights -> tint (multiplies the grey level, about 1 on average)
                float wRock = rock * (1 - basin), wDune = dune * flat, wBasin = basin * flat;
                float wPlain = MathF.Max(0, 1 - wRock - wDune - wBasin);
                float sum = wRock + wDune + wBasin + wPlain;
                float tr = (wRock * 1.06f + wPlain * 1.16f + wDune * 1.22f + wBasin * 1.06f) / sum;
                float tg = (wRock * 0.99f + wPlain * 1.00f + wDune * 0.93f + wBasin * 1.03f) / sum;
                float tb = (wRock * 0.95f + wPlain * 0.80f + wDune * 0.74f + wBasin * 0.86f) / sum;
                v *= (wRock + wPlain + wDune * 0.72f + wBasin) / sum;
                // broad hue drift so large areas do not read as one flat colour
                float drift = 0.06f * n.Fbm(wx / 700f + 31, wz / 700f - 17, 3);
                tr *= 1 + drift; tb *= 1 - drift;

                // Frozen slush from the cryovolcanoes: paler, greyer water ice, mottled, fading out
                // at the lobed margins. Steep fronts and pressure ridges keep some of the rock
                // colour.
                float slush = SlushCover(n, wx, wz) * (1 - 0.4f * rock);
                if (slush > 0)
                {
                    // near the map's 0.14 ceiling, so it shows in game
                    float vs = 0.128f + 0.008f * n.Fbm(wx / 45f + 7, wz / 45f - 11, 3);
                    v = Lerp(v, vs, slush);
                    tr = Lerp(tr, 1.00f, slush);
                    tg = Lerp(tg, 1.00f, slush);
                    tb = Lerp(tb, 1.03f, slush);
                }

                float dither = (DitherHash(px, py) - 0.5f) / 255f;
                img[px, py, 0] = Math.Clamp(v * tr + dither, 0, 0.14f);
                img[px, py, 1] = Math.Clamp(v * tg + dither, 0, 0.14f);
                img[px, py, 2] = Math.Clamp(v * tb + dither, 0, 0.14f);
            }
        });
        return img;
    }

    /// Square of the macro colormap around world (cx, cz), brightened 7x so its dark 0..0.14 range
    /// is visible.
    static Image ColormapCrop(Image map, float cx, float cz, int half)
    {
        int size = map.Width, scale = N / size;
        var img = new Image(2 * half / scale, 2 * half / scale, 3);
        for (int py = 0; py < img.Height; py++)
            for (int px = 0; px < img.Width; px++)
            {
                int mx = Math.Clamp((int)((cx - half + Half) / scale) + px, 0, size - 1);
                int my = Math.Clamp(size - 1 - (int)((cz + half + Half) / scale) + py, 0, size - 1);
                for (int c = 0; c < 3; c++) img[px, py, c] = Math.Min(1, map[mx, my, c] * 7);
            }
        return img;
    }

    static float DitherHash(int x, int y)
    {
        uint k = (uint)(x * 73856093 ^ y * 19349663);
        k = (k ^ (k >> 13)) * 1274126177u;
        return ((k ^ (k >> 16)) & 0xFFFF) / 65536f;
    }

    /// Tangent-space macro normals, R = -dh/dx, G = -dh/dz (north up), same convention as Europa's
    /// map.
    static Image NormalMap(float[,] h)
    {
        const int size = 2048;
        int step = N / size;
        var img = new Image(size, size, 4);
        Parallel.For(0, size, py =>
        {
            for (int px = 0; px < size; px++)
            {
                int x = px * step, z = (size - 1 - py) * step;
                int xa = Math.Max(0, x - step), xb = Math.Min(N - 1, x + step);
                int za = Math.Max(0, z - step), zb = Math.Min(N - 1, z + step);
                float dx = (h[xb, z] - h[xa, z]) / (xb - xa),
                    dz = (h[x, zb] - h[x, za]) / (zb - za);
                var nrm = Normalize(-dx, -dz, 1);
                img[px, py, 0] = nrm.x * 0.5f + 0.5f;
                img[px, py, 1] = nrm.y * 0.5f + 0.5f;
                img[px, py, 2] = nrm.z * 0.5f + 0.5f;
                img[px, py, 3] = 1;
            }
        });
        return img;
    }
}
