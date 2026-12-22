using TitanVT.Sea.Simulation;
using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

/// Builds the TitanVT world: terrain chunks, macro textures, minimap and region maps.
///
/// Coordinates: world x / z in metres, -2048..2048, north = +z. Column (x, z) of the height array
/// is world (x - 2048, z - 2048). All images are written north-up (top row = +z), which is how the
/// game samples them (RegionManager.TryGetRegionAtWorldPosition, terrain macro UVs).
public static partial class Generator
{
  const int N = Voxel.WorldSize;
  const int Half = N / 2;
  const int RegionTexSize = 512;

  /// Everything is shaped and classed in the heights the constants here use; only what the game
  /// reads (the chunks, the sea file, the importer export) is lifted by this. The game seeds ore
  /// in 32 m vein clusters from 96 m below the player, and the clusters under y = 0 take the key
  /// of the real one at y 0-31 (the key is clamped into the world), so that layer never gets ore.
  /// Lifted, the deepest sea floor stands well into the 32-63 m cluster.
  public const float WorldLift = 30;

  /// Lowest ground the game may see: a whole cluster above the dead 0-31 m layer's top, so the
  /// floor's cluster holds enough ground for the usual number of veins.
  const float MinShippedGround = 40;

  static float[,] Lift(float[,] a)
  {
    var b = new float[a.GetLength(0), a.GetLength(1)];
    Parallel.For(0, a.GetLength(0), x =>
    {
      // NaN (dry) stays NaN
      for (int z = 0; z < a.GetLength(1); z++) b[x, z] = a[x, z] + WorldLift;
    });
    return b;
  }

  /// Generates into a staging folder and only replaces the world's files (and the previews) once
  /// every step and check has passed, so a failed run leaves the world as it was instead of half
  /// new and half old.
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

