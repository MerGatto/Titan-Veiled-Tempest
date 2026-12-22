using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
  sealed record Spawn(string Key, string Name, string Description, float X, float Z,
    float Roughness, float Height);

  /// Start locations sit in dramatic places; each gets a small levelled pad so a base can go
  /// down. Low = search the lowest ground within 150 m (a canyon floor) instead of using the
  /// point as given.
  sealed record SpawnSite(string Key, string Name, string Description, float X, float Z,
    float Pad, bool Low = false);

  static readonly SpawnSite[] SpawnSites =
  {
    new("MaydaInsula", "Mayda Insula",
      "A rugged upland bench on Mayda Insula, with Kraken Mare on every side " +
      "and the Elivagar delta across the water.",
      -975, -75, 32),
    new("LigeiaShore", "Ligeia Shore",
      "A terrace on the north shore of Ligeia Mare, the Magic Islands offshore " +
      "and Ksa Crater on the heights behind.",
      1300, 1400, 36),
    new("WinnipegPits", "Winnipeg Pits",
      "An open plain among the deep methane pits of Winnipeg Lacus, " +
      "below the broken south rim of Menrva.",
      -160, 525, 32),
    new("SelkCrater", "Selk Crater",
      "The cracked melt sheet on the floor of Selk Crater, walled in by its terraced rim.",
      1360, -470, 40),
    new("DragonflyFields", "Dragonfly Fields",
      "Sandy interdunes at the edge of the Belet Dune Sea, chosen as Dragonfly's landing site, " +
      "within reach of Selk and Soi craters.",
      880, -1170, 40),
    // West flank of Doom Mons, past the end of its short 192-degree lobe and between the long
    // 160 and 218 lobes.
    new("DoomFlank", "Doom Mons Flank",
      "A bench on the west flank of Doom Mons between frozen slush flows, " +
      "the summit caldera above and the Winnipeg pits below.",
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

  /// Levels a disc to the median height of its centre. The flat core reaches 0.6 of the radius
  /// (at least 24 m); past it the ground is cut or filled to at most PadBankSlope, so the bank
  /// runs out into the hillside wherever it meets it. On a flank that makes a bench cut into the
  /// slope with a talus bank below, not a disc standing on walls: a fixed-width blend left Doom
  /// Mons Flank's pad on 18 m walls at 60 degrees. The pad's outline bulges out unevenly past the
  /// core, and the banks are cut like natural ground: slacker and steeper stretches, gullied and
  /// rough.
  static void Pad(Noise n, float[,] h, float wx, float wz, float radius)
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
        // The bank steepens over its first 8 m, so the pad's edge is a rounded lip rather
        // than a crease.
        float px = x - Half, pz = z - Half;
        float edge = flat + 7 * Smoothstep(-0.4f, 0.5f, n.Fbm(px / 24f + 40, pz / 24f - 21, 2));
        float e = MathF.Max(0, d - edge);
        // Slack only near the pad: farther up a hillside a slack bank might never meet the ground.
        float slack = 0.28f * Smoothstep(45f, 20f, e)
          * Smoothstep(0.35f, -0.35f, n.Fbm(px / 26f - 13, pz / 26f + 35, 2));
        float slope = bank * (1 - slack);
        float rise = slope * (e < 8 ? e * e / 16 : e - 4);
        float v = Math.Clamp(h[x, z], target - rise, target + rise);
        float cut = MathF.Abs(v - h[x, z]);
        // The pad itself: shallow swells and dips of a few tens of centimetres, so it reads as
        // ground, not as a floor, and still takes a base.
        v += (0.7f * n.Fbm(px / 14f + 27, pz / 14f - 45, 2)
          + 0.3f * n.Fbm(px / 5f - 9, pz / 5f + 31, 2))
          * Smoothstep(8f, 0f, e);
        // Properly rough only where the bank was cut or filled.
        float ux = dx / MathF.Max(d, 1), uz = dz / MathF.Max(d, 1);
        float gully = Smoothstep(0.05f, 0.5f,
          n.Perlin(ux * 6 + 9 + d / 60f, uz * 6 - 4) + 0.4f * n.Perlin(px / 9f, pz / 9f + 7));
        float rough = 2.2f * n.Fbm(px / 13f + 3, pz / 13f - 8, 3)
          + 1.2f * (n.Ridged(px / 9f - 5, pz / 9f + 6, 2) - 0.4f) - 2.4f * gully;
        v += rough * Smoothstep(2f, 12f, e) * Smoothstep(0f, 3f, cut);
        if (d > reach - 2 && MathF.Abs(v - h[x, z]) > 0.01f)
          throw new InvalidOperationException(
            $"spawn pad bank at ({wx},{wz}) does not meet the ground within {reach} m");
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
      if (!IsPlayable(mission, s.X, s.Z))
        throw new InvalidOperationException($"spawn {s.Key} is outside the playable area");
      float rough = Roughness(h, s.X, s.Z);
      if (rough > 1.5f)
        throw new InvalidOperationException(
          $"spawn {s.Key} is not flat enough ({rough:F1} m)");
      list.Add(new Spawn(s.Key, s.Name, s.Description, MathF.Round(s.X), MathF.Round(s.Z),
        rough, h[(int)s.X + Half, (int)s.Z + Half]));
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
}
