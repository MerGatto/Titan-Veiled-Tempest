using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    static float Sq(float v) => v * v;

    static float Height(Noise n, float wx, float wz, float carve, out float sand)
    {
        float h = BaseHeight(n, wx, wz, out sand, out float basin, out float land);

        // Volcanic landforms drape the base terrain.
        h = ApplyDoom(n, h, wx, wz);
        h = ApplyCone(n, h, wx, wz, Erebor, EreborR, EreborHeight, 2);
        h = ApplyDome(n, h, wx, wz, Ganesa, 270, 30, 60, 10);
        foreach (var f in Flows) h = ApplyFlow(n, f, h, wx, wz);
        h = ApplySotraPit(n, h, wx, wz);

        h = ApplySelk(n, h, wx, wz);
        h = ApplyCrater(n, Ksa, h, wx, wz);
        h = ApplyCrater(n, Soi, h, wx, wz);
        foreach (var c in SmallCraters) h = ApplyCrater(n, c, h, wx, wz);
        foreach (var p in WinnipegPits) h = ApplyRimmedPit(n, h, wx, wz, p.x, p.z, p.r);

        // Channels fade out on lakebed floors so they open onto them instead of trenching across.
        h -= carve * (1 - basin);

        // Fine surface roughness: less on sea bottoms, full on their dry upper terraces and on
        // islands.
        h += 1.1f * n.Fbm(wx / 45f, wz / 45f, 3)
            * (1 - 0.5f * Smoothstep(0.6f, 0.95f, basin) * (1 - land));

        // Keep peaks well under the 500 m storm ceiling.
        if (h > 270) h = 270 + (h - 270) * 0.4f;
        return h;
    }

    /// Everything except the point features; also used to level those features against their base.
    static float BaseHeight(Noise n, float wx, float wz, out float sand, out float basin) =>
        BaseHeight(n, wx, wz, out sand, out basin, out _);

    /// basin: 0..1 inside a sea's old floor, islands included (channels fade out there, rivers end
    /// there). land: 0..1 on islands standing out of a sea: upland ground, not seabed, for
    /// roughness and colour.
    static float BaseHeight(Noise n, float wx, float wz, out float sand,
        out float basin, out float land)
    {
        float wpx = wx + 140 * n.Fbm(wx / 900f, wz / 900f, 3);
        float wpz = wz + 140 * n.Fbm(wx / 900f + 50, wz / 900f - 30, 3);
        sand = 0; basin = 0; land = 0;

        // Rolling ground: broad swells, hills a few hundred metres across, small bumps.
        float swell = 92 + 38 * n.Fbm(wpx / 1500f, wpz / 1500f, 4);
        float h = swell + 26 * n.Fbm(wpx / 550f + 21, wpz / 550f - 13, 5)
                        + 7 * n.Fbm(wx / 200f, wz / 200f, 4);

        // Cuestas: the ground rises in tiers separated by winding escarpments 10-20 m high.
        {
            float s = 2.6f * n.Fbm(wpx / 1100f + 40, wpz / 1100f - 25, 3)
                + 0.25f * n.Fbm(wx / 180f, wz / 180f + 9, 2);
            float k = MathF.Floor(s), f = s - k;
            h += (12 + 6 * n.Fbm(wx / 800f + 3, wz / 800f, 2)) * (k + Smoothstep(0.72f, 0.95f, f));
        }

        // Hummocky hills over most of the open ground.
        float hummock = Smoothstep(-0.55f, 0.05f, n.Fbm(wx / 1100f + 70, wz / 1100f, 3));
        if (hummock > 0) h += hummock * 32 * n.Ridged(wpx / 320f, wpz / 320f, 4);

        // Buttes: scattered steep-sided remnants of a stripped-away upper layer.
        {
            float bx = wx + 35 * n.Fbm(wx / 120f + 2, wz / 120f, 3),
                bz = wz + 35 * n.Fbm(wx / 120f, wz / 120f + 7, 3);
            var (b1, _, bid) = n.Worley(bx / 260f + 13, bz / 260f - 29);
            if (bid % 5 == 0)
            {
                float rad = 0.12f + 0.04f * (bid % 3);
                h += (12 + 3 * (bid % 6)) * Smoothstep(rad, rad * 0.55f,
                    b1 * (1 + 0.3f * n.Fbm(wx / 70f, wz / 70f, 2)));
            }
        }

        // Dry valley networks: branching shallow valleys cut into the open ground.
        {
            float vx = wx + 80 * n.Fbm(wx / 500f + 1, wz / 500f, 3),
                vz = wz + 80 * n.Fbm(wx / 500f, wz / 500f + 2, 3);
            h -= 9 * Smoothstep(0.78f, 0.9f, n.Ridged(vx / 650f - 12, vz / 650f + 6, 4))
                   * Smoothstep(-0.4f, 0.2f, n.Perlin(wx / 1300f + 5, wz / 1300f - 5));
        }

        // Huygens floodplain: smoothed flat ground crossed by faint braided washes running west.
        float dhu = Dist(wx, wz, HuygensAt.x, HuygensAt.z);
        if (dhu < 280)
        {
            float k = Smoothstep(280, 160, dhu);
            h = Lerp(h, swell + 4, k * 0.85f);
            float qx = wx + 90 * n.Fbm(wx / 250f, wz / 250f + 4, 2),
                qz = wz + 50 * n.Fbm(wx / 250f + 6, wz / 250f, 2);
            h -= 1.6f * k * Smoothstep(0.78f, 0.95f, n.Ridged(qx / 320f + 9, qz / 70f + 3, 3));
        }

        // Sikun Labyrinthus: a plateau dissected by a dense, branching network of winding valleys,
        // gullies joining into tributaries and trunks that drain out to the plains. Where the
        // plateau has worn back, lone buttes stand out on the plains in front of it.
        float sw = SikunMask(n, wpx, wpz);
        if (sw > 0)
        {
            // Sample the network in warped coordinates so the valleys meander.
            float lx = wx + 22 * n.Fbm(wx / 160f + 3, wz / 160f, 3)
                + 6 * n.Fbm(wx / 45f + 5, wz / 45f, 2);
            float lz = wz + 22 * n.Fbm(wx / 160f, wz / 160f + 8, 3)
                + 6 * n.Fbm(wx / 45f, wz / 45f + 5, 2);
            float wide = Smoothstep(0.7f, 0.15f, sw);
            // Level ground under the plateau, easing back into the open ground toward its edges.
            float datum = swell + 6 + 2.5f * n.Fbm(wx / 170f + 9, wz / 170f, 3);
            float floor = Lerp(h, datum, Smoothstep(0, 0.6f, sw));
            // The plateau has worn back from the region's edge to a wandering escarpment.
            float plateau = Smoothstep(0.58f, 0.64f,
                sw + 0.14f * n.Fbm(wx / 220f + 1, wz / 220f - 3, 3));
            float depth = (44 + 8 * n.Fbm(wx / 500f - 4, wz / 500f, 3)) * plateau;
            // Ragged walls: spurs and alcoves tens of metres across, gullies a few metres across
            // cut into them.
            float jag = 9 * n.Fbm(wx / 34f + 2, wz / 34f - 6, 3)
                + 4 * (n.Ridged(wx / 11f - 3, wz / 11f + 8, 2) - 0.45f);
            var (cut, vfloor) = SikunNet(n).At(lx, lz, wide, depth + 3, jag);
            float top = floor + depth + 3 * n.Fbm(wx / 120f, wz / 120f + 2, 3);
            // Weathered bedrock on the plateau: uneven slabs, shallow runnels and scattered rocky
            // knobs.
            float bedrock = 2.4f * n.Fbm(wx / 38f, wz / 38f - 4, 4)
                + 1.8f * (n.Ridged(wx / 14f + 6, wz / 14f - 9, 3) - 0.45f);
            top += bedrock;
            var (k1, _, kid) = n.Worley(wx / 40f + 17, wz / 40f - 3);
            if (kid % 4 == 0)
                top += (2 + (kid >> 2) % 4) * Smoothstep(0.45f, 0.1f,
                    k1 * (1 + 0.4f * n.Fbm(wx / 9f, wz / 9f, 2)));
            // Dissolution sinkholes on the plateau
            var (p1, _, pid) = n.Worley(wx / 75f - 9, wz / 75f + 4);
            float sink = pid % 6 == 0
                ? (4 + pid % 5) * Smoothstep(0.12f + 0.03f * (pid % 5), 0.05f, p1)
                : 0;
            h = top - (depth + 3) * cut - sink * (1 - cut);
            // Rubble on the valley floors, and lumpy debris aprons heaped against the foot of the
            // walls.
            float rubble = 1.8f * n.Fbm(wx / 15f - 7, wz / 15f + 1, 3)
                + 1.4f * (n.Ridged(wx / 6f + 4, wz / 6f - 2, 2) - 0.45f);
            float apron = (1 - vfloor) * Smoothstep(0.25f, 0.6f, cut)
                * MathF.Max(0, 3 + 6 * n.Fbm(wx / 19f + 11, wz / 19f, 3));
            h += Smoothstep(0.2f, 0.5f, cut) * rubble + apron;

            // Outliers: where the plateau has worn back to the plains, lone flat-topped buttes of
            // the same rock still stand at its full height, ringed by their own debris.
            float band = Smoothstep(0.03f, 0.1f, sw) * Smoothstep(0.4f, 0, plateau);
            if (band > 0)
            {
                float ox = wx + 12 * n.Fbm(wx / 60f + 8, wz / 60f, 2),
                    oz = wz + 12 * n.Fbm(wx / 60f, wz / 60f - 8, 2);
                var (o1, _, oid) = n.Worley(ox / 120f - 23, oz / 120f + 41);
                if (oid % 5 < 3)
                {
                    float r = (0.22f + 0.05f * ((oid >> 3) % 4)) * Smoothstep(0, 0.5f, band);
                    float rim = o1 * (1 + 0.2f * n.Fbm(wx / 16f + 3, wz / 16f, 2));
                    float butte = datum + 42 + 5 * n.Fbm(wx / 300f, wz / 300f + 1, 2)
                        - 4 * ((oid >> 5) % 3) + bedrock;
                    float skirt = h + 5 * Smoothstep(r * 1.5f, r, rim);
                    h = MathF.Max(skirt, Lerp(h, butte, Smoothstep(r, r * 0.85f, rim)));
                }
            }
            // Dark sand drifts along the valley floors.
            sand = MathF.Max(sand, 0.55f * sw * vfloor * Smoothstep(0.3f, 0.6f, cut));
        }

        // Xanadu: rugged uplands along the east, broken into stepped cliffs and tors.
        float mx = Smoothstep(420, 1050, wpx) * Smoothstep(-1500, -900, wpz);
        if (mx > 0)
        {
            float up = 38 + 70 * n.Ridged(wx / 520f, wz / 520f, 5);
            float k = MathF.Floor(up / 22f), f = up / 22f - k;
            float stepped = (k + Smoothstep(0.5f, 0.9f, f)) * 22f;
            h += mx * Lerp(up, stepped,
                0.35f * Smoothstep(-0.1f, 0.4f, n.Perlin(wx / 600f + 8, wz / 600f)));
        }

        // Mithrim Montes: a fold belt of parallel ridges along the chain, crossed by a pass.
        {
            float vx = MithrimB.x - MithrimA.x, vz = MithrimB.z - MithrimA.z,
                len = MathF.Sqrt(vx * vx + vz * vz);
            float t = Math.Clamp(((wpx - MithrimA.x) * vx + (wpz - MithrimA.z) * vz) / (len * len),
                0, 1);
            float across = ((wpx - MithrimA.x) * -vz + (wpz - MithrimA.z) * vx) / len;
            float dm = SegmentDist(wpx, wpz, MithrimA, MithrimB);
            float mm = 1 - Smoothstep(80, 560, dm);
            if (mm > 0)
            {
                float pass = 1 - 0.6f * MathF.Exp(-Sq((t - MithrimPassT) / 0.045f));
                // Fold crests parallel to the chain, wavy, broken into overlapping segments.
                float folds = 0.5f + 0.5f * MathF.Cos((across / (140f + 30 * n.Fbm(t * 6, 3.1f, 2))
                    + 0.7f * n.Fbm(t * 7, across / 500f, 3)) * MathF.Tau);
                folds *= Smoothstep(-0.25f, 0.35f, n.Perlin(t * 9 + across / 300f, 2.1f))
                    * (0.5f + 0.7f * n.Ridged(wx / 200f, wz / 200f, 3));
                float roof = 45 * MathF.Exp(-Sq((t - RoofT) / 0.06f)) * Smoothstep(250, 0, dm);
                h += pass * (MathF.Pow(mm, 1.3f) * (45 + 95 * n.Ridged(wx / 420f + 3, wz / 420f, 5)
                    + 38 * folds * mm) + roof);
            }
        }

        h = ApplyMenrva(n, h, wx, wz);

        // Belet: linear dunes of hydrocarbon grains over a flat plain, crests running roughly
        // east-west. Short and criss-crossed in the west, long with wide flat interdunes in the
        // east (Dragonfly's fields), one megadune at Belet Crest. The Sikun maze stands clear of
        // it.
        float md = DuneCover(n, wpx, wpz);
        if (md > 0)
        {
            h = Lerp(h, 74 + 3 * n.Fbm(wx / 700f, wz / 700f, 3), md * 0.85f);
            float east = Smoothstep(750, 1100, wx), west = Smoothstep(-200, -600, wx);
            float a = -6 * MathF.PI / 180f;
            float u = wx * MathF.Cos(a) + wz * MathF.Sin(a);
            float v = -wx * MathF.Sin(a) + wz * MathF.Cos(a) + 40 * n.Fbm(wx / 500f, wz / 500f, 3);
            // Three dune fields with their own spacing, blended rather than stretched so crests
            // stay parallel.
            float Crest(float lam, float sharp, float shift)
            {
                float ph = (v + shift) / lam;
                float c = 1 - MathF.Abs(2 * (ph - MathF.Floor(ph)) - 1);
                return MathF.Pow(Smoothstep(0.1f, 1f, c), sharp) * MathF.Sqrt(lam / 85f);
            }
            float crest = Lerp(Crest(85, 1.6f, 0), Crest(55, 1.6f, 17), west);
            crest = Lerp(crest, Crest(150, 3.2f, 41), east);
            float amp = 15 * (0.6f + 0.4f * n.Fbm(u / 700f, 3.3f, 2));
            amp *= 1 + 1.4f * MathF.Exp(-Sq(Dist(wx, wz, MegaDune.x, MegaDune.z) / 300f));
            float breakup = Smoothstep(-0.65f, -0.1f, n.Perlin(u / 420f, v / 300f + 9));
            h += md * amp * crest * breakup;
            if (west > 0)
            {
                // A second, oblique set turns the western field into a reticulate dune net.
                float b = 55 * MathF.PI / 180f;
                float v2 = -wx * MathF.Sin(b) + wz * MathF.Cos(b)
                    + 30 * n.Fbm(wx / 400f + 7, wz / 400f, 3);
                float c2 = 1 - MathF.Abs(2 * (v2 / 70f - MathF.Floor(v2 / 70f)) - 1);
                h += md * west * 6 * MathF.Pow(Smoothstep(0.2f, 1f, c2), 1.8f);
            }
            sand = MathF.Max(sand, md);
        }

        // Dry seabeds: flat floors ringed by terraced palaeo-shorelines.
        h = ApplyKraken(n, h, wx, wz, wpx, wpz, ref sand, ref basin, ref land);
        h = ApplyBasin(n, Ligeia, LigeiaFloor, LigeiaSea, h, wx, wz, wpx, wpz, ref sand, ref basin,
            out float ligeiaDeep);
        if (ligeiaDeep > 0)
        {
            // Ligeia Deep: a scoured trough in the open water west of the islands, the one spot
            // where Ligeia gets nearly as deep as Kraken. Long and crooked, so it reads as a
            // drowned channel, not a bowl.
            float lx = wx - LigeiaDeepAt.x + 40 * n.Fbm(wx / 120f + 7, wz / 120f - 3, 3);
            float lz = wz - LigeiaDeepAt.z + 40 * n.Fbm(wx / 120f - 9, wz / 120f + 5, 3);
            float a = 25 * MathF.PI / 180f, u = lx * MathF.Cos(a) + lz * MathF.Sin(a),
                v = -lx * MathF.Sin(a) + lz * MathF.Cos(a);
            float t = MathF.Sqrt(u * u / (190f * 190f) + v * v / (80f * 80f));
            float trough = LigeiaTroughDepth * Smoothstep(1f, 0.15f, t)
                * Smoothstep(0f, 4f, ligeiaDeep);
            h -= trough;
            ligeiaDeep += trough;
        }

        // Magic Islands: an archipelago of fizz mounds over the whole Ligeia floor (MagicIslet).
        // Combined with max() so neighbours merge into one landmass instead of meeting in a seam,
        // and kept on the open floor (basin near 1) away from the shoreline terraces.
        if (basin > 0 && Dist(wx, wz, Ligeia.Cx, Ligeia.Cz) < Ligeia.A * 1.4f)
        {
            float islets = 0;
            for (int i = 0; i < MagicIslets.Length; i++)
                islets = MathF.Max(islets, MagicIslet(n, MagicIslets[i], i, wx, wz));
            islets *= Smoothstep(0.75f, 1.0f, basin);
            // Standing on the old floor, not on the deeper sea bottom around them: their flanks
            // drop further.
            h += islets + ligeiaDeep * Smoothstep(2.5f, 6f, islets);
            // Where an islet stands out of the sea (5 m over the floor) it is land, not seabed: see
            // ApplyKraken.
            float isle = Smoothstep(3f, 7f, islets);
            sand *= 1 - isle;
            land = MathF.Max(land, isle);
        }

        // Elivagar delta: a bird's-foot delta like the river mouths on the radar images of Titan's
        // seas: a low head of land round the mouth, then fingers of land along each distributary
        // reaching out into the sea, with open water in the bays between them. The channels fork as
        // they go (DeltaBranches) and hold liquid.
        float dd = Dist(wx, wz, Delta.x, Delta.z);
        if (dd < 380 && basin > 0)
        {
            // Measured from a slightly warped point, so banks and finger ends are ragged.
            float qx = wx + 5 * n.Perlin(wx / 22f + 3, wz / 22f),
                qz = wz + 5 * n.Perlin(wx / 22f - 6, wz / 22f + 4);
            // distance to the nearest channel, in its half widths, and how far out it is
            float dc = float.MaxValue, t = 1;
            foreach (var (a, b, bhw, bt) in DeltaBranches)
            {
                float d = SegmentDist(qx, qz, a, b) / bhw;
                if (d < dc) { dc = d; t = bt; }
            }
            float ang = MathF.Atan2(wz - Delta.z, wx - Delta.x);
            float head = Smoothstep(1.0f, 0.65f, dd / (80
                * (1 + 0.25f * n.Perlin(MathF.Cos(ang) * 1.5f + 7, MathF.Sin(ang) * 1.5f + 1))));
            // Fingers only out on the old sea floor, so no channel trenches into the mainland
            // shore.
            float finger = Smoothstep(4f, 1.8f, dc) * Smoothstep(0.4f, 0.8f, basin);
            // Kept off the island, with a strip of open liquid along its coast.
            float fan = MathF.Max(head, finger) * Smoothstep(1.0f, 1.2f, MaydaMetric(n, wx, wz));
            if (fan > 0)
            {
                // The head stands a few metres out of the sea, the fingers a metre or two, lower
                // toward their tips; levees crest each finger right beside its channel; low bars of
                // sediment over it all.
                float bars = 0.6f * n.Fbm(wx / 50f + 2, wz / 50f - 6, 3)
                    + 0.4f * n.Ridged(wx / 25f - 4, wz / 25f + 9, 2);
                float top = KrakenSea - 2f
                    + MathF.Max(head * 4.5f, finger * (4.3f - 1.5f * t)) + bars
                    + 0.7f * MathF.Exp(-Sq((dc - 1.35f) / 0.5f));
                // builds up only: the shore behind it keeps its height
                h = Lerp(h, MathF.Max(h, top), fan);

                // The Vid gorge's last reach, kept open across the head down to the trunk, and a
                // ragged pool where it splits.
                float gorge = SegmentDist(wx, wz, (-960, 260), Delta)
                    * (1 + 0.2f * n.Perlin(wx / 60f + 4, wz / 60f));
                float pool = dd
                    * (1 + 0.35f * n.Perlin(MathF.Cos(ang) * 1.5f + 3, MathF.Sin(ang) * 1.5f - 2));
                float ch = MathF.Max(Smoothstep(1f, 0.55f, dc),
                    MathF.Max(Smoothstep(12, 6, gorge), Smoothstep(26, 13, pool)));
                float bed = KrakenSea - 2.2f;
                h = Lerp(h, MathF.Min(h, bed), ch * fan);
            }
        }
        return h;
    }

    static float Dist(float ax, float az, float bx, float bz) =>
        MathF.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));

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
