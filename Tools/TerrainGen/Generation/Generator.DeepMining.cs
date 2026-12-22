using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    /// One piece of the deep mining map: a landform deposit, a corner sector or a patch, inside one
    /// named region. Fixed is its ore for deposits and corners, -1 for patches (their ore is picked
    /// by AssignPatchOres).
    sealed record OreUnit(int Region, int Fixed, string Name);

    /// Deep mining map: the landform deposits (OreShapes, each kept inside its named region), the
    /// corner regions cut into three around their landmark, the rest of every region cut into
    /// patches (k-means cells, so they come out even); then each patch gets an ore
    /// (AssignPatchOres). Returns the map and the ore per pixel.
    static (Image img, int[,] ore) DeepMiningMap(Noise n, int seed, List<Poi> pois, Image mission,
        List<Spawn> spawns)
    {
        const int S = RegionTexSize;
        int Ore(string id) => Array.FindIndex(DeepMining, d => d.Id == id) is var i && i >= 0 ? i
            : throw new InvalidOperationException($"no deep mining profile {id}");
        // Patch borders wiggle on a finer warp than the named regions'.
        (float x, float z) Warp(float wx, float wz) =>
            (wx + 70 * n.Fbm(wx / 300f + 41, wz / 300f, 3),
                wz + 70 * n.Fbm(wx / 300f, wz / 300f - 17, 3));

        var region = new int[S, S];
        var q = new (float x, float z)[S, S];
        var playable = new bool[S, S];
        var shapeAt = new int[S, S];
        Parallel.For(0, S, row =>
        {
            for (int px = 0; px < S; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, S);
                region[px, row] = NamedIndex(n, wx, wz);
                q[px, row] = Warp(wx, wz);
                playable[px, row] = IsPlayable(mission, wx, wz);
                // Landform deposits, edges wobbled a little; the last one drawn wins.
                int pick = -1;
                for (int i = 0; i < OreShapes.Length; i++)
                {
                    var sh = OreShapes[i];
                    bool inside;
                    if (sh.Line == null)
                    {
                        float dx = wx - sh.X, dz = wz - sh.Z,
                            len = MathF.Max(MathF.Sqrt(dx * dx + dz * dz), 1e-3f);
                        inside = len < sh.R * (1 + 0.15f * n.Perlin(dx / len * 1.5f + i * 7.1f,
                            dz / len * 1.5f - i * 3.3f));
                    }
                    else
                    {
                        float d = float.MaxValue;
                        for (int j = 0; j + 1 < sh.Line.Length; j++)
                            d = MathF.Min(d, SegmentDist(wx, wz, sh.Line[j], sh.Line[j + 1]));
                        inside = d < sh.R * (1 + 0.3f * n.Perlin(wx / 150f + i * 5.7f, wz / 150f));
                    }
                    if (inside) pick = i;
                }
                shapeAt[px, row] = pick;
            }
        });

        // Each deposit stays inside the named region most of it lies in.
        var units = new List<OreUnit>();
        var shapeRegion = new int[OreShapes.Length];
        {
            var inRegion = new int[OreShapes.Length, NamedRegions.Length];
            for (int row = 0; row < S; row++)
                for (int px = 0; px < S; px++)
                    if (shapeAt[px, row] >= 0) inRegion[shapeAt[px, row], region[px, row]]++;
            for (int i = 0; i < OreShapes.Length; i++)
            {
                int best = 0;
                for (int r = 1; r < NamedRegions.Length; r++)
                    if (inRegion[i, r] > inRegion[i, best]) best = r;
                shapeRegion[i] = best;
                units.Add(new OreUnit(best, Ore(OreShapes[i].Ore),
                    $"{OreShapes[i].Ore} deposit {i}"));
            }
            for (int row = 0; row < S; row++)
                for (int px = 0; px < S; px++)
                    if (shapeAt[px, row] >= 0 && shapeRegion[shapeAt[px, row]] != region[px, row])
                        shapeAt[px, row] = -1;
        }

        var rng = new Random(seed * 31 + 7);
        var seeds = new List<(int unit, float x, float z)>[NamedRegions.Length];
        for (int r = 0; r < NamedRegions.Length; r++)
        {
            seeds[r] = new();
            string key = NamedRegions[r].Key;
            if (!RegionOres.ContainsKey(key))
                throw new InvalidOperationException($"no deep mining ores for {key}");
            var corner = OreCorners.FirstOrDefault(c => c.Region == key);
            (float x, float z) cq = default;
            if (corner != null)
            {
                // Three seeds evenly round the landmark (in warped space) put the patches' meeting
                // point right on it.
                var poi = pois.Single(p => p.Key == corner.Poi);
                if (NamedIndex(n, poi.X, poi.Z) != r)
                    throw new InvalidOperationException($"corner {corner.Poi} is not in {key}");
                cq = Warp(poi.X, poi.Z);
                foreach (var (deg, patchOre) in corner.Patches)
                {
                    float a = deg * MathF.PI / 180f;
                    seeds[r].Add((units.Count, cq.x + corner.Radius * MathF.Cos(a),
                        cq.z + corner.Radius * MathF.Sin(a)));
                    units.Add(new OreUnit(r, Ore(patchOre), $"{corner.Poi} {patchOre}"));
                }
            }
            // Patches share out the ground the deposits leave.
            var pts = new List<(float x, float z)>();
            for (int row = 0; row < S; row++)
                for (int px = 0; px < S; px++)
                    if (region[px, row] == r && shapeAt[px, row] < 0
                        && (corner == null
                            || Dist(q[px, row].x, q[px, row].z, cq.x, cq.z) > corner.Radius * 2.2f))
                        pts.Add(q[px, row]);
            int k = Math.Max((int)MathF.Round(pts.Count / PatchPixels), corner == null ? 1 : 0);
            if (k == 0 || pts.Count == 0) continue;
            // Farthest-point start, then a few Lloyd steps.
            var centres = new List<(float x, float z)> { pts[rng.Next(pts.Count)] };
            while (centres.Count < k)
                centres.Add(pts.MaxBy(p => centres.Min(c => Dist(p.x, p.z, c.x, c.z))));
            for (int it = 0; it < 8; it++)
            {
                var sum = new (double x, double z, int c)[k];
                foreach (var p in pts)
                {
                    int bi = 0;
                    for (int i = 1; i < k; i++)
                        if (Dist(p.x, p.z, centres[i].x, centres[i].z) < Dist(p.x, p.z,
                            centres[bi].x, centres[bi].z))
                            bi = i;
                    sum[bi] = (sum[bi].x + p.x, sum[bi].z + p.z, sum[bi].c + 1);
                }
                for (int i = 0; i < k; i++)
                    if (sum[i].c > 0)
                        centres[i] = ((float)(sum[i].x / sum[i].c), (float)(sum[i].z / sum[i].c));
            }
            for (int i = 0; i < k; i++)
            {
                seeds[r].Add((units.Count, centres[i].x, centres[i].z));
                units.Add(new OreUnit(r, -1, $"{NamedRegions[r].Key} patch {i + 1}"));
            }
        }

        var unitAt = new int[S, S];
        Parallel.For(0, S, row =>
        {
            for (int px = 0; px < S; px++)
            {
                if (shapeAt[px, row] >= 0) { unitAt[px, row] = shapeAt[px, row]; continue; }
                var (qx, qz) = q[px, row];
                int pick = -1;
                float best = float.MaxValue;
                foreach (var s in seeds[region[px, row]])
                {
                    float d = Dist(qx, qz, s.x, s.z);
                    if (d < best) { best = d; pick = s.unit; }
                }
                unitAt[px, row] = pick;
            }
        });
        AbsorbSlivers(unitAt, units);

        // Area (playable pixels) of each unit, and how long a border each pair of units shares.
        var area = new double[units.Count];
        var border = new Dictionary<(int a, int b), int>();
        for (int row = 0; row < S; row++)
            for (int px = 0; px < S; px++)
            {
                int u = unitAt[px, row];
                if (playable[px, row]) area[u]++;
                foreach (var (nx, ny) in new[] { (px + 1, row), (px, row + 1) })
                {
                    if (nx >= S || ny >= S) continue;
                    int v = unitAt[nx, ny];
                    if (v != u)
                        border[(Math.Min(u, v), Math.Max(u, v))] = border.GetValueOrDefault(
                            (Math.Min(u, v), Math.Max(u, v))) + 1;
                }
            }
        var unitOre = AssignPatchOres(units, area, border, rng, Ore);

        var ore = new int[S, S];
        for (int row = 0; row < S; row++)
            for (int px = 0; px < S; px++)
                ore[px, row] = unitOre[unitAt[px, row]];

        var img = new Image(S, S, 3);
        for (int row = 0; row < S; row++)
            for (int px = 0; px < S; px++)
            {
                var c = DeepMining[ore[px, row]];
                img[px, row, 0] = c.R / 255f;
                img[px, row, 1] = c.G / 255f; img[px, row, 2] = c.B / 255f;
            }

        // Each corner must show all three of its ores right round the landmark (nothing drawn over
        // it).
        foreach (var c in OreCorners)
        {
            var poi = pois.Single(p => p.Key == c.Poi);
            var round = new SortedSet<string>();
            for (int a = 0; a < 16; a++)
            {
                float wx = poi.X + 48 * MathF.Cos(a * MathF.PI / 8),
                    wz = poi.Z + 48 * MathF.Sin(a * MathF.PI / 8);
                int px = Math.Clamp((int)((wx + Half) * S / N), 0, S - 1),
                    row = Math.Clamp(S - 1 - (int)((wz + Half) * S / N), 0, S - 1);
                round.Add(DeepMining[ore[px, row]].Id);
            }
            var want = new SortedSet<string>(c.Patches.Select(p => p.Ore));
            Log($"deep mining round {poi.Name}: {string.Join(", ", round)}");
            if (!round.SetEquals(want))
                throw new InvalidOperationException(
                    $"corner {c.Poi} shows {string.Join(", ", round)}, " +
                    $"want {string.Join(", ", want)}");
        }

        // Every named border must be an ore border, and no two pieces of one ore may run together,
        // except deposits of the same landform kind side by side (the Winnipeg pits).
        foreach (var ((a, b), len) in border)
        {
            if (unitOre[a] != unitOre[b]) continue;
            bool sameKind = units[a].Fixed >= 0 && units[b].Fixed >= 0
                && units[a].Region == units[b].Region;
            if (!sameKind)
                throw new InvalidOperationException(
                    $"deep mining: {units[a].Name} and {units[b].Name} " +
                    $"are both {DeepMining[unitOre[a]].Id} and meet over {len} px");
        }

        var (oreArea, patches) = OreStats(ore, mission);
        float playableArea = oreArea.Sum();
        for (int i = 0; i < DeepMining.Length; i++)
        {
            float share = 100f * oreArea[i] / playableArea, want = OreShare[DeepMining[i].Id];
            Log($"deep mining {DeepMining[i].Id}: {share:F1}% of the playable area " +
                $"(want {want:F1}%), {patches[i]} patches");
            if (patches[i] < 2)
                throw new InvalidOperationException($"deep mining {DeepMining[i].Id} turns up in " +
                    $"{patches[i]} places, want at least 2");
            if (MathF.Abs(share - want) > OreShareTolerance)
                throw new InvalidOperationException(
                    $"deep mining {DeepMining[i].Id} covers {share:F1}%, want {want:F1}%");
        }
        foreach (var s in spawns)
        {
            var near = new SortedSet<string>();
            for (int row = 0; row < S; row++)
                for (int px = 0; px < S; px++)
                {
                    var (wx, wz) = RegionPixelToWorld(px, row, S);
                    if (Dist(wx, wz, s.X, s.Z) < 400) near.Add(DeepMining[ore[px, row]].Id);
                }
            Log($"deep mining within 400 m of {s.Name}: {string.Join(", ", near)}");
        }
        return (img, ore);
    }

    /// Small bits of a unit (a patch's tip a deposit cut off, a speck of a deposit) go to the unit
    /// of the same region they border most; so do whole patches left that small.
    static void AbsorbSlivers(int[,] unitAt, List<OreUnit> units)
    {
        int S = unitAt.GetLength(0);
        for (int iter = 0; iter < 6; iter++)
        {
            var comp = new int[S, S];
            for (int x = 0; x < S; x++) for (int y = 0; y < S; y++) comp[x, y] = -1;
            var pieces = new List<(int unit, List<(int x, int y)> px)>();
            var stack = new Stack<(int x, int y)>();
            for (int x = 0; x < S; x++)
                for (int y = 0; y < S; y++)
                {
                    if (comp[x, y] >= 0) continue;
                    int u = unitAt[x, y], id = pieces.Count;
                    var list = new List<(int x, int y)>();
                    comp[x, y] = id; stack.Push((x, y));
                    while (stack.Count > 0)
                    {
                        var (cx, cy) = stack.Pop();
                        list.Add((cx, cy));
                        foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy),
                            (cx, cy + 1), (cx, cy - 1) })
                            if (nx >= 0 && ny >= 0 && nx < S && ny < S && comp[nx, ny] < 0
                                && unitAt[nx, ny] == u)
                            {
                                comp[nx, ny] = id; stack.Push((nx, ny));
                            }
                    }
                    pieces.Add((u, list));
                }
            var largest = new Dictionary<int, int>();
            for (int i = 0; i < pieces.Count; i++)
                if (!largest.TryGetValue(pieces[i].unit, out int j)
                    || pieces[j].px.Count < pieces[i].px.Count)
                    largest[pieces[i].unit] = i;
            bool changed = false;
            foreach (var (piece, i) in pieces.Select((p, i) => (p, i)).OrderBy(t => t.p.px.Count))
            {
                if (piece.px.Count >= MinPatchPiece) break;
                // A deposit keeps its main piece however small: it is the landform's own.
                if (largest[piece.unit] == i && units[piece.unit].Fixed >= 0) continue;
                var touch = new Dictionary<int, int>();
                foreach (var (x, y) in piece.px)
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y),
                        (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < S && ny < S && comp[nx, ny] != i)
                        {
                            int v = unitAt[nx, ny];
                            if (v != piece.unit && units[v].Region == units[piece.unit].Region)
                                touch[v] = touch.GetValueOrDefault(v) + 1;
                        }
                if (touch.Count == 0) continue;
                int to = touch.MaxBy(kv => kv.Value).Key;
                foreach (var (x, y) in piece.px) unitAt[x, y] = to;
                changed = true;
            }
            if (!changed) return;
        }
    }

    /// Picks each patch's ore from its region's RegionOres so that no two touching units share an
    /// ore, the shares come out at OreShare, touching units share no element (OreElements) where it
    /// can be helped, each region shows as many different ores as it can, the BedOres regions keep
    /// their bed, and every ore turns up in at least two places. A local search from many seeded
    /// starts; the best layout wins.
    static int[] AssignPatchOres(List<OreUnit> units, double[] area,
        Dictionary<(int a, int b), int> border, Random rng, Func<string, int> oreOf)
    {
        int U = units.Count, O = DeepMining.Length;
        double total = area.Sum();
        var target = DeepMining.Select(d => (double)OreShare[d.Id]).ToArray();
        var allowed = units.Select(u => u.Fixed >= 0 ? new[] { u.Fixed }
            : RegionOres[NamedRegions[u.Region].Key].Select(oreOf).ToArray()).ToArray();
        var nbrs = Enumerable.Range(0, U).Select(_ => new List<int>()).ToArray();
        foreach (var ((a, b), len) in border)
            if (!(units[a].Fixed >= 0 && units[b].Fixed >= 0)) { nbrs[a].Add(b); nbrs[b].Add(a); }
        var free = Enumerable.Range(0, U).Where(u => units[u].Fixed < 0).ToArray();
        var own = NamedRegions.Select(r => BedOres.TryGetValue(r.Key, out var b) ? oreOf(b) : -1)
            .ToArray();
        var regionArea = new double[NamedRegions.Length];
        for (int u = 0; u < U; u++) regionArea[units[u].Region] += area[u];
        var alike = new bool[O, O];
        for (int a = 0; a < O; a++) for (int b = 0; b < O; b++) alike[a, b] = SharesElement(a, b);

        double Cost(int[] o)
        {
            double c = 0;
            var share = new double[O];
            var count = new int[O];
            for (int u = 0; u < U; u++)
            {
                share[o[u]] += 100 * area[u] / total;
                if (area[u] > 40) count[o[u]]++;
                foreach (int v in nbrs[u])
                    if (v > u)
                        c += o[v] == o[u]
                            ? 10000
                            : alike[o[u], o[v]] ? 300 + 10 * border[(u, v)] : 0;
            }
            for (int i = 0; i < O; i++)
            {
                double d = Math.Abs(share[i] - target[i]);
                c += 50 * d * d + 20000 * Math.Max(0, d - 0.8 * OreShareTolerance)
                    * Math.Max(0, d - 0.8 * OreShareTolerance);
                if (count[i] < 2) c += 500;
            }
            // The same ore twice in one region (deposits included) costs a little: variety first.
            var seen = new HashSet<(int r, int o)>();
            for (int u = 0; u < U; u++)
                if (!seen.Add((units[u].Region, o[u]))) c += 3;
            var ownArea = new double[NamedRegions.Length];
            for (int u = 0; u < U; u++)
                if (o[u] == own[units[u].Region]) ownArea[units[u].Region] += area[u];
            for (int r = 0; r < NamedRegions.Length; r++)
                if (own[r] >= 0) c += 50000 * Math.Max(0, OwnOreShare - ownArea[r] / regionArea[r]);
            return c;
        }

        double Descend(int[] o)
        {
            double cost = Cost(o);
            for (bool improved = true; improved;)
            {
                improved = false;
                foreach (int u in free.OrderBy(_ => rng.Next()))
                {
                    int keep = o[u];
                    foreach (int cand in allowed[u])
                    {
                        if (cand == keep) continue;
                        o[u] = cand;
                        double c = Cost(o);
                        if (c < cost - 1e-9) { cost = c; keep = cand; improved = true; }
                    }
                    o[u] = keep;
                }
                // Swapping two patches' ores keeps the shares and gets out of spots one change at a
                // time cannot.
                for (int i = 0; i < free.Length && !improved; i++)
                    for (int j = i + 1; j < free.Length; j++)
                    {
                        int a = free[i], b = free[j];
                        if (o[a] == o[b] || !allowed[a].Contains(o[b])
                            || !allowed[b].Contains(o[a]))
                            continue;
                        (o[a], o[b]) = (o[b], o[a]);
                        double c = Cost(o);
                        if (c < cost - 1e-9) { cost = c; improved = true; }
                        else (o[a], o[b]) = (o[b], o[a]);
                    }
            }
            return cost;
        }

        // Many random starts, then kicks: a few patches of the best layout changed at random and
        // descended again.
        int[] best = null;
        double bestCost = double.MaxValue;
        for (int start = 0; start < 40; start++)
        {
            var o = new int[U];
            for (int u = 0; u < U; u++) o[u] = allowed[u][rng.Next(allowed[u].Length)];
            double cost = Descend(o);
            if (cost < bestCost) { bestCost = cost; best = o; }
        }
        for (int kick = 0; kick < 400; kick++)
        {
            var o = (int[])best.Clone();
            for (int k = 1 + rng.Next(4); k > 0; k--)
            {
                int u = free[rng.Next(free.Length)];
                o[u] = allowed[u][rng.Next(allowed[u].Length)];
            }
            double cost = Descend(o);
            if (cost < bestCost - 1e-9) { bestCost = cost; best = o; }
        }
        Log($"deep mining layout cost {bestCost:F1}");
        var problems = new List<string>();
        for (int u = 0; u < U; u++)
            foreach (int v in nbrs[u])
                if (v > u && best[u] != best[v] && alike[best[u], best[v]])
                    Log($"deep mining: {units[u].Name} ({DeepMining[best[u]].Id}) " +
                        $"touches {units[v].Name} ({DeepMining[best[v]].Id}) " +
                        $"over {border[(u, v)]} px");
        for (int r = 0; r < NamedRegions.Length; r++)
        {
            var inR = Enumerable.Range(0, U)
                .Where(u => units[u].Region == r && area[u] > 0).ToList();
            var has = inR.GroupBy(u => best[u]).OrderByDescending(g => g.Sum(u => area[u]))
                .Select(
                    g => $"{DeepMining[g.Key].Id} {100 * g.Sum(u => area[u]) / regionArea[r]:F0}%");
            Log($"deep mining in {NamedRegions[r].Name}: {string.Join(", ", has)}");
            double ownPart = inR.Where(u => best[u] == own[r]).Sum(u => area[u]) / regionArea[r];
            if (own[r] >= 0 && ownPart < OwnOreShare - 0.02)
                problems.Add($"{DeepMining[own[r]].Id} covers only {100 * ownPart:F0}% " +
                    $"of {NamedRegions[r].Name}");
        }
        if (problems.Count > 0)
            throw new InvalidOperationException("deep mining: " + string.Join("; ", problems));
        return best;
    }

    /// Playable pixels per ore, and how many separate patches (over 40 pixels) of it there are.
    static (int[] area, int[] patches) OreStats(int[,] ore, Image mission)
    {
        const int S = RegionTexSize;
        var area = new int[DeepMining.Length];
        var patches = new int[DeepMining.Length];
        var seen = new bool[S, S];
        var stack = new Stack<(int x, int y)>();
        for (int row = 0; row < S; row++)
            for (int px = 0; px < S; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, S);
                if (!IsPlayable(mission, wx, wz)) { seen[px, row] = true; continue; }
                area[ore[px, row]]++;
            }
        for (int row = 0; row < S; row++)
            for (int px = 0; px < S; px++)
            {
                if (seen[px, row]) continue;
                int o = ore[px, row], size = 0;
                seen[px, row] = true;
                stack.Push((px, row));
                while (stack.Count > 0)
                {
                    var (x, y) = stack.Pop();
                    size++;
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y),
                        (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < S && ny < S && !seen[nx, ny]
                            && ore[nx, ny] == o)
                        { seen[nx, ny] = true; stack.Push((nx, ny)); }
                }
                if (size > 40) patches[o]++;
            }
        return (area, patches);
    }
}
