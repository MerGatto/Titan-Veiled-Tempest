using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    /// World position of region texture pixel (px, row).
    static (float x, float z) RegionPixelToWorld(int px, int row, int size)
    {
        float m = (float)N / size;
        return (px * m - Half, (size - 1 - row) * m - Half);
    }

    static bool IsPlayable(Image mission, float wx, float wz)
    {
        int px = Math.Clamp((int)((wx + Half) / N * mission.Width), 0, mission.Width - 1);
        int row = mission.Height - 1 - Math.Clamp((int)((wz + Half) / N * mission.Height), 0,
            mission.Height - 1);
        return mission[px, row, 1] > 0.5f && mission[px, row, 0] < 0.5f
            && mission[px, row, 2] < 0.5f;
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
                    int bi = NamedIndex(n, wx, wz);
                    pick = NamedRegions[bi];
                    counts[bi]++;
                }
                img[px, row, 0] = pick.R / 255f;
                img[px, row, 1] = pick.G / 255f; img[px, row, 2] = pick.B / 255f;
            }
        for (int i = 0; i < NamedRegions.Length; i++)
            if (counts[i] < 200)
                throw new InvalidOperationException(
                    $"named region {NamedRegions[i].Name} is too small ({counts[i]} px)");
        return img;
    }

    /// Domain warp of the named regions.
    static (float x, float z) RegionWarp(Noise n, float wx, float wz) =>
        (wx + 160 * n.Fbm(wx / 700f + 11, wz / 700f, 4),
            wz + 160 * n.Fbm(wx / 700f, wz / 700f + 23, 4));

    /// Named region under a world position, ignoring the playable area (outlands continue the
    /// region next to them).
    static int NamedIndex(Noise n, float wx, float wz)
    {
        var grid = RegionGrid(n);
        int px = Math.Clamp((int)((wx + Half) * RegionTexSize / N), 0, RegionTexSize - 1);
        int row = Math.Clamp(RegionTexSize - 1 - (int)((wz + Half) * RegionTexSize / N), 0,
            RegionTexSize - 1);
        return grid[px, row];
    }

    // Cached per generation run, keyed on the run's Noise (see SelkBase).
    static (Noise Noise, int[,] Grid)? _regionGrid;
    static readonly object RegionGridLock = new();

    /// The named region of every region-map pixel. Each region is the ground of its own landform
    /// (LandformRegion), so borders follow the terrain; ground no landform claims goes to the
    /// nearest region seed (weighted Voronoi). Then the borders are smoothed and every region kept
    /// in one piece: stray specks go to the region round them.
    static int[,] RegionGrid(Noise n)
    {
        lock (RegionGridLock)
        {
            if (_regionGrid?.Noise == n) return _regionGrid.Value.Grid;
            const int S = RegionTexSize;
            var g = new int[S, S];
            Parallel.For(0, S, row =>
            {
                for (int px = 0; px < S; px++)
                {
                    var (wx, wz) = RegionPixelToWorld(px, row, S);
                    int r = LandformRegion(n, wx, wz);
                    if (r < 0)
                    {
                        var (qx, qz) = RegionWarp(n, wx, wz);
                        float best = float.MaxValue;
                        for (int i = 0; i < NamedRegions.Length; i++)
                        {
                            float d = Dist(qx, qz, NamedRegions[i].X, NamedRegions[i].Z)
                                / NamedRegions[i].Scale;
                            if (d < best) { best = d; r = i; }
                        }
                    }
                    g[px, row] = r;
                }
            });
            // Majority filter: ragged edges and single-pixel slivers smoothed away.
            for (int pass = 0; pass < 3; pass++)
            {
                var o = (int[,])g.Clone();
                var votes = new int[NamedRegions.Length];
                for (int y = 0; y < S; y++)
                    for (int x = 0; x < S; x++)
                    {
                        Array.Clear(votes);
                        for (int dy = -2; dy <= 2; dy++)
                            for (int dx = -2; dx <= 2; dx++)
                            {
                                int xx = x + dx, yy = y + dy;
                                if (xx >= 0 && yy >= 0 && xx < S && yy < S) votes[o[xx, yy]]++;
                            }
                        int bi = o[x, y];
                        for (int i = 0; i < votes.Length; i++) if (votes[i] > votes[bi]) bi = i;
                        g[x, y] = bi;
                    }
            }
            KeepRegionsWhole(g);
            _regionGrid = (n, g);
            return g;
        }
    }

    /// Each region keeps only its largest connected piece; every other piece goes to the region it
    /// borders most.
    static void KeepRegionsWhole(int[,] g)
    {
        int S = g.GetLength(0);
        for (int iter = 0; iter < 4; iter++)
        {
            var comp = new int[S, S];
            for (int x = 0; x < S; x++) for (int y = 0; y < S; y++) comp[x, y] = -1;
            var pieces = new List<(int region, List<(int x, int y)> px)>();
            var stack = new Stack<(int x, int y)>();
            for (int x = 0; x < S; x++)
                for (int y = 0; y < S; y++)
                {
                    if (comp[x, y] >= 0) continue;
                    int r = g[x, y], id = pieces.Count;
                    var list = new List<(int x, int y)>();
                    comp[x, y] = id; stack.Push((x, y));
                    while (stack.Count > 0)
                    {
                        var (cx, cy) = stack.Pop();
                        list.Add((cx, cy));
                        foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy),
                            (cx, cy + 1), (cx, cy - 1) })
                            if (nx >= 0 && ny >= 0 && nx < S && ny < S && comp[nx, ny] < 0
                                && g[nx, ny] == r)
                            {
                                comp[nx, ny] = id; stack.Push((nx, ny));
                            }
                    }
                    pieces.Add((r, list));
                }
            var largest = new Dictionary<int, int>();
            for (int i = 0; i < pieces.Count; i++)
                if (!largest.TryGetValue(pieces[i].region, out int j)
                    || pieces[j].px.Count < pieces[i].px.Count)
                    largest[pieces[i].region] = i;
            bool changed = false;
            for (int i = 0; i < pieces.Count; i++)
            {
                if (largest[pieces[i].region] == i) continue;
                var border = new Dictionary<int, int>();
                foreach (var (x, y) in pieces[i].px)
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y),
                        (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < S && ny < S && comp[nx, ny] != i)
                            border[g[nx, ny]] = border.GetValueOrDefault(g[nx, ny]) + 1;
                if (border.Count == 0) continue;
                int to = border.MaxBy(kv => kv.Value).Key;
                foreach (var (x, y) in pieces[i].px) g[x, y] = to;
                changed = true;
            }
            if (!changed) return;
        }
    }

    /// The region whose landform this ground belongs to, or -1 for plain ground: the same shapes
    /// (and the same warp) the height field stamps, tested in order so that what is drawn on top
    /// wins (a sea over the dunes it floods, a crater over the plain it hit).
    static int LandformRegion(Noise n, float wx, float wz)
    {
        static int R(string key) => Array.FindIndex(NamedRegions, r => r.Key == key);
        float wpx = wx + 140 * n.Fbm(wx / 900f, wz / 900f, 3);
        float wpz = wz + 140 * n.Fbm(wx / 900f + 50, wz / 900f - 30, 3);
        bool NearFlow(Flow f, float k)
        {
            float a = f.AngleDeg * MathF.PI / 180f;
            return SegmentDist(wx, wz, (f.X, f.Z),
                (f.X + f.Length * MathF.Cos(a), f.Z + f.Length * MathF.Sin(a))) < f.HalfWidth * k;
        }
        bool NearChannel(int i, float d, int from = 0)
        {
            var p = Channels[i].Points;
            for (int j = from; j + 1 < p.Length; j++)
                if (SegmentDist(wx, wz, p[j], p[j + 1]) < d) return true;
            return false;
        }

        // Seas: the sea and its old shorelines
        if (MathF.Min(KrakenN.Metric(n, wpx, wpz), KrakenS.Metric(n, wpx, wpz)) < 1.05f
            || SegmentDist(wx, wz, StraitA, StraitB) < StraitHalfWidth * 2.5f)
                return R("KrakenBasin");
        if (Ligeia.Metric(n, wpx, wpz) < 1.1f) return R("LigeiaBasin");
        // Craters and domes, with their ejecta
        if (Dist(wx, wz, Soi.Cx, Soi.Cz) < Soi.R * 2.5f) return R("AdiriPlains");
        if (Dist(wx, wz, Selk.Cx, Selk.Cz) < Selk.R * 1.5f) return R("SelkCrater");
        if (Dist(wx, wz, Menrva.x, Menrva.z) < MenrvaR * 1.25f) return R("MenrvaCrater");
        if (Dist(wx, wz, Ganesa.x, Ganesa.z) < 350) return R("GanesaMacula");
        // Cryovolcanoes and their flows
        if (Dist(wx, wz, DoomMons.x, DoomMons.z) < DoomR
            || Dist(wx, wz, Erebor.x, Erebor.z) < EreborR
            || Dist(wx, wz, SotraPit.Cx, SotraPit.Cz) < SotraPit.A * 2
                || Flows.Take(4).Any(f => NearFlow(f, 1.4f)))
                return R("SotraPatera");
        if (WinnipegPits.Any(p => Dist(wx, wz, p.x, p.z) < p.r * 2.5f)) return R("AdiriPlains");
        // River gorges, before the mountains they cut (their heads stay Mithrim's: the Roof of
        // Titan and the pass are there)
        var roof = (MithrimA.x + RoofT * (MithrimB.x - MithrimA.x),
            MithrimA.z + RoofT * (MithrimB.z - MithrimA.z));
        if ((NearChannel(0, 140, 1) || NearChannel(1, 130, 1) || NearChannel(2, 130))
            && Dist(wx, wz, roof.Item1, roof.Item2) > 250)
            return R("VidFlumina");
        // Labyrinth over dunes (the maze stands clear of them), then the dune sea
        if (SikunMask(n, wpx, wpz) > 0.08f) return R("SikunLabyrinthus");
        if (Belet.Metric(n, wpx, wpz) < 1.0f) return R("BeletDuneSea");
        // Uplands
        if (SegmentDist(wpx, wpz, MithrimA, MithrimB) < 420) return R("MithrimMontes");
        if (Smoothstep(420, 1050, wpx) * Smoothstep(-1500, -900, wpz) > 0.5f)
            return R("XanaduHighlands");
        return -1;
    }
}
