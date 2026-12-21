using System.Text;
using static TerrainGen.Noise;

namespace TerrainGen;

/// Builds the TitanVT world: terrain chunks, macro textures, minimap and region maps.
///
/// Coordinates: world x / z in metres, -2048..2048, north = +z. Column (x, z) of the height array is
/// world (x - 2048, z - 2048). All images are written north-up (top row = +z), which is how the game
/// samples them (RegionManager.TryGetRegionAtWorldPosition, terrain macro UVs).
public static partial class Generator
{
    const int N = Voxel.WorldSize;
    const int Half = N / 2;
    const int RegionTexSize = 512;

    // ------------------------------------------------------------------ layout
    //
    // Every landform is a scaled-down stand-in for a real Titan feature of the same name: the map is
    // 4 km across, the real ones are tens to hundreds of km, so shapes follow the real ones but not sizes.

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

    /// Simple impact crater; Ejecta > 0 adds a lobed, rayed ejecta blanket.
    sealed record Crater(string Key, float Cx, float Cz, float R, float Rim, float Depth, float Peak, float Ejecta = 0);

    /// River course. Braids > 0: that many shallow interlacing threads in a broad valley instead of one gorge.
    /// Liquid: depth of liquid methane running in the bed (0 = dry). A wet channel flows into a sea whose level is
    /// Sea, or, with Into >= 0, joins the river of channel Into at its last point.
    sealed record Channel(float Depth, float HalfWidth, (float x, float z)[] Points, int Braids = 0, float Liquid = 0,
        int Into = -1, float Sea = 0);

    /// One carved course, meandered: what RasterizeChannels stamps and what the rivers follow.
    sealed record Course(List<(float x, float z)> Pts, float Depth, float HalfWidth, float Wall, float Liquid,
        int Channel = -1, int Into = -1, float Sea = 0);

    /// A river along a course: flat liquid at Level from point Head down to the mouth (the points above stay dry).
    sealed record River(Course Course, int Head, float Level);

    // Sea levels: each sea sits a few metres over its old floor, so the palaeo-shoreline terraces stay dry above it.
    const float KrakenSea = KrakenFloor + 4, LigeiaSea = LigeiaFloor + 5;

    /// Tongue of cryovolcanic slush: starts at (X, Z), runs Length along AngleDeg (0 = east, 90 = north)
    /// and drapes whatever it runs over, with a steep lobed front and curved pressure ridges.
    sealed record Flow(float X, float Z, float AngleDeg, float Length, float HalfWidth, float Thickness, int Id);

    // Kraken Mare: two basins joined by a narrow strait (Seldon Fretum, the "Throat of Kraken"),
    // with Mayda Insula in the northern one and the deepest floor in the southern one.
    static readonly Blob KrakenN = new(-1090, -165, 480, 390, 40, 0.16f, 1);
    static readonly Blob KrakenS = new(-400, -600, 540, 310, 20, 0.16f, 5);
    static readonly (float x, float z) StraitA = (-860, -250), StraitB = (-590, -470);
    const float StraitHalfWidth = 55;
    // Mayda Insula, after Cassini's radar view of it: a broad block of dissected upland, long east-west, filling
    // most of the north basin so that only narrow channels part it from the mainland on the west, north and east,
    // with the open sea to the south. Summit plateau to the north-west behind sea cliffs, a terraced bench to the
    // south whose valleys are drowned into inlets. Its outline is a rounded block, not an ellipse (MaydaMetric).
    static readonly Blob Mayda = new(-1095, -155, 300, 195, 10, 0.12f, 6);
    /// Where along Mayda's north coast (u in MaydaUV) the cliffs stand.
    const float MaydaCliffsU = -0.05f;
    static readonly Blob MaydaSummit = new(-1230, -125, 130, 72, 10, 0.3f, 8);
    static readonly (float x, float z) Delta = (-820, 160);
    const float KrakenFloor = 46;
    // Elivagar delta: a bird's-foot delta grown from the apex west-south-west along the channel between Mayda and
    // the mainland, which it fills with a low plain cut by distributaries (GrowDelta), as in the radar images.
    static readonly float DeltaAxis = MathF.Atan2(-0.3f, -1f);
    static readonly List<((float x, float z) a, (float x, float z) b, float hw, float t)> DeltaBranches = GrowDelta();

    // Ligeia Mare, with the "Magic Islands" fizz mounds scattered over the whole of its floor
    static readonly Blob Ligeia = new(1080, 1100, 540, 380, -20, 0.18f, 2);

    /// How a Magic Island was built. Tableland: a mound that set hard, flat-topped with terraced flanks and gas
    /// pockmarks. VentRing: a mound that collapsed round its vent, a rim round a lagoon breached to the sea.
    /// Hummocks: a low mound broken into knobs, some just awash.
    enum IsletKind { Tableland, VentRing, Hummocks }

    /// A Magic Island: centre (U, V) in Ligeia's own frame (1 on its unwarped shore), R its half width in metres
    /// across, Stretch how much longer it is than wide along RotDeg (0 = east), H its height over the old floor.
    sealed record Islet(float U, float V, float R, float H, float Stretch, float RotDeg, IsletKind Kind);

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
    /// Where the Ligeia methane is filled from, and its deepest floor: west of the islands, open water.
    static readonly (float x, float z) LigeiaDeepAt = (880, 1180);
    const float LigeiaFloor = 64;
    /// How much deeper Ligeia Deep goes than the rest of the sea bottom (Kraken Deep stays the deepest).
    const float LigeiaTroughDepth = 12;

    // Dune sea
    static readonly Blob Belet = new(420, -1260, 1450, 540, -6, 0.10f, 4);
    static readonly (float x, float z) MegaDune = (650, -1290);

    // Mountain chain axis; a pass crosses it at MithrimPassT
    static readonly (float x, float z) MithrimA = (-1750, 500), MithrimB = (-300, 1600);
    const float MithrimPassT = 0.72f, RoofT = 0.38f;

    // Sotra complex: Doom Mons cone, the Sotra Patera collapse pit on its flank, Erebor Mons beside it
    static readonly (float x, float z) DoomMons = (560, 420), Erebor = (360, 720);
    const float DoomR = 440, DoomHeight = 180, EreborR = 230, EreborHeight = 80;
    /// Doom Mons' summit caldera: radius and how far its floor lies under the rim.
    const float DoomCalderaR = 70, DoomCalderaDepth = 30;
    /// Cryolava flow lobes down Doom Mons' flanks: direction (degrees, from east toward north), where they start
    /// and end (fractions of DoomR), half-width and thickness (m). None on the north-east, where Sotra Patera is.
    static readonly (float Deg, float From, float To, float HalfWidth, float Thick)[] DoomLobes =
    {
        (95, 0.14f, 0.78f, 38, 7), (128, 0.16f, 0.62f, 30, 6), (160, 0.13f, 0.9f, 44, 8), (192, 0.18f, 0.55f, 26, 5),
        (218, 0.14f, 0.82f, 40, 7), (248, 0.2f, 0.6f, 30, 6), (275, 0.13f, 0.88f, 46, 8), (305, 0.17f, 0.7f, 34, 6),
        (335, 0.15f, 0.58f, 28, 5), (-8, 0.22f, 0.75f, 32, 6),
    };
    /// Parasitic cones on Doom Mons' flanks: direction (degrees), distance (fraction of DoomR), radius, height.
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

    // Selk: complex crater with terraced walls, a melt-sheet floor, central peaks and a river breach in the rim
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

    // Winnipeg Lacus: a field of steep raised-rim pits (explosion craters, not impacts), each holding a lake, out on
    // the open plain between Kraken, Menrva and Doom Mons. The largest first: the POI is on it.
    static readonly (float x, float z, float r)[] WinnipegPits =
    {
        (-120, 280, 85), (-245, 360, 50), (-10, 375, 46), (-160, 150, 42),
        (30, 220, 36), (-290, 220, 34), (-60, 450, 30), (-140, 70, 28),
    };

    // Menrva: the largest crater on Titan, an old multi-ring basin worn down by rain and filled with sediment.
    // A rim broken into arcs, a low outer ring, a ring of hills inside, and Elivagar Flumina draining out through
    // a breach in the south-west rim (the real Elivagar runs off Menrva too). Mithrim's mountains back onto its
    // north-west rim.
    static readonly (float x, float z) Menrva = (-180, 1080);
    const float MenrvaR = 400, MenrvaFloor = 78, MenrvaBreachDeg = 235;

    static readonly (float x, float z) HuygensAt = (380, -20);

    // River channels draining the mountains and plateau into the basins
    static readonly Channel[] Channels =
    {
        // Vid Flumina: steep gorges from the Mithrim Montes down to the Kraken delta
        // (Like the real Vid Flumina, the lower gorges are drowned: Kraken's methane fills them.)
        new(30, 26, new[] { (-1380f, 1060f), (-1230f, 760f), (-1090f, 470f), (-960f, 260f), (-820f, 160f) }, Liquid: 3, Sea: KrakenSea),
        new(18, 18, new[] { (-720f, 1240f), (-800f, 980f), (-900f, 700f), (-1090f, 470f) }, Liquid: 2, Into: 0),
        new(20, 18, new[] { (-2040f, 700f), (-1700f, 620f), (-1450f, 430f), (-1200f, 300f), (-960f, 260f) }, Liquid: 2, Into: 0),
        // Elivagar Flumina: a braided river rising just outside Menrva's rim breach, feeding the same delta (dry, like the real one)
        new(3.5f, 9, new[] { (-467f, 670f), (-520f, 520f), (-650f, 330f), (-760f, 210f), (-820f, 160f) }, 4),
        // Down from Xanadu into Ligeia
        new(12, 18, new[] { (1780f, 560f), (1600f, 690f), (1460f, 800f), (1340f, 900f) }, Liquid: 2, Sea: LigeiaSea),
    };
    static readonly (float x, float z) VidConfluence = (-1090, 470);

    /// Named regions: each the ground of its landform (LandformRegion); plain ground no landform claims goes to the
    /// nearest of these seeds, distance divided by Scale (so the plains regions have the big scales). Outlands lie
    /// outside the playable area.
    sealed record NamedRegion(string Name, string Key, int R, int G, int B, float X, float Z, float Scale);

    /// Names are real Titan features (IAU), placed where the map has something like them, not to scale.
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

    /// What each deep mining profile yields. Touching patches should not share any of it (iron next to
    /// iron-copper-silicon next to coal-iron reads as the same ore three times).
    static readonly Dictionary<string, string[]> OreElements = new()
    {
        ["Iron"] = new[] { "Fe" }, ["Silicon"] = new[] { "Si" }, ["IronCopperSilicon"] = new[] { "Fe", "Cu", "Si" },
        ["Coal"] = new[] { "C" }, ["Nickel"] = new[] { "Ni" }, ["Lead"] = new[] { "Pb" }, ["Silver"] = new[] { "Ag" },
        ["Gold"] = new[] { "Au" }, ["Cobalt"] = new[] { "Co" }, ["GoldSilver"] = new[] { "Au", "Ag" },
        ["SilverLeadNickel"] = new[] { "Ag", "Pb", "Ni" }, ["CoalIron"] = new[] { "C", "Fe" },
    };

    static bool SharesElement(int a, int b) =>
        // The seas' pure coal is the thickest part of their coal-iron bed: it may lie inside it.
        !(DeepMining[a].Id is "Coal" or "CoalIron" && DeepMining[b].Id is "Coal" or "CoalIron")
        && OreElements[DeepMining[a].Id].Intersect(OreElements[DeepMining[b].Id]).Any();

    /// Deep mining is laid out the way the game's own worlds do it (compare the Moon's): a patchwork in which every
    /// ore turns up in several places, with landforms stamping their own shapes over it. Each named region is cut into
    /// patches that stay inside it; every patch gets one of the ores that fit its region's ground, never the ore of a
    /// patch it touches (so each named border is an ore border too), picked so the whole map keeps OreShare.
    /// Regions in BedOres also keep their bed ore over at least OwnOreShare of their ground.
    static readonly Dictionary<string, string[]> RegionOres = new()
    {
        // Fold mountains: metal veins
        ["MithrimMontes"] = new[] { "Nickel", "Iron", "Silver", "Gold", "SilverLeadNickel", "IronCopperSilicon" },
        // River country: gravels on the banks (the placers in the gorges themselves are OreShapes)
        ["VidFlumina"] = new[] { "Iron", "Silicon", "Silver", "IronCopperSilicon" },
        // Impact basin: metal from the impactor and the deep crust it dug up
        ["MenrvaCrater"] = new[] { "Cobalt", "IronCopperSilicon", "Nickel", "Iron", "Silicon" },
        // Cryovolcanic dome and the volcano (most of Sotra Patera is the Doom Mons corner): sulphides, flow nickel,
        // evaporite pans
        ["GanesaMacula"] = new[] { "Cobalt", "Lead", "Nickel" },
        ["SotraPatera"] = new[] { "Cobalt", "Nickel", "Lead", "Iron" },
        // Seas: organics settled out and pressed into coal, mixed with the iron dust the rivers and meteors
        // brought in (pure coal only in the deeps, see OreShapes); evaporites along the shores.
        ["LigeiaBasin"] = new[] { "CoalIron", "Lead", "Silicon" },
        ["KrakenBasin"] = new[] { "CoalIron", "Lead", "Silicon" },
        // Old battered crust
        ["XanaduHighlands"] = new[] { "IronCopperSilicon", "Gold", "Iron", "Silver", "Lead", "Nickel", "Cobalt" },
        // Impact melt and the vein metals of the uplifted floor
        ["SelkCrater"] = new[] { "Iron", "IronCopperSilicon", "SilverLeadNickel", "Gold", "Lead" },
        // Plains: silicate sediment over the bedrock's metal
        ["AdiriPlains"] = new[] { "Silicon", "Iron", "IronCopperSilicon", "Nickel", "Cobalt" },
        // Karst: vein minerals left behind as the plateau dissolved
        ["SikunLabyrinthus"] = new[] { "SilverLeadNickel", "Gold", "Lead", "Silicon", "Iron" },
        // Dunes: Titan's sand is grains of frozen hydrocarbons over an iron-stained floor, with heavy grains
        // (gold, silver) left behind where the wind winnows the interdunes
        ["BeletDuneSea"] = new[] { "CoalIron", "Silicon", "Iron", "GoldSilver", "Nickel", "Lead", "Silver" },
    };

    /// Share of the playable area each deep mining profile gets, in percent (balanced against Europa's: surface
    /// coal is already plentiful, 4x Europa, so pure deep coal is only the seas' deeps).
    static readonly Dictionary<string, float> OreShare = new()
    {
        ["Iron"] = 15.0f, ["Silicon"] = 10.3f, ["IronCopperSilicon"] = 8.6f, ["Coal"] = 1.7f,
        ["Nickel"] = 10.0f, ["Lead"] = 12.4f, ["Silver"] = 10.1f, ["Gold"] = 5.6f,
        ["Cobalt"] = 8.4f, ["GoldSilver"] = 7.5f, ["SilverLeadNickel"] = 4.0f, ["CoalIron"] = 6.4f,
    };

    /// The About tip promises coal and iron together on the sea beds and the dune fields: these regions always
    /// have that much of it.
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

    /// Landmarks where three patches meet, cut out of the landmark's own region: ore by bearing (0 = east, 90 = north).
    sealed record OreCorner(string Poi, string Region, float Radius, (float Deg, string Ore)[] Patches);

    static readonly OreCorner[] OreCorners =
    {
        // Doom Mons: sulphides on the north and north-east flank round the Sotra pit (the widest sector, so most of
        // the volcano is volcanic ore), nickel down the Mohini flows, evaporite pans toward Huygens
        new("DoomMons", "SotraPatera", 260, new[] { (50f, "Cobalt"), (-95f, "Nickel"), (205f, "Lead") }),
        // Roof of Titan: silver along the northern crest, gold in the western fold belt, nickel down toward Vid
        // (whose gorges carry the gold and silver placers)
        new("RoofOfTitan", "MithrimMontes", 280, new[] { (90f, "Silver"), (200f, "Gold"), (-40f, "Nickel") }),
    };

    /// A landform's own deposit, drawn over the patches: a disc of radius R, or with Line a strip R wide each side.
    /// It stays inside the named region most of it lies in. (The unnamed craters get none: lone dots read as noise.)
    sealed record OreShape(string Ore, float X, float Z, float R, (float x, float z)[] Line = null);

    static readonly OreShape[] OreShapes = BuildOreShapes();

    static OreShape[] BuildOreShapes()
    {
        var list = new List<OreShape>
        {
            // Placers along the river courses (the Vid's upper gorge would bury the Roof of Titan corner)
            new("GoldSilver", 0, 0, 55, Channels[0].Points[1..]),
            new("GoldSilver", 0, 0, 50, Channels[1].Points),
            new("GoldSilver", 0, 0, 50, Channels[2].Points),
            new("Gold", 0, 0, 85, Channels[3].Points),
            new("Silver", 0, 0, 60, Channels[4].Points),
            // Impact melt on the floor of Selk, meteoritic metal in Soi, a rich pocket under young Ksa
            new("Nickel", Selk.Cx, Selk.Cz, Selk.R * 0.8f),
            new("Nickel", Soi.Cx, Soi.Cz, Soi.R * 1.4f),
            new("GoldSilver", Ksa.Cx, Ksa.Cz, Ksa.R * 1.35f),
            // Islands and pits
            // Mayda: old crust standing out of the sea, its vein nickel bared by the waves
            new("Nickel", Mayda.Cx, Mayda.Cz, 200),
            // The seas' deeps: the thickest organic sediment, pure coal
            new("Coal", KrakenS.Cx, KrakenS.Cz, 230),
            new("Coal", LigeiaDeepAt.x, LigeiaDeepAt.z, 170),
            // Evaporite crusts round the mounds the nitrogen fizzed up (the islets' field, not the whole sea)
            new("Lead", MagicIslands.x, MagicIslands.z, 230),
        };
        list.AddRange(WinnipegPits.Select(p => new OreShape("Silver", p.x, p.z, p.r * 1.5f)));
        return list.ToArray();
    }

    // ------------------------------------------------------------------ entry

    /// Everything is shaped and classed in the heights the constants here use; only what the game reads (the
    /// chunks, the sea file, the importer export) is lifted by this. The game seeds ore in 32 m vein clusters from
    /// 96 m below the player, and the clusters under y = 0 take the key of the real one at y 0-31 (the key is
    /// clamped into the world), so that layer never gets ore. Lifted, the deepest sea floor stands well into
    /// the 32-63 m cluster.
    public const float WorldLift = 30;

    /// Lowest ground the game may see: a whole cluster above the dead 0-31 m layer's top, so the floor's
    /// cluster holds enough ground for the usual number of veins.
    const float MinShippedGround = 40;

    static float[,] Lift(float[,] a)
    {
        var b = new float[a.GetLength(0), a.GetLength(1)];
        Parallel.For(0, a.GetLength(0), x =>
        {
            for (int z = 0; z < a.GetLength(1); z++) b[x, z] = a[x, z] + WorldLift; // NaN (dry) stays NaN
        });
        return b;
    }

    /// Generates into a staging folder and only replaces the world's files (and the previews) once every step and
    /// check has passed, so a failed run leaves the world as it was instead of half new and half old.
    public static void Run(string worldDir, int seed)
    {
        string preview = Path.Combine(worldDir, "..", "..", "..", "Tools", "TerrainGen", "preview");
        string staging = Directory.CreateTempSubdirectory("TerrainGen-").FullName;
        try
        {
            Generate(worldDir, staging, seed);
            Log("publishing");
            Publish(staging, worldDir, preview);
        }
        finally
        {
            Directory.Delete(staging, true);
        }
    }

