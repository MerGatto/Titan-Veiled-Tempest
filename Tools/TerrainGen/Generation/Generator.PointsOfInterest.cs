using TitanVT.Tools.TerrainGen.Imaging;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    sealed record Poi(string Key, string Name, string Description, float X, float Z,
        int R, int G, int B);

    const float PoiRadius = 56;

    /// One POI per landform; the text tells what the real one is.
    static List<Poi> FindPois(float[,] h, float[,] sand, Image mission, List<Spawn> spawns)
    {
        (float x, float z) ArgMax(Func<float, float, bool> inside, Func<int, int, float> score)
        {
            float best = float.MinValue;
            (float, float) at = (float.NaN, float.NaN);
            for (int x = 0; x < N; x += 4)
                for (int z = 0; z < N; z += 4)
                {
                    float wx = x - Half, wz = z - Half;
                    if (!IsPlayable(mission, wx, wz) || !inside(wx, wz)) continue;
                    float v = score(x, z);
                    if (v > best) { best = v; at = (wx, wz); }
                }
            if (float.IsNaN(at.Item1))
                throw new InvalidOperationException("POI search found no candidate");
            return at;
        }
        float High(int x, int z) => h[x, z];
        float Low(int x, int z) => -h[x, z];

        var roof = ArgMax((x, z) => SegmentDist(x, z, MithrimA, MithrimB) < 350, High);
        var crest = ArgMax((x, z) => Dist(x, z, MegaDune.x, MegaDune.z) < 250, High);
        var tor = ArgMax((x, z) => x > 1000 && MathF.Abs(z) < 1100
            && Dist(x, z, Selk.Cx, Selk.Cz) > 500, High);
        var mayda = (MaydaSummit.Cx, MaydaSummit.Cz);
        var deep = ArgMax((x, z) => Dist(x, z, KrakenS.Cx, KrakenS.Cz) < 220, Low);
        var pit = ArgMax((x, z) => Dist(x, z, SotraPit.Cx, SotraPit.Cz) < 40, Low);
        // A mesa top deep inside the labyrinth
        var mesa = ArgMax((x, z) => Dist(x, z, -1450, -1300) < 220, High);
        // Flat sandy interdune south of Selk, like Dragonfly's first landing site
        var field = ArgMax((x, z) => Dist(x, z, 1200, -1150) < 200,
            (x, z) => sand[x, z] - 0.15f * Roughness(h, x - Half, z - Half));
        float mohiniA = Flows[0].AngleDeg * MathF.PI / 180f;
        var mohini = (Flows[0].X + 280 * MathF.Cos(mohiniA), Flows[0].Z + 280 * MathF.Sin(mohiniA));
        float breachA = SelkBreachDeg * MathF.PI / 180f;
        var breach = (Selk.Cx + Selk.R * 1.05f * MathF.Cos(breachA),
            Selk.Cz + Selk.R * 1.05f * MathF.Sin(breachA));
        // Menrva: the highest point of its rim, a massif of the inner ring, and the breach
        var rim = ArgMax((x, z) => Dist(x, z, Menrva.x, Menrva.z) is var d && d > MenrvaR * 0.92f
            && d < MenrvaR * 1.08f
            && Dist(x, z, 253, 1196) > 150, High);
        var innerRing = ArgMax((x, z) => Dist(x, z, Menrva.x, Menrva.z) is var d
            && d > MenrvaR * 0.35f && d < MenrvaR * 0.55f, High);
        float mbA = MenrvaBreachDeg * MathF.PI / 180f;
        var menrvaBreach = (Menrva.x + MenrvaR * MathF.Cos(mbA),
            Menrva.z + MenrvaR * MathF.Sin(mbA));
        var throat = ((StraitA.x + StraitB.x) / 2, (StraitA.z + StraitB.z) / 2);
        var pass = (MithrimA.x + MithrimPassT * (MithrimB.x - MithrimA.x),
            MithrimA.z + MithrimPassT * (MithrimB.z - MithrimA.z));
        // Points on Mayda in its own frame (u along, v across; 1 on the coast)
        (float x, float z) OnMayda(float u, float v)
        {
            float r = Mayda.RotDeg * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r);
            return (Mayda.Cx + u * Mayda.A * c - v * Mayda.B * s,
                Mayda.Cz + u * Mayda.A * s + v * Mayda.B * c);
        }
        var ligeiaDeep = ArgMax((x, z) => Dist(x, z, LigeiaDeepAt.x, LigeiaDeepAt.z) < 200, Low);
        // A lone butte out on the plain in front of the labyrinth's worn-back eastern escarpment:
        // the point that stands highest over everything 75 m around it.
        float Lone(int x, int z)
        {
            float ring = float.MinValue;
            for (int a = 0; a < 12; a++)
            {
                int rx = Math.Clamp(x + (int)(75 * MathF.Cos(a * MathF.Tau / 12)), 0, N - 1);
                int rz = Math.Clamp(z + (int)(75 * MathF.Sin(a * MathF.Tau / 12)), 0, N - 1);
                ring = MathF.Max(ring, h[rx, rz]);
            }
            return h[x, z] - ring;
        }
        var remnant = ArgMax((x, z) => x > -900 && x < -300 && z > -1700 && z < -850, Lone);

        var list = new (string Key, string Name, string Desc, (float x, float z) At)[]
        {
            ("RoofOfTitan", "Roof of Titan",
                "Titan's highest peaks, crowning the Mithrim fold belt", roof),
            ("DoomMons", "Doom Mons",
                "A towering ice volcano above frozen slush flows", DoomMons),
            ("SotraPatera", "Sotra Patera",
                "A sheer-walled pit, the deepest on Titan", pit),
            ("MohiniFluctus", "Mohini Fluctus",
                "Frozen tongues of slush spilling down from Doom Mons", mohini),
            ("SelkMeltLake", "Selk Melt Lake",
                "A cracked sheet of frozen impact melt on the crater floor",
                (Selk.Cx - 110, Selk.Cz + 40)),
            ("SelkBreach", "Selk Breach",
                "An easy way into Selk, through a river-cut gap in its rim", breach),
            ("DragonflyField", "Dragonfly Field",
                "Wide, flat interdunes where Dragonfly set down", field),
            ("KsaCrater", "Ksa Crater",
                "A young, sharp crater the dunes have not yet buried", (Ksa.Cx, Ksa.Cz)),
            ("SoiCrater", "Soi Crater",
                "A lone small crater out on the Adiri Plains", (Soi.Cx, Soi.Cz)),
            ("WinnipegPits", "Winnipeg Lacus",
                "Deep methane lakes, each inside a raised rim",
                (WinnipegPits[0].x, WinnipegPits[0].z)),
            ("KrakenDeep", "Kraken Deep",
                "The deepest point of Kraken Mare", deep),
            ("ThroatOfKraken", "Throat of Kraken",
                "A shallow strait joining Kraken's two basins", throat),
            ("MaydaInsula", "Mayda Insula",
                "A rugged upland island ringed by Kraken Mare", mayda),
            ("MagicIslands", "Magic Islands",
                "A scatter of low mounds out in Ligeia Mare", MagicIslands),
            ("VidGorges", "Vid Gorges",
                "Deep gorges carved by rivers of liquid methane", VidConfluence),
            ("ElivagarDelta", "Elivagar Delta",
                "Ice-pebble bars where the rivers reach the sea", Delta),
            ("BeletCrest", "Belet Crest",
                "A high dune crest overlooking the Belet Dune Sea", crest),
            ("XanaduTor", "Xanadu Tor",
                "A rocky tor with views across the Xanadu highlands", tor),
            ("SikunLabyrinth", "Sikun Labyrinth",
                "A plateau worn by methane rain into a maze of canyons", mesa),
            ("HuygensRest", "Huygens Rest",
                "A flat floodplain strewn with rounded ice cobbles", HuygensAt),
            ("MenrvaRim", "Menrva Rim",
                "The rim of Menrva, Titan's largest crater", rim),
            ("MenrvaInnerRing", "Menrva Inner Ring",
                "A ring of hills inside the Menrva basin", innerRing),
            ("ElivagarBreach", "Elivagar Breach",
                "Where Elivagar Flumina breaks out through Menrva's rim", menrvaBreach),
            ("MithrimPass", "Mithrim Pass",
                "The one low gap through the Mithrim fold belt", pass),
            ("GanesaMacula", "Ganesa Macula",
                "A round dome with a central pit, amid rugged hills", Ganesa),
            ("MaydaCliffs", "Mayda Cliffs",
                "Sheer sea cliffs with rock stacks standing offshore",
                OnMayda(MaydaCliffsU, 0.92f)),
            ("MaydaRias", "Mayda Rias",
                "Drowned river valleys cutting into Mayda's coast", OnMayda(0.3f, -0.95f)),
            ("LigeiaDeep", "Ligeia Deep",
                "A deep drowned trough on the floor of Ligeia Mare", ligeiaDeep),
            ("SikunRemnants", "Sikun Remnants",
                "Lone buttes left standing as the plateau wore back", remnant),
        };

        var pois = new List<Poi>();
        for (int i = 0; i < list.Length; i++)
        {
            var p = list[i];
            if (!IsPlayable(mission, p.At.x, p.At.z))
                throw new InvalidOperationException($"POI {p.Key} is outside the playable area");
            // The discovery popup shows the description on one line; longer text runs off the
            // screen.
            if (p.Desc.Length > 60)
                throw new InvalidOperationException(
                    $"POI {p.Key} description is {p.Desc.Length} characters, keep it to 60");
            foreach (var s in spawns)
                if (Dist(p.At.x, p.At.z, s.X, s.Z) < PoiRadius * 2.5f)
                    throw new InvalidOperationException($"POI {p.Key} is on top of spawn {s.Key}");
            foreach (var q in pois)
                if (Dist(p.At.x, p.At.z, q.X, q.Z) < PoiRadius * 2.5f)
                    throw new InvalidOperationException($"POI {p.Key} overlaps {q.Key}");
            // Unique colour per POI; black means none.
            if ((i + 1) * 8 > 255)
                throw new InvalidOperationException("too many POIs for their colours");
            pois.Add(new Poi(p.Key, p.Name, p.Desc, MathF.Round(p.At.x), MathF.Round(p.At.z),
                (i + 1) * 8, 200, 255 - (i + 1) * 8));
        }
        return pois;
    }

    static Image PoiMap(List<Poi> pois)
    {
        var img = new Image(RegionTexSize, RegionTexSize, 3); // black = no POI
        const float radius = PoiRadius;
        for (int row = 0; row < RegionTexSize; row++)
            for (int px = 0; px < RegionTexSize; px++)
            {
                var (wx, wz) = RegionPixelToWorld(px, row, RegionTexSize);
                foreach (var p in pois)
                    if (Dist(wx, wz, p.X, p.Z) <= radius)
                    {
                        img[px, row, 0] = p.R / 255f;
                        img[px, row, 1] = p.G / 255f; img[px, row, 2] = p.B / 255f;
                    }
            }
        return img;
    }
}
