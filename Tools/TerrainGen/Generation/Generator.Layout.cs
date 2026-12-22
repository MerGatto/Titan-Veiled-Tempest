using TitanVT.Tools.TerrainGen.Terrain;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    // Every landform is a scaled-down stand-in for a real Titan feature of the same name: the map
    // is 4 km across, the real ones are tens to hundreds of km, so shapes follow the real ones but
    // not sizes.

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
            float boundary = 1 + Wobble * n.Perlin(u / len * 1.7f + Id * 13.1f,
                v / len * 1.7f - Id * 7.3f);
            return len / boundary;
        }
    }

    /// Simple impact crater; Ejecta > 0 adds a lobed, rayed ejecta blanket.
    sealed record Crater(string Key, float Cx, float Cz, float R, float Rim, float Depth,
        float Peak, float Ejecta = 0);

    /// River course. Braids > 0: that many shallow interlacing threads in a broad valley instead of
    /// one gorge. Liquid: depth of liquid methane running in the bed (0 = dry). A wet channel flows
    /// into a sea whose level is Sea, or, with Into >= 0, joins the river of channel Into at its
    /// last point.
    sealed record Channel(float Depth, float HalfWidth, (float x, float z)[] Points, int Braids = 0,
        float Liquid = 0,
        int Into = -1, float Sea = 0);

    /// One carved course, meandered: what RasterizeChannels stamps and what the rivers follow.
    sealed record Course(List<(float x, float z)> Pts, float Depth, float HalfWidth,
        float Wall, float Liquid,
        int Channel = -1, int Into = -1, float Sea = 0);

    /// A river along a course: flat liquid at Level from point Head down to the mouth (the points
    /// above stay dry).
    sealed record River(Course Course, int Head, float Level);

    // Sea levels: each sea sits a few metres over its old floor, so the palaeo-shoreline terraces
    // stay dry above it.
    const float KrakenSea = KrakenFloor + 4, LigeiaSea = LigeiaFloor + 5;

    /// Tongue of cryovolcanic slush: starts at (X, Z), runs Length along AngleDeg (0 = east, 90 =
    /// north) and drapes whatever it runs over, with a steep lobed front and curved pressure
    /// ridges.
    sealed record Flow(float X, float Z, float AngleDeg, float Length, float HalfWidth,
        float Thickness, int Id);

    // Kraken Mare: two basins joined by a narrow strait (Seldon Fretum, the "Throat of Kraken"),
    // with Mayda Insula in the northern one and the deepest floor in the southern one.
    static readonly Blob KrakenN = new(-1090, -165, 480, 390, 40, 0.16f, 1);
    static readonly Blob KrakenS = new(-400, -600, 540, 310, 20, 0.16f, 5);
    static readonly (float x, float z) StraitA = (-860, -250), StraitB = (-590, -470);
    const float StraitHalfWidth = 55;
    // Mayda Insula, after Cassini's radar view of it: a broad block of dissected upland, long
    // east-west, filling most of the north basin so that only narrow channels part it from the
    // mainland on the west, north and east, with the open sea to the south. Summit plateau to the
    // north-west behind sea cliffs, a terraced bench to the south whose valleys are drowned into
    // inlets. Its outline is a rounded block, not an ellipse (MaydaMetric).
    static readonly Blob Mayda = new(-1095, -155, 300, 195, 10, 0.12f, 6);
    /// Where along Mayda's north coast (u in MaydaUV) the cliffs stand.
    const float MaydaCliffsU = -0.05f;
    static readonly Blob MaydaSummit = new(-1230, -125, 130, 72, 10, 0.3f, 8);
    static readonly (float x, float z) Delta = (-820, 160);
    const float KrakenFloor = 46;
    // Elivagar delta: a bird's-foot delta grown from the apex west-south-west along the channel
    // between Mayda and the mainland, which it fills with a low plain cut by distributaries
    // (GrowDelta), as in the radar images.
    static readonly float DeltaAxis = MathF.Atan2(-0.3f, -1f);
    static readonly List<((float x, float z) a, (float x, float z) b, float hw,
        float t)> DeltaBranches = GrowDelta();

    // Ligeia Mare, with the "Magic Islands" fizz mounds scattered over the whole of its floor
    static readonly Blob Ligeia = new(1080, 1100, 540, 380, -20, 0.18f, 2);

    /// How a Magic Island was built. Tableland: a mound that set hard, flat-topped with terraced
    /// flanks and gas pockmarks. VentRing: a mound that collapsed round its vent, a rim round a
    /// lagoon breached to the sea. Hummocks: a low mound broken into knobs, some just awash.
    enum IsletKind { Tableland, VentRing, Hummocks }

    /// A Magic Island: centre (U, V) in Ligeia's own frame (1 on its unwarped shore), R its half
    /// width in metres across, Stretch how much longer it is than wide along RotDeg (0 = east), H
    /// its height over the old floor.
    sealed record Islet(float U, float V, float R, float H, float Stretch, float RotDeg,
        IsletKind Kind);

    static readonly Islet[] MagicIslets =
    {
        // the largest first: the POI and the must-stay-dry point are on it
        new(0.15f, 0.05f, 110, 26, 1.35f, 20, IsletKind.Tableland),
        new(0.45f, 0.32f, 80, 18, 1.5f, -30, IsletKind.VentRing),
        new(-0.08f, 0.48f, 72, 17, 1.7f, 60, IsletKind.Hummocks),
        new(-0.55f, 0.35f, 70, 20, 1.25f, 10, IsletKind.Tableland),
        new(-0.70f, -0.08f, 58, 16, 1.5f, 80, IsletKind.Hummocks),
        new(-0.33f, -0.45f, 85, 17, 1.7f, -10, IsletKind.VentRing),
        new(0.06f, -0.44f, 75, 22, 1.3f, 40, IsletKind.Tableland),
        new(0.33f, -0.28f, 55, 15, 1.5f, -60, IsletKind.Hummocks),
        new(0.66f, 0.06f, 62, 16, 1.4f, 30, IsletKind.Tableland),
        new(0.26f, 0.58f, 52, 15, 1.3f, 0, IsletKind.Hummocks),
        new(-0.25f, 0.26f, 48, 15, 1.2f, 45, IsletKind.Tableland),
        new(-0.13f, -0.14f, 55, 16, 1.5f, -40, IsletKind.VentRing),
        new(-0.62f, -0.38f, 46, 14, 1.4f, 20, IsletKind.Hummocks),
        new(-0.43f, 0.62f, 42, 14, 1.3f, -20, IsletKind.Tableland),
    };

    /// Centre of an islet in world coordinates.
    static (float x, float z) IsletAt(Islet it)
    {
        float r = Ligeia.RotDeg * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r);
        float u = it.U * Ligeia.A, v = it.V * Ligeia.B;
        return (Ligeia.Cx + u * c - v * s, Ligeia.Cz + u * s + v * c);
    }

    static readonly (float x, float z) MagicIslands = IsletAt(MagicIslets[0]);
    /// Where the Ligeia methane is filled from, and its deepest floor: west of the islands, open
    /// water.
    static readonly (float x, float z) LigeiaDeepAt = (880, 1180);
    const float LigeiaFloor = 64;
    /// How much deeper Ligeia Deep goes than the rest of the sea bottom (Kraken Deep stays the
    /// deepest).
    const float LigeiaTroughDepth = 12;

    // Dune sea
    static readonly Blob Belet = new(420, -1260, 1450, 540, -6, 0.10f, 4);
    static readonly (float x, float z) MegaDune = (650, -1290);

    // Mountain chain axis; a pass crosses it at MithrimPassT
    static readonly (float x, float z) MithrimA = (-1750, 500), MithrimB = (-300, 1600);
    const float MithrimPassT = 0.72f, RoofT = 0.38f;

    // Sotra complex: Doom Mons cone, the Sotra Patera collapse pit on its flank, Erebor Mons beside
    // it
    static readonly (float x, float z) DoomMons = (560, 420), Erebor = (360, 720);
    const float DoomR = 440, DoomHeight = 180, EreborR = 230, EreborHeight = 80;
    /// Doom Mons' summit caldera: radius and how far its floor lies under the rim.
    const float DoomCalderaR = 70, DoomCalderaDepth = 30;
    /// Cryolava flow lobes down Doom Mons' flanks: direction (degrees, from east toward north),
    /// where they start and end (fractions of DoomR), half-width and thickness (m). None on the
    /// north-east, where Sotra Patera is.
    static readonly (float Deg, float From, float To, float HalfWidth, float Thick)[] DoomLobes =
    {
        (95, 0.14f, 0.78f, 38, 7), (128, 0.16f, 0.62f, 30, 6), (160, 0.13f, 0.9f, 44, 8),
            (192, 0.18f, 0.55f, 26, 5),
        (218, 0.14f, 0.82f, 40, 7), (248, 0.2f, 0.6f, 30, 6), (275, 0.13f, 0.88f, 46, 8),
            (305, 0.17f, 0.7f, 34, 6),
        (335, 0.15f, 0.58f, 28, 5), (-8, 0.22f, 0.75f, 32, 6),
    };
    /// Parasitic cones on Doom Mons' flanks: direction (degrees), distance (fraction of DoomR),
    /// radius, height.
    static readonly (float Deg, float R, float Radius, float Height)[] DoomVents =
    {
        (205, 0.52f, 42, 15), (292, 0.42f, 34, 12), (118, 0.64f, 30, 10),
    };
    static readonly Blob SotraPit = new(860, 560, 125, 70, 25, 0.3f, 7);
    const float SotraPitFloor = 65;

    // Pancake dome
    static readonly (float x, float z) Ganesa = (350, 1560);

    static readonly Flow[] Flows =
    {
        // Mohini Fluctus, off the south-east flank of Doom Mons
        new(650, 300, -25, 720, 85, 9, 1),
        new(650, 300, -50, 520, 70, 8, 2),
        new(650, 300, -5, 520, 75, 7, 3),
        // Erebor Mons
        new(360, 720, 150, 300, 55, 7, 4),
        // An old flow field on the western edge
        new(-1800, -100, -70, 330, 70, 8, 7),
        new(-1800, 60, -60, 300, 55, 6, 8),
    };

    // Selk: complex crater with terraced walls, a melt-sheet floor, central peaks and a river
    // breach in the rim
    static readonly Crater Selk = new("Selk", 1250, -450, 310, 36, 34, 46);
    const float SelkBreachDeg = -100;
    // Ksa: young, on the heights above Ligeia
    static readonly Crater Ksa = new("Ksa", 1500, 1620, 115, 16, 22, 10, 7);
    static readonly Crater Soi = new("Soi", 720, -560, 60, 7, 11, 0, 3);

    // Small unnamed craters scattered over the plains
    static readonly Crater[] SmallCraters =
    {
        new("", -1200, -1450, 55, 7, 10, 0),
        new("", -60, -880, 45, 6, 8, 0),
        new("", -1650, 200, 40, 5, 7, 0),
        new("", 1650, -950, 50, 6, 9, 0),
        new("", -1700, 1300, 90, 8, 12, 8),
        new("", -1250, 1600, 45, 6, 8, 0),
        new("", 1750, -250, 70, 6, 10, 0, 3),
        new("", 950, -1650, 55, 5, 8, 0),
        new("", -800, -1650, 65, 6, 10, 0),
        new("", 1100, 1600, 60, 7, 10, 0, 3),
        new("", -1750, -1700, 50, 6, 8, 0),
        // A younger crater punched into Menrva's east rim
        new("", 253, 1196, 55, 6, 12, 0),
    };

    // Winnipeg Lacus: a field of steep raised-rim pits (explosion craters, not impacts), each
    // holding a lake, out on the open plain between Kraken, Menrva and Doom Mons. The largest
    // first: the POI is on it.
    static readonly (float x, float z, float r)[] WinnipegPits =
    {
        (-120, 280, 85), (-245, 360, 50), (-10, 375, 46), (-160, 150, 42),
        (30, 220, 36), (-290, 220, 34), (-60, 450, 30), (-140, 70, 28),
    };

    // Menrva: the largest crater on Titan, an old multi-ring basin worn down by rain and filled
    // with sediment. A rim broken into arcs, a low outer ring, a ring of hills inside, and Elivagar
    // Flumina draining out through a breach in the south-west rim (the real Elivagar runs off
    // Menrva too). Mithrim's mountains back onto its north-west rim.
    static readonly (float x, float z) Menrva = (-180, 1080);
    const float MenrvaR = 400, MenrvaFloor = 78, MenrvaBreachDeg = 235;

    static readonly (float x, float z) HuygensAt = (380, -20);

    // River channels draining the mountains and plateau into the basins
    static readonly Channel[] Channels =
    {
        // Vid Flumina: steep gorges from the Mithrim Montes down to the Kraken delta
        // (Like the real Vid Flumina, the lower gorges are drowned: Kraken's methane fills them.)
        new(30, 26, new[] { (-1380f, 1060f), (-1230f, 760f), (-1090f, 470f), (-960f, 260f),
            (-820f, 160f) }, Liquid: 3, Sea: KrakenSea),
        new(18, 18, new[] { (-720f, 1240f), (-800f, 980f), (-900f, 700f), (-1090f, 470f) },
            Liquid: 2, Into: 0),
        new(20, 18, new[] { (-2040f, 700f), (-1700f, 620f), (-1450f, 430f), (-1200f, 300f),
            (-960f, 260f) }, Liquid: 2, Into: 0),
        // Elivagar Flumina: a braided river rising just outside Menrva's rim breach, feeding the
        // same delta (dry, like the real one)
        new(3.5f, 9, new[] { (-467f, 670f), (-520f, 520f), (-650f, 330f), (-760f, 210f),
            (-820f, 160f) }, 4),
        // Down from Xanadu into Ligeia
        new(12, 18, new[] { (1780f, 560f), (1600f, 690f), (1460f, 800f), (1340f, 900f) }, Liquid: 2,
            Sea: LigeiaSea),
    };
    static readonly (float x, float z) VidConfluence = (-1090, 470);

    /// Named regions: each the ground of its landform (LandformRegion); plain ground no landform
    /// claims goes to the nearest of these seeds, distance divided by Scale (so the plains regions
    /// have the big scales). Outlands lie outside the playable area.
    sealed record NamedRegion(string Name, string Key, int R, int G, int B, float X,
        float Z, float Scale);

    /// Names are real Titan features (IAU), placed where the map has something like them, not to
    /// scale.
    static readonly NamedRegion[] NamedRegions =
    {
        // Each one a landform that fills it.
        // north-west: mountains and rivers
        new("Mithrim Montes", "MithrimMontes", 150, 80, 60, -1300, 1100, 1.0f),
        new("Vid Flumina", "VidFlumina", 70, 180, 160, -1200, 450, 0.5f),
        // north: crater, volcano, sea
        new("Menrva Crater", "MenrvaCrater", 200, 140, 60, -180, 1080, 0.8f),
        new("Ganesa Macula", "GanesaMacula", 90, 60, 140, 350, 1560, 0.5f),
        new("Sotra Patera", "SotraPatera", 220, 60, 60, 600, 420, 0.6f),
        new("Ligeia Basin", "LigeiaBasin", 40, 170, 220, 1080, 1100, 0.5f),
        // east: highlands and craters
        new("Xanadu Highlands", "XanaduHighlands", 170, 200, 90, 1650, 300, 1.0f),
        new("Selk Crater", "SelkCrater", 230, 200, 60, 1250, -450, 0.6f),
        // centre and west
        new("Adiri Plains", "AdiriPlains", 190, 170, 140, 0, 100, 1.6f),
        new("Kraken Basin", "KrakenBasin", 60, 110, 200, -750, -350, 0.5f),
        // south: labyrinth and dune sea
        new("Sikun Labyrinthus", "SikunLabyrinthus", 180, 60, 140, -1350, -1350, 0.9f),
        new("Belet Dune Sea", "BeletDuneSea", 120, 70, 30, 600, -1400, 0.9f),
    };

    static readonly NamedRegion[] Outlands =
    {
        new("Northern Outlands", "NorthOutlands", 80, 80, 80, 0, 1, 1),
        new("Eastern Outlands", "EastOutlands", 100, 100, 100, 1, 0, 1),
        new("Southern Outlands", "SouthOutlands", 120, 120, 120, 0, -1, 1),
        new("Western Outlands", "WestOutlands", 140, 140, 140, -1, 0, 1),
    };

    /// Deep mining profiles: same ids and colours as the world XML.
    static readonly (string Id, int R, int G, int B)[] DeepMining =
    {
        ("Iron", 255, 129, 0),
        ("Silicon", 255, 8, 0),
        ("IronCopperSilicon", 0, 255, 180),
        ("Coal", 255, 0, 239),
        ("Nickel", 184, 0, 255),
        ("Lead", 0, 237, 255),
        ("Silver", 0, 153, 255),
        ("Gold", 0, 66, 255),
        ("Cobalt", 119, 255, 0),
        ("GoldSilver", 255, 255, 0),
        ("SilverLeadNickel", 255, 194, 0),
        // Titan only (TitanVTDeepMinableProfileCoalIron): coal and iron together
        ("CoalIron", 150, 75, 40),
    };

    /// What each deep mining profile yields. Touching patches should not share any of it (iron next
    /// to iron-copper-silicon next to coal-iron reads as the same ore three times).
    static readonly Dictionary<string, string[]> OreElements = new()
    {
        ["Iron"] = new[] { "Fe" }, ["Silicon"] = new[] { "Si" },
            ["IronCopperSilicon"] = new[] { "Fe", "Cu", "Si" },
        ["Coal"] = new[] { "C" }, ["Nickel"] = new[] { "Ni" }, ["Lead"] = new[] { "Pb" },
            ["Silver"] = new[] { "Ag" },
        ["Gold"] = new[] { "Au" }, ["Cobalt"] = new[] { "Co" },
            ["GoldSilver"] = new[] { "Au", "Ag" },
        ["SilverLeadNickel"] = new[] { "Ag", "Pb", "Ni" }, ["CoalIron"] = new[] { "C", "Fe" },
    };

    static bool SharesElement(int a, int b) =>
        // The seas' pure coal is the thickest part of their coal-iron bed: it may lie inside it.
        !(DeepMining[a].Id is "Coal" or "CoalIron" && DeepMining[b].Id is "Coal" or "CoalIron")
        && OreElements[DeepMining[a].Id].Intersect(OreElements[DeepMining[b].Id]).Any();

    /// Deep mining is laid out the way the game's own worlds do it (compare the Moon's): a
    /// patchwork in which every ore turns up in several places, with landforms stamping their own
    /// shapes over it. Each named region is cut into patches that stay inside it; every patch gets
    /// one of the ores that fit its region's ground, never the ore of a patch it touches (so each
    /// named border is an ore border too), picked so the whole map keeps OreShare. Regions in
    /// BedOres also keep their bed ore over at least OwnOreShare of their ground.
    static readonly Dictionary<string, string[]> RegionOres = new()
    {
        // Fold mountains: metal veins
        ["MithrimMontes"] = new[] { "Nickel", "Iron", "Silver", "Gold", "SilverLeadNickel",
            "IronCopperSilicon" },
        // River country: gravels on the banks (the placers in the gorges themselves are OreShapes)
        ["VidFlumina"] = new[] { "Iron", "Silicon", "Silver", "IronCopperSilicon" },
        // Impact basin: metal from the impactor and the deep crust it dug up
        ["MenrvaCrater"] = new[] { "Cobalt", "IronCopperSilicon", "Nickel", "Iron", "Silicon" },
        // Cryovolcanic dome and the volcano (most of Sotra Patera is the Doom Mons corner):
        // sulphides, flow nickel, evaporite pans
        ["GanesaMacula"] = new[] { "Cobalt", "Lead", "Nickel" },
        ["SotraPatera"] = new[] { "Cobalt", "Nickel", "Lead", "Iron" },
        // Seas: organics settled out and pressed into coal, mixed with the iron dust the rivers and
        // meteors brought in (pure coal only in the deeps, see OreShapes); evaporites along the
        // shores.
        ["LigeiaBasin"] = new[] { "CoalIron", "Lead", "Silicon" },
        ["KrakenBasin"] = new[] { "CoalIron", "Lead", "Silicon" },
        // Old battered crust
        ["XanaduHighlands"] = new[] { "IronCopperSilicon", "Gold", "Iron", "Silver", "Lead",
            "Nickel", "Cobalt" },
        // Impact melt and the vein metals of the uplifted floor
        ["SelkCrater"] = new[] { "Iron", "IronCopperSilicon", "SilverLeadNickel", "Gold", "Lead" },
        // Plains: silicate sediment over the bedrock's metal
        ["AdiriPlains"] = new[] { "Silicon", "Iron", "IronCopperSilicon", "Nickel", "Cobalt" },
        // Karst: vein minerals left behind as the plateau dissolved
        ["SikunLabyrinthus"] = new[] { "SilverLeadNickel", "Gold", "Lead", "Silicon", "Iron" },
        // Dunes: Titan's sand is grains of frozen hydrocarbons over an iron-stained floor, with
        // heavy grains (gold, silver) left behind where the wind winnows the interdunes
        ["BeletDuneSea"] = new[] { "CoalIron", "Silicon", "Iron", "GoldSilver", "Nickel",
            "Lead", "Silver" },
    };

    /// Share of the playable area each deep mining profile gets, in percent (balanced against
    /// Europa's: surface coal is already plentiful, 4x Europa, so pure deep coal is only the seas'
    /// deeps).
    static readonly Dictionary<string, float> OreShare = new()
    {
        ["Iron"] = 15.0f, ["Silicon"] = 10.3f, ["IronCopperSilicon"] = 8.6f, ["Coal"] = 1.7f,
        ["Nickel"] = 10.0f, ["Lead"] = 12.4f, ["Silver"] = 10.1f, ["Gold"] = 5.6f,
        ["Cobalt"] = 8.4f, ["GoldSilver"] = 7.5f, ["SilverLeadNickel"] = 4.0f, ["CoalIron"] = 6.4f,
    };

    /// The About tip promises coal and iron together on the sea beds and the dune fields: these
    /// regions always have that much of it.
    static readonly Dictionary<string, string> BedOres = new()
    {
        ["KrakenBasin"] = "CoalIron", ["LigeiaBasin"] = "CoalIron", ["BeletDuneSea"] = "CoalIron",
    };

    /// Least part of a BedOres region its bed ore covers.
    const float OwnOreShare = 0.15f;

    /// How far (percentage points) an ore's share may end up from OreShare.
    const float OreShareTolerance = 1.0f;

    /// Ordinary patches are about this many region-map pixels (8 x 8 m) each: roughly 0.35 km2.
    const float PatchPixels = 5500;

    /// Bits of a patch smaller than this (region-map pixels) go to the patch round them.
    const int MinPatchPiece = 120;

    /// Landmarks where three patches meet, cut out of the landmark's own region: ore by bearing (0
    /// = east, 90 = north).
    sealed record OreCorner(string Poi, string Region, float Radius,
        (float Deg, string Ore)[] Patches);

    static readonly OreCorner[] OreCorners =
    {
        // Doom Mons: sulphides on the north and north-east flank round the Sotra pit (the widest
        // sector, so most of the volcano is volcanic ore), nickel down the Mohini flows, evaporite
        // pans toward Huygens
        new("DoomMons", "SotraPatera", 260,
            new[] { (50f, "Cobalt"), (-95f, "Nickel"), (205f, "Lead") }),
        // Roof of Titan: silver along the northern crest, gold in the western fold belt, nickel
        // down toward Vid (whose gorges carry the gold and silver placers)
        new("RoofOfTitan", "MithrimMontes", 280,
            new[] { (90f, "Silver"), (200f, "Gold"), (-40f, "Nickel") }),
    };

    /// A landform's own deposit, drawn over the patches: a disc of radius R, or with Line a strip R
    /// wide each side. It stays inside the named region most of it lies in. (The unnamed craters
    /// get none: lone dots read as noise.)
    sealed record OreShape(string Ore, float X, float Z, float R, (float x, float z)[] Line = null);

    static readonly OreShape[] OreShapes = BuildOreShapes();

    static OreShape[] BuildOreShapes()
    {
        var list = new List<OreShape>
        {
            // Placers along the river courses (the Vid's upper gorge would bury the Roof of Titan
            // corner)
            new("GoldSilver", 0, 0, 55, Channels[0].Points[1..]),
            new("GoldSilver", 0, 0, 50, Channels[1].Points),
            new("GoldSilver", 0, 0, 50, Channels[2].Points),
            new("Gold", 0, 0, 85, Channels[3].Points),
            new("Silver", 0, 0, 60, Channels[4].Points),
            // Impact melt on the floor of Selk, meteoritic metal in Soi, a rich pocket under young
            // Ksa
            new("Nickel", Selk.Cx, Selk.Cz, Selk.R * 0.8f),
            new("Nickel", Soi.Cx, Soi.Cz, Soi.R * 1.4f),
            new("GoldSilver", Ksa.Cx, Ksa.Cz, Ksa.R * 1.35f),
            // Islands and pits
            // Mayda: old crust standing out of the sea, its vein nickel bared by the waves
            new("Nickel", Mayda.Cx, Mayda.Cz, 200),
            // The seas' deeps: the thickest organic sediment, pure coal
            new("Coal", KrakenS.Cx, KrakenS.Cz, 230),
            new("Coal", LigeiaDeepAt.x, LigeiaDeepAt.z, 170),
            // Evaporite crusts round the mounds the nitrogen fizzed up (the islets' field, not the
            // whole sea)
            new("Lead", MagicIslands.x, MagicIslands.z, 230),
        };
        list.AddRange(WinnipegPits.Select(p => new OreShape("Silver", p.x, p.z, p.r * 1.5f)));
        return list.ToArray();
    }
}