  /// Moves everything generated into place: the staged preview folder into the previews, the rest
  /// into the world. All files are first copied next to their targets, then renamed over them,
  /// which keeps the window in which a failure could mix old and new files short. Terrain chunks
  /// the new run did not write are removed.
  static void Publish(string staging, string worldDir, string preview)
  {
    string stagedPreview = Path.Combine(staging, "preview");
    var moves = Directory.GetFiles(staging, "*", SearchOption.AllDirectories).Select(src =>
    {
      string rel = Path.GetRelativePath(stagedPreview, src);
      bool isPreview = !rel.StartsWith("..") && !Path.IsPathRooted(rel);
      string dst = isPreview
        ? Path.Combine(preview, rel)
        : Path.Combine(worldDir, Path.GetRelativePath(staging, src));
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
    var fresh = moves.Select(m => Path.GetFullPath(m.dst))
      .ToHashSet(StringComparer.OrdinalIgnoreCase);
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
    // Rivers run down through the old shorelines and end where their course reaches the flat
    // sea floor.
    var courses = Courses(noise).Select(c => c with
    {
      Pts = c.Pts.TakeWhile(p => BasinAt(noise, p.x, p.z) < 0.97f).ToList()
    }).ToList();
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
    var rivers = GradeBeds(noise, raw, courses);

    var wear = WornWalls(noise, courses);
    var talus = Talus(noise, wear);

    // Nothing steeper than 55 degrees: cliff tops are cut back to talus slopes (floors are
    // never raised). Sotra Patera may stand at 62, so its funnel does not eat into Doom Mons.
    var sotra = new float[N, N];
    Parallel.For(0, N, x =>
    {
      for (int z = 0; z < N; z++)
        sotra[x, z] = Smoothstep(SotraPit.A * 2.2f, SotraPit.A * 1.7f,
          Dist(x - Half, z - Half, SotraPit.Cx, SotraPit.Cz));
    });
    Log("slope limit");
    LimitSlope(raw, talus, Slopes(sotra, MathF.Tan(62 * MathF.PI / 180f)));
    // The limit leaves steep walls as smooth planes: cut rock into them, then limit again,
    // letting the faces stand steeper (70 degrees, Sotra Patera and Doom's caldera 75) so their
    // beds keep risers.
    Log("rock faces");
    // Menrva's inner walls, the Sikun valleys and the Winnipeg pits.
    var beds = new float[N, N];
    Parallel.For(0, N, x =>
    {
      for (int z = 0; z < N; z++)
      {
        float r = Dist(x - Half, z - Half, Menrva.x, Menrva.z) / MenrvaR;
        beds[x, z] = Smoothstep(0.62f, 0.72f, r) * Smoothstep(1.25f, 1.12f, r);
        beds[x, z] = MathF.Max(beds[x, z],
          Smoothstep(0.05f, 0.3f, SikunMaskAt(noise, x - Half, z - Half)));
        foreach (var p in WinnipegPits)
          beds[x, z] = MathF.Max(beds[x, z],
            Smoothstep(1.4f, 1.2f, Dist(x - Half, z - Half, p.x, p.z) / p.r));
        beds[x, z] *= 1 - wear[x, z];
      }
    });
    var bedFaces = RockFaces(noise, raw, beds, 4.5f, 2f);
    var pits = new float[N, N];
    Parallel.For(0, N, x =>
    {
      for (int z = 0; z < N; z++)
        // Sotra's own walls only: wider, it cut squiggles into the slope down to Ligeia.
        pits[x, z] = MathF.Max(
          Smoothstep(1.75f, 1.5f, SotraPit.Metric(noise, x - Half, z - Half)),
          Smoothstep(DoomCalderaR * 1.6f, DoomCalderaR * 1.3f,
            Dist(x - Half, z - Half, DoomMons.x, DoomMons.z)));
    });
    var pitFaces = RockFaces(noise, raw, pits, 7f, 3f);
    var wornFaces = GulliedFaces(noise, raw, wear);
    var limits = Slopes(bedFaces, MathF.Tan(70 * MathF.PI / 180f));
    var wornLimits = Slopes(wornFaces, MathF.Tan(70 * MathF.PI / 180f));
    var pitLimits = Slopes(pitFaces, MathF.Tan(75 * MathF.PI / 180f));
    Parallel.For(0, N, x =>
    {
      for (int z = 0; z < N; z++)
        limits[x, z] = MathF.Max(
          MathF.Max(MathF.Max(limits[x, z], wornLimits[x, z]), pitLimits[x, z]),
          Lerp(0, MathF.Tan(62 * MathF.PI / 180f), sotra[x, z]));
    });
    LimitSlope(raw, talus, limits);

    Log("spawn pads");
    var sites = ResolveSpawnSites(raw);
    foreach (var s in sites) Pad(noise, raw, s.X, s.Z, s.Pad);

    // The game's importer blurs with radius 1; do the same so the result matches an in-game
    // import.
    var height = Blur(raw);
    Stats(height);

    // Liquid methane (the mod's own sea, see SeaLevel.cs). Each sea stops at its lowest sill;
    // spawn pads always stay dry.
    Log("methane");
    var pads = sites.Select(s => (s.X, s.Z)).ToArray();
    (float x, float z)[] Dry(params (float x, float z)[] extra) => extra.Concat(pads).ToArray();
    var water = Water.Fill(height, new[]
    {
      // Kraken Mare: both basins and the Throat between them, around Mayda Insula, a few
      // metres over the old floor so the palaeo-shoreline terraces stay dry above it. It may
      // run up the delta's channels.
      new Water.Body("Kraken Mare", KrakenS.Cx, KrakenS.Cz, Dry(), MaxLevel: (int)KrakenSea),
      // Ligeia Mare, Titan's second sea: the same few metres over the old floor, the Magic
      // Islands standing out of it.
      new Water.Body("Ligeia Mare", LigeiaDeepAt.x, LigeiaDeepAt.z, Dry(MagicIslands),
        MaxLevel: (int)LigeiaSea),
    }
    // Winnipeg Lacus: the larger raised-rim pits hold small deep lakes, all at one level under
    // the plain around them. (MaxRadius allows 16 m past the rim crest for the shore.)
    .Concat(WinnipegPits.Where(p => p.lake).Select((p, i) =>
      new Water.Body($"Winnipeg pit {i}", p.x, p.z, pads,
        MaxLevel: (int)WinnipegSea, MaxRadius: p.r + 16, MinDepth: 2))),
    // Rivers: Vid Flumina into Kraken, the Xanadu river into Ligeia.
    RiverPoints(rivers), pads, Log);

    Log("surface types");
    var types = SurfaceTypes(noise, height, sand, water);

    Log("terrain chunks");
    var shipped = Lift(height);
    float lowest = float.MaxValue;
    foreach (float v in shipped) lowest = MathF.Min(lowest, v);
    Log($"shipped ground from {lowest:F1} m");
    if (lowest < MinShippedGround)
      throw new InvalidOperationException(
        $"shipped ground dips to {lowest:F1} m, under {MinShippedGround} m: no ore there");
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
    foreach (var p in pois)
      Log($"POI {p.Name}: {NamedRegions[NamedIndex(noise, p.X, p.Z)].Name}");
    foreach (var s in spawns)
      Log($"spawn {s.Name}: {NamedRegions[NamedIndex(noise, s.X, s.Z)].Name}");
    Png.Write(Path.Combine(textures, "titan_poi_regions.png"), PoiMap(pois));
    var (deep, ores) = DeepMiningMap(noise, seed, pois, mission, spawns);
    Png.Write(Path.Combine(textures, "titan_deep_mining_regions.png"), deep);
    Png.Write(Path.Combine(preview, "deep_mining.png"),
      DeepMiningPreview(height, deep, ores, named, mission, pois, spawns));

    Water.Save(Lift(water), shipped, Path.Combine(staging, SeaFileFormat.FileName));
    Water.Exposed(height, water, Log);

    Log("surface deposits");
    var (deposits, depositCls) = SurfaceDepositMap(noise, height, water, courses,
      mission, spawns);
    Png.Write(Path.Combine(textures, "titan_surface_deposits.png"), deposits);
    Png.Write(Path.Combine(preview, "surface_deposits.png"),
      SurfaceDepositPreview(height, deposits, depositCls, spawns));

    // How much of each river (below its head) actually has liquid over the bed.
    foreach (var rv in rivers)
    {
      var run = rv.Course.Pts.Skip(rv.Head).ToList();
      int wet = run.Count(p => Water.SurfaceAt(water, p.x, p.z) - BedAt(height, p) > 0.3f);
      Log($"river of channel {rv.Course.Channel}: " +
        $"liquid over {100f * wet / run.Count:F0}% of it");
    }
    Png.Write(Path.Combine(preview, "relief_kraken_methane.png"),
      WaterRelief(height, water, KrakenS.Cx - 150, KrakenS.Cz + 100, 1400, 1024));
    Png.Write(Path.Combine(preview, "relief_mayda_methane.png"),
      WaterRelief(height, water, KrakenN.Cx, KrakenN.Cz + 50, 1100, 1024));
    Png.Write(Path.Combine(preview, "relief_kraken_throat.png"), WaterRelief(height, water,
      (StraitA.x + StraitB.x) / 2, (StraitA.z + StraitB.z) / 2, 512, 1024));
    Png.Write(Path.Combine(preview, "relief_ligeia_methane.png"),
      WaterRelief(height, water, Ligeia.Cx, Ligeia.Cz, 1000, 1024));
    Png.Write(Path.Combine(preview, "relief_vid_methane.png"),
      WaterRelief(height, water, -1150, 620, 1100, 1024));
    Png.Write(Path.Combine(preview, "relief_vid_mouth_methane.png"),
      WaterRelief(height, water, -930, 260, 360, 1024));
    Png.Write(Path.Combine(preview, "relief_vid_gorge.png"),
      Relief(height, -1220, 760, 400, 400));
    Png.Write(Path.Combine(preview, "relief_doom_mons.png"),
      Relief(height, DoomMons.x, DoomMons.z, 900, 900));
    foreach (var s in sites)
      Png.Write(Path.Combine(preview, $"relief_spawn_{s.Key}.png"),
        Relief(height, s.X, s.Z, 260, 780));
    Png.Write(Path.Combine(preview, "relief_selk.png"),
      Relief(height, Selk.Cx, Selk.Cz, 400, 1200));
    Png.Write(Path.Combine(preview, "relief_menrva.png"),
      Relief(height, Menrva.x, Menrva.z, 1100, 1100));
    Png.Write(Path.Combine(preview, "relief_sotra_patera.png"),
      Relief(height, SotraPit.Cx, SotraPit.Cz, 400, 400));
    Png.Write(Path.Combine(preview, "relief_sikun.png"),
      Relief(height, -1150, -1350, 1100, 1100));
    Png.Write(Path.Combine(preview, "relief_sikun_close.png"),
      Relief(height, -1400, -1300, 400, 800));
    Png.Write(Path.Combine(preview, "relief_delta_methane.png"),
      WaterRelief(height, water, Delta.x - 120, Delta.z - 120, 700, 1024));
    Png.Write(Path.Combine(preview, "relief_xanadu_river_methane.png"),
      WaterRelief(height, water, 1480, 790, 500, 1024));
    Png.Write(Path.Combine(preview, "relief_winnipeg_methane.png"),
      WaterRelief(height, water, WinnipegPits[0].x - 20, WinnipegPits[0].z - 10, 640, 800));

    ExportForGameImporter(Lift(raw), types, preview);
    Png.Write(Path.Combine(preview, "height.png"), HeightPreview(height));
    Png.Write(Path.Combine(preview, "colormap_mohini.png"),
      ColormapCrop(colormap, 900, 150, 640));
    Png.Write(Path.Combine(preview, "colormap_west_flows.png"),
      ColormapCrop(colormap, -1650, -100, 380));
    Png.Write(Path.Combine(preview, "colormap_belet.png"),
      ColormapCrop(colormap, MegaDune.x, MegaDune.z, 400));
    Png.Write(Path.Combine(preview, "overview.png"),
      Overview(height, water, named, pois, spawns));
    Png.Write(Path.Combine(preview, "overview_vanilla.png"),
      Overview(height, water, named, pois, spawns, dry: true));
    Png.Write(Path.Combine(preview, "named_regions.png"),
      NamedRegionPreview(height, water, named, spawns));
    // Shaded relief of each quadrant at 2 m per pixel, for checking landforms up close.
    foreach (var (name, qx, qz) in new[] { ("nw", -1024, 1024), ("ne", 1024, 1024),
      ("sw", -1024, -1024), ("se", 1024, -1024) })
      Png.Write(Path.Combine(preview, $"relief_{name}.png"),
        Relief(height, qx, qz, 2048, 1024));
    Png.Write(Path.Combine(preview, "relief_mayda.png"),
      Relief(height, Mayda.Cx, Mayda.Cz, 640, 640));
    Png.Write(Path.Combine(preview, "relief_mayda_cliffs.png"),
      Relief(height, Mayda.Cx - 40, Mayda.Cz + 190, 260, 260));
    Png.Write(Path.Combine(preview, "relief_magic_islands.png"),
      Relief(height, Ligeia.Cx, Ligeia.Cz, 1200, 1024));
    File.WriteAllText(Path.Combine(preview, "generated.xml"), Snippets(pois, spawns));
    File.WriteAllText(Path.Combine(preview, "teleports.md"),
      Teleports(pois, spawns, RegionCentres(height, water, named)));
    Log("generated into " + staging);
  }

  /// Where walls are weathered (Talus, GulliedFaces), 0..1: the river gorges, the Magic Islands and
  /// the impact craters with Selk's breach.
  static float[,] WornWalls(Noise n, List<Course> courses)
  {
    var wear = new float[N, N];
    foreach (var c in courses.Where(c => c.Liquid > 0)) Stamp(wear, c.Pts, 1, 130, 0.6f);
    float ba = SelkBreachDeg * MathF.PI / 180f, ca = MathF.Cos(ba), sa = MathF.Sin(ba);
    var from = (Selk.Cx + 0.6f * Selk.R * ca, Selk.Cz + 0.6f * Selk.R * sa);
    var to = (Selk.Cx + 1.8f * Selk.R * ca, Selk.Cz + 1.8f * Selk.R * sa);
    var craters = SmallCraters.Append(Ksa).Append(Soi).ToArray();
    Parallel.For(0, N, x =>
    {
      for (int z = 0; z < N; z++)
      {
        float wx = x - Half, wz = z - Half, w = wear[x, z];
        foreach (var c in craters)
          w = MathF.Max(w, Smoothstep(1.5f, 1.25f, Dist(wx, wz, c.Cx, c.Cz) / c.R));
        float d = Dist(wx, wz, Selk.Cx, Selk.Cz) / Selk.R;
        if (d < 2.2f)
          w = MathF.Max(w, MathF.Max(Smoothstep(0.5f, 0.6f, d) * Smoothstep(1.3f, 1.15f, d),
            Smoothstep(130, 100, SegmentDist(wx, wz, from, to))));
        if (Dist(wx, wz, Ligeia.Cx, Ligeia.Cz) < Ligeia.A * 1.2f)
          for (int i = 0; i < MagicIslets.Length; i++)
            w = MathF.Max(w, Smoothstep(0.3f, 1.5f, MagicIslet(n, MagicIslets[i], i, wx, wz)));
        wear[x, z] = w;
      }
    });
    return wear;
  }

  static void Log(string s) => Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {s}");

  /// Writes the inputs of the in-game importer (console command "terraineditor") so the chunks
  /// can be rebuilt with the official tool as a cross-check. The importer blurs itself, so the
  /// unblurred field is exported. Its height formula is value * (Max - 128) + Min.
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
        BitConverter.TryWriteBytes(bytes.AsSpan(((row * N) + x) * 4),
          (raw[x, N - 1 - row] - min) / range);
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
      "terraineditor import settings for heightmap_4096.raw\n" +
      "Terrain size: 4096\n" +
      $"Min height: {min}\n" +
      $"Max height: {range + 128}\n" +
      "Blur radius: 1\nFill type: Dirt\nCrust type map: crust_type_4096.png\n");
  }
}
