using System.Text;
using static TerrainGen.Noise;

namespace TerrainGen;

/// Builds the TitanVT world: terrain chunks, macro textures, minimap and region maps.
///
/// Coordinates: world x / z in metres, -2048..2048, north = +z. Column (x, z) of the height array is
/// world (x - 2048, z - 2048). All images are written north-up (top row = +z), which is how the game
/// samples them (RegionManager.TryGetRegionAtWorldPosition, terrain macro UVs).
public static class Generator
{
    const int N = Voxel.WorldSize;
    const int Half = N / 2;
    const int RegionTexSize = 512;

    // ------------------------------------------------------------------ layout

    sealed record Blob(float Cx, float Cz, float A, float B, float RotDeg, float Wobble, int Id)
    {
        /// Normalised elliptic distance: 1 on the (noisy) boundary.
        public float Metric(Noise n, float x, float z)
        {
            float dx = x - Cx, dz = z - Cz;
            float r = RotDeg * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r);
            float u = (dx * c + dz * s) / A, v = (-dx * s + dz * c) / B;
            float len = MathF.Sqrt(u * u + v * v);
            if (len < 1e-4f) return 0;
            float boundary = 1 + Wobble * n.Perlin(u / len * 1.7f + Id * 13.1f, v / len * 1.7f - Id * 7.3f);
            return len / boundary;
        }
    }

    sealed record Crater(string Key, float Cx, float Cz, float R, float Rim, float Depth, float Peak);

    sealed record Channel(float Depth, float HalfWidth, (float x, float z)[] Points);

    // Dry methane lakebeds
    static readonly Blob Kraken = new(-700, -330, 700, 430, 25, 0.16f, 1);
    static readonly Blob Ligeia = new(900, 980, 420, 300, -30, 0.18f, 2);
    const float KrakenFloor = 46, LigeiaFloor = 64;

    // Upland plateau and dune sea
    static readonly Blob Hotei = new(-80, 1120, 560, 430, 15, 0.12f, 3);
    static readonly Blob Belet = new(250, -1220, 1300, 520, -6, 0.10f, 4);
    const float HoteiTop = 150;

    // Mountain chain axis
    static readonly (float x, float z) MithrimA = (-1750, 500), MithrimB = (-300, 1600);

    // Cryovolcano
    const float SotraX = 620, SotraZ = 380, SotraR = 440, SotraHeight = 118, SotraCalderaR = 80, SotraCalderaDepth = 36;

    static readonly Crater Selk = new("Selk", 1250, -450, 310, 36, 34, 46);
    static readonly Crater Ksa = new("Ksa", 1480, 1280, 115, 16, 20, 0);

    // Small unnamed craters scattered over the plains
    static readonly Crater[] SmallCraters =
    {
        new("", -1450, -650, 75, 9, 13, 0),
        new("", -1200, -1450, 55, 7, 10, 0),
        new("", -250, -700, 45, 6, 8, 0),
        new("", 720, -560, 60, 7, 11, 0),
        new("", -1650, 200, 40, 5, 7, 0),
        new("", 280, 820, 50, 6, 9, 0),
        new("", 1650, -950, 50, 6, 9, 0),
    };

    // River channels draining the mountains and plateau into the basins
    static readonly Channel[] Channels =
    {
        new(10, 22, new[] { (-1380f, 1060f), (-1230f, 760f), (-1090f, 470f), (-960f, 220f), (-880f, 10f) }),
        new(7, 15, new[] { (-720f, 1240f), (-800f, 980f), (-900f, 700f), (-1090f, 470f) }),
        new(7, 15, new[] { (-1700f, 620f), (-1450f, 430f), (-1200f, 280f), (-960f, 220f) }),
        new(6, 13, new[] { (-330f, 880f), (-480f, 600f), (-650f, 330f), (-780f, 120f), (-880f, 10f) }),
        new(8, 18, new[] { (1700f, 650f), (1420f, 760f), (1180f, 880f), (1010f, 940f) }),
    };
    static readonly (float x, float z) VidConfluence = (-1090, 470);

    /// Named regions: weighted Voronoi around these seeds, outlands outside the playable area.
    sealed record NamedRegion(string Name, string Key, int R, int G, int B, float X, float Z, float Scale);

    static readonly NamedRegion[] NamedRegions =
    {
        new("Kraken Basin", "KrakenBasin", 60, 110, 200, -700, -330, 1.35f),
        new("Ligeia Basin", "LigeiaBasin", 40, 170, 220, 900, 980, 0.95f),
        new("Mithrim Montes", "MithrimMontes", 150, 80, 60, -1150, 1000, 1.25f),
        new("Hotei Plateau", "HoteiPlateau", 200, 140, 60, -80, 1120, 1.05f),
        new("Sotra Patera", "SotraPatera", 220, 60, 60, 620, 380, 1.0f),
        new("Selk Crater", "SelkCrater", 230, 200, 60, 1250, -450, 0.85f),
        new("Xanadu Highlands", "XanaduHighlands", 170, 200, 90, 1550, 250, 1.0f),
        new("Belet Dune Sea", "BeletDuneSea", 120, 70, 30, 250, -1250, 1.35f),
        new("Vid Flumina", "VidFlumina", 70, 180, 160, -1150, 420, 0.8f),
        new("Adiri Plains", "AdiriPlains", 190, 170, 140, 100, -250, 1.0f),
        new("Shangri-La Flats", "ShangriLaFlats", 140, 120, 190, -1450, -1200, 1.05f),
        new("Menrva Rise", "MenrvaRise", 100, 150, 60, 1500, 1350, 0.9f),
        new("Western Shelf", "WesternShelf", 110, 110, 150, -1600, -250, 0.85f),
        new("Senkyo Lowlands", "SenkyoLowlands", 200, 110, 160, 1450, -1350, 0.9f),
        new("Ontario Shelf", "OntarioShelf", 90, 130, 110, -250, 420, 0.8f),
    };

    static readonly NamedRegion[] Outlands =
    {
        new("Northern Outlands", "NorthOutlands", 80, 80, 80, 0, 1, 1),
        new("Eastern Outlands", "EastOutlands", 100, 100, 100, 1, 0, 1),
        new("Southern Outlands", "SouthOutlands", 120, 120, 120, 0, -1, 1),
        new("Western Outlands", "WestOutlands", 140, 140, 140, -1, 0, 1),
    };

    /// Deep mining profiles: same ids and colours as the world XML; weight = number of cells.
    static readonly (string Id, int R, int G, int B, int Weight)[] DeepMining =
    {
        ("Iron", 255, 129, 0, 5),
        ("Silicon", 255, 8, 0, 4),
        ("IronCopperSilicon", 0, 255, 180, 5),
        ("Coal", 255, 0, 239, 3),
        ("Nickel", 184, 0, 255, 3),
        ("Lead", 0, 237, 255, 3),
        ("Silver", 0, 153, 255, 3),
        ("Gold", 0, 66, 255, 2),
        ("Cobalt", 119, 255, 0, 3),
        ("GoldSilver", 255, 255, 0, 2),
        ("SilverLeadNickel", 255, 194, 0, 3),
    };

    // ------------------------------------------------------------------ entry

    public static void Run(string worldDir, int seed)
    {
        var noise = new Noise(seed);
        string textures = Path.Combine(worldDir, "Textures");
        string terrain = Path.Combine(worldDir, "Terrain");
        string preview = Path.Combine(worldDir, "..", "..", "..", "Tools", "TerrainGen", "preview");
        Directory.CreateDirectory(preview);

        Log("carving channels");
        var carve = RasterizeChannels(noise);

        Log("height field");
        var raw = new float[N, N];
        var sand = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                raw[x, z] = Height(noise, x - Half, z - Half, carve[x, z], out float s);
                sand[x, z] = s;
            }
        });

        // The game's importer blurs with radius 1; do the same so the result matches an in-game import.
        var height = Blur(raw);
        Stats(height);

        Log("surface types");
        var types = SurfaceTypes(noise, height, sand);

        Log("terrain chunks");
        Voxel.Encode(height, types, terrain);

        Log("textures");
        Png.Write(Path.Combine(textures, "titan_minimap.png"), Minimap(height));
        Png.Write(Path.Combine(textures, "titan_colormap.png"), Colormap(noise, height, sand));
        Png.Write(Path.Combine(textures, "titan_normal.png"), NormalMap(height));

        Log("regions");
        var mission = Png.Read(Path.Combine(textures, "4KMissionArea.png"));
        var named = NamedRegionMap(noise, mission);
        Png.Write(Path.Combine(textures, "titan_named_regions.png"), named);
        Png.Write(Path.Combine(textures, "titan_deep_mining_regions.png"), DeepMiningMap(noise, seed));
        var pois = FindPois(height);
        Png.Write(Path.Combine(textures, "titan_poi_regions.png"), PoiMap(pois));
        var spawns = FindSpawns(height, mission);

        ExportForGameImporter(raw, types, preview);
        Png.Write(Path.Combine(preview, "height.png"), Program.Preview(height));
        Png.Write(Path.Combine(preview, "overview.png"), Overview(height, named, pois, spawns));
        File.WriteAllText(Path.Combine(preview, "generated.xml"), Snippets(pois, spawns));
        Log("wrote " + Path.GetFullPath(preview));
    }

    static void Log(string s) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}");

    // ------------------------------------------------------------------ height

    static float Height(Noise n, float wx, float wz, float carve, out float sand)
    {
        float h = BaseHeight(n, wx, wz, out sand, out float basin);

        // Cryovolcano: a shallow cone with radial gullies and a flat-floored summit caldera.
        float dv = Dist(wx, wz, SotraX, SotraZ);
        if (dv < SotraR * 1.2f)
        {
            float r = dv / SotraR;
            float ang = MathF.Atan2(wz - SotraZ, wx - SotraX);
            float gullies = 1 + 0.14f * r * n.Perlin(MathF.Cos(ang) * 6 + 40, MathF.Sin(ang) * 6 + r * 2.5f);
            h += SotraHeight * MathF.Pow(Math.Clamp(1 - r, 0, 1), 1.5f) * gullies;
            float floor = SotraSummit(n) - SotraCalderaDepth;
            h = Lerp(h, floor, Smoothstep(1.0f, 0.8f, dv / SotraCalderaR));
        }

        h = ApplyCrater(n, Selk, h, wx, wz);
        h = ApplyCrater(n, Ksa, h, wx, wz);
        foreach (var c in SmallCraters) h = ApplyCrater(n, c, h, wx, wz);

        // Channels fade out on lakebed floors so they open onto them instead of trenching across.
        h -= carve * (1 - basin);

        // Fine surface roughness, almost none on lakebeds.
        h += 1.1f * n.Fbm(wx / 45f, wz / 45f, 3) * (1 - 0.85f * basin);

        // Keep peaks well under the 500 m storm ceiling.
        if (h > 235) h = 235 + (h - 235) * 0.4f;
        return h;
    }

    /// Everything except the point features; also used to level those features against their base.
    static float BaseHeight(Noise n, float wx, float wz, out float sand, out float basin)
    {
        float wpx = wx + 140 * n.Fbm(wx / 900f, wz / 900f, 3);
        float wpz = wz + 140 * n.Fbm(wx / 900f + 50, wz / 900f - 30, 3);
        sand = 0; basin = 0;

        // Rolling ground: broad swells, hills a few hundred metres across, small bumps.
        float h = 92 + 28 * n.Fbm(wpx / 1500f, wpz / 1500f, 4)
                     + 18 * n.Fbm(wpx / 550f + 21, wpz / 550f - 13, 5)
                     + 6 * n.Fbm(wx / 200f, wz / 200f, 4);

        // Hummocky hills over most of the open ground.
        float hummock = Smoothstep(-0.3f, 0.2f, n.Fbm(wx / 1100f + 70, wz / 1100f, 3));
        if (hummock > 0) h += hummock * 24 * n.Ridged(wpx / 320f, wpz / 320f, 4);

        // Flat-topped mesas in the south-west.
        float sw = Smoothstep(-700, -1000, wpx) * Smoothstep(-500, -800, wpz);
        if (sw > 0)
        {
            var (mf1, _, _) = n.Worley(wpx / 320f + 5, wpz / 320f + 5);
            h += sw * Smoothstep(0.24f, 0.17f, mf1) * (22 + 4 * n.Fbm(wx / 90f, wz / 90f, 2));
        }

        // Xanadu: rugged uplands along the east.
        float mx = Smoothstep(500, 1150, wpx) * Smoothstep(-1500, -900, wpz);
        if (mx > 0) h += mx * (38 + 55 * n.Ridged(wx / 520f, wz / 520f, 5));

        // Mithrim Montes: ridged mountain chain in the north-west.
        float dm = SegmentDist(wpx, wpz, MithrimA, MithrimB);
        float mm = 1 - Smoothstep(80, 560, dm);
        if (mm > 0) h += MathF.Pow(mm, 1.3f) * (55 + 125 * n.Ridged(wx / 420f + 3, wz / 420f, 6));

        // Hotei: a raised upland with a ragged escarpment and a hilly top.
        float eh = Hotei.Metric(n, wpx, wpz) + 0.06f * n.Fbm(wx / 160f + 4, wz / 160f, 3);
        float mp = Smoothstep(1.0f, 0.85f, eh);
        if (mp > 0)
        {
            float top = HoteiTop + 12 * n.Fbm(wx / 450f, wz / 450f, 4) + 14 * n.Ridged(wpx / 300f + 7, wpz / 300f, 4);
            h = Lerp(h, top + 0.3f * MathF.Max(0, h - top), mp);
        }

        // Belet: linear dunes over a flat sand plain, crests running roughly east-west.
        float eb = Belet.Metric(n, wpx, wpz);
        float md = Smoothstep(1.0f, 0.65f, eb);
        if (md > 0)
        {
            h = Lerp(h, 74 + 3 * n.Fbm(wx / 700f, wz / 700f, 3), md * 0.85f);
            float a = -6 * MathF.PI / 180f;
            float u = wx * MathF.Cos(a) + wz * MathF.Sin(a);
            float v = -wx * MathF.Sin(a) + wz * MathF.Cos(a) + 40 * n.Fbm(wx / 500f, wz / 500f, 3);
            float ph = v / 85f;
            float c = 1 - MathF.Abs(2 * (ph - MathF.Floor(ph)) - 1);
            c = MathF.Pow(Smoothstep(0.1f, 1f, c), 1.6f);
            float amp = 15 * (0.6f + 0.4f * n.Fbm(u / 700f, 3.3f, 2));
            float breakup = Smoothstep(-0.65f, -0.1f, n.Perlin(u / 420f, v / 300f + 9));
            h += md * amp * c * breakup;
            sand = MathF.Max(sand, md);
        }

        // Dry lakebeds: flat floors ringed by terraced palaeo-shorelines.
        h = ApplyBasin(n, Kraken, KrakenFloor, h, wx, wz, wpx, wpz, ref sand, ref basin);
        h = ApplyBasin(n, Ligeia, LigeiaFloor, h, wx, wz, wpx, wpz, ref sand, ref basin);
        return h;
    }

    static float ApplyBasin(Noise n, Blob b, float floorH, float h, float wx, float wz, float wpx, float wpz, ref float sand, ref float basin)
    {
        float e = b.Metric(n, wpx, wpz);
        float m = Smoothstep(1.0f, 0.8f, e);
        if (m <= 0) return h;
        float floor = floorH + 0.5f * n.Fbm(wx / 600f, wz / 600f, 2);
        h = Lerp(h, floor, m);
        float t = h - floor;
        if (t > 0)
        {
            float k = MathF.Floor(t / 7f), f = t / 7f - k;
            float terraced = floor + (k + Smoothstep(0.35f, 0.65f, f)) * 7f;
            float band = Smoothstep(0.0f, 0.3f, m) * Smoothstep(1.0f, 0.7f, m);
            h = Lerp(h, terraced, 0.7f * band);
        }
        sand = MathF.Max(sand, m);
        basin = MathF.Max(basin, m);
        return h;
    }

    static float ApplyCrater(Noise n, Crater c, float h, float wx, float wz)
    {
        float d = Dist(wx, wz, c.Cx, c.Cz);
        if (d > c.R * 2.2f) return h;
        float ang = MathF.Atan2(wz - c.Cz, wx - c.Cx);
        float r = c.R * (1 + 0.05f * n.Perlin(MathF.Cos(ang) * 2.5f + c.Cx, MathF.Sin(ang) * 2.5f));
        float dr = d / r;
        float delta = dr < 1
            ? -c.Depth + (c.Depth + c.Rim) * MathF.Pow(Smoothstep(0.62f, 1.0f, dr), 1.5f)
            : c.Rim * MathF.Exp(-(dr - 1) * 4f);
        delta += c.Peak * MathF.Exp(-(dr / 0.13f) * (dr / 0.13f));
        if (dr < 1)
        {
            float b0 = BaseHeight(n, c.Cx, c.Cz, out _, out _);
            h = Lerp(h, b0, Smoothstep(1.0f, 0.6f, dr));
        }
        return h + delta;
    }

    static float _sotraSummit = float.NaN;

    static float SotraSummit(Noise n)
    {
        if (float.IsNaN(_sotraSummit)) _sotraSummit = BaseHeight(n, SotraX, SotraZ, out _, out _) + SotraHeight;
        return _sotraSummit;
    }

    static float[,] RasterizeChannels(Noise n)
    {
        var carve = new float[N, N];
        foreach (var ch in Channels)
        {
            // Resample every 8 m and meander perpendicular to the course; ends stay put so joins connect.
            var pts = new List<(float x, float z)>();
            float total = 0;
            for (int i = 0; i + 1 < ch.Points.Length; i++) total += Dist(ch.Points[i].x, ch.Points[i].z, ch.Points[i + 1].x, ch.Points[i + 1].z);
            float s = 0;
            for (int i = 0; i + 1 < ch.Points.Length; i++)
            {
                var (ax, az) = ch.Points[i];
                var (bx, bz) = ch.Points[i + 1];
                float len = Dist(ax, az, bx, bz);
                float nx = -(bz - az) / len, nz = (bx - ax) / len;
                for (float t = 0; t < len; t += 8, s += 8)
                {
                    float fade = Smoothstep(0, 150, s) * Smoothstep(0, 150, total - s);
                    float off = fade * (45 * n.Perlin(s / 260f, ch.Depth * 3.1f) + 12 * n.Perlin(s / 70f, ch.HalfWidth));
                    pts.Add((ax + (bx - ax) * t / len + nx * off, az + (bz - az) * t / len + nz * off));
                }
            }
            pts.Add(ch.Points[^1]);

            for (int i = 0; i + 1 < pts.Count; i++)
            {
                float k = (float)i / pts.Count;
                float hw = ch.HalfWidth * (0.7f + 0.5f * k);
                var a = pts[i];
                var b = pts[i + 1];
                int x0 = (int)(MathF.Min(a.x, b.x) - hw) + Half, x1 = (int)(MathF.Max(a.x, b.x) + hw) + Half;
                int z0 = (int)(MathF.Min(a.z, b.z) - hw) + Half, z1 = (int)(MathF.Max(a.z, b.z) + hw) + Half;
                for (int x = Math.Max(0, x0); x <= Math.Min(N - 1, x1); x++)
                    for (int z = Math.Max(0, z0); z <= Math.Min(N - 1, z1); z++)
                    {
                        float d = SegmentDist(x - Half, z - Half, a, b);
                        float v = ch.Depth * Smoothstep(1.0f, 0.35f, d / hw);
                        if (v > carve[x, z]) carve[x, z] = v;
                    }
            }
        }
        return carve;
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
        if (min < 8) throw new InvalidOperationException("terrain dips below the importer minimum of 8 m");
    }

    static float Slope(float[,] h, int x, int z)
    {
        int x0 = Math.Max(0, x - 1), x1 = Math.Min(N - 1, x + 1), z0 = Math.Max(0, z - 1), z1 = Math.Min(N - 1, z + 1);
        float dx = (h[x1, z] - h[x0, z]) / (x1 - x0), dz = (h[x, z1] - h[x, z0]) / (z1 - z0);
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    // ------------------------------------------------------------------ surface

    /// Surface band node type per column: Crust (rock detail set) on slopes, Dirt (ground detail set)
    /// on sand and lakebeds, both in between. Macro is always set so the macro textures apply.
    static byte[,] SurfaceTypes(Noise n, float[,] h, float[,] sand)
    {
        var t = new byte[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                float rock = Slope(h, x, z) * 1.6f + 0.35f * n.Fbm((x - Half) / 250f, (z - Half) / 250f, 3) - sand[x, z] * 0.8f;
                t[x, z] = rock > 0.55f ? (byte)5 : rock > 0.25f ? (byte)7 : (byte)6;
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
                float dx = (h[xb, z] - h[xa, z]) / (xb - xa), dz = (h[x, zb] - h[x, za]) / (zb - za);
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

    /// Dark grey macro albedo in the same 0..0.125 range as the tuned Europa-based map:
    /// brighter on sand and lakebeds, darker on rock.
    static Image Colormap(Noise n, float[,] h, float[,] sand)
    {
        const int size = 2048;
        int step = N / size;
        var img = new Image(size, size, 3);
        Parallel.For(0, size, py =>
        {
            for (int px = 0; px < size; px++)
            {
                int x = px * step, z = (size - 1 - py) * step;
                float flat = 1 - Smoothstep(0.15f, 0.8f, Slope(h, x, z));
                float v = 0.035f + 0.09f * Math.Clamp(0.5f * flat + 0.6f * sand[x, z], 0, 1);
                v += 0.008f * n.Fbm((x - Half) / 120f, (z - Half) / 120f, 3);
                v = Math.Clamp(v, 0, 0.125f);
                img[px, py, 0] = v; img[px, py, 1] = v * 0.985f; img[px, py, 2] = v;
            }
        });
        return img;
    }

    /// Tangent-space macro normals, R = -dh/dx, G = -dh/dz (north up), same convention as Europa's map.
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
                float dx = (h[xb, z] - h[xa, z]) / (xb - xa), dz = (h[x, zb] - h[x, za]) / (zb - za);
                var nrm = Normalize(-dx, -dz, 1);
                img[px, py, 0] = nrm.x * 0.5f + 0.5f;
                img[px, py, 1] = nrm.y * 0.5f + 0.5f;
                img[px, py, 2] = nrm.z * 0.5f + 0.5f;
                img[px, py, 3] = 1;
            }
        });
        return img;
    }

    // ------------------------------------------------------------------ regions

    /// World position of region texture pixel (px, row).
    static (float x, float z) RegionPixelToWorld(int px, int row, int size)
    {
        float m = (float)N / size;
        return (px * m - Half, (size - 1 - row) * m - Half);
    }

    static bool IsPlayable(Image mission, float wx, float wz)
    {
        int px = Math.Clamp((int)((wx + Half) / N * mission.Width), 0, mission.Width - 1);
        int row = mission.Height - 1 - Math.Clamp((int)((wz + Half) / N * mission.Height), 0, mission.Height - 1);
        return mission[px, row, 1] > 0.5f && mission[px, row, 0] < 0.5f && mission[px, row, 2] < 0.5f;
    }

    static Image NamedRegionMap(Noise n, Image mission)
    {
        var img = new Image(RegionTexSize, RegionTexSize, 3);
        var counts = new int[NamedRegions.Length];
        for (int row = 0; row < RegionTexSize; row++)
            for (int px = 0; px < RegionTexSize; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, RegionTexSize);
                NamedRegion pick;
                if (!IsPlayable(mission, wx, wz))
                {
                    pick = MathF.Abs(wx) > MathF.Abs(wz)
                        ? (wx > 0 ? Outlands[1] : Outlands[3])
                        : (wz > 0 ? Outlands[0] : Outlands[2]);
                }
                else
                {
                    float qx = wx + 160 * n.Fbm(wx / 700f + 11, wz / 700f, 4);
                    float qz = wz + 160 * n.Fbm(wx / 700f, wz / 700f + 23, 4);
                    float best = float.MaxValue;
                    int bi = 0;
                    for (int i = 0; i < NamedRegions.Length; i++)
                    {
                        float d = Dist(qx, qz, NamedRegions[i].X, NamedRegions[i].Z) / NamedRegions[i].Scale;
                        if (d < best) { best = d; bi = i; }
                    }
                    pick = NamedRegions[bi];
                    counts[bi]++;
                }
                img[px, row, 0] = pick.R / 255f; img[px, row, 1] = pick.G / 255f; img[px, row, 2] = pick.B / 255f;
            }
        for (int i = 0; i < NamedRegions.Length; i++)
            if (counts[i] < 200) throw new InvalidOperationException($"named region {NamedRegions[i].Name} is too small ({counts[i]} px)");
        return img;
    }

    static Image DeepMiningMap(Noise n, int seed)
    {
        // One profile per Voronoi cell, cells about 650 m across, shuffled with a fixed seed.
        var cells = DeepMining.SelectMany(p => Enumerable.Repeat(p, p.Weight)).ToList();
        var rng = new Random(seed * 31 + 7);
        for (int i = cells.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); (cells[i], cells[j]) = (cells[j], cells[i]); }
        int grid = 6;
        var seeds = new List<(float x, float z)>();
        for (int gz = 0; gz < grid; gz++)
            for (int gx = 0; gx < grid; gx++)
                seeds.Add(((gx + 0.15f + 0.7f * (float)rng.NextDouble()) * N / grid - Half,
                           (gz + 0.15f + 0.7f * (float)rng.NextDouble()) * N / grid - Half));
        var img = new Image(RegionTexSize, RegionTexSize, 3);
        for (int row = 0; row < RegionTexSize; row++)
            for (int px = 0; px < RegionTexSize; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, RegionTexSize);
                float qx = wx + 220 * n.Fbm(wx / 600f - 5, wz / 600f, 4);
                float qz = wz + 220 * n.Fbm(wx / 600f, wz / 600f - 9, 4);
                int bi = 0; float best = float.MaxValue;
                for (int i = 0; i < seeds.Count; i++)
                {
                    float d = Dist(qx, qz, seeds[i].x, seeds[i].z);
                    if (d < best) { best = d; bi = i; }
                }
                var c = cells[bi];
                img[px, row, 0] = c.R / 255f; img[px, row, 1] = c.G / 255f; img[px, row, 2] = c.B / 255f;
            }
        return img;
    }

    sealed record Poi(string Key, string Name, string Description, float X, float Z, int R, int G, int B);

    static List<Poi> FindPois(float[,] h)
    {
        (float x, float z) ArgMax(Func<float, float, bool> inside, bool max = true)
        {
            float best = max ? float.MinValue : float.MaxValue;
            (float, float) at = (0, 0);
            for (int x = 0; x < N; x += 4)
                for (int z = 0; z < N; z += 4)
                {
                    float wx = x - Half, wz = z - Half;
                    if (!inside(wx, wz)) continue;
                    float v = h[x, z];
                    if (max ? v > best : v < best) { best = v; at = (wx, wz); }
                }
            return at;
        }

        var doom = ArgMax((x, z) => SegmentDist(x, z, MithrimA, MithrimB) < 350 && MathF.Abs(x) < 1800 && MathF.Abs(z) < 1800);
        var dune = ArgMax((x, z) => Dist(x, z, Belet.Cx, Belet.Cz) < 450);
        var hotei = ArgMax((x, z) => Dist(x, z, Hotei.Cx, Hotei.Cz) < 300);
        var spire = ArgMax((x, z) => x > 1000 && MathF.Abs(x) < 1800 && MathF.Abs(z) < 1500 && Dist(x, z, Selk.Cx, Selk.Cz) > 500 && Dist(x, z, Ksa.Cx, Ksa.Cz) > 250);

        return new List<Poi>
        {
            new("DoomMons", "Doom Mons", "Highest summit of the Mithrim Montes", doom.x, doom.z, 0, 250, 0),
            new("SotraCaldera", "Sotra Caldera", "Collapsed summit pit of an old cryovolcano", SotraX, SotraZ, 125, 0, 125),
            new("SelkPeak", "Selk Central Peak", "Rebound peak in the middle of Selk Crater", Selk.Cx, Selk.Cz, 0, 125, 250),
            new("KsaCrater", "Ksa Crater", "A small, sharp-rimmed impact crater", Ksa.Cx, Ksa.Cz, 125, 125, 0),
            new("KrakenFloor", "Kraken Floor", "The dry bed of a vanished methane sea", Kraken.Cx, Kraken.Cz, 125, 125, 250),
            new("LigeiaFloor", "Ligeia Floor", "A smaller lakebed, ringed by old shorelines", Ligeia.Cx, Ligeia.Cz, 0, 0, 125),
            new("VidConfluence", "Vid Confluence", "Where the Vid channels meet", VidConfluence.x, VidConfluence.z, 0, 0, 250),
            new("HoteiSummit", "Hotei Summit", "Highest ground on the Hotei Plateau", hotei.x, hotei.z, 0, 125, 0),
            new("GreatDune", "Great Dune", "Tallest crest of the Belet dune sea", dune.x, dune.z, 0, 125, 125),
            new("XanaduSpire", "Xanadu Spire", "The highest ground in the Xanadu Highlands", spire.x, spire.z, 0, 250, 125),
        };
    }

    static Image PoiMap(List<Poi> pois)
    {
        var img = new Image(RegionTexSize, RegionTexSize, 3); // black = no POI
        const float radius = 56;
        for (int row = 0; row < RegionTexSize; row++)
            for (int px = 0; px < RegionTexSize; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, RegionTexSize);
                foreach (var p in pois)
                    if (Dist(wx, wz, p.X, p.Z) <= radius)
                    {
                        img[px, row, 0] = p.R / 255f; img[px, row, 1] = p.G / 255f; img[px, row, 2] = p.B / 255f;
                    }
            }
        return img;
    }

    sealed record Spawn(string Key, string Name, string Description, float X, float Z, float Roughness, float Height);

    static List<Spawn> FindSpawns(float[,] h, Image mission)
    {
        Spawn Find(string key, string name, string desc, float tx, float tz)
        {
            float best = float.MaxValue; (float x, float z) at = (tx, tz);
            for (float dx = -160; dx <= 160; dx += 4)
                for (float dz = -160; dz <= 160; dz += 4)
                {
                    float x = tx + dx, z = tz + dz;
                    if (!IsPlayable(mission, x, z)) continue;
                    float score = Roughness(h, x, z) + 0.002f * MathF.Sqrt(dx * dx + dz * dz);
                    if (score < best) { best = score; at = (x, z); }
                }
            return new Spawn(key, name, desc, MathF.Round(at.x), MathF.Round(at.z), Roughness(h, at.x, at.z), h[(int)at.x + Half, (int)at.z + Half]);
        }

        return new List<Spawn>
        {
            Find("KrakenShore", "Kraken Shore", "Flat lakebed below the old shorelines of the Kraken Basin.", -470, -200),
            Find("BeletCorridor", "Belet Corridor", "A flat corridor between the long dunes of the Belet Dune Sea.", 250, -1150),
            Find("AdiriPlains", "Adiri Plains", "Open, gently rolling plains between the basin and the volcano.", 120, -260),
            Find("SelkCrater", "Selk Crater", "The sheltered floor of Selk Crater, walled in by its rim.", Selk.Cx + 150, Selk.Cz - 20),
            Find("LigeiaFloor", "Ligeia Lakebed", "The smooth bed of the Ligeia Basin, below the Xanadu Highlands.", Ligeia.Cx - 60, Ligeia.Cz - 40),
        };
    }

    /// Largest height difference to the centre within 16 m: a crude flatness score for a base site.
    static float Roughness(float[,] h, float wx, float wz)
    {
        int cx = (int)wx + Half, cz = (int)wz + Half;
        float c = h[cx, cz], worst = 0;
        for (int dx = -16; dx <= 16; dx += 4)
            for (int dz = -16; dz <= 16; dz += 4)
            {
                int x = Math.Clamp(cx + dx, 0, N - 1), z = Math.Clamp(cz + dz, 0, N - 1);
                worst = MathF.Max(worst, MathF.Abs(h[x, z] - c));
            }
        return worst;
    }

    /// Writes the inputs of the in-game importer (console command "terraineditor") so the chunks can be
    /// rebuilt with the official tool as a cross-check. The importer blurs itself, so the unblurred field
    /// is exported. Its height formula is value * (Max - 128) + Min.
    static void ExportForGameImporter(float[,] raw, byte[,] types, string dir)
    {
        const float min = 8;
        float max = 0;
        foreach (float v in raw) max = MathF.Max(max, v);
        float range = MathF.Ceiling(max - min + 1);
        // RFloat raw, top row = north (LoadRaw flips rows), terrain size 4096.
        var bytes = new byte[N * N * 4];
        for (int row = 0; row < N; row++)
            for (int x = 0; x < N; x++)
                BitConverter.TryWriteBytes(bytes.AsSpan(((row * N) + x) * 4), (raw[x, N - 1 - row] - min) / range);
        File.WriteAllBytes(Path.Combine(dir, "heightmap_4096.raw"), bytes);

        // Crust type map: grayscale > 2/3 = Crust, > 1/3 = Crust|Dirt, else Dirt.
        var crust = new Image(N, N, 1);
        for (int row = 0; row < N; row++)
            for (int x = 0; x < N; x++)
            {
                byte t = types[x, N - 1 - row];
                crust[x, row, 0] = t == 5 ? 1f : t == 7 ? 0.5f : 0f;
            }
        Png.Write(Path.Combine(dir, "crust_type_4096.png"), crust);
        File.WriteAllText(Path.Combine(dir, "importer_settings.txt"),
            $"terraineditor import settings for heightmap_4096.raw\nTerrain size: 4096\nMin height: {min}\nMax height: {range + 128}\nBlur radius: 1\nFill type: Dirt\nCrust type map: crust_type_4096.png\n");
    }

    // ------------------------------------------------------------------ outputs for review

    static Image Overview(float[,] h, Image named, List<Poi> pois, List<Spawn> spawns)
    {
        var mini = Minimap(h);
        var img = new Image(512, 512, 3);
        for (int y = 0; y < 512; y++)
            for (int x = 0; x < 512; x++)
                for (int c = 0; c < 3; c++)
                    img[x, y, c] = mini[x, y, c] * 0.7f + named[x, y, c] * 0.3f;
        void Dot(float wx, float wz, float r, float g, float b, int size)
        {
            int px = (int)((wx + Half) / 8), py = 511 - (int)((wz + Half) / 8);
            for (int dy = -size; dy <= size; dy++)
                for (int dx = -size; dx <= size; dx++)
                {
                    int x = px + dx, y = py + dy;
                    if (x < 0 || y < 0 || x >= 512 || y >= 512) continue;
                    img[x, y, 0] = r; img[x, y, 1] = g; img[x, y, 2] = b;
                }
        }
        foreach (var p in pois) Dot(p.X, p.Z, 1, 1, 0, 3);
        foreach (var s in spawns) Dot(s.X, s.Z, 1, 0, 0, 4);
        return img;
    }

    static string Snippets(List<Poi> pois, List<Spawn> spawns)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!-- start locations -->");
        foreach (var s in spawns)
        {
            sb.AppendLine($"<!-- roughness {s.Roughness:F1} m, ground {s.Height:F0} m -->");
            sb.AppendLine($"<StartLocation Id=\"TitanVTSpawn{s.Key}\">");
            sb.AppendLine($"  <Name Key=\"TitanVTSpawn{s.Key}Name\"/>");
            sb.AppendLine($"  <Description Key=\"TitanVTSpawn{s.Key}Description\"/>");
            sb.AppendLine($"  <Position x=\"{s.X}\" y=\"{s.Z}\"/>");
            sb.AppendLine("</StartLocation>");
        }
        sb.AppendLine("<!-- named regions -->");
        foreach (var r in NamedRegions.Concat(Outlands))
            sb.AppendLine($"<Region Id=\"TitanVTNamedRegion{r.Key}\" R=\"{r.R}\" G=\"{r.G}\" B=\"{r.B}\"><Name Key=\"TitanVTNamedRegion{r.Key}Name\"/></Region>");
        sb.AppendLine("<!-- poi regions -->");
        foreach (var p in pois)
            sb.AppendLine($"<Region Id=\"TitanVTPoiRegion{p.Key}\" R=\"{p.R}\" G=\"{p.G}\" B=\"{p.B}\"/>");
        foreach (var p in pois)
        {
            sb.AppendLine($"<PointOfInterest Id=\"TitanVTPoi{p.Key}\">");
            sb.AppendLine($"  <Region Id=\"TitanVTPoiRegion{p.Key}\"/>");
            sb.AppendLine($"  <Name Key=\"TitanVTPoi{p.Key}Name\"/>");
            sb.AppendLine($"  <Description Key=\"TitanVTPoi{p.Key}Description\"/>");
            sb.AppendLine("</PointOfInterest>");
        }
        sb.AppendLine("<!-- language -->");
        void Rec(string k, string v) => sb.AppendLine($"<Record><Key>{k}</Key><Value>{v}</Value></Record>");
        foreach (var s in spawns) { Rec($"TitanVTSpawn{s.Key}Name", s.Name); Rec($"TitanVTSpawn{s.Key}Description", s.Description); }
        foreach (var r in NamedRegions.Concat(Outlands)) Rec($"TitanVTNamedRegion{r.Key}Name", r.Name);
        foreach (var p in pois) { Rec($"TitanVTPoi{p.Key}Name", p.Name); Rec($"TitanVTPoi{p.Key}Description", p.Description); }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ math

    static float Dist(float ax, float az, float bx, float bz) => MathF.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));

    static float SegmentDist(float px, float pz, (float x, float z) a, (float x, float z) b)
    {
        float vx = b.x - a.x, vz = b.z - a.z;
        float t = Math.Clamp(((px - a.x) * vx + (pz - a.z) * vz) / (vx * vx + vz * vz), 0, 1);
        return Dist(px, pz, a.x + vx * t, a.z + vz * t);
    }

    static (float x, float y, float z) Normalize(float x, float y, float z)
    {
        float l = MathF.Sqrt(x * x + y * y + z * z);
        return (x / l, y / l, z / l);
    }
}
