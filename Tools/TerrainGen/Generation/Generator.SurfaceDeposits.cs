using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;

namespace TitanVT.Tools.TerrainGen.Generation;

/// Surface ore deposits round the liquid: a region map that the world XML ties to its own surface
/// Minables (see GameData/mineables.xml). Everywhere else keeps the planet-wide surface set.
///
/// The game tests a Minables region once per vein cluster, at the centre of a 32 m cube, and every
/// set whose conditions hold adds its veins: so the planet-wide set excludes these regions, and
/// every band here is drawn wider than 32 m so it holds cluster centres all along its length.
public static partial class Generator
{
    sealed record SurfaceDeposit(string Key, string Name, int R, int G, int B);

    /// In order of precedence: where two overlap, the first wins.
    static readonly SurfaceDeposit[] SurfaceDeposits =
    {
        // The nitrogen landforms: the fizz mounds of the Magic Islands and the Winnipeg explosion
        // pits
        new("NitrogenVents", "Nitrogen vents", 220, 80, 220),
        // The gorges of the Vid and the Xanadu river: water-ice cobbles and heavy placer grains
        new("RiverBed", "River beds", 60, 200, 230),
        // Elivagar's braided plain and the delta it built into Kraken: sand and organics
        new("Delta", "Elivagar plain and delta", 200, 120, 60),
        // Under the methane of Kraken and Ligeia: organic sediment and clathrate
        new("SeaFloor", "Sea floors", 40, 70, 170),
        // The dry ground just above the seas: evaporite crusts over exposed ice
        new("Shore", "Shorelines", 230, 200, 90),
    };

    /// Shoreline band: dry ground no more than this far from the sea's edge and this high over its
    /// level.
    const float ShoreReach = 80, ShoreRise = 18;
    /// River beds reach this far past the gorge's half width; Elivagar's plain this far from a
    /// braid.
    const float RiverBank = 24, BraidReach = 60;

    /// The deposit index per region pixel (-1 = none) and the map the world XML reads (black =
    /// none).
    static (Image img, int[,] cls) SurfaceDepositMap(Noise n, float[,] h, float[,] water,
        List<Course> courses, Image mission, List<Spawn> spawns)
    {
        const int S = RegionTexSize;
        int Index(string key) => Array.FindIndex(SurfaceDeposits, d => d.Key == key);
        int vents = Index("NitrogenVents"), river = Index("RiverBed"), delta = Index("Delta"),
            sea = Index("SeaFloor"), shore = Index("Shore");

        float Ground(float wx, float wz) =>
            h[Math.Clamp((int)wx + Half, 0, N - 1), Math.Clamp((int)wz + Half, 0, N - 1)];

        var gorges = courses.Where(c => c.Channel >= 0).ToList();
        var braids = courses.Where(c => c.Channel < 0).ToList();

        var cls = new int[S, S];
        var level = new float[S, S];
        Parallel.For(0, S, row =>
        {
            for (int px = 0; px < S; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, S);
                float surf = Water.SurfaceAt(water, wx, wz);
                bool wet = surf - Ground(wx, wz) > 0.5f;
                level[px, row] = wet ? surf : float.NaN;
                int pick = -1;

                bool vent = WinnipegPits.Any(p => Dist(wx, wz, p.x, p.z) < p.r * 1.5f)
                    || MagicIslets.Any(m => Dist(wx, wz, IsletAt(m).x, IsletAt(m).z) < m.R
                        * m.Stretch * 1.2f + 8);
                if (vent) pick = vents;

                if (pick < 0)
                    foreach (var c in gorges)
                    {
                        for (int i = 0; i + 1 < c.Pts.Count && pick < 0; i++)
                        {
                            float hw = c.HalfWidth * (0.7f + 0.5f * i / c.Pts.Count) + RiverBank;
                            if (SegmentDist(wx, wz, c.Pts[i], c.Pts[i + 1]) < hw) pick = river;
                        }
                        if (pick >= 0) break;
                    }

                if (pick < 0)
                {
                    float dd = Dist(wx, wz, Delta.x, Delta.z);
                    // The delta's head and its fingers, as BaseHeight builds them.
                    bool fan = (dd < 100 || DeltaDist(wx, wz) < 40)
                        && MaydaMetric(n, wx, wz) > 1.05f;
                    bool braid = braids.Any(c => Enumerable.Range(0, c.Pts.Count - 1)
                        .Any(i => SegmentDist(wx, wz, c.Pts[i], c.Pts[i + 1]) < BraidReach));
                    if (fan || braid) pick = delta;
                }

                if (pick < 0 && wet) pick = sea;
                cls[px, row] = pick;
            }
        });

        // Shorelines: dry ground near a sea pixel and not far above that sea's level.
        int reach = (int)MathF.Ceiling(ShoreReach / 8);
        var shoreCls = (int[,])cls.Clone();
        Parallel.For(0, S, row =>
        {
            for (int px = 0; px < S; px++)
            {
                if (cls[px, row] >= 0 || !float.IsNaN(level[px, row])) continue;
                var (wx, wz) = RegionPixelToWorld(px, row, S);
                float g = Ground(wx, wz), best = float.MaxValue, lv = float.NaN;
                for (int dy = -reach; dy <= reach; dy++)
                    for (int dx = -reach; dx <= reach; dx++)
                    {
                        int x = px + dx, y = row + dy;
                        if (x < 0 || y < 0 || x >= S || y >= S || cls[x, y] != sea) continue;
                        float d = dx * dx + dy * dy;
                        if (d < best) { best = d; lv = level[x, y]; }
                    }
                if (!float.IsNaN(lv) && MathF.Sqrt(best) * 8 <= ShoreReach && g < lv + ShoreRise)
                    shoreCls[px, row] = shore;
            }
        });
        cls = shoreCls;