    /// Moves everything generated into place: the staged preview folder into the previews, the rest into the world.
    /// All files are first copied next to their targets, then renamed over them, which keeps the window in which a
    /// failure could mix old and new files short. Terrain chunks the new run did not write are removed.
    static void Publish(string staging, string worldDir, string preview)
    {
        string stagedPreview = Path.Combine(staging, "preview");
        var moves = Directory.GetFiles(staging, "*", SearchOption.AllDirectories).Select(src =>
        {
            string rel = Path.GetRelativePath(stagedPreview, src);
            bool isPreview = !rel.StartsWith("..") && !Path.IsPathRooted(rel);
            string dst = isPreview ? Path.Combine(preview, rel) : Path.Combine(worldDir, Path.GetRelativePath(staging, src));
            return (src, dst, tmp: dst + ".new");
        }).ToList();

        try
        {
            foreach (var (src, _, tmp) in moves)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(tmp)!);
                File.Copy(src, tmp, true);
            }
        }
        catch
        {
            foreach (var (_, _, tmp) in moves) File.Delete(tmp);
            throw;
        }

        string terrain = Path.Combine(worldDir, "Terrain");
        var fresh = moves.Select(m => Path.GetFullPath(m.dst)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(terrain))
            foreach (var f in Directory.GetFiles(terrain, "Terrain*.dat"))
                if (!fresh.Contains(Path.GetFullPath(f))) File.Delete(f);
        foreach (var (_, dst, tmp) in moves) File.Move(tmp, dst, true);
        Log($"published {moves.Count} files");
    }

    static void Generate(string worldDir, string staging, int seed)
    {
        var noise = new Noise(seed);
        // Inputs are read from the world; everything generated goes to the staging folder.
        string worldTextures = Path.Combine(worldDir, "Textures");
        string textures = Path.Combine(staging, "Textures");
        string terrain = Path.Combine(staging, "Terrain");
        string preview = Path.Combine(staging, "preview");
        Directory.CreateDirectory(textures);
        Directory.CreateDirectory(preview);

        Log("carving channels");
        // Rivers run down through the old shorelines and end where their course reaches the flat sea floor.
        var courses = Courses(noise).Select(c => c with { Pts = c.Pts.TakeWhile(p => BasinAt(noise, p.x, p.z) < 0.97f).ToList() }).ToList();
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

        Log("rivers");
        var rivers = GradeBeds(raw, courses);

        // Nothing steeper than 55 degrees: cliff tops are cut back to talus slopes (floors are never raised).
        // Sotra Patera may stand at 62, so its funnel does not eat into Doom Mons.
        float tan55 = MathF.Tan(55 * MathF.PI / 180f);
        var sotra = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
                sotra[x, z] = Smoothstep(SotraPit.A * 2.2f, SotraPit.A * 1.7f, Dist(x - Half, z - Half, SotraPit.Cx, SotraPit.Cz));
        });
        Log("slope limit");
        LimitSlope(raw, tan55, Slopes(sotra, MathF.Tan(62 * MathF.PI / 180f)));
        // The limit leaves steep walls as smooth planes: cut rock into them, then limit again, letting the faces
        // stand steeper (Vid gorges and Menrva's walls 70 degrees, Sotra Patera and Doom's caldera 75) so their beds keep risers.
        Log("rock faces");
        var vid = new float[N, N];
        foreach (var c in courses.Where(c => c.Channel is >= 0 and <= 2)) Stamp(vid, c.Pts, 1, 130, 0.6f);
        // Menrva's inner walls and the Sikun valleys take the same faces.
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                float r = Dist(x - Half, z - Half, Menrva.x, Menrva.z) / MenrvaR;
                vid[x, z] = MathF.Max(vid[x, z], Smoothstep(0.62f, 0.72f, r) * Smoothstep(1.25f, 1.12f, r));
                vid[x, z] = MathF.Max(vid[x, z], Smoothstep(0.05f, 0.3f, SikunMaskAt(noise, x - Half, z - Half)));
            }
        });
        var vidFaces = RockFaces(noise, raw, vid, 4.5f, 2f);
        var pits = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
                pits[x, z] = MathF.Max(Smoothstep(SotraPit.A * 2.4f, SotraPit.A * 1.9f, Dist(x - Half, z - Half, SotraPit.Cx, SotraPit.Cz)),
                    Smoothstep(DoomCalderaR * 1.6f, DoomCalderaR * 1.3f, Dist(x - Half, z - Half, DoomMons.x, DoomMons.z)));
        });
        var pitFaces = RockFaces(noise, raw, pits, 7f, 3f);
        var limits = Slopes(vidFaces, MathF.Tan(70 * MathF.PI / 180f));
        var pitLimits = Slopes(pitFaces, MathF.Tan(75 * MathF.PI / 180f));
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++) limits[x, z] = MathF.Max(MathF.Max(limits[x, z], pitLimits[x, z]), Lerp(0, MathF.Tan(62 * MathF.PI / 180f), sotra[x, z]));
        });
        LimitSlope(raw, tan55, limits);

        Log("spawn pads");
        var sites = ResolveSpawnSites(raw);
        foreach (var s in sites) Pad(raw, s.X, s.Z, s.Pad);

        // The game's importer blurs with radius 1; do the same so the result matches an in-game import.
        var height = Blur(raw);
        Stats(height);

        // Liquid methane (the mod's own sea, see SeaLevel.cs). Each sea stops at its lowest sill; spawn pads always stay dry.
        Log("methane");
        var pads = sites.Select(s => (s.X, s.Z)).ToArray();
        (float x, float z)[] Dry(params (float x, float z)[] extra) => extra.Concat(pads).ToArray();
        var water = Water.Fill(height, new[]
        {
            // Kraken Mare: both basins and the Throat between them, around Mayda Insula, a few metres over the
            // old floor so the palaeo-shoreline terraces stay dry above it. It may run up the delta's channels.
            new Water.Body("Kraken Mare", KrakenS.Cx, KrakenS.Cz, Dry(), MaxLevel: (int)KrakenSea),
            // Ligeia Mare, Titan's second sea: the same few metres over the old floor, the Magic Islands standing out of it.
            new Water.Body("Ligeia Mare", LigeiaDeepAt.x, LigeiaDeepAt.z, Dry(MagicIslands), MaxLevel: (int)LigeiaSea),
        }
        // Winnipeg Lacus: the raised-rim pits hold small deep lakes, each filled to just under its lowest rim.
        // (MaxRadius allows 16 m past the rim crest for the shore.)
        .Concat(WinnipegPits.Select((p, i) => new Water.Body($"Winnipeg pit {i}", p.x, p.z, pads, MaxRadius: p.r + 16, MinDepth: 2))),
        // Rivers: Vid Flumina into Kraken, the Xanadu river into Ligeia.
        RiverPoints(rivers), pads, Log);

        Log("surface types");
        var types = SurfaceTypes(noise, height, sand, water);

        Log("terrain chunks");
        var shipped = Lift(height);
        float lowest = float.MaxValue;
        foreach (float v in shipped) lowest = MathF.Min(lowest, v);
        Log($"shipped ground from {lowest:F1} m");
        if (lowest < MinShippedGround) throw new InvalidOperationException($"shipped ground dips to {lowest:F1} m, under {MinShippedGround} m: no ore there");
        Voxel.Encode(shipped, types, terrain);

        Log("textures");
        Png.Write(Path.Combine(textures, "titan_minimap.png"), Minimap(height));
        var colormap = Colormap(noise, height, sand);
        Png.Write(Path.Combine(textures, "titan_colormap.png"), colormap);
        Png.Write(Path.Combine(textures, "titan_normal.png"), NormalMap(height));

        Log("regions");
        var mission = Png.Read(Path.Combine(worldTextures, "4KMissionArea.png"));
        var named = NamedRegionMap(noise, mission);
        Png.Write(Path.Combine(textures, "titan_named_regions.png"), named);
        var spawns = FindSpawns(height, mission, sites);
        var pois = FindPois(height, sand, mission, spawns);
        foreach (var p in pois) Log($"POI {p.Name}: {NamedRegions[NamedIndex(noise, p.X, p.Z)].Name}");
        foreach (var s in spawns) Log($"spawn {s.Name}: {NamedRegions[NamedIndex(noise, s.X, s.Z)].Name}");
        Png.Write(Path.Combine(textures, "titan_poi_regions.png"), PoiMap(pois));
        var (deep, ores) = DeepMiningMap(noise, seed, pois, mission, spawns);
        Png.Write(Path.Combine(textures, "titan_deep_mining_regions.png"), deep);
        Png.Write(Path.Combine(preview, "deep_mining.png"), DeepMiningPreview(height, deep, ores, named, mission, pois, spawns));

        Water.Save(Lift(water), shipped, Path.Combine(staging, "titan_methane_sea.bin"));
        Water.Exposed(height, water, Log);

        Log("surface deposits");
        var (deposits, depositCls) = SurfaceDepositMap(noise, height, water, courses, mission, spawns);
        Png.Write(Path.Combine(textures, "titan_surface_deposits.png"), deposits);
        Png.Write(Path.Combine(preview, "surface_deposits.png"), SurfaceDepositPreview(height, deposits, depositCls, spawns));

        // How much of each river (below its head) actually has liquid over the bed.
        foreach (var rv in rivers)
        {
            var run = rv.Course.Pts.Skip(rv.Head).ToList();
            int wet = run.Count(p => Water.SurfaceAt(water, p.x, p.z) - BedAt(height, p) > 0.3f);
            Log($"river of channel {rv.Course.Channel}: liquid over {100f * wet / run.Count:F0}% of it");
        }
        Png.Write(Path.Combine(preview, "relief_kraken_methane.png"), WaterRelief(height, water, KrakenS.Cx - 150, KrakenS.Cz + 100, 1400, 1024));
        Png.Write(Path.Combine(preview, "relief_mayda_methane.png"), WaterRelief(height, water, KrakenN.Cx, KrakenN.Cz + 50, 1100, 1024));
        Png.Write(Path.Combine(preview, "relief_kraken_throat.png"), WaterRelief(height, water, (StraitA.x + StraitB.x) / 2, (StraitA.z + StraitB.z) / 2, 512, 1024));
        Png.Write(Path.Combine(preview, "relief_ligeia_methane.png"), WaterRelief(height, water, Ligeia.Cx, Ligeia.Cz, 1000, 1024));
        Png.Write(Path.Combine(preview, "relief_vid_methane.png"), WaterRelief(height, water, -1150, 620, 1100, 1024));
        Png.Write(Path.Combine(preview, "relief_vid_mouth_methane.png"), WaterRelief(height, water, -930, 260, 360, 1024));
        Png.Write(Path.Combine(preview, "relief_vid_gorge.png"), Relief(height, -1220, 760, 400, 400));
        Png.Write(Path.Combine(preview, "relief_doom_mons.png"), Relief(height, DoomMons.x, DoomMons.z, 900, 900));
        Png.Write(Path.Combine(preview, "relief_menrva.png"), Relief(height, Menrva.x, Menrva.z, 1100, 1100));
        Png.Write(Path.Combine(preview, "relief_sotra_patera.png"), Relief(height, SotraPit.Cx, SotraPit.Cz, 400, 400));
        Png.Write(Path.Combine(preview, "relief_sikun.png"), Relief(height, -1150, -1350, 1100, 1100));
        Png.Write(Path.Combine(preview, "relief_sikun_close.png"), Relief(height, -1400, -1300, 400, 800));
        Png.Write(Path.Combine(preview, "relief_delta_methane.png"), WaterRelief(height, water, Delta.x - 120, Delta.z - 120, 700, 1024));
        Png.Write(Path.Combine(preview, "relief_xanadu_river_methane.png"), WaterRelief(height, water, 1480, 790, 500, 1024));
        Png.Write(Path.Combine(preview, "relief_winnipeg_methane.png"), WaterRelief(height, water, WinnipegPits[0].x - 20, WinnipegPits[0].z - 10, 640, 800));

        ExportForGameImporter(Lift(raw), types, preview);
        Png.Write(Path.Combine(preview, "height.png"), Program.Preview(height));
        Png.Write(Path.Combine(preview, "colormap_mohini.png"), ColormapCrop(colormap, 900, 150, 640));
        Png.Write(Path.Combine(preview, "colormap_west_flows.png"), ColormapCrop(colormap, -1650, -100, 380));
        Png.Write(Path.Combine(preview, "colormap_belet.png"), ColormapCrop(colormap, MegaDune.x, MegaDune.z, 400));
        Png.Write(Path.Combine(preview, "overview.png"), Overview(height, water, named, pois, spawns));
        Png.Write(Path.Combine(preview, "named_regions.png"), NamedRegionPreview(height, water, named, spawns));
        // Shaded relief of each quadrant at 2 m per pixel, for checking landforms up close.
        foreach (var (name, qx, qz) in new[] { ("nw", -1024, 1024), ("ne", 1024, 1024), ("sw", -1024, -1024), ("se", 1024, -1024) })
            Png.Write(Path.Combine(preview, $"relief_{name}.png"), Relief(height, qx, qz, 2048, 1024));
        Png.Write(Path.Combine(preview, "relief_mayda.png"), Relief(height, Mayda.Cx, Mayda.Cz, 640, 640));
        Png.Write(Path.Combine(preview, "relief_mayda_cliffs.png"), Relief(height, Mayda.Cx - 40, Mayda.Cz + 190, 260, 260));
        Png.Write(Path.Combine(preview, "relief_magic_islands.png"), Relief(height, Ligeia.Cx, Ligeia.Cz, 1200, 1024));
        File.WriteAllText(Path.Combine(preview, "generated.xml"), Snippets(pois, spawns));
        File.WriteAllText(Path.Combine(preview, "teleports.md"), Teleports(pois, spawns, RegionCentres(height, water, named)));
        Log("generated into " + staging);
    }

    static void Log(string s) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}");

    // ------------------------------------------------------------------ height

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

        // Fine surface roughness: less on sea bottoms, full on their dry upper terraces and on islands.
        h += 1.1f * n.Fbm(wx / 45f, wz / 45f, 3) * (1 - 0.5f * Smoothstep(0.6f, 0.95f, basin) * (1 - land));

        // Keep peaks well under the 500 m storm ceiling.
        if (h > 270) h = 270 + (h - 270) * 0.4f;
        return h;
    }

    /// Everything except the point features; also used to level those features against their base.
    static float BaseHeight(Noise n, float wx, float wz, out float sand, out float basin) =>
        BaseHeight(n, wx, wz, out sand, out basin, out _);

    /// basin: 0..1 inside a sea's old floor, islands included (channels fade out there, rivers end there).
    /// land: 0..1 on islands standing out of a sea: upland ground, not seabed, for roughness and colour.
    static float BaseHeight(Noise n, float wx, float wz, out float sand, out float basin, out float land)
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
            float s = 2.6f * n.Fbm(wpx / 1100f + 40, wpz / 1100f - 25, 3) + 0.25f * n.Fbm(wx / 180f, wz / 180f + 9, 2);
            float k = MathF.Floor(s), f = s - k;
            h += (12 + 6 * n.Fbm(wx / 800f + 3, wz / 800f, 2)) * (k + Smoothstep(0.72f, 0.95f, f));
        }

        // Hummocky hills over most of the open ground.
        float hummock = Smoothstep(-0.55f, 0.05f, n.Fbm(wx / 1100f + 70, wz / 1100f, 3));
        if (hummock > 0) h += hummock * 32 * n.Ridged(wpx / 320f, wpz / 320f, 4);

        // Buttes: scattered steep-sided remnants of a stripped-away upper layer.
        {
            float bx = wx + 35 * n.Fbm(wx / 120f + 2, wz / 120f, 3), bz = wz + 35 * n.Fbm(wx / 120f, wz / 120f + 7, 3);
            var (b1, _, bid) = n.Worley(bx / 260f + 13, bz / 260f - 29);
            if (bid % 5 == 0)
            {
                float rad = 0.12f + 0.04f * (bid % 3);
                h += (12 + 3 * (bid % 6)) * Smoothstep(rad, rad * 0.55f, b1 * (1 + 0.3f * n.Fbm(wx / 70f, wz / 70f, 2)));
            }
        }

        // Dry valley networks: branching shallow valleys cut into the open ground.
        {
            float vx = wx + 80 * n.Fbm(wx / 500f + 1, wz / 500f, 3), vz = wz + 80 * n.Fbm(wx / 500f, wz / 500f + 2, 3);
            h -= 9 * Smoothstep(0.78f, 0.9f, n.Ridged(vx / 650f - 12, vz / 650f + 6, 4))
                   * Smoothstep(-0.4f, 0.2f, n.Perlin(wx / 1300f + 5, wz / 1300f - 5));
        }

        // Huygens floodplain: smoothed flat ground crossed by faint braided washes running west.
        float dhu = Dist(wx, wz, HuygensAt.x, HuygensAt.z);
        if (dhu < 280)
        {
            float k = Smoothstep(280, 160, dhu);
            h = Lerp(h, swell + 4, k * 0.85f);
            float qx = wx + 90 * n.Fbm(wx / 250f, wz / 250f + 4, 2), qz = wz + 50 * n.Fbm(wx / 250f + 6, wz / 250f, 2);
            h -= 1.6f * k * Smoothstep(0.78f, 0.95f, n.Ridged(qx / 320f + 9, qz / 70f + 3, 3));
        }

        // Sikun Labyrinthus: a plateau dissected by a dense, branching network of winding valleys, gullies joining
        // into tributaries and trunks that drain out to the plains. Where the plateau has worn back, lone buttes
        // stand out on the plains in front of it.
        float sw = SikunMask(n, wpx, wpz);
        if (sw > 0)
        {
            // Sample the network in warped coordinates so the valleys meander.
            float lx = wx + 22 * n.Fbm(wx / 160f + 3, wz / 160f, 3) + 6 * n.Fbm(wx / 45f + 5, wz / 45f, 2);
            float lz = wz + 22 * n.Fbm(wx / 160f, wz / 160f + 8, 3) + 6 * n.Fbm(wx / 45f, wz / 45f + 5, 2);
            float wide = Smoothstep(0.7f, 0.15f, sw);
            // Level ground under the plateau, easing back into the open ground toward its edges.
            float datum = swell + 6 + 2.5f * n.Fbm(wx / 170f + 9, wz / 170f, 3);
            float floor = Lerp(h, datum, Smoothstep(0, 0.6f, sw));
            // The plateau has worn back from the region's edge to a wandering escarpment.
            float plateau = Smoothstep(0.58f, 0.64f, sw + 0.14f * n.Fbm(wx / 220f + 1, wz / 220f - 3, 3));
            float depth = (44 + 8 * n.Fbm(wx / 500f - 4, wz / 500f, 3)) * plateau;
            // Ragged walls: spurs and alcoves tens of metres across, gullies a few metres across cut into them.
            float jag = 9 * n.Fbm(wx / 34f + 2, wz / 34f - 6, 3) + 4 * (n.Ridged(wx / 11f - 3, wz / 11f + 8, 2) - 0.45f);
            var (cut, vfloor) = SikunNet(n).At(lx, lz, wide, depth + 3, jag);
            float top = floor + depth + 3 * n.Fbm(wx / 120f, wz / 120f + 2, 3);
            // Weathered bedrock on the plateau: uneven slabs, shallow runnels and scattered rocky knobs.
            float bedrock = 2.4f * n.Fbm(wx / 38f, wz / 38f - 4, 4) + 1.8f * (n.Ridged(wx / 14f + 6, wz / 14f - 9, 3) - 0.45f);
            top += bedrock;
            var (k1, _, kid) = n.Worley(wx / 40f + 17, wz / 40f - 3);
            if (kid % 4 == 0) top += (2 + (kid >> 2) % 4) * Smoothstep(0.45f, 0.1f, k1 * (1 + 0.4f * n.Fbm(wx / 9f, wz / 9f, 2)));
            // Dissolution sinkholes on the plateau
            var (p1, _, pid) = n.Worley(wx / 75f - 9, wz / 75f + 4);
            float sink = pid % 6 == 0 ? (4 + pid % 5) * Smoothstep(0.12f + 0.03f * (pid % 5), 0.05f, p1) : 0;
            h = top - (depth + 3) * cut - sink * (1 - cut);
            // Rubble on the valley floors, and lumpy debris aprons heaped against the foot of the walls.
            float rubble = 1.8f * n.Fbm(wx / 15f - 7, wz / 15f + 1, 3) + 1.4f * (n.Ridged(wx / 6f + 4, wz / 6f - 2, 2) - 0.45f);
            float apron = (1 - vfloor) * Smoothstep(0.25f, 0.6f, cut) * MathF.Max(0, 3 + 6 * n.Fbm(wx / 19f + 11, wz / 19f, 3));
            h += Smoothstep(0.2f, 0.5f, cut) * rubble + apron;

            // Outliers: where the plateau has worn back to the plains, lone flat-topped buttes of the same rock
            // still stand at its full height, ringed by their own debris.
            float band = Smoothstep(0.03f, 0.1f, sw) * Smoothstep(0.4f, 0, plateau);
            if (band > 0)
            {
                float ox = wx + 12 * n.Fbm(wx / 60f + 8, wz / 60f, 2), oz = wz + 12 * n.Fbm(wx / 60f, wz / 60f - 8, 2);
                var (o1, _, oid) = n.Worley(ox / 120f - 23, oz / 120f + 41);
                if (oid % 5 < 3)
                {
                    float r = (0.22f + 0.05f * ((oid >> 3) % 4)) * Smoothstep(0, 0.5f, band);
                    float rim = o1 * (1 + 0.2f * n.Fbm(wx / 16f + 3, wz / 16f, 2));
                    float butte = datum + 42 + 5 * n.Fbm(wx / 300f, wz / 300f + 1, 2) - 4 * ((oid >> 5) % 3) + bedrock;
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
            h += mx * Lerp(up, stepped, 0.35f * Smoothstep(-0.1f, 0.4f, n.Perlin(wx / 600f + 8, wz / 600f)));
        }

        // Mithrim Montes: a fold belt of parallel ridges along the chain, crossed by a pass.
        {
            float vx = MithrimB.x - MithrimA.x, vz = MithrimB.z - MithrimA.z, len = MathF.Sqrt(vx * vx + vz * vz);
            float t = Math.Clamp(((wpx - MithrimA.x) * vx + (wpz - MithrimA.z) * vz) / (len * len), 0, 1);
            float across = ((wpx - MithrimA.x) * -vz + (wpz - MithrimA.z) * vx) / len;
            float dm = SegmentDist(wpx, wpz, MithrimA, MithrimB);
            float mm = 1 - Smoothstep(80, 560, dm);
            if (mm > 0)
            {
                float pass = 1 - 0.6f * MathF.Exp(-Sq((t - MithrimPassT) / 0.045f));
                // Fold crests parallel to the chain, wavy, broken into overlapping segments.
                float folds = 0.5f + 0.5f * MathF.Cos((across / (140f + 30 * n.Fbm(t * 6, 3.1f, 2)) + 0.7f * n.Fbm(t * 7, across / 500f, 3)) * MathF.Tau);
                folds *= Smoothstep(-0.25f, 0.35f, n.Perlin(t * 9 + across / 300f, 2.1f)) * (0.5f + 0.7f * n.Ridged(wx / 200f, wz / 200f, 3));
                float roof = 45 * MathF.Exp(-Sq((t - RoofT) / 0.06f)) * Smoothstep(250, 0, dm);
                h += pass * (MathF.Pow(mm, 1.3f) * (45 + 95 * n.Ridged(wx / 420f + 3, wz / 420f, 5) + 38 * folds * mm) + roof);
            }
        }

        h = ApplyMenrva(n, h, wx, wz);

        // Belet: linear dunes of hydrocarbon grains over a flat plain, crests running roughly east-west. Short
        // and criss-crossed in the west, long with wide flat interdunes in the east (Dragonfly's fields), one
        // megadune at Belet Crest. The Sikun maze stands clear of it.
        float md = DuneCover(n, wpx, wpz);
        if (md > 0)
        {
            h = Lerp(h, 74 + 3 * n.Fbm(wx / 700f, wz / 700f, 3), md * 0.85f);
            float east = Smoothstep(750, 1100, wx), west = Smoothstep(-200, -600, wx);
            float a = -6 * MathF.PI / 180f;
            float u = wx * MathF.Cos(a) + wz * MathF.Sin(a);
            float v = -wx * MathF.Sin(a) + wz * MathF.Cos(a) + 40 * n.Fbm(wx / 500f, wz / 500f, 3);
            // Three dune fields with their own spacing, blended rather than stretched so crests stay parallel.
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
                float v2 = -wx * MathF.Sin(b) + wz * MathF.Cos(b) + 30 * n.Fbm(wx / 400f + 7, wz / 400f, 3);
                float c2 = 1 - MathF.Abs(2 * (v2 / 70f - MathF.Floor(v2 / 70f)) - 1);
                h += md * west * 6 * MathF.Pow(Smoothstep(0.2f, 1f, c2), 1.8f);
            }
            sand = MathF.Max(sand, md);
        }

        // Dry seabeds: flat floors ringed by terraced palaeo-shorelines.
        h = ApplyKraken(n, h, wx, wz, wpx, wpz, ref sand, ref basin, ref land);
        h = ApplyBasin(n, Ligeia, LigeiaFloor, LigeiaSea, h, wx, wz, wpx, wpz, ref sand, ref basin, out float ligeiaDeep);
        if (ligeiaDeep > 0)
        {
            // Ligeia Deep: a scoured trough in the open water west of the islands, the one spot where Ligeia
            // gets nearly as deep as Kraken. Long and crooked, so it reads as a drowned channel, not a bowl.
            float lx = wx - LigeiaDeepAt.x + 40 * n.Fbm(wx / 120f + 7, wz / 120f - 3, 3);
            float lz = wz - LigeiaDeepAt.z + 40 * n.Fbm(wx / 120f - 9, wz / 120f + 5, 3);
            float a = 25 * MathF.PI / 180f, u = lx * MathF.Cos(a) + lz * MathF.Sin(a), v = -lx * MathF.Sin(a) + lz * MathF.Cos(a);
            float t = MathF.Sqrt(u * u / (190f * 190f) + v * v / (80f * 80f));
            float trough = LigeiaTroughDepth * Smoothstep(1f, 0.15f, t) * Smoothstep(0f, 4f, ligeiaDeep);
            h -= trough;
            ligeiaDeep += trough;
        }

        // Magic Islands: an archipelago of fizz mounds over the whole Ligeia floor (MagicIslet). Combined with
        // max() so neighbours merge into one landmass instead of meeting in a seam, and kept on the open floor
        // (basin near 1) away from the shoreline terraces.
        if (basin > 0 && Dist(wx, wz, Ligeia.Cx, Ligeia.Cz) < Ligeia.A * 1.4f)
        {
            float islets = 0;
            for (int i = 0; i < MagicIslets.Length; i++) islets = MathF.Max(islets, MagicIslet(n, MagicIslets[i], i, wx, wz));
            islets *= Smoothstep(0.75f, 1.0f, basin);
            // Standing on the old floor, not on the deeper sea bottom around them: their flanks drop further.
            h += islets + ligeiaDeep * Smoothstep(2.5f, 6f, islets);
            // Where an islet stands out of the sea (5 m over the floor) it is land, not seabed: see ApplyKraken.
            float isle = Smoothstep(3f, 7f, islets);
            sand *= 1 - isle;
            land = MathF.Max(land, isle);
        }

        // Elivagar delta: a bird's-foot delta like the river mouths on the radar images of Titan's seas: a low
        // head of land round the mouth, then fingers of land along each distributary reaching out into the sea,
        // with open water in the bays between them. The channels fork as they go (DeltaBranches) and hold liquid.
        float dd = Dist(wx, wz, Delta.x, Delta.z);
        if (dd < 380 && basin > 0)
        {
            // Measured from a slightly warped point, so banks and finger ends are ragged.
            float qx = wx + 5 * n.Perlin(wx / 22f + 3, wz / 22f), qz = wz + 5 * n.Perlin(wx / 22f - 6, wz / 22f + 4);
            float dc = float.MaxValue, t = 1; // distance to the nearest channel, in its half widths, and how far out it is
            foreach (var (a, b, bhw, bt) in DeltaBranches)
            {
                float d = SegmentDist(qx, qz, a, b) / bhw;
                if (d < dc) { dc = d; t = bt; }
            }
            float ang = MathF.Atan2(wz - Delta.z, wx - Delta.x);
            float head = Smoothstep(1.0f, 0.65f, dd / (80 * (1 + 0.25f * n.Perlin(MathF.Cos(ang) * 1.5f + 7, MathF.Sin(ang) * 1.5f + 1))));
            // Fingers only out on the old sea floor, so no channel trenches into the mainland shore.
            float finger = Smoothstep(4f, 1.8f, dc) * Smoothstep(0.4f, 0.8f, basin);
            // Kept off the island, with a strip of open liquid along its coast.
            float fan = MathF.Max(head, finger) * Smoothstep(1.0f, 1.2f, MaydaMetric(n, wx, wz));
            if (fan > 0)
            {
                // The head stands a few metres out of the sea, the fingers a metre or two, lower toward their tips;
                // levees crest each finger right beside its channel; low bars of sediment over it all.
                float bars = 0.6f * n.Fbm(wx / 50f + 2, wz / 50f - 6, 3) + 0.4f * n.Ridged(wx / 25f - 4, wz / 25f + 9, 2);
                float top = KrakenSea - 2f + MathF.Max(head * 4.5f, finger * (4.3f - 1.5f * t)) + bars
                          + 0.7f * MathF.Exp(-Sq((dc - 1.35f) / 0.5f));
                h = Lerp(h, MathF.Max(h, top), fan); // builds up only: the shore behind it keeps its height

                // The Vid gorge's last reach, kept open across the head down to the trunk, and a ragged pool where
                // it splits.
                float gorge = SegmentDist(wx, wz, (-960, 260), Delta) * (1 + 0.2f * n.Perlin(wx / 60f + 4, wz / 60f));
                float pool = dd * (1 + 0.35f * n.Perlin(MathF.Cos(ang) * 1.5f + 3, MathF.Sin(ang) * 1.5f - 2));
                float ch = MathF.Max(Smoothstep(1f, 0.55f, dc), MathF.Max(Smoothstep(12, 6, gorge), Smoothstep(26, 13, pool)));
                float bed = KrakenSea - 2.2f;
                h = Lerp(h, MathF.Min(h, bed), ch * fan);
            }
        }
        return h;
    }

    /// One Magic Island's height over the old Ligeia floor (the sea stands 5 m over it). The outline is the islet's
    /// stretched ellipse warped and lobed by noise, so no two are alike; one side (its own bearing) rises in cliffs
    /// straight out of the sea, the opposite side shelves gently down to it.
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
        float lobes = 1 + 0.35f * n.Fbm(MathF.Cos(ang) * 1.6f + id * 3.1f, MathF.Sin(ang) * 1.6f - id * 1.7f, 3);
        float r = len / lobes;
        if (r > 1.7f) return 0;
        // Cliff side and gentle side: the flank starts high up on one bearing, low down on the other.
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
                body = Lerp(body, (k + Smoothstep(0.3f, 0.7f, f)) * 4f, 0.6f * Smoothstep(0.3f, 0.8f, r));
                // Pockmarks: pits where gas still bubbles up through the top
                var (p1, _, pid) = n.Worley(wx / 34f + id * 9, wz / 34f - id * 5);
                float pitR = 0.1f + 0.05f * (pid % 4);
                if (pid % 5 == 0) body -= (2 + pid % 3) * Smoothstep(pitR, pitR * 0.35f, p1) * Smoothstep(0.75f, 0.5f, r);
                break;
            }
            case IsletKind.VentRing:
            {
                // A flat-topped rim round a lagoon well under the sea, its wall breached on one bearing
                float rim = it.H * flank * Smoothstep(0.3f, 0.5f, r);
                float breach = MathF.Exp(-Sq(MathF.Atan2(MathF.Sin(ang - id * 1.3f), MathF.Cos(ang - id * 1.3f)) / 0.22f));
                body = rim * (1 - 0.97f * breach) + 2 * n.Fbm(wx / 30f, wz / 30f + id, 2) * Smoothstep(0.35f, 0.55f, r) * flank;
                break;
            }
            default:
            {
                // A low mound broken into knobs and stacks, the low ground between them in and out of the sea, so
                // the knobs stand in a maze of shallow channels
                float lowland = (4 + 2.5f * n.Fbm(wx / 35f + id * 5, wz / 35f, 3)) * flank;
                var (k1, k2, kid) = n.Worley(wx / 42f + id * 13, wz / 42f + id * 3);
                float knob = it.H * (0.5f + 0.5f * (kid % 5) / 4f) * Smoothstep(0.62f, 0.15f, k1)
                           * (0.85f + 0.3f * n.Ridged(wx / 15f + id, wz / 15f, 2)) * Smoothstep(1.1f, 0.5f, r);
                body = MathF.Max(lowland, knob);
                break;
            }
        }
        return MathF.Max(body + crags, apron);
    }

    /// The Elivagar delta's distributaries as a branching tree: a trunk out of the apex that forks four times,
    /// each fork turning its two branches apart (and both a little to one side), narrower and shorter each time,
    /// some ending early. Each branch meanders through two jittered midpoints. (a, b): a stretch of channel,
    /// hw: its half width (the sea mesh has 8 m cells: narrower channels would stay dry), t: 0 at the apex to
    /// 1 at the farthest tips.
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
        foreach (var (a, b, _, _) in DeltaBranches) best = MathF.Min(best, SegmentDist(wx, wz, a, b));
        return best;
    }

    /// A point in Mayda's own frame: u along its long axis, v across, both 1 at the (unwobbled) coast.
    static (float u, float v) MaydaUV(float wx, float wz)
    {
        var b = Mayda;
        float dx = wx - b.Cx, dz = wz - b.Cz;
        float r = b.RotDeg * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r);
        return ((dx * c + dz * s) / b.A, (-dx * s + dz * c) / b.B);
    }

    /// Mayda Insula's island metric: 0 at the centre, 1 on the (noisy) coast. A superellipse, so the island is a
    /// rounded block like the real one rather than an ellipse.
    static float MaydaMetric(Noise n, float wx, float wz)
    {
        var b = Mayda;
        var (u, v) = MaydaUV(wx, wz);
        float e = MathF.Sqrt(u * u + v * v);
        if (e < 1e-4f) return 0;
        float len = MathF.Pow(MathF.Pow(MathF.Abs(u), 4) + MathF.Pow(MathF.Abs(v), 4), 1 / 4f);
        float boundary = 1 + b.Wobble * n.Perlin(u / e * 1.7f + b.Id * 13.1f, v / e * 1.7f - b.Id * 7.3f);
        return len / boundary;
    }

    /// A sea basin: its old floor at floorH, ringed by palaeo-shoreline terraces, and below that the sea bottom,
    /// shelving off the shore and deepest in the middle (deep: how far it lies under the old floor there).
    static float ApplyBasin(Noise n, Blob b, float floorH, float sea, float h, float wx, float wz, float wpx, float wpz,
        ref float sand, ref float basin, out float deep)
    {
        deep = 0;
        float e = b.Metric(n, wpx, wpz);
        float m = Smoothstep(1.3f, 0.8f, e);
        if (m <= 0) return h;
        float floor = floorH + 0.5f * n.Fbm(wx / 600f, wz / 600f, 2);
        h = Lerp(h, floor, m);
        h = Terrace(n, h, floor, Smoothstep(0.0f, 0.3f, m) * Smoothstep(1.0f, 0.7f, m), wx, wz);
        float ew = e * (1 + 0.12f * n.Fbm(wx / 160f + 5, wz / 160f - 2, 3)); // so depth contours wander
        deep = ((sea - floorH) * Smoothstep(0.9f, 1f, m) * Shelf(n, ew, wx, wz) + 4 * Smoothstep(0.85f, 0.25f, ew)) * m;
        h -= deep;
        h += SeabedRelief(n, wx, wz, b.RotDeg, sea - h);
        sand = MathF.Max(sand, m);
        basin = MathF.Max(basin, m);
        return h;
    }

    /// Relief on a sea bottom, so it is not a flat sheet: broad swells, long sediment ridges lying along the
    /// basin (angDeg) and scattered scour hollows. depth: the liquid over this point; the relief is scaled to it
    /// (none in the shallows) so a ridge never breaks the surface as a stray islet.
    static float SeabedRelief(Noise n, float wx, float wz, float angDeg, float depth)
    {
        if (depth <= 1) return 0;
        float a = angDeg * MathF.PI / 180f, u = wx * MathF.Cos(a) + wz * MathF.Sin(a), v = -wx * MathF.Sin(a) + wz * MathF.Cos(a);
        float swell = n.Fbm(wx / 190f + 17, wz / 190f - 5, 3);
        float ridges = n.Ridged(u / 220f + 3 + 0.5f * n.Perlin(wx / 120f, wz / 120f + 4), v / 50f - 9, 2) - 0.35f;
        float hollow = Smoothstep(0.25f, 0.55f, n.Fbm(wx / 110f - 13, wz / 110f + 21, 3));
        float r = 0.9f * swell + 0.5f * ridges - 0.8f * hollow; // about -1..1
        return r * MathF.Min(3.5f, 0.3f * depth) * Smoothstep(1f, 4f, depth);
    }

    /// 0..1: how far the bottom has dropped off the shallow coastal shelf, at basin metric e (1 on the old
    /// shoreline). The shelf is some tens of metres wide, wider in some stretches than others.
    static float Shelf(Noise n, float e, float wx, float wz) =>
        Smoothstep(0.88f, 0.78f - 0.1f * n.Fbm(wx / 130f + 41, wz / 130f - 9, 2), e);

    /// Palaeo-shoreline terraces about every 7 m above the floor, weight 0..1. Not level rings: the old
    /// shorelines are warped up and down by a few metres along the coast (so treads climb, merge and pinch out),
    /// their spacing varies, they are eroded away in stretches, and their risers vary from crisp to worn.
    static float Terrace(Noise n, float h, float floor, float weight, float wx, float wz)
    {
        float baseLevel = floor - 6f * n.Fbm(wx / 170f + 11, wz / 170f - 7, 3);
        float step = 7f * (1 + 0.25f * n.Perlin(wx / 380f - 9, wz / 380f + 2));
        float t = h - baseLevel;
        weight *= Smoothstep(-0.3f, 0.3f, n.Perlin(wx / 110f - 3, wz / 110f + 5));
        if (t <= 0 || weight <= 0) return h;
        float k = MathF.Floor(t / step), f = t / step - k;
        float riser = 0.15f + 0.08f * n.Perlin(wx / 90f + 2, wz / 90f - 4);
        return Lerp(h, baseLevel + (k + Smoothstep(0.5f - riser, 0.5f + riser, f)) * step, 0.7f * weight);
    }

    static float ApplyKraken(Noise n, float h, float wx, float wz, float wpx, float wpz, ref float sand, ref float basin,
        ref float land)
    {
        float eN = KrakenN.Metric(n, wpx, wpz), eS = KrakenS.Metric(n, wpx, wpz);
        // The strait: a straight segment, but measured in warped coordinates so it bends and its walls wander.
        float sx = wx + 55 * n.Fbm(wx / 160f + 71, wz / 160f - 12, 3), sz = wz + 55 * n.Fbm(wx / 160f - 33, wz / 160f + 48, 3);
        float ds = SegmentDist(sx, sz, StraitA, StraitB) / (StraitHalfWidth * (1 + 0.3f * n.Perlin(wx / 90f + 5, wz / 90f) + 0.15f * n.Perlin(wx / 35f - 6, wz / 35f + 2)));
        // Smooth union (1 - product of complements), not max: max leaves a crease where the strait meets a basin
        // wall, which made the headlands either side into sharp wedges with straight walls and creased terraces.
        float m = 1 - (1 - Smoothstep(1.15f, 0.8f, eN)) * (1 - Smoothstep(1.15f, 0.8f, eS)) * (1 - Smoothstep(1.6f, 0.55f, ds));
        if (m <= 0) return h;
        float floor = KrakenFloor + 0.5f * n.Fbm(wx / 600f, wz / 600f, 2);
        h = Lerp(h, floor, m);
        float band = Smoothstep(0.0f, 0.3f, m) * Smoothstep(1.0f, 0.7f, m);

        // Mayda Insula: sea cliffs and a stepped summit plateau on the north-west, a wide bench sloping down in
        // shoreline terraces on the south, the whole cut by branching valleys whose mouths are drowned.
        float em = MaydaMetric(n, wx, wz) * (1 + 0.13f * n.Fbm(wx / 70f + 3, wz / 70f, 4));
        float rot = Mayda.RotDeg * MathF.PI / 180f;
        float sideS = ((wx - Mayda.Cx) * MathF.Sin(rot) - (wz - Mayda.Cz) * MathF.Cos(rot)) / Mayda.B;
        float gentle = Smoothstep(-0.2f, 0.6f, sideS);
        // Mayda Cliffs: a stretch of the north coast where the upland ends in a sheer wall straight into the sea,
        // its top lifted into a rim, with sea stacks left standing off it where the wall has retreated.
        var (mu, mv) = MaydaUV(wx, wz);
        float cliff = Smoothstep(0.6f, 0.3f, MathF.Abs(mu - MaydaCliffsU)) * Smoothstep(0.2f, 0.6f, mv);
        // A ragged line of headlands and coves, not the island's smooth outline.
        em *= 1 + cliff * (0.06f * n.Ridged(wx / 45f + 21, wz / 45f - 8, 3) - 0.03f + 0.03f * n.Fbm(wx / 18f, wz / 18f + 6, 2));
        float mi = Smoothstep(1.0f, Lerp(Lerp(0.84f, 0.5f, gentle), 0.975f, cliff), em);
        float valley = 0;
        if (mi > 0)
        {
            float summit = Smoothstep(1.0f, 0.72f, MaydaSummit.Metric(n, wx, wz));
            float top = floor + 22 + 3 * n.Fbm(wx / 90f, wz / 90f, 3) + summit * (24 + 6 * n.Ridged(wx / 70f + 4, wz / 70f, 3))
                      + MaydaRelief(n, wx, wz, em, summit, out valley);
            top += cliff * 14 * Smoothstep(0.55f, 0.92f, em);
            valley *= 1 - cliff; // no inlets through the wall
            float hTop = Lerp(h, top, mi);
            if (cliff > 0)
            {
                // The wall's own face, drawn at about the slope limit so LimitSlope does not plane it smooth:
                // beds of rock a few metres thick, each a steep riser over a narrow ledge (the beds dip and
                // pinch out along the coast), ribbed by buttresses and cut by chutes from the brink down.
                float f = Math.Clamp((1f - em) / 0.2f, 0f, 1f); // 0 at the toe, 1 at the brink
                float hFace = KrakenSea - 1 + f * (top - KrakenSea + 1);
                float bedH = 4.5f + 1.5f * n.Fbm(wx / 70f, wz / 70f + 3, 2);
                float q = (hFace - KrakenSea) / bedH + 0.45f * n.Fbm(wx / 28f + 2, wz / 28f - 6, 2);
                float fq = q - MathF.Floor(q);
                float stepped = hFace + bedH * (Smoothstep(0.35f, 0.85f, fq) - fq);
                float along = mu * Mayda.A;
                float rib = 2.5f * n.Ridged(along / 9f + 5, wz / 30f - 2, 2) - 1.2f;
                float chute = Smoothstep(0.09f, 0f, MathF.Abs(n.Perlin(along / 34f + 11, em * 2f))) * 7 * Smoothstep(0.1f, 0.6f, f);
                float face = MathF.Min(top, stepped + rib * Smoothstep(0f, 0.25f, f) * Smoothstep(1f, 0.8f, f) - chute);
                float hCliff = em < 0.8f ? top - chute * Smoothstep(0.76f, 0.8f, em) : Lerp(h, face, Smoothstep(1.0f, 0.99f, em));
                hTop = Lerp(hTop, hCliff, cliff);
            }
            h = hTop;
            band = MathF.Max(band, Smoothstep(0.0f, 0.4f, mi) * Smoothstep(1.0f, 0.6f, mi) * (0.4f + 0.6f * gentle));
        }
        h = Terrace(n, h, floor, band, wx, wz);
        // Rias: the main valleys' lower reaches are drowned, notching the coast with narrow inlets, most of all
        // along the gentle south coast (on the cliffs they stay hanging valleys, cut only partway down).
        float ria = valley * Smoothstep(0.55f, 0.7f, em) * Lerp(0.5f, 1f, gentle);
        h = Lerp(h, MathF.Min(h, KrakenSea - 1.8f), ria);

        // Bathymetry: deepest in the south basin, scoured along the strait except at the Throat, where a
        // shoal stays at floor level: the shallowest crossing between the basins.
        float sillR = 130 * (1 + 0.3f * n.Fbm(wx / 80f + 9, wz / 80f - 4, 3));
        float sill = Smoothstep(1.0f, 0.25f, Dist(wx, wz, (StraitA.x + StraitB.x) / 2, (StraitA.z + StraitB.z) / 2) / sillR);
        // Below the old floor the bottom shelves off the shore (Smoothstep on m) and deepens toward the middle.
        // The metrics wobble so the depth contours wander instead of running round in rings; where the south
        // basin and the strait scour add up, the depth eases off toward 26 m under the old floor.
        float wob = 1 + 0.12f * n.Fbm(wx / 160f + 5, wz / 160f - 2, 3);
        float raw = 32 * Smoothstep(0.85f, 0.15f, eS * wob) + 14 * Smoothstep(0.85f, 0.25f, eN * wob) + 18 * Smoothstep(1.0f, 0.2f, ds * wob) * (1 - sill);
        float deep = raw <= 18 ? raw : 18 + 8 * MathF.Tanh((raw - 18) / 8);
        float shelf = Smoothstep(0.9f, 1f, m) * MathF.Max(Shelf(n, MathF.Min(eN, eS) * wob, wx, wz), Smoothstep(1.0f, 0.6f, ds * wob));
        h -= (deep * m * (1 - mi) + (KrakenSea - KrakenFloor) * shelf * Smoothstep(0.18f, 0f, mi)) * (1 - ria);
        h += SeabedRelief(n, wx, wz, -40, KrakenSea - h) * (1 - mi);
        // Sea stacks off Mayda Cliffs: steep pillars of the old upland in the water just off the wall.
        float stackBand = cliff * Smoothstep(1.0f, 1.04f, em) * Smoothstep(1.28f, 1.12f, em);
        if (stackBand > 0)
        {
            // Warped cells, so the stacks come out as ragged slabs and arches' stumps, not round pillars; sizes
            // and heights vary from a wave-washed reef to a pillar nearly as tall as the wall.
            float kx = wx + 9 * n.Fbm(wx / 20f + 3, wz / 20f - 7, 2), kz = wz + 9 * n.Fbm(wx / 20f - 11, wz / 20f + 4, 2);
            var (f1, _, sid) = n.Worley(kx / 30f + 77, kz / 30f - 31);
            if (sid % 3 != 1)
            {
                float size = 0.18f + 0.2f * (sid % 7) / 6f;
                float stack = Smoothstep(size + 0.08f, size, f1) * stackBand;
                float stackTop = KrakenSea + 2 + 20 * ((sid / 7) % 5) / 4f * Smoothstep(0.1f, 0.3f, size) + 1.5f * n.Ridged(wx / 9f, wz / 9f + 3, 2);
                h = Lerp(h, MathF.Max(h, stackTop), stack);
                land = MathF.Max(land, Smoothstep(0.3f, 0.8f, stack) * Smoothstep(KrakenSea, KrakenSea + 2, stackTop));
            }
        }
        // A wave-cut ledge at the foot of the wall, just awash: the stump of the cliff's former line.
        float ledge = cliff * Smoothstep(0.97f, 1.0f, em) * Smoothstep(1.09f, 1.02f, em);
        h = Lerp(h, MathF.Max(h, KrakenSea - 1.2f + 0.6f * n.Fbm(wx / 12f, wz / 12f, 2)), ledge);
        // Blocks fallen from the wall, piled along its foot and strewn out over the ledge.
        float scree = cliff * Smoothstep(0.96f, 0.99f, em) * Smoothstep(1.08f, 1.0f, em);
        if (scree > 0)
        {
            var (b1, _, bid) = n.Worley(wx / 5f + 13, wz / 5f - 29);
            if (bid % 3 != 0)
                h = MathF.Max(h, Lerp(h, KrakenSea - 0.5f + (0.8f + 2.2f * (bid % 5) / 4f) * Smoothstep(0.5f, 0.15f, b1), scree));
        }
        // The island is upland standing out of the sea, not seabed: no lakebed smoothing, rock detail on its
        // slopes, rock and plains colours. The shore (sea level is at about mi 0.18) stays seabed.
        float isle = Smoothstep(0.15f, 0.45f, mi);
        sand = MathF.Max(sand, m * (1 - isle));
        basin = MathF.Max(basin, m);
        land = MathF.Max(land, isle);
        return h;
    }

    /// Mayda Insula's own ground, added to its smooth base: rolling hills, a wandering net of valleys over the
    /// whole upland (the dissected terrain of the radar images), short coastal valleys cut down to the sea whose
    /// mouths flood, and rocky knobs on the bench.
    /// em is the island metric: 0 at the centre, 1 on the coast. summit is 1 on the summit plateau: craggy there,
    /// the knobs and crags toned down on the benches so they stay about as buildable as the mainland plains.
    /// valley: 0..1 across the coastal valleys' floors, which widen to a few tens of metres at the coast, enough
    /// for the sea mesh's 8 m cells to show them flooded as inlets (ApplyKraken).
    static float MaydaRelief(Noise n, float wx, float wz, float em, float summit, out float valley)
    {
        float rugged = Lerp(0.3f, 1f, summit);
        float hills = 7 * n.Fbm(wx / 80f + 61, wz / 80f - 23, 3);

        // The net: zero lines of warped noise, wandering and joining in every direction, deeper toward the coast.
        float nx = wx + 25 * n.Perlin(wx / 90f + 1, wz / 90f - 3), nz = wz + 25 * n.Perlin(wx / 90f - 5, wz / 90f + 2);
        float g1 = n.Fbm(nx / 75f + 9, nz / 75f - 4, 2);
        float net = MathF.Pow(Smoothstep(0.12f, 0f, MathF.Abs(g1)), 1.5f) * (2.5f + 2.5f * Smoothstep(0.3f, 0.9f, em));
        // Tributaries: finer lines, only beside the net's valleys, so they branch off them at an angle.
        float g2 = n.Perlin(wx / 32f + 3, wz / 32f - 8) + 0.3f * n.Perlin(wx / 12f - 2, wz / 12f + 5);
        float trib = 1.6f * MathF.Pow(Smoothstep(0.1f, 0f, MathF.Abs(g2)), 1.5f) * Smoothstep(0.4f, 0.12f, MathF.Abs(g1));

        // Coastal valleys: zero lines of noise sampled on a circle in the island's own (u, v) frame, so they run
        // straight off the nearest coast. They start halfway out and widen into funnels toward their mouths.
        var (u, v) = MaydaUV(wx, wz);
        float e = MathF.Max(1e-3f, MathF.Sqrt(u * u + v * v));
        float gc = n.Fbm(u / e * 3 + 50 + 0.3f * n.Perlin(wx / 40f, wz / 40f + 7), v / e * 3 - 20 + em * 1.3f, 2);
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

    /// Volcanic cone with radial gullies and a small summit crater.
    static float ApplyCone(Noise n, float h, float wx, float wz, (float x, float z) c, float r0, float height, int id)
    {
        float d = Dist(wx, wz, c.x, c.z);
        if (d > r0) return h;
        float r = d / r0;
        float ang = MathF.Atan2(wz - c.z, wx - c.x);
        float gullies = 1 + 0.12f * r * n.Fbm(MathF.Cos(ang) * 3 + id * 40, MathF.Sin(ang) * 3 + r * 4, 3);
        float cone = height * MathF.Pow(1 - r, 1.5f) * gullies
                   + 9 * r * (1 - r) * 4 * n.Ridged(wx / 110f + id * 5, wz / 110f, 4);
        cone -= 14 * Smoothstep(0.11f, 0.06f, r);
        return h + cone;
    }

    /// Menrva: an old multi-ring impact basin, worn down and filled in. A flat sediment floor with a shallow moat
    /// inside the rim, a ring of hills about halfway in, the rim itself broken into arcs (inner side steep, outer
    /// side a long ejecta slope), a low outer ring further out, and a breach in the south-west rim where
    /// Elivagar Flumina runs out of it.
    static float ApplyMenrva(Noise n, float h, float wx, float wz)
    {
        float d = Dist(wx, wz, Menrva.x, Menrva.z);
        if (d > MenrvaR * 1.8f) return h;
        float ang = MathF.Atan2(wz - Menrva.z, wx - Menrva.x);
        float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
        float r = d / (MenrvaR * (1 + 0.07f * n.Fbm(ca * 1.8f + 3, sa * 1.8f - 2, 3)));
        float breachA = MenrvaBreachDeg * MathF.PI / 180f;
        float breach = MathF.Exp(-Sq(MathF.Atan2(MathF.Sin(ang - breachA), MathF.Cos(ang - breachA)) / 0.2f));

        // Floor: sediment over everything inside the rim, the mountains' feet included.
        // Low swells, knobs of buried hills poking through, and a moat just inside the rim.
        float floor = MenrvaFloor + 8 * n.Fbm(wx / 220f + 8, wz / 220f, 3) + 4 * n.Fbm(wx / 60f - 3, wz / 60f + 7, 3)
                    + 6 * MathF.Max(0, n.Ridged(wx / 110f + 15, wz / 110f - 4, 3) - 0.35f)
                    - 6 * MathF.Exp(-Sq((r - 0.8f) / 0.1f));
        h = Lerp(h, floor, Smoothstep(1.0f, 0.8f, r));
        // Through the breach the floor runs out onto the plain.
        float outside = Smoothstep(0.9f, 1.4f, r);
        h = Lerp(h, Lerp(floor, h, outside), breach * Smoothstep(1.7f, 1.2f, r));

        // The rim: worn into arcs with low gaps between them.
        float worn = 0.55f + 0.45f * Smoothstep(-0.3f, 0.3f, n.Perlin(ca * 2.2f + 1, sa * 2.2f + 2.3f));
        float rimH = 50 * worn * (1 - 0.95f * breach) * (0.7f + 0.6f * n.Ridged(wx / 90f + 2, wz / 90f - 5, 3));
        float profile = r < 1 ? MathF.Exp(-Sq((r - 1) / 0.07f)) : MathF.Exp(-(r - 1) / 0.22f) * Smoothstep(1.75f, 1.45f, r);
        h += rimH * profile;
        // The outer ring: a low, broken scarp.
        float worn2 = Smoothstep(-0.1f, 0.35f, n.Perlin(ca * 1.8f - 5, sa * 1.8f + 6.1f));
        h += 12 * worn2 * (1 - breach) * MathF.Exp(-Sq((r - 1.5f) / 0.08f)) * (0.7f + 0.6f * n.Ridged(wx / 60f, wz / 60f + 9, 2));
        // The inner ring: massifs standing out of the floor, gaps between them.
        // The inner ring: one unbroken, rounded ridge of low hills (no gaps through it), higher in some stretches
        // than others, and inside it the centre sunk a few metres more.
        float rw = (r - 0.45f - 0.05f * n.Perlin(ca * 2f + 8.8f, sa * 2f)) / (0.09f + 0.03f * n.Perlin(ca * 3f, sa * 3f - 6));
        float band = MathF.Exp(-rw * rw);
        float along = 0.65f + 0.35f * Smoothstep(-0.3f, 0.3f, n.Perlin(ca * 2.5f - 2, sa * 2.5f + 4.4f));
        h += 13 * band * along * (0.8f + 0.35f * n.Fbm(wx / 35f - 4, wz / 35f + 1, 3));
        h -= 4 * Smoothstep(0.45f, 0.3f, r);
        return h;
    }

    /// Doom Mons, after Cassini's view of it: a broad cryovolcano with concave flanks steepening to the top, a
    /// summit caldera with a broken rim (steep walls; a frozen pond with pressure ridges on its floor and a vent
    /// pit at one side), tongues of cryolava radiating down the flanks (levees, wrinkled backs, steep snouts),
    /// a few parasitic cones, and gullies cut down between the lobes. Sotra Patera opens on its north-east flank.
    static float ApplyDoom(Noise n, float h, float wx, float wz)
    {
        var c = DoomMons;
        float d = Dist(wx, wz, c.x, c.z);
        if (d > DoomR) return h;
        float r = d / DoomR;
        float ang = MathF.Atan2(wz - c.z, wx - c.x);
        float gullies = 1 + 0.12f * r * n.Fbm(MathF.Cos(ang) * 3 + 40, MathF.Sin(ang) * 3 + r * 4, 3);
        float cone = DoomHeight * MathF.Pow(1 - r, 1.5f) * gullies
                   + 9 * r * (1 - r) * 4 * n.Ridged(wx / 110f + 5, wz / 110f, 4);
        // Radial gullies: zero lines of noise around the cone, deepest at mid-flank.
        float g = n.Perlin(MathF.Cos(ang) * 2.5f + 0.25f * n.Perlin(wx / 90f, wz / 90f), MathF.Sin(ang) * 2.5f + r * 1.2f + 11);
        cone -= 5 * Smoothstep(0.05f, 0f, MathF.Abs(g)) * Smoothstep(0.2f, 0.4f, r) * Smoothstep(0.95f, 0.65f, r);

        // Flow lobes, max-combined so overlapping tongues stack instead of adding up.
        float lobes = 0;
        for (int i = 0; i < DoomLobes.Length; i++)
        {
            var l = DoomLobes[i];
            float from = l.From * DoomR, to = l.To * DoomR * (1 + 0.08f * n.Perlin(i * 3.1f, 7));
            if (d < from - 10 || d > to + l.HalfWidth) continue;
            // The tongue wanders as it runs down, and widens toward its snout.
            float dir = l.Deg * MathF.PI / 180f + 0.35f * n.Perlin(d / 160f + i * 5, i * 2.3f) * Smoothstep(from, to, d);
            float da = MathF.Atan2(MathF.Sin(ang - dir), MathF.Cos(ang - dir));
            float t = Math.Clamp((d - from) / (to - from), 0, 1);
            float w = l.HalfWidth * (0.6f + 0.6f * t) * (1 + 0.2f * n.Fbm(d / 40f + i, i * 1.7f, 2));
            float lat = MathF.Abs(da * d) / w;
            float snout = to - d;
            float body = Smoothstep(1f, 0.75f, lat) * Smoothstep(0f, 6f, snout) * Smoothstep(from - 10, from + 20, d);
            // Tip: a rounded front.
            float tip = Smoothstep(1f, 0.7f, MathF.Sqrt(lat * lat + Sq(MathF.Max(0, -snout) / l.HalfWidth))) * Smoothstep(-l.HalfWidth, 0, snout);
            float shape = MathF.Max(body, tip);
            if (shape <= 0) continue;
            float levee = 0.5f * MathF.Exp(-Sq((lat - 0.78f) / 0.12f));
            // Pressure ridges: arcs across the flow, bowed downstream.
            float ridges = 0.25f * n.Ridged((d - 18 * lat * lat) / 9f + i * 13, lat * 1.5f, 2);
            lobes = MathF.Max(lobes, 1.7f * l.Thick * shape * (1 + levee + ridges - 0.15f * t));
        }
        cone += lobes;

        // Parasitic cones.
        foreach (var v in DoomVents)
        {
            float va = v.Deg * MathF.PI / 180f;
            float vx = c.x + MathF.Cos(va) * v.R * DoomR, vz = c.z + MathF.Sin(va) * v.R * DoomR;
            float vd = Dist(wx, wz, vx, vz) * (1 + 0.1f * n.Perlin(wx / 20f + v.Deg, wz / 20f)) / v.Radius;
            if (vd > 1) continue;
            float vc = v.Height * MathF.Pow(1 - vd, 1.3f) - v.Height * 0.6f * Smoothstep(0.32f, 0.18f, vd);
            cone += vc;
        }

        // Summit caldera.
        float cr = DoomCalderaR * (1 + 0.12f * n.Fbm(MathF.Cos(ang) * 1.6f + 9, MathF.Sin(ang) * 1.6f - 4, 3));
        float rimH = DoomHeight * MathF.Pow(1 - DoomCalderaR / DoomR, 1.5f);
        float dc = d / cr;
        if (dc < 1.6f)
        {
            // A rim crest, broken down in one sector (toward Sotra) where the wall has slumped.
            float breach = MathF.Exp(-Sq(MathF.Atan2(MathF.Sin(ang - 0.75f), MathF.Cos(ang - 0.75f)) / 0.35f));
            cone += 6 * (1 - 0.7f * breach) * MathF.Exp(-Sq((dc - 1) / 0.18f));
            float floorH = rimH - DoomCalderaDepth + 2 * n.Fbm(wx / 30f, wz / 30f, 2)
                         + 1.2f * n.Ridged(wx / 11f + 3, wz / 11f - 2, 2) * Smoothstep(0.8f, 0.3f, dc);
            // Vent pit near the western wall.
            float vx = c.x - 0.45f * DoomCalderaR, vz = c.z + 0.1f * DoomCalderaR;
            floorH -= 9 * Smoothstep(14, 6, Dist(wx, wz, vx, vz));
            cone = Lerp(cone, floorH, Smoothstep(1f, 0.86f, dc));
        }
        return h + cone;
    }

    /// Steep-sided, flat-topped pancake dome with a summit pit.
    static float ApplyDome(Noise n, float h, float wx, float wz, (float x, float z) c, float r0, float height, float pitR, float pitDepth)
    {
        float d = Dist(wx, wz, c.x, c.z);
        if (d > r0 * 1.3f) return h;
        float ang = MathF.Atan2(wz - c.z, wx - c.x);
        float r = d / (r0 * (1 + 0.08f * n.Perlin(ang * 2 + c.x, 1.1f)));
        float dome = height * Smoothstep(1.0f, 0.78f, r) * (1 - 0.15f * r * r);
        dome -= pitDepth * Smoothstep(pitR, pitR * 0.6f, d);
        return h + dome;
    }

    /// Footprint of a flow at (wx, wz): 0 outside, 1 on its body, with the lobed margin in between.
    static float FlowMask(Noise n, Flow f, float wx, float wz, out float along, out float across, out float prog, out float w)
    {
        along = across = prog = w = 0;
        float dx = wx - f.X, dz = wz - f.Z;
        float reach = f.Length + f.HalfWidth * 1.6f;
        if (dx * dx + dz * dz > reach * reach) return 0;
        float a = f.AngleDeg * MathF.PI / 180f, ca = MathF.Cos(a), sa = MathF.Sin(a);
        along = dx * ca + dz * sa;
        across = -dx * sa + dz * ca + 0.25f * f.HalfWidth * n.Perlin(along / 150f + f.Id * 9, f.Id * 1.7f);
        if (along < 0) return 0;
        prog = along / f.Length;
        w = f.HalfWidth * (0.35f + 0.65f * Smoothstep(0, 0.6f, prog));
        float tip = f.Length - w;
        float m = along > tip ? MathF.Sqrt(Sq((along - tip) / w) + Sq(across / w)) : MathF.Abs(across) / w;
        // Lobed margins, raggedest at the front where the flow broke out in toes
        m /= 1 + (0.15f + 0.2f * prog) * n.Fbm(along / 60f + f.Id * 3, across / 60f, 3);
        return Smoothstep(1.0f, 0.75f, m) * Smoothstep(0, 0.25f, prog);
    }

    /// How much of the Belet dune field covers a point, 0..1, in BaseHeight's warped coordinates (wpx, wpz).
    /// The Sikun maze in the south-west stands clear of it.
    static float DuneCover(Noise n, float wpx, float wpz)
    {
        // The dunes stop at Sikun's edge, so they do not bury its outliers.
        float sw = SikunMask(n, wpx, wpz);
        return Smoothstep(1.0f, 0.65f, Belet.Metric(n, wpx, wpz)) * Smoothstep(0.1f, 0, sw);
    }

    /// How much of (wx, wz) is covered by frozen slush from any cryovolcanic flow, 0..1.
    static float SlushCover(Noise n, float wx, float wz)
    {
        float c = 0;
        foreach (var f in Flows) c = MathF.Max(c, FlowMask(n, f, wx, wz, out _, out _, out _, out _));
        return c;
    }

    static float ApplyFlow(Noise n, Flow f, float h, float wx, float wz)
    {
        float mask = FlowMask(n, f, wx, wz, out float along, out float across, out float prog, out float w);
        if (mask <= 0) return h;
        // Thin near the vent, thick at the front; curved pressure ridges, convex downstream
        float thick = f.Thickness * (0.35f + 0.9f * Smoothstep(0.1f, 0.9f, prog)) * (0.85f + 0.15f * n.Fbm(wx / 80f, wz / 80f, 2));
        float ridges = 0.5f + 0.5f * MathF.Sin((along - Sq(across) / (w * 1.5f)) / 14f);
        return h + mask * (thick + 1.2f * ridges * prog);
    }

    /// Sotra Patera: a deep, irregular collapse pit with slumped, stepped walls.
    static float ApplySotraPit(Noise n, float h, float wx, float wz)
    {
        if (Dist(wx, wz, SotraPit.Cx, SotraPit.Cz) > SotraPit.A * 2.0f) return h;
        float mask = Smoothstep(1.3f, 0.78f, SotraPit.Metric(n, wx, wz));
        if (mask <= 0) return h;
        float k = MathF.Floor(mask * 4), f = mask * 4 - k;
        float t = Lerp(mask, (k + Smoothstep(0.3f, 1.0f, f)) / 4f, 0.3f);
        float e = SotraPit.Metric(n, wx, wz);
        // The floor is the wreck of what fell in, not a flat sheet: rubble and boulders everywhere, big slumped
        // blocks out from the walls, talus aprons banked against their feet, and a second, smaller collapse
        // dropping below the rest (the deepest point).
        float floor = SotraPitFloor + 1.5f * n.Fbm(wx / 60f, wz / 60f, 2) + 7f * n.Fbm(wx / 22f + 5, wz / 22f - 3, 3) + 3f * n.Ridged(wx / 40f - 6, wz / 40f + 1, 3);
        var (f1, _, bid) = n.Worley(wx / 16f + 9, wz / 16f - 4);
        float boulder = bid % 3 == 0 ? (1.5f + 3.5f * (bid % 5) / 4f) * Smoothstep(0.45f, 0.15f, f1) : 0;
        var (g1, _, sid) = n.Worley(wx / 38f - 7, wz / 38f + 2);
        float slump = sid % 2 == 0 ? (5 + 7f * (sid % 4) / 3f + 1.5f * n.Ridged(wx / 12f, wz / 12f, 2)) * Smoothstep(0.42f, 0.3f, g1) : 0;
        slump *= Smoothstep(0.25f, 0.6f, e);
        float apron = 16 * MathF.Pow(Smoothstep(0.45f, 0.85f, e + 0.06f * n.Fbm(wx / 30f + 2, wz / 30f, 2)), 1.6f);
        float sx = wx - SotraPit.Cx + 15 + 10 * n.Fbm(wx / 25f + 3, wz / 25f, 2), sz = wz - SotraPit.Cz - 8 + 10 * n.Fbm(wx / 25f, wz / 25f + 3, 2);
        float sub = 11 * Smoothstep(1f, 0.5f, MathF.Sqrt(sx * sx + sz * sz) / 24f);
        floor += MathF.Max(boulder, slump) * (1 - Smoothstep(0.3f, 0.8f, sub / 11f)) + apron - sub;
        return Lerp(h, floor, t);
    }

    static float ApplyCrater(Noise n, Crater c, float h, float wx, float wz)
    {
        float d = Dist(wx, wz, c.Cx, c.Cz);
        if (d > c.R * 2.7f) return h;
        float ang = MathF.Atan2(wz - c.Cz, wx - c.Cx);
        float r = c.R * (1 + 0.05f * n.Perlin(MathF.Cos(ang) * 2.5f + c.Cx, MathF.Sin(ang) * 2.5f));
        float dr = d / r;
        float delta = dr < 1
            ? -c.Depth + (c.Depth + c.Rim) * MathF.Pow(Smoothstep(0.62f, 1.0f, dr), 1.5f)
            : c.Rim * MathF.Exp(-(dr - 1) * 4f);
        delta += c.Peak * MathF.Exp(-(dr / 0.13f) * (dr / 0.13f));
        if (c.Ejecta > 0 && dr > 1)
        {
            // Lobed blanket ending in a low rampart, streaked by rays.
            float edge = dr * (1 + 0.15f * n.Perlin(ang * 5 + c.Cx, 2.3f));
            float rays = 0.5f + 0.5f * Smoothstep(-0.2f, 0.4f, n.Perlin(ang * 14 + c.Cz, dr * 1.5f));
            delta += c.Ejecta * (Smoothstep(2.5f, 2.0f, edge) * rays + 0.5f * MathF.Exp(-Sq((edge - 2.25f) / 0.12f)));
        }
        if (dr < 1)
        {
            float b0 = BaseHeight(n, c.Cx, c.Cz, out _, out _);
            h = Lerp(h, b0, Smoothstep(1.0f, 0.6f, dr));
        }
        return h + delta;
    }

    // Selk's base height, cached per generation run: keyed on the run's Noise so a later run with another seed
    // in the same process doesn't reuse it (same pattern as SikunNet).
    static (Noise Noise, float Base)? _selkBase;
    static readonly object SelkBaseLock = new();

    static float SelkBase(Noise n)
    {
        lock (SelkBaseLock)
        {
            if (_selkBase?.Noise != n) _selkBase = (n, BaseHeight(n, Selk.Cx, Selk.Cz, out _, out _));
            return _selkBase.Value.Base;
        }
    }

    /// Selk: terraced walls, a flat melt sheet cracked into cooling polygons, a central peak cluster,
    /// hummocky ejecta and a river gorge breaching the southern rim down to the floor.
    static float ApplySelk(Noise n, float h, float wx, float wz)
    {
        var c = Selk;
        float d = Dist(wx, wz, c.Cx, c.Cz);
        if (d > c.R * 2.3f) return h;
        float b0 = SelkBase(n), floorH = b0 - c.Depth;
        float ang = MathF.Atan2(wz - c.Cz, wx - c.Cx);
        float r = c.R * (1 + 0.05f * n.Perlin(MathF.Cos(ang) * 2.5f + c.Cx, MathF.Sin(ang) * 2.5f));
        float dr = d / r;

        if (dr < 1)
        {
            float rel;
            if (dr < 0.5f)
            {
                var (f1, f2, _) = n.Worley(wx / 45f + 70, wz / 45f);
                rel = -c.Depth + 0.6f * n.Fbm(wx / 200f, wz / 200f, 2) - 1.4f * Smoothstep(0.12f, 0.03f, f2 - f1);
            }
            else
            {
                float s = (dr - 0.5f) / 0.5f;
                float k = MathF.Floor(s * 3), f = s * 3 - k;
                float prof = Lerp(MathF.Pow(s, 1.6f), (k + Smoothstep(0.3f, 0.95f, f)) / 3f, 0.45f);
                rel = Lerp(-c.Depth, c.Rim, prof) + 2 * n.Fbm(wx / 60f, wz / 60f, 2) * s;
            }
            rel += c.Peak * MathF.Exp(-Sq(dr / 0.13f)) * (0.6f + 0.6f * n.Ridged(wx / 70f, wz / 70f, 3));
            h = Lerp(h, b0, Smoothstep(1.0f, 0.75f, dr)) + rel;
        }
        else
        {
            float edge = dr * (1 + 0.12f * n.Perlin(ang * 4 + 11, 0.7f));
            h += c.Rim * MathF.Exp(-(dr - 1) * 4f)
               + 7 * Smoothstep(2.2f, 1.3f, edge) * Smoothstep(1.0f, 1.15f, dr) * (0.4f + 0.6f * n.Ridged(wx / 90f, wz / 90f, 3));
        }

        // The breach: a gorge cut through the rim, its bed ramping from the floor out to the plain.
        float ba = SelkBreachDeg * MathF.PI / 180f;
        float along = ((wx - c.Cx) * MathF.Cos(ba) + (wz - c.Cz) * MathF.Sin(ba)) / c.R;
        float across = MathF.Abs(-(wx - c.Cx) * MathF.Sin(ba) + (wz - c.Cz) * MathF.Cos(ba)
                                 + 35 * n.Perlin(along * 2.2f, 7.1f) + 10 * n.Perlin(along * 7, 1.3f));
        if (along > 0.4f && along < 2.0f)
        {
            float bed = Lerp(floorH + 3, b0 - 4, Smoothstep(0.5f, 1.8f, along));
            float w = Smoothstep(80, 16, across * (1 + 0.3f * n.Perlin(along * 6, 3.3f)))
                    * Smoothstep(0.4f, 0.55f, along) * Smoothstep(2.0f, 1.75f, along);
            h = Lerp(h, MathF.Min(h, bed), w);
        }
        return h;
    }

    /// Raised-rim pit: flat floor, near-vertical walls, a narrow rampart standing above the plain.
    static float ApplyRimmedPit(Noise n, float h, float wx, float wz, float cx, float cz, float r0)
    {
        float d = Dist(wx, wz, cx, cz);
        if (d > r0 * 1.7f) return h;
        float ang = MathF.Atan2(wz - cz, wx - cx);
        float dr = d / (r0 * (1 + 0.07f * n.Perlin(ang * 3 + cx, 0.4f)));
        float rim = 0.2f * r0, depth = 0.32f * r0;
        float b0 = BaseHeight(n, cx, cz, out _, out _);
        // Where the ground falls away below the pit's own level, a rampart holds the pit up to that level, so the
        // wall never dips below the floor and the pit can hold a lake (Winnipeg Lacus).
        float datum = Lerp(MathF.Max(h, b0), h, Smoothstep(1.0f, 1.5f, dr));
        if (dr >= 1) return datum + rim * MathF.Exp(-Sq((dr - 1) / 0.16f));
        float inner = Lerp(-depth + 0.5f * n.Fbm(wx / 40f, wz / 40f, 2), rim, MathF.Pow(Smoothstep(0.78f, 1.0f, dr), 1.4f));
        return Lerp(datum, b0, Smoothstep(1.0f, 0.7f, dr)) + inner;
    }

    /// The carved courses of all channels, head to mouth: one per gorge, one per braid thread.
    static List<Course> Courses(Noise n)
    {
        var list = new List<Course>();
        for (int g = 0; g < Channels.Length; g++)
        {
            var ch = Channels[g];
            if (ch.Braids == 0)
                // One gorge: flat bed, steep walls.
                list.Add(new Course(Meander(n, ch.Points, ch.Depth * 3.1f, 45), ch.Depth, ch.HalfWidth, 0.45f, ch.Liquid, g, ch.Into, ch.Sea));
            else
                // Braided: interlacing threads that split and rejoin (in a broad valley, see RasterizeChannels).
                for (int b = 0; b < ch.Braids; b++)
                    list.Add(new Course(Meander(n, ch.Points, 11.3f * (b + 1), 60), ch.Depth, ch.HalfWidth, 0.35f, ch.Liquid));
        }
        return list;
    }

    static float[,] RasterizeChannels(Noise n)
    {
        var carve = new float[N, N];
        var valley = new float[N, N];
        foreach (var c in Courses(n)) Stamp(carve, c.Pts, c.Depth, c.HalfWidth, c.Wall);
        foreach (var ch in Channels)
            if (ch.Braids > 0) Stamp(valley, Meander(n, ch.Points, 77, 20), 4, 110, 0.0f);
        for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
                carve[x, z] += valley[x, z];
        return carve;
    }

    static float BasinAt(Noise n, float wx, float wz)
    {
        BaseHeight(n, wx, wz, out _, out float basin);
        return basin;
    }

    /// Rivers are drowned canyons, like the real Vid Flumina: liquid flat at the level of what they flow into
    /// (their sea, or the main river at a confluence, which is the same sea), filling the gorge upstream as far
    /// as its floor can be cut to the river's depth under that level by at most RiverMaxCut. A flat surface has
    /// no slope for the liquid to run down or spill sideways from. The canyon ends in a headwall below the dry
    /// gorge, like a fjord (the slope limit that runs next keeps it from being sheer).
    const float RiverMaxCut = 60;

    static List<River> GradeBeds(float[,] h, List<Course> courses)
    {
        var rivers = new List<River>();
        foreach (var c in courses)
        {
            if (c.Liquid <= 0 || c.Pts.Count < 2) continue;
            int count = c.Pts.Count;
            var nat = c.Pts.Select(p => BedAt(h, p)).ToArray();

            float level = c.Sea;
            if (c.Into >= 0)
            {
                var main = rivers.FirstOrDefault(r => r.Course.Channel == c.Into);
                int at = main == null ? -1 : Nearest(main.Course.Pts, c.Pts[^1]);
                if (main == null || at < main.Head) { Log($"river of channel {c.Channel}: joins a dry stretch, left dry"); continue; }
                level = main.Level;
            }

            // The canyon: from the mouth up while the floor can be cut down to the river's bed.
            var bed = new float[count];
            Array.Fill(bed, float.NaN);
            float floor = level - c.Liquid;
            int head = count;
            while (head > 0 && nat[head - 1] - floor <= RiverMaxCut) { head--; bed[head] = floor; }
            if (count - head < 2) { Log($"river of channel {c.Channel}: no room for a canyon, left dry"); continue; }
            float most = 0;
            CutRiver(h, c, nat, bed);
            rivers.Add(new River(c, head, level));
            for (int i = head; i < count; i++) most = MathF.Max(most, nat[i] - bed[i]);
            float length = 0;
            for (int i = head; i + 1 < count; i++) length += Dist(c.Pts[i].x, c.Pts[i].z, c.Pts[i + 1].x, c.Pts[i + 1].z);
            Log($"river of channel {c.Channel}: flat at {level:F0} m for {length:F0} m, head at ({c.Pts[head].x:F0}, {c.Pts[head].z:F0}), bed cut up to {most:F1} m");
        }
        return rivers;
    }

    static int Nearest(List<(float x, float z)> pts, (float x, float z) p)
    {
        int best = 0;
        for (int i = 1; i < pts.Count; i++)
            if (Dist(pts[i].x, pts[i].z, p.x, p.z) < Dist(pts[best].x, pts[best].z, p.x, p.z)) best = i;
        return best;
    }

    /// Cuts a course's floor down to bedAt (per point; NaN = leave it): each pixel takes the cut of the nearest
    /// point of the course (interpolated along its segment) with the channel's cross-section, and the flat floor
    /// is set to the bed exactly. Hollows below it are left. The cut only ever lowers ground, so a tributary
    /// cuts freely into its main river's gorge where they meet.
    static void CutRiver(float[,] h, Course c, float[] nat, float[] bedAt)
    {
        var near = new float[N, N];
        var cut = new float[N, N];
        var bed = new float[N, N];
        var flat = new float[N, N];
        for (int x = 0; x < N; x++) for (int z = 0; z < N; z++) near[x, z] = float.MaxValue;
        for (int i = 0; i + 1 < c.Pts.Count; i++)
        {
            if (float.IsNaN(bedAt[i]) || float.IsNaN(bedAt[i + 1])) continue;
            float b0 = bedAt[i], b1 = bedAt[i + 1];
            float c0 = MathF.Max(0, nat[i] - b0), c1 = MathF.Max(0, nat[i + 1] - b1);
            float hw = c.HalfWidth * (0.7f + 0.5f * i / c.Pts.Count);
            var a = c.Pts[i];
            var b = c.Pts[i + 1];
            float vx = b.x - a.x, vz = b.z - a.z, len2 = MathF.Max(1e-6f, vx * vx + vz * vz);
            int x0 = (int)(MathF.Min(a.x, b.x) - hw) + Half, x1 = (int)(MathF.Max(a.x, b.x) + hw) + Half;
            int z0 = (int)(MathF.Min(a.z, b.z) - hw) + Half, z1 = (int)(MathF.Max(a.z, b.z) + hw) + Half;
            for (int x = Math.Max(0, x0); x <= Math.Min(N - 1, x1); x++)
                for (int z = Math.Max(0, z0); z <= Math.Min(N - 1, z1); z++)
                {
                    float d = SegmentDist(x - Half, z - Half, a, b);
                    if (d >= hw || d >= near[x, z]) continue;
                    near[x, z] = d;
                    float t = Math.Clamp(((x - Half - a.x) * vx + (z - Half - a.z) * vz) / len2, 0, 1), r = d / hw;
                    cut[x, z] = (c0 + (c1 - c0) * t) * Smoothstep(1.0f, c.Wall, r);
                    bed[x, z] = b0 + (b1 - b0) * t;
                    flat[x, z] = Smoothstep(c.Wall + 0.15f, c.Wall, r);
                }
        }
        for (int x = 0; x < N; x++)
            for (int z = 0; z < N; z++)
            {
                if (near[x, z] == float.MaxValue) continue;
                float v = h[x, z] - cut[x, z];
                h[x, z] = Lerp(v, MathF.Min(v, bed[x, z]), flat[x, z]);
            }
    }

    /// The liquid along each river: flat, filling the floor and a little up the walls.
    static List<Water.RiverPoint> RiverPoints(List<River> rivers)
    {
        var list = new List<Water.RiverPoint>();
        foreach (var rv in rivers)
        {
            var c = rv.Course;
            for (int i = rv.Head; i < c.Pts.Count; i++)
            {
                float hw = c.HalfWidth * (0.7f + 0.5f * i / c.Pts.Count) * (c.Wall + 0.3f);
                list.Add(new Water.RiverPoint(c.Pts[i].x, c.Pts[i].z, rv.Level, hw));
            }
        }
        return list;
    }

    /// Bed height under a course point: the lowest ground within 3 m.
    static float BedAt(float[,] h, (float x, float z) p)
    {
        float m = float.MaxValue;
        for (int dx = -3; dx <= 3; dx++)
            for (int dz = -3; dz <= 3; dz++)
            {
                int x = Math.Clamp((int)p.x + dx + Half, 0, N - 1), z = Math.Clamp((int)p.z + dz + Half, 0, N - 1);
                m = MathF.Min(m, h[x, z]);
            }
        return m;
    }

    /// Resamples a course every 8 m and meanders it sideways; the ends stay put so joins connect.
    static List<(float x, float z)> Meander(Noise n, (float x, float z)[] points, float key, float amplitude)
    {
        var pts = new List<(float x, float z)>();
        float total = 0;
        for (int i = 0; i + 1 < points.Length; i++) total += Dist(points[i].x, points[i].z, points[i + 1].x, points[i + 1].z);
        float s = 0;
        for (int i = 0; i + 1 < points.Length; i++)
        {
            var (ax, az) = points[i];
            var (bx, bz) = points[i + 1];
            float len = Dist(ax, az, bx, bz);
            float nx = -(bz - az) / len, nz = (bx - ax) / len;
            for (float t = 0; t < len; t += 8, s += 8)
            {
                float fade = Smoothstep(0, 150, s) * Smoothstep(0, 150, total - s);
                float off = fade * (amplitude * n.Perlin(s / 260f, key) + 12 * n.Perlin(s / 70f, key + 0.5f));
                pts.Add((ax + (bx - ax) * t / len + nx * off, az + (bz - az) * t / len + nz * off));
            }
        }
        pts.Add(points[^1]);
        return pts;
    }

    /// Carves a polyline into target (max-combined). wall: 0 = rounded V, larger = flatter bed and steeper walls.
    static void Stamp(float[,] target, List<(float x, float z)> pts, float depth, float halfWidth, float wall)
    {
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            float k = (float)i / pts.Count;
            float hw = halfWidth * (0.7f + 0.5f * k);
            float head = 0.25f + 0.75f * Smoothstep(0, 0.2f, k); // gorges deepen downstream from their heads
            var a = pts[i];
            var b = pts[i + 1];
            int x0 = (int)(MathF.Min(a.x, b.x) - hw) + Half, x1 = (int)(MathF.Max(a.x, b.x) + hw) + Half;
            int z0 = (int)(MathF.Min(a.z, b.z) - hw) + Half, z1 = (int)(MathF.Max(a.z, b.z) + hw) + Half;
            for (int x = Math.Max(0, x0); x <= Math.Min(N - 1, x1); x++)
                for (int z = Math.Max(0, z0); z <= Math.Min(N - 1, z1); z++)
                {
                    float d = SegmentDist(x - Half, z - Half, a, b);
                    float v = depth * head * Smoothstep(1.0f, wall, d / hw);
                    if (v > target[x, z]) target[x, z] = v;
                }
        }
    }

    /// Gives the steep walls where near > 0 (the Vid gorges, Sotra Patera) a rock face instead of the smooth plane
    /// LimitSlope leaves at 55 degrees: beds of rock a few metres thick, each a riser over a ledge (the beds dip
    /// and pinch out), chutes running down the face and ribs between them. The beds step the plane up and down
    /// about itself, so their risers come out at about 67 degrees: returns where the next LimitSlope must allow
    /// that (0..1).
    static float[,] RockFaces(Noise n, float[,] h, float[,] near, float bedBase, float bedVary)
    {
        var src = (float[,])h.Clone();
        var faces = new float[N, N];
        float limit = MathF.Tan(55 * MathF.PI / 180f);
        Parallel.For(1, N - 1, x =>
        {
            for (int z = 1; z < N - 1; z++)
            {
                if (near[x, z] <= 0) continue;
                float gx = (src[x + 1, z] - src[x - 1, z]) * 0.5f, gz = (src[x, z + 1] - src[x, z - 1]) * 0.5f;
                float w = near[x, z] * Smoothstep(0.55f * limit, 0.9f * limit, MathF.Sqrt(gx * gx + gz * gz));
                if (w <= 0) continue;
                faces[x, z] = w;
                float wx = x - Half, wz = z - Half, v = src[x, z];
                float bedH = bedBase + bedVary * n.Fbm(wx / 90f + 31, wz / 90f - 17, 2);
                float q = v / bedH + 0.6f * n.Fbm(wx / 35f - 8, wz / 35f + 12, 2);
                float fq = q - MathF.Floor(q);
                float beds = bedH * (Smoothstep(0.4f, 0.95f, fq) - fq);
                float chute = 4 * Smoothstep(0.1f, 0f, MathF.Abs(n.Perlin(wx / 28f + 3, wz / 28f - 5)));
                float rib = 1.8f * (n.Ridged(wx / 11f - 4, wz / 11f + 9, 2) - 0.5f);
                h[x, z] = v + w * (beds + rib - chute);
            }
        });
        // Grow the allowance a few cells, so a riser at the face's edge is not cut back by its plain neighbour.
        var grown = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                float m = 0;
                for (int dx = -2; dx <= 2; dx++)
                    for (int dz = -2; dz <= 2; dz++)
                    {
                        int xx = x + dx, zz = z + dz;
                        if (xx >= 0 && xx < N && zz >= 0 && zz < N) m = MathF.Max(m, faces[xx, zz]);
                    }
                grown[x, z] = m;
            }
        });
        return grown;
    }

    /// Per-cell slope limits from a 0..1 weight: the full slope where the weight is 1, none (0) where it is 0.
    static float[,] Slopes(float[,] weight, float slope)
    {
        var s = new float[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++) s[x, z] = weight[x, z] * slope;
        });
        return s;
    }

    /// Lowers every cell to at most (neighbour + maxSlope * distance): a chamfer distance transform run
    /// in forward and backward sweeps until nothing changes.
    /// limits (optional): a steeper limit per cell, where it is over maxSlope.
    static void LimitSlope(float[,] h, float maxSlope, float[,] limits = null)
    {
        float r2 = MathF.Sqrt(2);
        for (int iter = 0; iter < 20; iter++)
        {
            long changed = 0;
            for (int x = 0; x < N; x++)
                for (int z = 0; z < N; z++)
                {
                    float v = h[x, z], m = v;
                    float d1 = limits == null ? maxSlope : MathF.Max(maxSlope, limits[x, z]), d2 = d1 * r2;
                    if (x > 0) m = MathF.Min(m, h[x - 1, z] + d1);
                    if (z > 0) m = MathF.Min(m, h[x, z - 1] + d1);
                    if (x > 0 && z > 0) m = MathF.Min(m, h[x - 1, z - 1] + d2);
                    if (x > 0 && z < N - 1) m = MathF.Min(m, h[x - 1, z + 1] + d2);
                    if (m < v) { h[x, z] = m; changed++; }
                }
            for (int x = N - 1; x >= 0; x--)
                for (int z = N - 1; z >= 0; z--)
                {
                    float v = h[x, z], m = v;
                    float d1 = limits == null ? maxSlope : MathF.Max(maxSlope, limits[x, z]), d2 = d1 * r2;
                    if (x < N - 1) m = MathF.Min(m, h[x + 1, z] + d1);
                    if (z < N - 1) m = MathF.Min(m, h[x, z + 1] + d1);
                    if (x < N - 1 && z < N - 1) m = MathF.Min(m, h[x + 1, z + 1] + d2);
                    if (x < N - 1 && z > 0) m = MathF.Min(m, h[x + 1, z - 1] + d2);
                    if (m < v) { h[x, z] = m; changed++; }
                }
            Log($"  pass {iter + 1}: {changed} cells lowered");
            if (changed == 0) break;
        }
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

    /// Slope as the surface classes (detail set and colormap) see it. In the Belet dune field it counts for
    /// less, so dune flanks stay sand and only the steepest megadune faces turn rocky; sand elsewhere (dry
    /// seabeds) keeps its rocky terrace scarps. Capped by sand so a sea or island drawn over the dunes wins.
    static float SurfaceSlope(Noise n, float[,] h, float[,] sand, int x, int z)
    {
        float wx = x - Half, wz = z - Half;
        float wpx = wx + 140 * n.Fbm(wx / 900f, wz / 900f, 3);
        float wpz = wz + 140 * n.Fbm(wx / 900f + 50, wz / 900f - 30, 3);
        float dune = MathF.Min(sand[x, z], DuneCover(n, wpx, wpz));
        return Slope(h, x, z) * (1 - 0.6f * dune);
    }

    static float Slope(float[,] h, int x, int z)
    {
        int x0 = Math.Max(0, x - 1), x1 = Math.Min(N - 1, x + 1), z0 = Math.Max(0, z - 1), z1 = Math.Min(N - 1, z + 1);
        float dx = (h[x1, z] - h[x0, z]) / (x1 - x0), dz = (h[x, z1] - h[x, z0]) / (z1 - z0);
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    // ------------------------------------------------------------------ surface

    /// Surface band node type per column: Dirt (GroupOne, the rock detail set) on slopes, Crust (GroupTwo, the
    /// sand set) on sand, lakebeds, slush flows and open ground, both in between. That is the vanilla pairing:
    /// the mesh packer turns Crust into vertex colour z = 0 and Dirt into z = 1, and the shader draws z = 0 with
    /// GroupTwo, so Europa's and Mars's flat ground is Crust (snow, Mars detail) and their cliffs are Dirt
    /// (ChunkyRock, DarkPointyRock). Macro is always set so the macro textures apply.
    /// Ground under liquid always has Crust as well: the game gives a 32 m vein cluster its surface ore sets
    /// (Surface Value="true", the sea floor and river bed deposits among them) only where some voxel in it has
    /// the Crust flag, so a rocky sea floor of Dirt alone would get no surface ore.
    static byte[,] SurfaceTypes(Noise n, float[,] h, float[,] sand, float[,] water)
    {
        var t = new byte[N, N];
        Parallel.For(0, N, x =>
        {
            for (int z = 0; z < N; z++)
            {
                float wx = x - Half, wz = z - Half;
                // Slush flows are smooth ice like the sand set; only their steep fronts and ridges stay rock.
                float rock = SurfaceSlope(n, h, sand, x, z) * 1.6f + 0.35f * n.Fbm(wx / 250f, wz / 250f, 3) - sand[x, z] * 0.8f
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

    /// Macro albedo, 1 m per pixel, in the same dark 0..0.125 range as the tuned Europa-based map:
    /// brighter on sand and lakebeds, darker on rock. Each terrain class gets a hue around that brightness:
    /// warm grey rock, tan plains, darker red-brown dune sand, pale yellowish evaporite on lakebeds,
    /// pale grey ice on the cryovolcanic slush flows.
    /// Dithered, because the whole map only spans 32 of the 256 levels.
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

                // Frozen slush from the cryovolcanoes: paler, greyer water ice, mottled, fading out at the lobed
                // margins. Steep fronts and pressure ridges keep some of the rock colour.
                float slush = SlushCover(n, wx, wz) * (1 - 0.4f * rock);
                if (slush > 0)
                {
                    float vs = 0.128f + 0.008f * n.Fbm(wx / 45f + 7, wz / 45f - 11, 3); // near the map's 0.14 ceiling, so it shows in game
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

    /// Square of the macro colormap around world (cx, cz), brightened 7x so its dark 0..0.14 range is visible.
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
                    int bi = NamedIndex(n, wx, wz);
                    pick = NamedRegions[bi];
                    counts[bi]++;
                }
                img[px, row, 0] = pick.R / 255f; img[px, row, 1] = pick.G / 255f; img[px, row, 2] = pick.B / 255f;
            }
        for (int i = 0; i < NamedRegions.Length; i++)
            if (counts[i] < 200) throw new InvalidOperationException($"named region {NamedRegions[i].Name} is too small ({counts[i]} px)");
        return img;
    }

    /// Domain warp of the named regions.
    static (float x, float z) RegionWarp(Noise n, float wx, float wz) =>
        (wx + 160 * n.Fbm(wx / 700f + 11, wz / 700f, 4), wz + 160 * n.Fbm(wx / 700f, wz / 700f + 23, 4));

    /// Named region under a world position, ignoring the playable area (outlands continue the region next to them).
    static int NamedIndex(Noise n, float wx, float wz)
    {
        var grid = RegionGrid(n);
        int px = Math.Clamp((int)((wx + Half) * RegionTexSize / N), 0, RegionTexSize - 1);
        int row = Math.Clamp(RegionTexSize - 1 - (int)((wz + Half) * RegionTexSize / N), 0, RegionTexSize - 1);
        return grid[px, row];
    }

    // Cached per generation run, keyed on the run's Noise (see SelkBase).
    static (Noise Noise, int[,] Grid)? _regionGrid;
    static readonly object RegionGridLock = new();

    /// The named region of every region-map pixel. Each region is the ground of its own landform (LandformRegion),
    /// so borders follow the terrain; ground no landform claims goes to the nearest region seed (weighted Voronoi).
    /// Then the borders are smoothed and every region kept in one piece: stray specks go to the region round them.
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
                            float d = Dist(qx, qz, NamedRegions[i].X, NamedRegions[i].Z) / NamedRegions[i].Scale;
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

    /// Each region keeps only its largest connected piece; every other piece goes to the region it borders most.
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
                        foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                            if (nx >= 0 && ny >= 0 && nx < S && ny < S && comp[nx, ny] < 0 && g[nx, ny] == r)
                            {
                                comp[nx, ny] = id; stack.Push((nx, ny));
                            }
                    }
                    pieces.Add((r, list));
                }
            var largest = new Dictionary<int, int>();
            for (int i = 0; i < pieces.Count; i++)
                if (!largest.TryGetValue(pieces[i].region, out int j) || pieces[j].px.Count < pieces[i].px.Count) largest[pieces[i].region] = i;
            bool changed = false;
            for (int i = 0; i < pieces.Count; i++)
            {
                if (largest[pieces[i].region] == i) continue;
                var border = new Dictionary<int, int>();
                foreach (var (x, y) in pieces[i].px)
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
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

    /// The region whose landform this ground belongs to, or -1 for plain ground: the same shapes (and the same
    /// warp) the height field stamps, tested in order so that what is drawn on top wins (a sea over the dunes it
    /// floods, a crater over the plain it hit).
    static int LandformRegion(Noise n, float wx, float wz)
    {
        static int R(string key) => Array.FindIndex(NamedRegions, r => r.Key == key);
        float wpx = wx + 140 * n.Fbm(wx / 900f, wz / 900f, 3);
        float wpz = wz + 140 * n.Fbm(wx / 900f + 50, wz / 900f - 30, 3);
        bool NearFlow(Flow f, float k)
        {
            float a = f.AngleDeg * MathF.PI / 180f;
            return SegmentDist(wx, wz, (f.X, f.Z), (f.X + f.Length * MathF.Cos(a), f.Z + f.Length * MathF.Sin(a))) < f.HalfWidth * k;
        }
        bool NearChannel(int i, float d, int from = 0)
        {
            var p = Channels[i].Points;
            for (int j = from; j + 1 < p.Length; j++) if (SegmentDist(wx, wz, p[j], p[j + 1]) < d) return true;
            return false;
        }

        // Seas: the sea and its old shorelines
        if (MathF.Min(KrakenN.Metric(n, wpx, wpz), KrakenS.Metric(n, wpx, wpz)) < 1.05f
            || SegmentDist(wx, wz, StraitA, StraitB) < StraitHalfWidth * 2.5f) return R("KrakenBasin");
        if (Ligeia.Metric(n, wpx, wpz) < 1.1f) return R("LigeiaBasin");
        // Craters and domes, with their ejecta
        if (Dist(wx, wz, Soi.Cx, Soi.Cz) < Soi.R * 2.5f) return R("AdiriPlains");
        if (Dist(wx, wz, Selk.Cx, Selk.Cz) < Selk.R * 1.5f) return R("SelkCrater");
        if (Dist(wx, wz, Menrva.x, Menrva.z) < MenrvaR * 1.25f) return R("MenrvaCrater");
        if (Dist(wx, wz, Ganesa.x, Ganesa.z) < 350) return R("GanesaMacula");
        // Cryovolcanoes and their flows
        if (Dist(wx, wz, DoomMons.x, DoomMons.z) < DoomR || Dist(wx, wz, Erebor.x, Erebor.z) < EreborR
            || Dist(wx, wz, SotraPit.Cx, SotraPit.Cz) < SotraPit.A * 2 || Flows.Take(4).Any(f => NearFlow(f, 1.4f))) return R("SotraPatera");
        if (WinnipegPits.Any(p => Dist(wx, wz, p.x, p.z) < p.r * 2.5f)) return R("AdiriPlains");
        // River gorges, before the mountains they cut (their heads stay Mithrim's: the Roof of Titan and the pass are there)
        var roof = (MithrimA.x + RoofT * (MithrimB.x - MithrimA.x), MithrimA.z + RoofT * (MithrimB.z - MithrimA.z));
        if ((NearChannel(0, 140, 1) || NearChannel(1, 130, 1) || NearChannel(2, 130)) && Dist(wx, wz, roof.Item1, roof.Item2) > 250)
            return R("VidFlumina");
        // Labyrinth over dunes (the maze stands clear of them), then the dune sea
        if (SikunMask(n, wpx, wpz) > 0.08f) return R("SikunLabyrinthus");
        if (Belet.Metric(n, wpx, wpz) < 1.0f) return R("BeletDuneSea");
        // Uplands
        if (SegmentDist(wpx, wpz, MithrimA, MithrimB) < 420) return R("MithrimMontes");
        if (Smoothstep(420, 1050, wpx) * Smoothstep(-1500, -900, wpz) > 0.5f) return R("XanaduHighlands");
        return -1;
    }

    /// One piece of the deep mining map: a landform deposit, a corner sector or a patch, inside one named region.
    /// Fixed is its ore for deposits and corners, -1 for patches (their ore is picked by AssignPatchOres).
    sealed record OreUnit(int Region, int Fixed, string Name);

    /// Deep mining map: the landform deposits (OreShapes, each kept inside its named region), the corner regions cut
    /// into three around their landmark, the rest of every region cut into patches (k-means cells, so they come out
    /// even); then each patch gets an ore (AssignPatchOres). Returns the map and the ore per pixel.
    static (Image img, int[,] ore) DeepMiningMap(Noise n, int seed, List<Poi> pois, Image mission, List<Spawn> spawns)
    {
        const int S = RegionTexSize;
        int Ore(string id) => Array.FindIndex(DeepMining, d => d.Id == id) is var i && i >= 0 ? i
            : throw new InvalidOperationException($"no deep mining profile {id}");
        // Patch borders wiggle on a finer warp than the named regions'.
        (float x, float z) Warp(float wx, float wz) =>
            (wx + 70 * n.Fbm(wx / 300f + 41, wz / 300f, 3), wz + 70 * n.Fbm(wx / 300f, wz / 300f - 17, 3));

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
                        float dx = wx - sh.X, dz = wz - sh.Z, len = MathF.Max(MathF.Sqrt(dx * dx + dz * dz), 1e-3f);
                        inside = len < sh.R * (1 + 0.15f * n.Perlin(dx / len * 1.5f + i * 7.1f, dz / len * 1.5f - i * 3.3f));
                    }
                    else
                    {
                        float d = float.MaxValue;
                        for (int j = 0; j + 1 < sh.Line.Length; j++) d = MathF.Min(d, SegmentDist(wx, wz, sh.Line[j], sh.Line[j + 1]));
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
                for (int r = 1; r < NamedRegions.Length; r++) if (inRegion[i, r] > inRegion[i, best]) best = r;
                shapeRegion[i] = best;
                units.Add(new OreUnit(best, Ore(OreShapes[i].Ore), $"{OreShapes[i].Ore} deposit {i}"));
            }
            for (int row = 0; row < S; row++)
                for (int px = 0; px < S; px++)
                    if (shapeAt[px, row] >= 0 && shapeRegion[shapeAt[px, row]] != region[px, row]) shapeAt[px, row] = -1;
        }

        var rng = new Random(seed * 31 + 7);
        var seeds = new List<(int unit, float x, float z)>[NamedRegions.Length];
        for (int r = 0; r < NamedRegions.Length; r++)
        {
            seeds[r] = new();
            string key = NamedRegions[r].Key;
            if (!RegionOres.ContainsKey(key)) throw new InvalidOperationException($"no deep mining ores for {key}");
            var corner = OreCorners.FirstOrDefault(c => c.Region == key);
            (float x, float z) cq = default;
            if (corner != null)
            {
                // Three seeds evenly round the landmark (in warped space) put the patches' meeting point right on it.
                var poi = pois.Single(p => p.Key == corner.Poi);
                if (NamedIndex(n, poi.X, poi.Z) != r) throw new InvalidOperationException($"corner {corner.Poi} is not in {key}");
                cq = Warp(poi.X, poi.Z);
                foreach (var (deg, patchOre) in corner.Patches)
                {
                    float a = deg * MathF.PI / 180f;
                    seeds[r].Add((units.Count, cq.x + corner.Radius * MathF.Cos(a), cq.z + corner.Radius * MathF.Sin(a)));
                    units.Add(new OreUnit(r, Ore(patchOre), $"{corner.Poi} {patchOre}"));
                }
            }
            // Patches share out the ground the deposits leave.
            var pts = new List<(float x, float z)>();
            for (int row = 0; row < S; row++)
                for (int px = 0; px < S; px++)
                    if (region[px, row] == r && shapeAt[px, row] < 0
                        && (corner == null || Dist(q[px, row].x, q[px, row].z, cq.x, cq.z) > corner.Radius * 2.2f))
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
                        if (Dist(p.x, p.z, centres[i].x, centres[i].z) < Dist(p.x, p.z, centres[bi].x, centres[bi].z)) bi = i;
                    sum[bi] = (sum[bi].x + p.x, sum[bi].z + p.z, sum[bi].c + 1);
                }
                for (int i = 0; i < k; i++)
                    if (sum[i].c > 0) centres[i] = ((float)(sum[i].x / sum[i].c), (float)(sum[i].z / sum[i].c));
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
                    if (v != u) border[(Math.Min(u, v), Math.Max(u, v))] = border.GetValueOrDefault((Math.Min(u, v), Math.Max(u, v))) + 1;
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
                img[px, row, 0] = c.R / 255f; img[px, row, 1] = c.G / 255f; img[px, row, 2] = c.B / 255f;
            }

        // Each corner must show all three of its ores right round the landmark (nothing drawn over it).
        foreach (var c in OreCorners)
        {
            var poi = pois.Single(p => p.Key == c.Poi);
            var round = new SortedSet<string>();
            for (int a = 0; a < 16; a++)
            {
                float wx = poi.X + 48 * MathF.Cos(a * MathF.PI / 8), wz = poi.Z + 48 * MathF.Sin(a * MathF.PI / 8);
                int px = Math.Clamp((int)((wx + Half) * S / N), 0, S - 1), row = Math.Clamp(S - 1 - (int)((wz + Half) * S / N), 0, S - 1);
                round.Add(DeepMining[ore[px, row]].Id);
            }
            var want = new SortedSet<string>(c.Patches.Select(p => p.Ore));
            Log($"deep mining round {poi.Name}: {string.Join(", ", round)}");
            if (!round.SetEquals(want)) throw new InvalidOperationException($"corner {c.Poi} shows {string.Join(", ", round)}, want {string.Join(", ", want)}");
        }

        // Every named border must be an ore border, and no two pieces of one ore may run together, except
        // deposits of the same landform kind side by side (the Winnipeg pits).
        foreach (var ((a, b), len) in border)
        {
            if (unitOre[a] != unitOre[b]) continue;
            bool sameKind = units[a].Fixed >= 0 && units[b].Fixed >= 0 && units[a].Region == units[b].Region;
            if (!sameKind) throw new InvalidOperationException($"deep mining: {units[a].Name} and {units[b].Name} are both {DeepMining[unitOre[a]].Id} and meet over {len} px");
        }

        var (oreArea, patches) = OreStats(ore, mission);
        float playableArea = oreArea.Sum();
        for (int i = 0; i < DeepMining.Length; i++)
        {
            float share = 100f * oreArea[i] / playableArea, want = OreShare[DeepMining[i].Id];
            Log($"deep mining {DeepMining[i].Id}: {share:F1}% of the playable area (want {want:F1}%), {patches[i]} patches");
            if (patches[i] < 2) throw new InvalidOperationException($"deep mining {DeepMining[i].Id} turns up in {patches[i]} places, want at least 2");
            if (MathF.Abs(share - want) > OreShareTolerance)
                throw new InvalidOperationException($"deep mining {DeepMining[i].Id} covers {share:F1}%, want {want:F1}%");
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

    /// Small bits of a unit (a patch's tip a deposit cut off, a speck of a deposit) go to the unit of the same
    /// region they border most; so do whole patches left that small.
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
                        foreach (var (nx, ny) in new[] { (cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1) })
                            if (nx >= 0 && ny >= 0 && nx < S && ny < S && comp[nx, ny] < 0 && unitAt[nx, ny] == u)
                            {
                                comp[nx, ny] = id; stack.Push((nx, ny));
                            }
                    }
                    pieces.Add((u, list));
                }
            var largest = new Dictionary<int, int>();
            for (int i = 0; i < pieces.Count; i++)
                if (!largest.TryGetValue(pieces[i].unit, out int j) || pieces[j].px.Count < pieces[i].px.Count) largest[pieces[i].unit] = i;
            bool changed = false;
            foreach (var (piece, i) in pieces.Select((p, i) => (p, i)).OrderBy(t => t.p.px.Count))
            {
                if (piece.px.Count >= MinPatchPiece) break;
                // A deposit keeps its main piece however small: it is the landform's own.
                if (largest[piece.unit] == i && units[piece.unit].Fixed >= 0) continue;
                var touch = new Dictionary<int, int>();
                foreach (var (x, y) in piece.px)
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < S && ny < S && comp[nx, ny] != i)
                        {
                            int v = unitAt[nx, ny];
                            if (v != piece.unit && units[v].Region == units[piece.unit].Region) touch[v] = touch.GetValueOrDefault(v) + 1;
                        }
                if (touch.Count == 0) continue;
                int to = touch.MaxBy(kv => kv.Value).Key;
                foreach (var (x, y) in piece.px) unitAt[x, y] = to;
                changed = true;
            }
            if (!changed) return;
        }
    }

    /// Picks each patch's ore from its region's RegionOres so that no two touching units share an ore, the
    /// shares come out at OreShare, touching units share no element (OreElements) where it can be helped, each
    /// region shows as many different ores as it can, the BedOres regions keep their bed, and every ore turns up
    /// in at least two places. A local search from many seeded starts; the best layout wins.
    static int[] AssignPatchOres(List<OreUnit> units, double[] area, Dictionary<(int a, int b), int> border, Random rng, Func<string, int> oreOf)
    {
        int U = units.Count, O = DeepMining.Length;
        double total = area.Sum();
        var target = DeepMining.Select(d => (double)OreShare[d.Id]).ToArray();
        var allowed = units.Select(u => u.Fixed >= 0 ? new[] { u.Fixed } : RegionOres[NamedRegions[u.Region].Key].Select(oreOf).ToArray()).ToArray();
        var nbrs = Enumerable.Range(0, U).Select(_ => new List<int>()).ToArray();
        foreach (var ((a, b), len) in border)
            if (!(units[a].Fixed >= 0 && units[b].Fixed >= 0)) { nbrs[a].Add(b); nbrs[b].Add(a); }
        var free = Enumerable.Range(0, U).Where(u => units[u].Fixed < 0).ToArray();
        var own = NamedRegions.Select(r => BedOres.TryGetValue(r.Key, out var b) ? oreOf(b) : -1).ToArray();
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
                    if (v > u) c += o[v] == o[u] ? 10000 : alike[o[u], o[v]] ? 300 + 10 * border[(u, v)] : 0;
            }
            for (int i = 0; i < O; i++)
            {
                double d = Math.Abs(share[i] - target[i]);
                c += 50 * d * d + 20000 * Math.Max(0, d - 0.8 * OreShareTolerance) * Math.Max(0, d - 0.8 * OreShareTolerance);
                if (count[i] < 2) c += 500;
            }
            // The same ore twice in one region (deposits included) costs a little: variety first.
            var seen = new HashSet<(int r, int o)>();
            for (int u = 0; u < U; u++)
                if (!seen.Add((units[u].Region, o[u]))) c += 3;
            var ownArea = new double[NamedRegions.Length];
            for (int u = 0; u < U; u++) if (o[u] == own[units[u].Region]) ownArea[units[u].Region] += area[u];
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
                // Swapping two patches' ores keeps the shares and gets out of spots one change at a time cannot.
                for (int i = 0; i < free.Length && !improved; i++)
                    for (int j = i + 1; j < free.Length; j++)
                    {
                        int a = free[i], b = free[j];
                        if (o[a] == o[b] || !allowed[a].Contains(o[b]) || !allowed[b].Contains(o[a])) continue;
                        (o[a], o[b]) = (o[b], o[a]);
                        double c = Cost(o);
                        if (c < cost - 1e-9) { cost = c; improved = true; }
                        else (o[a], o[b]) = (o[b], o[a]);
                    }
            }
            return cost;
        }

        // Many random starts, then kicks: a few patches of the best layout changed at random and descended again.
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
                    Log($"deep mining: {units[u].Name} ({DeepMining[best[u]].Id}) touches {units[v].Name} ({DeepMining[best[v]].Id}) over {border[(u, v)]} px");
        for (int r = 0; r < NamedRegions.Length; r++)
        {
            var inR = Enumerable.Range(0, U).Where(u => units[u].Region == r && area[u] > 0).ToList();
            var has = inR.GroupBy(u => best[u]).OrderByDescending(g => g.Sum(u => area[u]))
                .Select(g => $"{DeepMining[g.Key].Id} {100 * g.Sum(u => area[u]) / regionArea[r]:F0}%");
            Log($"deep mining in {NamedRegions[r].Name}: {string.Join(", ", has)}");
            double ownPart = inR.Where(u => best[u] == own[r]).Sum(u => area[u]) / regionArea[r];
            if (own[r] >= 0 && ownPart < OwnOreShare - 0.02) problems.Add($"{DeepMining[own[r]].Id} covers only {100 * ownPart:F0}% of {NamedRegions[r].Name}");
        }
        if (problems.Count > 0) throw new InvalidOperationException("deep mining: " + string.Join("; ", problems));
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
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < S && ny < S && !seen[nx, ny] && ore[nx, ny] == o)
                        { seen[nx, ny] = true; stack.Push((nx, ny)); }
                }
                if (size > 40) patches[o]++;
            }
        return (area, patches);
    }

    sealed record Poi(string Key, string Name, string Description, float X, float Z, int R, int G, int B);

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
            if (float.IsNaN(at.Item1)) throw new InvalidOperationException("POI search found no candidate");
            return at;
        }
        float High(int x, int z) => h[x, z];
        float Low(int x, int z) => -h[x, z];

        var roof = ArgMax((x, z) => SegmentDist(x, z, MithrimA, MithrimB) < 350, High);
        var crest = ArgMax((x, z) => Dist(x, z, MegaDune.x, MegaDune.z) < 250, High);
        var tor = ArgMax((x, z) => x > 1000 && MathF.Abs(z) < 1100 && Dist(x, z, Selk.Cx, Selk.Cz) > 500, High);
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
        var breach = (Selk.Cx + Selk.R * 1.05f * MathF.Cos(breachA), Selk.Cz + Selk.R * 1.05f * MathF.Sin(breachA));
        // Menrva: the highest point of its rim, a massif of the inner ring, and the breach
        var rim = ArgMax((x, z) => Dist(x, z, Menrva.x, Menrva.z) is var d && d > MenrvaR * 0.92f && d < MenrvaR * 1.08f
            && Dist(x, z, 253, 1196) > 150, High);
        var innerRing = ArgMax((x, z) => Dist(x, z, Menrva.x, Menrva.z) is var d && d > MenrvaR * 0.35f && d < MenrvaR * 0.55f, High);
        float mbA = MenrvaBreachDeg * MathF.PI / 180f;
        var menrvaBreach = (Menrva.x + MenrvaR * MathF.Cos(mbA), Menrva.z + MenrvaR * MathF.Sin(mbA));
        var throat = ((StraitA.x + StraitB.x) / 2, (StraitA.z + StraitB.z) / 2);
        var pass = (MithrimA.x + MithrimPassT * (MithrimB.x - MithrimA.x), MithrimA.z + MithrimPassT * (MithrimB.z - MithrimA.z));
        // Points on Mayda in its own frame (u along, v across; 1 on the coast)
        (float x, float z) OnMayda(float u, float v)
        {
            float r = Mayda.RotDeg * MathF.PI / 180f, c = MathF.Cos(r), s = MathF.Sin(r);
            return (Mayda.Cx + u * Mayda.A * c - v * Mayda.B * s, Mayda.Cz + u * Mayda.A * s + v * Mayda.B * c);
        }
        var ligeiaDeep = ArgMax((x, z) => Dist(x, z, LigeiaDeepAt.x, LigeiaDeepAt.z) < 200, Low);
        // A lone butte out on the plain in front of the labyrinth's worn-back eastern escarpment: the point that
        // stands highest over everything 75 m around it.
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
                "A cracked sheet of frozen impact melt on the crater floor", (Selk.Cx - 110, Selk.Cz + 40)),
            ("SelkBreach", "Selk Breach",
                "An easy way into Selk, through a river-cut gap in its rim", breach),
            ("DragonflyField", "Dragonfly Field",
                "Wide, flat interdunes where Dragonfly set down", field),
            ("KsaCrater", "Ksa Crater",
                "A young, sharp crater the dunes have not yet buried", (Ksa.Cx, Ksa.Cz)),
            ("SoiCrater", "Soi Crater",
                "A lone small crater out on the Adiri Plains", (Soi.Cx, Soi.Cz)),
            ("WinnipegPits", "Winnipeg Lacus",
                "Deep methane lakes, each inside a raised rim", (WinnipegPits[0].x, WinnipegPits[0].z)),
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
                "Sheer sea cliffs with rock stacks standing offshore", OnMayda(MaydaCliffsU, 0.92f)),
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
            // The discovery popup shows the description on one line; longer text runs off the screen.
            if (p.Desc.Length > 60)
                throw new InvalidOperationException($"POI {p.Key} description is {p.Desc.Length} characters, keep it to 60");
            foreach (var s in spawns)
                if (Dist(p.At.x, p.At.z, s.X, s.Z) < PoiRadius * 2.5f)
                    throw new InvalidOperationException($"POI {p.Key} is on top of spawn {s.Key}");
            foreach (var q in pois)
                if (Dist(p.At.x, p.At.z, q.X, q.Z) < PoiRadius * 2.5f)
                    throw new InvalidOperationException($"POI {p.Key} overlaps {q.Key}");
            // Unique colour per POI; black means none.
            if ((i + 1) * 8 > 255) throw new InvalidOperationException("too many POIs for their colours");
            pois.Add(new Poi(p.Key, p.Name, p.Desc, MathF.Round(p.At.x), MathF.Round(p.At.z), (i + 1) * 8, 200, 255 - (i + 1) * 8));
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
                        img[px, row, 0] = p.R / 255f; img[px, row, 1] = p.G / 255f; img[px, row, 2] = p.B / 255f;
                    }
            }
        return img;
    }

    sealed record Spawn(string Key, string Name, string Description, float X, float Z, float Roughness, float Height);

    /// Start locations sit in dramatic places; each gets a small levelled pad so a base can go down.
    /// Low = search the lowest ground within 150 m (a canyon floor) instead of using the point as given.
    sealed record SpawnSite(string Key, string Name, string Description, float X, float Z, float Pad, bool Low = false);

    static readonly SpawnSite[] SpawnSites =
    {
        new("MaydaInsula", "Mayda Insula",
            "A rugged upland bench on Mayda Insula, with Kraken Mare on every side and the Elivagar delta across the water.",
            -975, -75, 32),
        new("LigeiaShore", "Ligeia Shore",
            "A terrace on the north shore of Ligeia Mare, the Magic Islands offshore and Ksa Crater on the heights behind.", 1300, 1400, 36),
        new("WinnipegPits", "Winnipeg Pits",
            "An open plain among the deep methane pits of Winnipeg Lacus, below the broken south rim of Menrva.", -160, 525, 32),
        new("SelkCrater", "Selk Crater",
            "The cracked melt sheet on the floor of Selk Crater, walled in by its terraced rim.", 1360, -470, 40),
        new("DragonflyFields", "Dragonfly Fields",
            "Sandy interdunes at the edge of the Belet Dune Sea where Dragonfly set down, within reach of Selk and Soi craters.",
            880, -1170, 40),
        // West flank of Doom Mons, past the end of its short 192-degree lobe and between the long 160 and 218 lobes.
        new("DoomFlank", "Doom Mons Flank",
            "A bench on the west flank of Doom Mons between frozen slush flows, the summit caldera above and the Winnipeg pits below.",
            275, 395, 36),
    };

    static List<SpawnSite> ResolveSpawnSites(float[,] raw)
    {
        var list = new List<SpawnSite>();
        foreach (var s in SpawnSites)
        {
            if (!s.Low) { list.Add(s); continue; }
            float best = float.MaxValue, bx = s.X, bz = s.Z;
            for (float dx = -150; dx <= 150; dx += 4)
                for (float dz = -150; dz <= 150; dz += 4)
                {
                    if (dx * dx + dz * dz > 150 * 150) continue;
                    int x = (int)(s.X + dx) + Half, z = (int)(s.Z + dz) + Half;
                    // lowest ground that also has some room around it
                    float v = raw[x, z] + 0.5f * Roughness(raw, s.X + dx, s.Z + dz);
                    if (v < best) { best = v; bx = s.X + dx; bz = s.Z + dz; }
                }
            list.Add(s with { X = MathF.Round(bx), Z = MathF.Round(bz) });
        }
        return list;
    }

    /// Levels a disc to the median height of its centre. The flat core reaches 0.6 of the radius (at least 24 m);
    /// past it the ground is cut or filled to at most PadBankSlope, so the bank runs out into the hillside wherever
    /// it meets it. On a flank that makes a bench cut into the slope with a talus bank below, not a disc standing
    /// on walls: a fixed-width blend left Doom Mons Flank's pad on 18 m walls at 60 degrees.
    static void Pad(float[,] h, float wx, float wz, float radius)
    {
        int cx = (int)wx + Half, cz = (int)wz + Half, r = (int)radius;
        var core = new List<float>();
        for (int dx = -r / 2; dx <= r / 2; dx++)
            for (int dz = -r / 2; dz <= r / 2; dz++)
                if (dx * dx + dz * dz <= r * r / 4) core.Add(h[cx + dx, cz + dz]);
        core.Sort();
        float target = core[core.Count / 2];
        float flat = Math.Max(radius * 0.6f, 24), bank = MathF.Tan(PadBankSlope * MathF.PI / 180f);
        const int reach = 160; // far enough for any bank to meet the ground; checked below
        for (int dx = -reach; dx <= reach; dx++)
            for (int dz = -reach; dz <= reach; dz++)
            {
                float d = MathF.Sqrt(dx * dx + dz * dz);
                if (d > reach) continue;
                int x = cx + dx, z = cz + dz;
                // The bank steepens over its first 8 m, so the pad's edge is a rounded lip rather than a crease.
                float e = MathF.Max(0, d - flat), rise = bank * (e < 8 ? e * e / 16 : e - 4);
                float v = Math.Clamp(h[x, z], target - rise, target + rise);
                if (d > reach - 2 && MathF.Abs(v - h[x, z]) > 0.01f)
                    throw new InvalidOperationException($"spawn pad bank at ({wx},{wz}) does not meet the ground within {reach} m");
                h[x, z] = v;
            }
    }

    /// Steepest cut or fill round a spawn pad, in degrees: talus, well under the 55 degree cap.
    const float PadBankSlope = 40;

    static List<Spawn> FindSpawns(float[,] h, Image mission, List<SpawnSite> sites)
    {
        var list = new List<Spawn>();
        foreach (var s in sites)
        {
            if (!IsPlayable(mission, s.X, s.Z)) throw new InvalidOperationException($"spawn {s.Key} is outside the playable area");
            float rough = Roughness(h, s.X, s.Z);
            if (rough > 1.5f) throw new InvalidOperationException($"spawn {s.Key} is not flat enough ({rough:F1} m)");
            list.Add(new Spawn(s.Key, s.Name, s.Description, MathF.Round(s.X), MathF.Round(s.Z), rough, h[(int)s.X + Half, (int)s.Z + Half]));
        }
        return list;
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

    /// Hillshade of a square of side extent (m) centred on world (cx, cz), north up.
    static Image Relief(float[,] h, float cx, float cz, float extent, int size)
    {
        var img = new Image(size, size, 3);
        var light = Normalize(-1, 1, 1.0f);
        float m = extent / size;
        for (int py = 0; py < size; py++)
            for (int px = 0; px < size; px++)
            {
                int x = Math.Clamp((int)(cx - extent / 2 + px * m) + Half, 1, N - 2);
                int z = Math.Clamp((int)(cz + extent / 2 - py * m) + Half, 1, N - 2);
                float dx = (h[x + 1, z] - h[x - 1, z]) / 2, dz = (h[x, z + 1] - h[x, z - 1]) / 2;
                var nrm = Normalize(-dx * 1.5f, -dz * 1.5f, 1);
                float shade = Math.Clamp(nrm.x * light.x + nrm.y * light.y + nrm.z * light.z, 0, 1);
                float elev = Math.Clamp((h[x, z] - 30) / 260f, 0, 1);
                float v = 0.15f + 0.7f * shade;
                img[px, py, 0] = v * (0.75f + 0.25f * elev); img[px, py, 1] = v * (0.8f + 0.1f * elev); img[px, py, 2] = v * (1.0f - 0.2f * elev);
            }
        return img;
    }

    /// Relief with the liquid the game will draw: dark where its surface is above the ground, deeper = darker.
    static Image WaterRelief(float[,] h, float[,] water, float cx, float cz, float extent, int size)
    {
        var img = Relief(h, cx, cz, extent, size);
        float m = extent / size;
        for (int py = 0; py < size; py++)
            for (int px = 0; px < size; px++)
            {
                float wx = cx - extent / 2 + px * m, wz = cz + extent / 2 - py * m;
                int x = Math.Clamp((int)wx + Half, 0, N - 1), z = Math.Clamp((int)wz + Half, 0, N - 1);
                float depth = Water.SurfaceAt(water, wx, wz) - h[x, z];
                if (depth <= 0) continue;
                float a = 0.55f + 0.4f * Math.Clamp(depth / 15f, 0, 1);
                float[] liquid = { 0.16f, 0.11f, 0.05f };
                for (int c = 0; c < 3; c++) img[px, py, c] = img[px, py, c] * (1 - a) + liquid[c] * a;
            }
        return img;
    }

    /// Minimap tinted by named region; liquid methane in solid blue (darker = deeper) with a white shoreline;
    /// POIs yellow and numbered, spawns red as S1.., with a legend naming each on the right.
    static Image Overview(float[,] h, float[,] water, Image named, List<Poi> pois, List<Spawn> spawns)
    {
        var mini = Minimap(h);
        var img = new Image(512, 512, 3);
        var depth = new float[512, 512];
        for (int y = 0; y < 512; y++)
            for (int x = 0; x < 512; x++)
            {
                float wx = x * 8 + 4 - Half, wz = (511 - y) * 8 + 4 - Half;
                depth[x, y] = Water.SurfaceAt(water, wx, wz) - h[(int)wx + Half, (int)wz + Half];
            }
        for (int y = 0; y < 512; y++)
            for (int x = 0; x < 512; x++)
            {
                float d = depth[x, y];
                if (d > 0)
                {
                    bool shore = false;
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y), (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < 512 && ny < 512 && depth[nx, ny] <= 0) shore = true;
                    float t = Math.Clamp(d / 20f, 0, 1);
                    float[] col = shore ? new[] { 0.92f, 0.97f, 1f } : new[] { Lerp(0.25f, 0.04f, t), Lerp(0.55f, 0.16f, t), Lerp(0.95f, 0.5f, t) };
                    for (int c = 0; c < 3; c++) img[x, y, c] = col[c];
                    continue;
                }
                for (int c = 0; c < 3; c++)
                    img[x, y, c] = mini[x, y, c] * 0.7f + named[x, y, c] * 0.3f;
            }
        // Doubled map with numbered markers (spawns S1.., POIs 1..) and a legend panel on the right.
        const int scale = 2, mapPx = 512 * scale, panelW = 470, line = 18;
        var outImg = new Image(mapPx + panelW, mapPx, 3);
        for (int y = 0; y < mapPx; y++)
            for (int x = 0; x < mapPx + panelW; x++)
                for (int c = 0; c < 3; c++)
                    outImg[x, y, c] = x < mapPx ? img[x / scale, y / scale, c] : 0.12f;

        var spawnCol = (1f, 0.25f, 0.2f);
        var poiCol = (1f, 0.9f, 0.1f);
        var white = (0.95f, 0.95f, 0.95f);
        void Marker(int px, int py, (float r, float g, float b) col, int size)
        {
            for (int dy = -size - 1; dy <= size + 1; dy++)
                for (int dx = -size - 1; dx <= size + 1; dx++)
                {
                    int x = px + dx, y = py + dy;
                    if (x < 0 || y < 0 || x >= outImg.Width || y >= mapPx) continue;
                    bool rim = Math.Abs(dx) > size || Math.Abs(dy) > size;
                    outImg[x, y, 0] = rim ? 0.05f : col.r; outImg[x, y, 1] = rim ? 0.05f : col.g; outImg[x, y, 2] = rim ? 0.05f : col.b;
                }
        }
        (int x, int y) ToPx(float wx, float wz) => ((int)((wx + Half) / 8 * scale), mapPx - 1 - (int)((wz + Half) / 8 * scale));
        void OnMap(float wx, float wz, string label, (float r, float g, float b) col, int size)
        {
            var (px, py) = ToPx(wx, wz);
            Marker(px, py, col, size);
            // label to the right, or to the left near the east edge
            int w = PixelFont.Measure(label, 2);
            int lx = px + size + 4 + w < mapPx ? px + size + 4 : px - size - 4 - w;
            PixelFont.Draw(outImg, lx, py - PixelFont.GlyphH, label, 2, col, outline: true);
        }
        for (int i = 0; i < pois.Count; i++) OnMap(pois[i].X, pois[i].Z, $"{i + 1}", poiCol, 4);
        for (int i = 0; i < spawns.Count; i++) OnMap(spawns[i].X, spawns[i].Z, $"S{i + 1}", spawnCol, 6);

        int maxChars = (panelW - 70) / ((PixelFont.GlyphW + 1) * 2);
        string Fit(string t) => t.Length <= maxChars ? t : t[..(maxChars - 2)] + "..";
        int ly = 14, lx0 = mapPx + 16;
        void Heading(string t) { PixelFont.Draw(outImg, lx0, ly, t, 2, white); ly += line + 6; }
        void Entry(string id, string name, (float r, float g, float b) col)
        {
            PixelFont.Draw(outImg, lx0, ly, id, 2, col);
            PixelFont.Draw(outImg, lx0 + 48, ly, Fit(name), 2, white);
            ly += line;
        }
        Heading("SPAWNS");
        for (int i = 0; i < spawns.Count; i++) Entry($"S{i + 1}", spawns[i].Name, spawnCol);
        ly += 12;
        Heading("POINTS OF INTEREST");
        for (int i = 0; i < pois.Count; i++) Entry($"{i + 1}", pois[i].Name, poiCol);
        ly += 12;
        // the map is tinted by the named region colour; a swatch of each tint, over the mean ground colour
        var ground = new float[3];
        for (int y = 0; y < 512; y++)
            for (int x = 0; x < 512; x++)
                for (int c = 0; c < 3; c++) ground[c] += mini[x, y, c] / (512 * 512);
        void Swatch(NamedRegion r, string name)
        {
            float[] col = { r.R / 255f, r.G / 255f, r.B / 255f };
            for (int y = ly; y < ly + 14; y++)
                for (int x = lx0; x < lx0 + 32; x++)
                    for (int c = 0; c < 3; c++) outImg[x, y, c] = ground[c] * 0.7f + col[c] * 0.3f;
            PixelFont.Draw(outImg, lx0 + 48, ly, Fit(name), 2, white);
            ly += line;
        }
        Heading("NAMED REGIONS");
        foreach (var r in NamedRegions) Swatch(r, r.Name);
        Swatch(Outlands[0], "OUTLANDS (GREYS)");
        ly += 12;
        PixelFont.Draw(outImg, lx0, Math.Max(ly, mapPx - 30), "BLUE: LIQUID METHANE", 2, (0.4f, 0.65f, 1f));
        return outImg;
    }

    /// The named region image split back into regions: region index per pixel (named regions, then outlands),
    /// liquid methane per pixel, pixel count per region, and each pixel's distance in pixels to another region.
    static (NamedRegion[] regions, int[,] idx, bool[,] wet, int[] count, float[,] dist) RegionLayout(float[,] h, float[,] water, Image named)
    {
        const int size = RegionTexSize;
        var regions = NamedRegions.Concat(Outlands).ToArray();
        int Index(int x, int y)
        {
            int r = (int)MathF.Round(named[x, y, 0] * 255), g = (int)MathF.Round(named[x, y, 1] * 255), b = (int)MathF.Round(named[x, y, 2] * 255);
            for (int i = 0; i < regions.Length; i++)
                if (regions[i].R == r && regions[i].G == g && regions[i].B == b) return i;
            throw new InvalidOperationException($"named region colour {r},{g},{b} is not in the region list");
        }
        var idx = new int[size, size];
        var wet = new bool[size, size];
        var count = new int[regions.Length];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                idx[x, y] = Index(x, y);
                count[idx[x, y]]++;
                float wx = x * 8 + 4 - Half, wz = (size - 1 - y) * 8 + 4 - Half;
                wet[x, y] = Water.SurfaceAt(water, wx, wz) - h[(int)wx + Half, (int)wz + Half] > 0.3f;
            }

        // distance of each pixel to the nearest other region (chamfer distance, two passes)
        var dist = new float[size, size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool border = x == 0 || y == 0 || x == size - 1 || y == size - 1
                    || idx[x - 1, y] != idx[x, y] || idx[x + 1, y] != idx[x, y] || idx[x, y - 1] != idx[x, y] || idx[x, y + 1] != idx[x, y];
                dist[x, y] = border ? 0 : float.MaxValue;
            }
        for (int y = 1; y < size; y++)
            for (int x = 1; x < size - 1; x++)
                dist[x, y] = MathF.Min(dist[x, y], MathF.Min(MathF.Min(dist[x - 1, y], dist[x, y - 1]) + 1,
                    MathF.Min(dist[x - 1, y - 1], dist[x + 1, y - 1]) + 1.414f));
        for (int y = size - 2; y >= 0; y--)
            for (int x = size - 2; x > 0; x--)
                dist[x, y] = MathF.Min(dist[x, y], MathF.Min(MathF.Min(dist[x + 1, y], dist[x, y + 1]) + 1,
                    MathF.Min(dist[x + 1, y + 1], dist[x - 1, y + 1]) + 1.414f));
        return (regions, idx, wet, count, dist);
    }

    /// Teleport target in the middle of each named region: the dry point farthest from its borders.
    static List<(string Name, float X, float Z)> RegionCentres(float[,] h, float[,] water, Image named)
    {
        const int size = RegionTexSize;
        var (_, idx, wet, _, dist) = RegionLayout(h, water, named);
        var best = new (int x, int y, float d)[NamedRegions.Length];
        for (int i = 0; i < best.Length; i++) best[i].d = -1;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (idx[x, y] < NamedRegions.Length && !wet[x, y] && dist[x, y] > best[idx[x, y]].d)
                    best[idx[x, y]] = (x, y, dist[x, y]);
        return NamedRegions.Select((r, i) =>
        {
            if (best[i].d < 0) throw new InvalidOperationException($"named region {r.Name} has no dry ground");
            var (wx, wz) = RegionPixelToWorld(best[i].x, best[i].y, size);
            return (r.Name, wx + 4, wz + 4); // pixel centre
        }).ToList();
    }

    /// Named region map: the minimap shaded in each region's colour, region borders dark, the shoreline of the
    /// liquid methane white, the area outside the mission boundary (the outlands) dimmed, each region numbered at
    /// the point deepest inside it, spawns marked, and a legend of numbers, names and shares of the playable area.
    static Image NamedRegionPreview(float[,] h, float[,] water, Image named, List<Spawn> spawns)
    {
        const int size = RegionTexSize, scale = 2, mapPx = size * scale, panelW = 470, line = 19;
        var (regions, idx, wet, count, dist) = RegionLayout(h, water, named);
        // Label spot: the pixel of each region farthest from any other region...
        // ...and clear of the spawn markers, so a number never sits on one.
        var spawnPx = spawns.Select(s => ((s.X + Half) / 8, size - 1 - (s.Z + Half) / 8)).ToArray();
        var spot = new (int x, int y, float d)[regions.Length];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float score = dist[x, y];
                foreach (var (sx, sy) in spawnPx) score = MathF.Min(score, Dist(x, y, sx, sy) - 8);
                if (score > spot[idx[x, y]].d) spot[idx[x, y]] = (x, y, score);
            }

        var mini = Minimap(h);
        var img = new Image(mapPx + panelW, mapPx, 3);
        for (int y = 0; y < mapPx; y++)
            for (int x = 0; x < mapPx + panelW; x++)
            {
                if (x >= mapPx) { for (int c = 0; c < 3; c++) img[x, y, c] = 0.12f; continue; }
                int sx = x / scale, sy = y / scale;
                int nx = Math.Min(size - 1, sx + (x % scale == scale - 1 ? 1 : 0)), ny = Math.Min(size - 1, sy + (y % scale == scale - 1 ? 1 : 0));
                bool edge = idx[nx, sy] != idx[sx, sy] || idx[sx, ny] != idx[sx, sy];
                bool shore = wet[nx, sy] != wet[sx, sy] || wet[sx, ny] != wet[sx, sy];
                var reg = regions[idx[sx, sy]];
                bool outland = idx[sx, sy] >= NamedRegions.Length;
                float shade = mini[sx, sy, 0]; // grey relief, 0.25..1
                float[] col = { reg.R / 255f, reg.G / 255f, reg.B / 255f };
                for (int c = 0; c < 3; c++)
                {
                    float v = col[c] * (0.35f + 0.85f * shade);
                    if (wet[sx, sy]) v = v * 0.55f + new[] { 0.10f, 0.22f, 0.50f }[c] * 0.45f;
                    if (outland) v *= 0.5f;
                    img[x, y, c] = edge ? 0.04f : shore ? 0.92f : Math.Clamp(v, 0, 1);
                }
            }

        var white = (0.95f, 0.95f, 0.95f);
        var spawnCol = (1f, 0.25f, 0.2f);
        for (int i = 0; i < NamedRegions.Length; i++)
        {
            string label = $"{i + 1}";
            int w = PixelFont.Measure(label, 3);
            PixelFont.Draw(img, spot[i].x * scale - w / 2, spot[i].y * scale - PixelFont.GlyphH * 3 / 2, label, 3, white, outline: true);
        }
        for (int i = 0; i < spawns.Count; i++)
        {
            int px = (int)((spawns[i].X + Half) / 8 * scale), py = mapPx - 1 - (int)((spawns[i].Z + Half) / 8 * scale);
            for (int dy = -5; dy <= 5; dy++)
                for (int dx = -5; dx <= 5; dx++)
                {
                    int x = px + dx, y = py + dy;
                    if (x < 0 || y < 0 || x >= mapPx || y >= mapPx) continue;
                    bool rim = Math.Abs(dx) > 4 || Math.Abs(dy) > 4;
                    img[x, y, 0] = rim ? 0.05f : 1f; img[x, y, 1] = rim ? 0.05f : 0.25f; img[x, y, 2] = rim ? 0.05f : 0.2f;
                }
            string label = $"S{i + 1}";
            int w = PixelFont.Measure(label, 2);
            int lx = px + 9 + w < mapPx ? px + 9 : px - 9 - w;
            PixelFont.Draw(img, lx, py - PixelFont.GlyphH, label, 2, spawnCol, outline: true);
        }

        int playable = 0;
        for (int i = 0; i < NamedRegions.Length; i++) playable += count[i];
        int ly = 14, lx0 = mapPx + 16;
        void Swatch(NamedRegion r)
        {
            for (int y = ly; y < ly + 14; y++)
                for (int x = lx0 + 36; x < lx0 + 60; x++) { img[x, y, 0] = r.R / 255f; img[x, y, 1] = r.G / 255f; img[x, y, 2] = r.B / 255f; }
        }
        PixelFont.Draw(img, lx0, ly, "NAMED REGIONS", 2, white); ly += line + 6;
        for (int i = 0; i < NamedRegions.Length; i++)
        {
            var r = NamedRegions[i];
            PixelFont.Draw(img, lx0, ly, $"{i + 1}", 2, white);
            Swatch(r);
            PixelFont.Draw(img, lx0 + 70, ly, $"{r.Name} {100f * count[i] / playable:F0} PCT", 2, white);
            ly += line;
        }
        ly += 12;
        PixelFont.Draw(img, lx0, ly, "OUTSIDE THE MISSION AREA", 2, white); ly += line + 6;
        for (int i = NamedRegions.Length; i < regions.Length; i++)
        {
            Swatch(regions[i]);
            PixelFont.Draw(img, lx0 + 70, ly, regions[i].Name, 2, white);
            ly += line;
        }
        ly += 12;
        PixelFont.Draw(img, lx0, ly, "RED S1..: SPAWNS", 2, spawnCol); ly += line;
        PixelFont.Draw(img, lx0, ly, "BLUE TINT: LIQUID METHANE", 2, (0.4f, 0.65f, 1f));
        return img;
    }

    /// Minimap tinted by deep mining profile, profile borders in black, named-region borders faint,
    /// POIs and spawns marked by number, and a legend of the profiles.
    static Image DeepMiningPreview(float[,] h, Image deep, int[,] ores, Image named, Image mission, List<Poi> pois, List<Spawn> spawns)
    {
        var mini = Minimap(h);
        const int scale = 2, mapPx = RegionTexSize * scale, panelW = 470, line = 19;
        var img = new Image(mapPx + panelW, mapPx, 3);
        bool Differs(Image src, int x0, int y0, int x1, int y1)
        {
            if (x1 < 0 || y1 < 0 || x1 >= RegionTexSize || y1 >= RegionTexSize) return false;
            for (int c = 0; c < 3; c++) if (MathF.Abs(src[x0, y0, c] - src[x1, y1, c]) > 0.01f) return true;
            return false;
        }
        for (int y = 0; y < mapPx; y++)
            for (int x = 0; x < mapPx + panelW; x++)
            {
                if (x >= mapPx) { for (int c = 0; c < 3; c++) img[x, y, c] = 0.12f; continue; }
                int sx = x / scale, sy = y / scale;
                // borders on the right and bottom edge of each source pixel
                int nx = (x % scale == scale - 1) ? sx + 1 : sx, ny = (y % scale == scale - 1) ? sy + 1 : sy;
                bool edge = (nx != sx || ny != sy) && (Differs(deep, sx, sy, nx, sy) || Differs(deep, sx, sy, sx, ny));
                bool namedEdge = (nx != sx || ny != sy) && (Differs(named, sx, sy, nx, sy) || Differs(named, sx, sy, sx, ny));
                for (int c = 0; c < 3; c++)
                    img[x, y, c] = edge ? 0.02f : namedEdge ? 0.85f : mini[sx, sy, c] * 0.45f + deep[sx, sy, c] * 0.55f;
            }

        var spawnCol = (1f, 0.25f, 0.2f);
        var poiCol = (1f, 1f, 1f);
        var white = (0.95f, 0.95f, 0.95f);
        void Marker(int px, int py, (float r, float g, float b) col, int size)
        {
            for (int dy = -size - 1; dy <= size + 1; dy++)
                for (int dx = -size - 1; dx <= size + 1; dx++)
                {
                    int x = px + dx, y = py + dy;
                    if (x < 0 || y < 0 || x >= mapPx || y >= mapPx) continue;
                    bool rim = Math.Abs(dx) > size || Math.Abs(dy) > size;
                    img[x, y, 0] = rim ? 0.05f : col.r; img[x, y, 1] = rim ? 0.05f : col.g; img[x, y, 2] = rim ? 0.05f : col.b;
                }
        }
        void OnMap(float wx, float wz, string label, (float r, float g, float b) col, int size)
        {
            int px = (int)((wx + Half) / 8 * scale), py = mapPx - 1 - (int)((wz + Half) / 8 * scale);
            Marker(px, py, col, size);
            int w = PixelFont.Measure(label, 2);
            int lx = px + size + 4 + w < mapPx ? px + size + 4 : px - size - 4 - w;
            PixelFont.Draw(img, lx, py - PixelFont.GlyphH, label, 2, col, outline: true);
        }
        for (int i = 0; i < pois.Count; i++) OnMap(pois[i].X, pois[i].Z, $"{i + 1}", poiCol, 3);
        for (int i = 0; i < spawns.Count; i++) OnMap(spawns[i].X, spawns[i].Z, $"S{i + 1}", spawnCol, 5);

        int ly = 14, lx0 = mapPx + 16;
        PixelFont.Draw(img, lx0, ly, "DEEP MINING", 2, white); ly += line + 6;
        var (area, patches) = OreStats(ores, mission);
        float total = area.Sum();
        for (int k = 0; k < DeepMining.Length; k++)
        {
            var d = DeepMining[k];
            for (int y = ly; y < ly + 14; y++)
                for (int x = lx0; x < lx0 + 30; x++)
                { img[x, y, 0] = d.R / 255f; img[x, y, 1] = d.G / 255f; img[x, y, 2] = d.B / 255f; }
            PixelFont.Draw(img, lx0 + 42, ly, $"{d.Id.ToUpperInvariant()} {100f * area[k] / total:F0} PCT X{patches[k]}", 2, white);
            ly += line;
        }
        ly += 12;
        PixelFont.Draw(img, lx0, ly, "CORNERS", 2, white); ly += line + 6;
        foreach (var c in OreCorners)
        {
            int i = pois.FindIndex(p => p.Key == c.Poi);
            PixelFont.Draw(img, lx0, ly, $"{i + 1} {pois[i].Name.ToUpperInvariant()}", 2, white);
            ly += line;
        }
        ly += 12;
        PixelFont.Draw(img, lx0, ly, "BLACK: PROFILE BORDER", 2, white); ly += line;
        PixelFont.Draw(img, lx0, ly, "WHITE: NAMED REGION BORDER", 2, white);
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
            sb.AppendLine($"<!-- {p.Name}: teleport {p.X} {p.Z} -->");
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

    /// Console commands to jump to each POI and spawn, numbered as on overview.png, each in its own code block
    /// so it copies in one click. The game's teleport takes world x and z (it calls the second one y) and finds
    /// the ground itself.
    static string Teleports(List<Poi> pois, List<Spawn> spawns, List<(string Name, float X, float Z)> regions)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# TitanVT teleports");
        sb.AppendLine();
        sb.AppendLine("Paste into the game console. Spawn and POI numbers match `overview.png`, region numbers `named_regions.png`.");
        void Section(string title, IEnumerable<(string label, string name, float x, float z)> rows)
        {
            sb.AppendLine();
            sb.AppendLine($"## {title}");
            foreach (var (label, name, x, z) in rows)
            {
                sb.AppendLine();
                sb.AppendLine($"**{label} {name}**");
                sb.AppendLine("```");
                sb.AppendLine($"teleport {x} {z}");
                sb.AppendLine("```");
            }
        }
        Section("Spawns", spawns.Select((s, i) => ($"S{i + 1}", s.Name, s.X, s.Z)));
        Section("Points of interest", pois.Select((p, i) => ($"{i + 1}", p.Name, p.X, p.Z)));
        Section("Named regions (middle, on dry ground)", regions.Select((r, i) => ($"{i + 1}", r.Name, r.X, r.Z)));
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
