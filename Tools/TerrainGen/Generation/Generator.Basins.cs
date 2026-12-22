using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    /// One Magic Island's height over the old Ligeia floor (the sea stands 5 m over it). The
    /// outline is the islet's stretched ellipse warped and lobed by noise, so no two are alike; one
    /// side (its own bearing) rises in cliffs straight out of the sea, the opposite side shelves
    /// gently down to it.
    static float MagicIslet(Noise n, Islet it, int id, float wx, float wz)
    {
        var (cx, cz) = IsletAt(it);
        float dx = wx - cx, dz = wz - cz, reach = it.R * it.Stretch * 1.9f;
        if (dx * dx + dz * dz > reach * reach) return 0;
        float ra = it.RotDeg * MathF.PI / 180f, c = MathF.Cos(ra), s = MathF.Sin(ra);
        float a = (dx * c + dz * s) / it.Stretch, b = -dx * s + dz * c;
        // Warp: bays and headlands tens of metres across
        a += 0.3f * it.R * n.Fbm(wx / 55f + id * 7.3f, wz / 55f - id * 2.9f, 3);
        b += 0.3f * it.R * n.Fbm(wx / 55f - id * 4.1f, wz / 55f + id * 5.7f, 3);
        float len = MathF.Sqrt(a * a + b * b) / it.R, ang = MathF.Atan2(b, a);
        float lobes = 1 + 0.35f * n.Fbm(MathF.Cos(ang) * 1.6f + id * 3.1f,
            MathF.Sin(ang) * 1.6f - id * 1.7f, 3);
        float r = len / lobes;
        if (r > 1.7f) return 0;
        // Cliff side and gentle side: the flank starts high up on one bearing, low down on the
        // other.
        float side = 0.5f + 0.5f * MathF.Cos(ang - id * 2.39996f);
        float inner = Lerp(0.35f, 0.88f, side);
        float flank = Smoothstep(1.0f, inner, r);
        float apron = 2.5f * Smoothstep(1.7f, 1.0f, r);
        float crags = 1.6f * n.Ridged(wx / 18f + id, wz / 18f - id, 3) * Smoothstep(1.0f, 0.6f, r);
        float body;
        switch (it.Kind)
        {
            case IsletKind.Tableland:
            {
                body = it.H * flank + 3 * n.Fbm(wx / 40f + id * 11, wz / 40f, 3) * flank;
                // Old sea levels cut terraces about every 4 m into the flanks
                float k = MathF.Floor(body / 4f), f = body / 4f - k;
                body = Lerp(body, (k + Smoothstep(0.3f, 0.7f, f)) * 4f,
                    0.6f * Smoothstep(0.3f, 0.8f, r));
                // Pockmarks: pits where gas still bubbles up through the top
                var (p1, _, pid) = n.Worley(wx / 34f + id * 9, wz / 34f - id * 5);
                float pitR = 0.1f + 0.05f * (pid % 4);
                if (pid % 5 == 0)
                    body -= (2 + pid % 3) * Smoothstep(pitR, pitR * 0.35f, p1)
                        * Smoothstep(0.75f, 0.5f, r);
                break;
            }
            case IsletKind.VentRing:
            {
                // A flat-topped rim round a lagoon well under the sea, its wall breached on one
                // bearing
                float rim = it.H * flank * Smoothstep(0.3f, 0.5f, r);
                float breach = MathF.Exp(-Sq(
                    MathF.Atan2(MathF.Sin(ang - id * 1.3f), MathF.Cos(ang - id * 1.3f)) / 0.22f));
                body = rim * (1 - 0.97f * breach)
                    + 2 * n.Fbm(wx / 30f, wz / 30f + id, 2) * Smoothstep(0.35f, 0.55f, r) * flank;
                break;
            }
            default:
            {
                // A low mound broken into knobs and stacks, the low ground between them in and out
                // of the sea, so the knobs stand in a maze of shallow channels
                float lowland = (4 + 2.5f * n.Fbm(wx / 35f + id * 5, wz / 35f, 3)) * flank;
                var (k1, k2, kid) = n.Worley(wx / 42f + id * 13, wz / 42f + id * 3);
                float knob = it.H * (0.5f + 0.5f * (kid % 5) / 4f) * Smoothstep(0.62f, 0.15f, k1)
                    * (0.85f + 0.3f * n.Ridged(wx / 15f + id, wz / 15f, 2))
                    * Smoothstep(1.1f, 0.5f, r);
                body = MathF.Max(lowland, knob);
                break;
            }
        }
        return MathF.Max(body + crags, apron);
    }

    /// The Elivagar delta's distributaries as a branching tree: a trunk out of the apex that forks
    /// four times, each fork turning its two branches apart (and both a little to one side),
    /// narrower and shorter each time, some ending early. Each branch meanders through two jittered
    /// midpoints. (a, b): a stretch of channel, hw: its half width (the sea mesh has 8 m cells:
    /// narrower channels would stay dry), t: 0 at the apex to 1 at the farthest tips.
    static List<((float x, float z) a, (float x, float z) b, float hw, float t)> GrowDelta()
    {
        var rng = new Random(2207);
        var list = new List<((float x, float z) a, (float x, float z) b, float hw, float t)>();
        const float Reach = 290;
        void Grow((float x, float z) from, float ang, float hw, float len, int level, float dist)
        {
            float cx = MathF.Cos(ang), cz = MathF.Sin(ang);
            var prev = from;
            for (int k = 1; k <= 3; k++)
            {
                float f = k / 3f, j = k < 3 ? ((float)rng.NextDouble() - 0.5f) * 0.35f * len : 0;
                var p = (from.x + cx * len * f - cz * j, from.z + cz * len * f + cx * j);
                list.Add((prev, p, hw * (1 - 0.06f * k), MathF.Min(1, (dist + len * f) / Reach)));
                prev = p;
            }
            if (level == 4 || (level >= 2 && rng.NextDouble() < 0.3)) return;
            float spread = (0.25f + 0.15f * (float)rng.NextDouble()) * (1 - 0.12f * level);
            float skew = ((float)rng.NextDouble() - 0.5f) * 0.3f;
            Grow(prev, ang - spread + skew, hw * 0.88f, len * 0.9f, level + 1, dist + len);
            Grow(prev, ang + spread + skew, hw * 0.88f, len * 0.9f, level + 1, dist + len);
        }
        Grow(Delta, DeltaAxis, 18, 70, 0, 0);
        return list;
    }

    /// Distance from the nearest Elivagar delta channel's centre line.
    static float DeltaDist(float wx, float wz)
    {
        float best = float.MaxValue;
        foreach (var (a, b, _, _) in DeltaBranches)
            best = MathF.Min(best, SegmentDist(wx, wz, a, b));
        return best;
    }

    /// A point in Mayda's own frame: u along its long axis, v across, both 1 at the (unwobbled)
    /// coast.
    static (float u, float v) MaydaUV(float wx, float wz)
    {
        var b = Mayda;
        float dx = wx - b.Cx, dz = wz - b.Cz;
        float r = b.RotDeg * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r);
        return ((dx * c + dz * s) / b.A, (-dx * s + dz * c) / b.B);
    }

    /// Mayda Insula's island metric: 0 at the centre, 1 on the (noisy) coast. A superellipse, so
    /// the island is a rounded block like the real one rather than an ellipse.
    static float MaydaMetric(Noise n, float wx, float wz)
    {
        var b = Mayda;
        var (u, v) = MaydaUV(wx, wz);
        float e = MathF.Sqrt(u * u + v * v);
        if (e < 1e-4f) return 0;
        float len = MathF.Pow(MathF.Pow(MathF.Abs(u), 4) + MathF.Pow(MathF.Abs(v), 4), 1 / 4f);
        float boundary = 1 + b.Wobble * n.Perlin(u / e * 1.7f + b.Id * 13.1f,
            v / e * 1.7f - b.Id * 7.3f);
        return len / boundary;
    }

    /// A sea basin: its old floor at floorH, ringed by palaeo-shoreline terraces, and below that
    /// the sea bottom, shelving off the shore and deepest in the middle (deep: how far it lies
    /// under the old floor there).
    static float ApplyBasin(Noise n, Blob b, float floorH, float sea, float h, float wx, float wz,
        float wpx, float wpz,
        ref float sand, ref float basin, out float deep)
    {
        deep = 0;
        float e = b.Metric(n, wpx, wpz);
        float m = Smoothstep(1.3f, 0.8f, e);
        if (m <= 0) return h;
        float floor = floorH + 0.5f * n.Fbm(wx / 600f, wz / 600f, 2);
        h = Lerp(h, floor, m);
        h = Terrace(n, h, floor, Smoothstep(0.0f, 0.3f, m) * Smoothstep(1.0f, 0.7f, m), wx, wz);
        // so depth contours wander
        float ew = e * (1 + 0.12f * n.Fbm(wx / 160f + 5, wz / 160f - 2, 3));
        deep = ((sea - floorH) * Smoothstep(0.9f, 1f, m) * Shelf(n, ew, wx, wz)
            + 4 * Smoothstep(0.85f, 0.25f, ew)) * m;
        h -= deep;
        h += SeabedRelief(n, wx, wz, b.RotDeg, sea - h);
        sand = MathF.Max(sand, m);
        basin = MathF.Max(basin, m);
        return h;
    }

    /// Relief on a sea bottom, so it is not a flat sheet: broad swells, long sediment ridges lying
    /// along the basin (angDeg) and scattered scour hollows. depth: the liquid over this point; the
    /// relief is scaled to it (none in the shallows) so a ridge never breaks the surface as a stray
    /// islet.
    static float SeabedRelief(Noise n, float wx, float wz, float angDeg, float depth)
    {
        if (depth <= 1) return 0;
        float a = angDeg * MathF.PI / 180f, u = wx * MathF.Cos(a) + wz * MathF.Sin(a),
            v = -wx * MathF.Sin(a) + wz * MathF.Cos(a);
        float swell = n.Fbm(wx / 190f + 17, wz / 190f - 5, 3);
        float ridges = n.Ridged(u / 220f + 3 + 0.5f * n.Perlin(wx / 120f, wz / 120f + 4),
            v / 50f - 9, 2) - 0.35f;
        float hollow = Smoothstep(0.25f, 0.55f, n.Fbm(wx / 110f - 13, wz / 110f + 21, 3));
        float r = 0.9f * swell + 0.5f * ridges - 0.8f * hollow; // about -1..1
        return r * MathF.Min(3.5f, 0.3f * depth) * Smoothstep(1f, 4f, depth);
    }

    /// 0..1: how far the bottom has dropped off the shallow coastal shelf, at basin metric e (1 on
    /// the old
    /// shoreline). The shelf is some tens of metres wide, wider in some stretches than others.
    static float Shelf(Noise n, float e, float wx, float wz) =>
        Smoothstep(0.88f, 0.78f - 0.1f * n.Fbm(wx / 130f + 41, wz / 130f - 9, 2), e);

    /// Palaeo-shoreline terraces about every 7 m above the floor, weight 0..1. Not level rings: the
    /// old shorelines are warped up and down by a few metres along the coast (so treads climb,
    /// merge and pinch out), their spacing varies, they are eroded away in stretches, and their
    /// risers vary from crisp to worn.
    static float Terrace(Noise n, float h, float floor, float weight, float wx, float wz)
    {
        float baseLevel = floor - 6f * n.Fbm(wx / 170f + 11, wz / 170f - 7, 3);
        float step = 7f * (1 + 0.25f * n.Perlin(wx / 380f - 9, wz / 380f + 2));
        float t = h - baseLevel;
        weight *= Smoothstep(-0.3f, 0.3f, n.Perlin(wx / 110f - 3, wz / 110f + 5));
        if (t <= 0 || weight <= 0) return h;
        float k = MathF.Floor(t / step), f = t / step - k;
        float riser = 0.15f + 0.08f * n.Perlin(wx / 90f + 2, wz / 90f - 4);
        return Lerp(h, baseLevel + (k + Smoothstep(0.5f - riser, 0.5f + riser, f)) * step,
            0.7f * weight);
    }

    static float ApplyKraken(Noise n, float h, float wx, float wz, float wpx, float wpz,
        ref float sand, ref float basin,
        ref float land)
    {
        float eN = KrakenN.Metric(n, wpx, wpz), eS = KrakenS.Metric(n, wpx, wpz);
        // The strait: a straight segment, but measured in warped coordinates so it bends and its
        // walls wander.
        float sx = wx + 55 * n.Fbm(wx / 160f + 71, wz / 160f - 12, 3),
            sz = wz + 55 * n.Fbm(wx / 160f - 33, wz / 160f + 48, 3);
        float ds = SegmentDist(sx, sz, StraitA, StraitB) / (StraitHalfWidth * (1 + 0.3f
            * n.Perlin(wx / 90f + 5, wz / 90f) + 0.15f * n.Perlin(wx / 35f - 6, wz / 35f + 2)));
        // Smooth union (1 - product of complements), not max: max leaves a crease where the strait
        // meets a basin wall, which made the headlands either side into sharp wedges with straight
        // walls and creased terraces.
        float m = 1 - (1 - Smoothstep(1.15f, 0.8f, eN)) * (1 - Smoothstep(1.15f, 0.8f, eS))
            * (1 - Smoothstep(1.6f, 0.55f, ds));
        if (m <= 0) return h;
        float floor = KrakenFloor + 0.5f * n.Fbm(wx / 600f, wz / 600f, 2);
        h = Lerp(h, floor, m);
        float band = Smoothstep(0.0f, 0.3f, m) * Smoothstep(1.0f, 0.7f, m);

        // Mayda Insula: sea cliffs and a stepped summit plateau on the north-west, a wide bench
        // sloping down in shoreline terraces on the south, the whole cut by branching valleys whose
        // mouths are drowned.
        float em = MaydaMetric(n, wx, wz) * (1 + 0.13f * n.Fbm(wx / 70f + 3, wz / 70f, 4));
        float rot = Mayda.RotDeg * MathF.PI / 180f;
        float sideS = ((wx - Mayda.Cx) * MathF.Sin(rot) - (wz - Mayda.Cz) * MathF.Cos(rot))
            / Mayda.B;
        float gentle = Smoothstep(-0.2f, 0.6f, sideS);
        // Mayda Cliffs: a stretch of the north coast where the upland ends in a sheer wall straight
        // into the sea, its top lifted into a rim, with sea stacks left standing off it where the
        // wall has retreated.
        var (mu, mv) = MaydaUV(wx, wz);
        float cliff = Smoothstep(0.6f, 0.3f, MathF.Abs(mu - MaydaCliffsU))
            * Smoothstep(0.2f, 0.6f, mv);
        // A ragged line of headlands and coves, not the island's smooth outline.
        em *= 1 + cliff * (0.06f * n.Ridged(wx / 45f + 21, wz / 45f - 8, 3) - 0.03f
            + 0.03f * n.Fbm(wx / 18f, wz / 18f + 6, 2));
        float mi = Smoothstep(1.0f, Lerp(Lerp(0.84f, 0.5f, gentle), 0.975f, cliff), em);
        float valley = 0;
        if (mi > 0)
        {
            float summit = Smoothstep(1.0f, 0.72f, MaydaSummit.Metric(n, wx, wz));
            float top = floor + 22 + 3 * n.Fbm(wx / 90f, wz / 90f, 3)
                + summit * (24 + 6 * n.Ridged(wx / 70f + 4, wz / 70f, 3))
                + MaydaRelief(n, wx, wz, em, summit, out valley);
            top += cliff * 14 * Smoothstep(0.55f, 0.92f, em);
            valley *= 1 - cliff; // no inlets through the wall
            float hTop = Lerp(h, top, mi);
            if (cliff > 0)
            {
                // The wall's own face, drawn at about the slope limit so LimitSlope does not plane
                // it smooth: beds of rock a few metres thick, each a steep riser over a narrow
                // ledge (the beds dip and pinch out along the coast), ribbed by buttresses and cut
                // by chutes from the brink down.
                float f = Math.Clamp((1f - em) / 0.2f, 0f, 1f); // 0 at the toe, 1 at the brink
                float hFace = KrakenSea - 1 + f * (top - KrakenSea + 1);
                float bedH = 4.5f + 1.5f * n.Fbm(wx / 70f, wz / 70f + 3, 2);
                float q = (hFace - KrakenSea) / bedH + 0.45f * n.Fbm(wx / 28f + 2, wz / 28f - 6, 2);
                float fq = q - MathF.Floor(q);
                float stepped = hFace + bedH * (Smoothstep(0.35f, 0.85f, fq) - fq);
                float along = mu * Mayda.A;
                float rib = 2.5f * n.Ridged(along / 9f + 5, wz / 30f - 2, 2) - 1.2f;
                float chute = Smoothstep(0.09f, 0f, MathF.Abs(n.Perlin(along / 34f + 11, em * 2f)))
                    * 7 * Smoothstep(0.1f, 0.6f, f);
                float face = MathF.Min(top,
                    stepped + rib * Smoothstep(0f, 0.25f, f) * Smoothstep(1f, 0.8f, f) - chute);
                float hCliff = em < 0.8f
                    ? top - chute * Smoothstep(0.76f, 0.8f, em)
                    : Lerp(h, face, Smoothstep(1.0f, 0.99f, em));
                hTop = Lerp(hTop, hCliff, cliff);
            }
            h = hTop;
            band = MathF.Max(band,
                Smoothstep(0.0f, 0.4f, mi) * Smoothstep(1.0f, 0.6f, mi) * (0.4f + 0.6f * gentle));
        }
        h = Terrace(n, h, floor, band, wx, wz);
        // Rias: the main valleys' lower reaches are drowned, notching the coast with narrow inlets,
        // most of all along the gentle south coast (on the cliffs they stay hanging valleys, cut
        // only partway down).
        float ria = valley * Smoothstep(0.55f, 0.7f, em) * Lerp(0.5f, 1f, gentle);
        h = Lerp(h, MathF.Min(h, KrakenSea - 1.8f), ria);

        // Bathymetry: deepest in the south basin, scoured along the strait except at the Throat,
        // where a shoal stays at floor level: the shallowest crossing between the basins.
        float sillR = 130 * (1 + 0.3f * n.Fbm(wx / 80f + 9, wz / 80f - 4, 3));
        float sill = Smoothstep(1.0f, 0.25f,
            Dist(wx, wz, (StraitA.x + StraitB.x) / 2, (StraitA.z + StraitB.z) / 2) / sillR);
        // Below the old floor the bottom shelves off the shore (Smoothstep on m) and deepens toward
        // the middle. The metrics wobble so the depth contours wander instead of running round in
        // rings; where the south basin and the strait scour add up, the depth eases off toward 26 m
        // under the old floor.
        float wob = 1 + 0.12f * n.Fbm(wx / 160f + 5, wz / 160f - 2, 3);
        float raw = 32 * Smoothstep(0.85f, 0.15f, eS * wob) + 14 * Smoothstep(0.85f, 0.25f,
            eN * wob) + 18 * Smoothstep(1.0f, 0.2f, ds * wob) * (1 - sill);
        float deep = raw <= 18 ? raw : 18 + 8 * MathF.Tanh((raw - 18) / 8);
        float shelf = Smoothstep(0.9f, 1f, m) * MathF.Max(Shelf(n, MathF.Min(eN, eS) * wob, wx, wz),
            Smoothstep(1.0f, 0.6f, ds * wob));
        h -= (deep * m * (1 - mi) + (KrakenSea - KrakenFloor) * shelf * Smoothstep(0.18f, 0f, mi))
            * (1 - ria);
        h += SeabedRelief(n, wx, wz, -40, KrakenSea - h) * (1 - mi);
        // Sea stacks off Mayda Cliffs: steep pillars of the old upland in the water just off the
        // wall.
        float stackBand = cliff * Smoothstep(1.0f, 1.04f, em) * Smoothstep(1.28f, 1.12f, em);
        if (stackBand > 0)
        {
            // Warped cells, so the stacks come out as ragged slabs and arches' stumps, not round
            // pillars; sizes and heights vary from a wave-washed reef to a pillar nearly as tall as
            // the wall.
            float kx = wx + 9 * n.Fbm(wx / 20f + 3, wz / 20f - 7, 2),
                kz = wz + 9 * n.Fbm(wx / 20f - 11, wz / 20f + 4, 2);
            var (f1, _, sid) = n.Worley(kx / 30f + 77, kz / 30f - 31);
            if (sid % 3 != 1)
            {
                float size = 0.18f + 0.2f * (sid % 7) / 6f;
                float stack = Smoothstep(size + 0.08f, size, f1) * stackBand;
                float stackTop = KrakenSea + 2 + 20 * ((sid / 7) % 5) / 4f
                    * Smoothstep(0.1f, 0.3f, size) + 1.5f * n.Ridged(wx / 9f, wz / 9f + 3, 2);
                h = Lerp(h, MathF.Max(h, stackTop), stack);
                land = MathF.Max(land,
                    Smoothstep(0.3f, 0.8f, stack) * Smoothstep(KrakenSea, KrakenSea + 2, stackTop));
            }
        }
        // A wave-cut ledge at the foot of the wall, just awash: the stump of the cliff's former
        // line.
        float ledge = cliff * Smoothstep(0.97f, 1.0f, em) * Smoothstep(1.09f, 1.02f, em);
        h = Lerp(h, MathF.Max(h, KrakenSea - 1.2f + 0.6f * n.Fbm(wx / 12f, wz / 12f, 2)), ledge);
        // Blocks fallen from the wall, piled along its foot and strewn out over the ledge.
        float scree = cliff * Smoothstep(0.96f, 0.99f, em) * Smoothstep(1.08f, 1.0f, em);
        if (scree > 0)
        {
            var (b1, _, bid) = n.Worley(wx / 5f + 13, wz / 5f - 29);
            if (bid % 3 != 0)
                h = MathF.Max(h, Lerp(h, KrakenSea - 0.5f
                    + (0.8f + 2.2f * (bid % 5) / 4f) * Smoothstep(0.5f, 0.15f, b1), scree));
        }
        // The island is upland standing out of the sea, not seabed: no lakebed smoothing, rock
        // detail on its slopes, rock and plains colours. The shore (sea level is at about mi 0.18)
        // stays seabed.
        float isle = Smoothstep(0.15f, 0.45f, mi);
        sand = MathF.Max(sand, m * (1 - isle));
        basin = MathF.Max(basin, m);
        land = MathF.Max(land, isle);
        return h;
    }

    /// Mayda Insula's own ground, added to its smooth base: rolling hills, a wandering net of
    /// valleys over the whole upland (the dissected terrain of the radar images), short coastal
    /// valleys cut down to the sea whose mouths flood, and rocky knobs on the bench. em is the
    /// island metric: 0 at the centre, 1 on the coast. summit is 1 on the summit plateau: craggy
    /// there, the knobs and crags toned down on the benches so they stay about as buildable as the
    /// mainland plains. valley: 0..1 across the coastal valleys' floors, which widen to a few tens
    /// of metres at the coast, enough for the sea mesh's 8 m cells to show them flooded as inlets
    /// (ApplyKraken).
    static float MaydaRelief(Noise n, float wx, float wz, float em, float summit, out float valley)
    {
        float rugged = Lerp(0.3f, 1f, summit);
        float hills = 7 * n.Fbm(wx / 80f + 61, wz / 80f - 23, 3);

        // The net: zero lines of warped noise, wandering and joining in every direction, deeper
        // toward the coast.
        float nx = wx + 25 * n.Perlin(wx / 90f + 1, wz / 90f - 3),
            nz = wz + 25 * n.Perlin(wx / 90f - 5, wz / 90f + 2);
        float g1 = n.Fbm(nx / 75f + 9, nz / 75f - 4, 2);
        float net = MathF.Pow(Smoothstep(0.12f, 0f, MathF.Abs(g1)), 1.5f)
            * (2.5f + 2.5f * Smoothstep(0.3f, 0.9f, em));
        // Tributaries: finer lines, only beside the net's valleys, so they branch off them at an
        // angle.
        float g2 = n.Perlin(wx / 32f + 3, wz / 32f - 8)
            + 0.3f * n.Perlin(wx / 12f - 2, wz / 12f + 5);
        float trib = 1.6f * MathF.Pow(Smoothstep(0.1f, 0f, MathF.Abs(g2)), 1.5f)
            * Smoothstep(0.4f, 0.12f, MathF.Abs(g1));

        // Coastal valleys: zero lines of noise sampled on a circle in the island's own (u, v)
        // frame, so they run straight off the nearest coast. They start halfway out and widen into
        // funnels toward their mouths.
        var (u, v) = MaydaUV(wx, wz);
        float e = MathF.Max(1e-3f, MathF.Sqrt(u * u + v * v));
        float gc = n.Fbm(u / e * 3 + 50 + 0.3f * n.Perlin(wx / 40f, wz / 40f + 7),
            v / e * 3 - 20 + em * 1.3f, 2);
        float w = Lerp(0.08f, 0.3f, Smoothstep(0.55f, 0.95f, em));
        valley = Smoothstep(w, w * 0.3f, MathF.Abs(gc)) * Smoothstep(0.5f, 0.75f, em);
        float coastal = valley * 6 * (0.7f + 0.3f * n.Perlin(wx / 120f + 3, wz / 120f + 9));

        float gully = MathF.Max(MathF.Max(net, trib), coastal);

        // Knobs: every fifth Worley cell holds a rocky tor a few metres high.
        var (f1, _, id) = n.Worley(wx / 30f + 41, wz / 30f - 17);
        float knob = id % 5 == 0 ? (2.5f + 2 * (id % 7) / 6f) * Smoothstep(0.5f, 0.12f, f1) : 0;

        float crags = 1.2f * n.Ridged(wx / 22f + 13, wz / 22f - 5, 3);
        return hills - gully + rugged * (knob + crags);
    }
}