        // Outside the playable area nothing (the planet-wide set carries on there).
        for (int row = 0; row < S; row++)
            for (int px = 0; px < S; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, S);
                if (!IsPlayable(mission, wx, wz)) cls[px, row] = -1;
            }

        var img = new Image(S, S, 3);
        for (int row = 0; row < S; row++)
            for (int px = 0; px < S; px++)
            {
                int k = cls[px, row];
                if (k < 0) continue;
                var d = SurfaceDeposits[k];
                img[px, row, 0] = d.R / 255f;
                img[px, row, 1] = d.G / 255f; img[px, row, 2] = d.B / 255f;
            }

        // What the game will see: one sample per vein cluster.
        var clusters = ClusterCounts(cls);
        for (int k = 0; k < SurfaceDeposits.Length; k++)
        {
            Log($"surface deposit {SurfaceDeposits[k].Key}: {clusters[k]} vein clusters " +
                $"({clusters[k] * 32 * 32 / 1e6f:F2} km2)");
            if (clusters[k] < 10)
                throw new InvalidOperationException(
                    $"surface deposit {SurfaceDeposits[k].Key} catches " +
                    $"only {clusters[k]} vein clusters");
        }
        foreach (var s in spawns)
        {
            var near = new SortedDictionary<string, int>();
            foreach (var (cx, cz, k) in Clusters(cls))
                if (Dist(cx, cz, s.X, s.Z) < 200)
                {
                    string key = k < 0 ? "planet-wide" : SurfaceDeposits[k].Key;
                    near[key] = near.GetValueOrDefault(key) + 1;
                }
            Log($"surface deposits within 200 m of {s.Name}: " +
                $"{string.Join(", ", near.Select(e => $"{e.Key} {e.Value}"))}");
        }
        return (img, cls);
    }

    /// Vein cluster centres (32 m cubes from the map corner) and the deposit under each.
    static IEnumerable<(float x, float z, int k)> Clusters(int[,] cls)
    {
        const int S = RegionTexSize;
        for (int cz = 0; cz < N / 32; cz++)
            for (int cx = 0; cx < N / 32; cx++)
            {
                float wx = cx * 32 + 16 - Half, wz = cz * 32 + 16 - Half;
                int px = Math.Clamp((int)((wx + Half) * S / N), 0, S - 1),
                    row = Math.Clamp(S - 1 - (int)((wz + Half) * S / N), 0, S - 1);
                yield return (wx, wz, cls[px, row]);
            }
    }

    static int[] ClusterCounts(int[,] cls)
    {
        var counts = new int[SurfaceDeposits.Length];
        foreach (var (_, _, k) in Clusters(cls)) if (k >= 0) counts[k]++;
        return counts;
    }

    static Image SurfaceDepositPreview(float[,] h, Image deposits, int[,] cls, List<Spawn> spawns)
    {
        var mini = Minimap(h);
        const int scale = 2, mapPx = RegionTexSize * scale, panelW = 470, line = 19;
        var img = new Image(mapPx + panelW, mapPx, 3);
        for (int y = 0; y < mapPx; y++)
            for (int x = 0; x < mapPx + panelW; x++)
            {
                if (x >= mapPx) { for (int c = 0; c < 3; c++) img[x, y, c] = 0.12f; continue; }
                int sx = x / scale, sy = y / scale;
                bool has = cls[sx, sy] >= 0;
                for (int c = 0; c < 3; c++)
                    img[x, y, c] = has
                        ? mini[sx, sy, c] * 0.35f + deposits[sx, sy, c] * 0.65f
                        : mini[sx, sy, c] * 0.8f;
            }
        var white = (0.95f, 0.95f, 0.95f);
        var spawnCol = (1f, 0.25f, 0.2f);
        for (int i = 0; i < spawns.Count; i++)
        {
            int px = (int)((spawns[i].X + Half) / 8 * scale),
                py = mapPx - 1 - (int)((spawns[i].Z + Half) / 8 * scale);
            for (int dy = -6; dy <= 6; dy++)
                for (int dx = -6; dx <= 6; dx++)
                {
                    int x = px + dx, y = py + dy;
                    if (x < 0 || y < 0 || x >= mapPx || y >= mapPx) continue;
                    bool rim = Math.Abs(dx) > 5 || Math.Abs(dy) > 5;
                    img[x, y, 0] = rim ? 0.05f : spawnCol.Item1;
                    img[x, y, 1] = rim ? 0.05f : spawnCol.Item2;
                    img[x, y, 2] = rim ? 0.05f : spawnCol.Item3;
                }
            PixelFont.Draw(img, px + 10, py - PixelFont.GlyphH, $"S{i + 1}", 2,
                spawnCol, outline: true);
        }
        int ly = 14, lx0 = mapPx + 16;
        PixelFont.Draw(img, lx0, ly, "SURFACE DEPOSITS", 2, white); ly += line + 6;
        var counts = ClusterCounts(cls);
        for (int k = 0; k < SurfaceDeposits.Length; k++)
        {
            var d = SurfaceDeposits[k];
            for (int y = ly; y < ly + 14; y++)
                for (int x = lx0; x < lx0 + 30; x++)
                { img[x, y, 0] = d.R / 255f; img[x, y, 1] = d.G / 255f; img[x, y, 2] = d.B / 255f; }
            PixelFont.Draw(img, lx0 + 42, ly, $"{d.Name.ToUpperInvariant()} {counts[k]}", 2, white);
            ly += line;
        }
        ly += 12;
        PixelFont.Draw(img, lx0, ly, "NUMBER: VEIN CLUSTERS (32 M)", 2, white);
        return img;
    }
}
