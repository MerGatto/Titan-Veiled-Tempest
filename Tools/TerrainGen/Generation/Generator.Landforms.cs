using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
  /// Volcanic cone with radial gullies and a small summit crater.
  static float ApplyCone(Noise n, float h, float wx, float wz, (float x, float z) c, float r0,
    float height, int id)
  {
    float d = Dist(wx, wz, c.x, c.z);
    if (d > r0) return h;
    float r = d / r0;
    float ang = MathF.Atan2(wz - c.z, wx - c.x);
    float gullies = 1 + 0.12f * r * n.Fbm(MathF.Cos(ang) * 3 + id * 40,
      MathF.Sin(ang) * 3 + r * 4, 3);
    float cone = height * MathF.Pow(1 - r, 1.5f) * gullies
      + 9 * r * (1 - r) * 4 * n.Ridged(wx / 110f + id * 5, wz / 110f, 4);
    cone -= 14 * Smoothstep(0.11f, 0.06f, r);
    return h + cone;
  }

  /// Menrva: an old multi-ring impact basin, worn down and filled in. A flat sediment floor with
  /// a shallow moat inside the rim, a ring of hills about halfway in, the rim itself broken into
  /// arcs (inner side steep, outer side a long ejecta slope), a low outer ring further out, and a
  /// breach in the south-west rim where Elivagar Flumina runs out of it.
  static float ApplyMenrva(Noise n, float h, float wx, float wz)
  {
    float d = Dist(wx, wz, Menrva.x, Menrva.z);
    if (d > MenrvaR * 1.8f) return h;
    float ang = MathF.Atan2(wz - Menrva.z, wx - Menrva.x);
    float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
    float r = d / (MenrvaR * (1 + 0.07f * n.Fbm(ca * 1.8f + 3, sa * 1.8f - 2, 3)));
    float breachA = MenrvaBreachDeg * MathF.PI / 180f;
    float breach = MathF.Exp(
      -Sq(MathF.Atan2(MathF.Sin(ang - breachA), MathF.Cos(ang - breachA)) / 0.2f));

    // Floor: sediment over everything inside the rim, the mountains' feet included.
    // Low swells, knobs of buried hills poking through, and a moat just inside the rim.
    float floor = MenrvaFloor + 8 * n.Fbm(wx / 220f + 8, wz / 220f, 3)
      + 4 * n.Fbm(wx / 60f - 3, wz / 60f + 7, 3)
      + 6 * MathF.Max(0, n.Ridged(wx / 110f + 15, wz / 110f - 4, 3) - 0.35f)
      - 6 * MathF.Exp(-Sq((r - 0.8f) / 0.1f));
    h = Lerp(h, floor, Smoothstep(1.0f, 0.8f, r));
    // Through the breach the floor runs out onto the plain.
    float outside = Smoothstep(0.9f, 1.4f, r);
    h = Lerp(h, Lerp(floor, h, outside), breach * Smoothstep(1.7f, 1.2f, r));

    // The rim: worn into arcs with low gaps between them.
    float worn = 0.55f + 0.45f * Smoothstep(-0.3f, 0.3f,
      n.Perlin(ca * 2.2f + 1, sa * 2.2f + 2.3f));
    float rimH = 50 * worn * (1 - 0.95f * breach)
      * (0.7f + 0.6f * n.Ridged(wx / 90f + 2, wz / 90f - 5, 3));
    float profile = r < 1
      ? MathF.Exp(-Sq((r - 1) / 0.07f))
      : MathF.Exp(-(r - 1) / 0.22f) * Smoothstep(1.75f, 1.45f, r);
    h += rimH * profile;
    // The outer ring: a low, broken scarp.
    float worn2 = Smoothstep(-0.1f, 0.35f, n.Perlin(ca * 1.8f - 5, sa * 1.8f + 6.1f));
    h += 12 * worn2 * (1 - breach) * MathF.Exp(-Sq((r - 1.5f) / 0.08f))
      * (0.7f + 0.6f * n.Ridged(wx / 60f, wz / 60f + 9, 2));
    // The inner ring: massifs standing out of the floor, gaps between them. The inner ring: one
    // unbroken, rounded ridge of low hills (no gaps through it), higher in some stretches than
    // others, and inside it the centre sunk a few metres more.
    float rw = (r - 0.45f - 0.05f * n.Perlin(ca * 2f + 8.8f, sa * 2f))
      / (0.09f + 0.03f * n.Perlin(ca * 3f, sa * 3f - 6));
    float band = MathF.Exp(-rw * rw);
    float along = 0.65f + 0.35f * Smoothstep(-0.3f, 0.3f,
      n.Perlin(ca * 2.5f - 2, sa * 2.5f + 4.4f));
    h += 13 * band * along * (0.8f + 0.35f * n.Fbm(wx / 35f - 4, wz / 35f + 1, 3));
    h -= 4 * Smoothstep(0.45f, 0.3f, r);
    return h;
  }

  /// Doom Mons, after Cassini's view of it: a broad cryovolcano with concave flanks steepening to
  /// the top, a summit caldera with a broken rim (steep walls; a frozen pond with pressure ridges
  /// on its floor and a vent pit at one side), tongues of cryolava radiating down the flanks
  /// (levees, wrinkled backs, steep snouts), a few parasitic cones, and gullies cut down between
  /// the lobes. Sotra Patera opens on its north-east flank.
  static float ApplyDoom(Noise n, float h, float wx, float wz)
  {
    var c = DoomMons;
    float d = Dist(wx, wz, c.x, c.z);
    if (d > DoomR) return h;
    float r = d / DoomR;
    float ang = MathF.Atan2(wz - c.z, wx - c.x);
    float gullies = 1 + 0.12f * r * n.Fbm(MathF.Cos(ang) * 3 + 40,
      MathF.Sin(ang) * 3 + r * 4, 3);
    float cone = DoomHeight * MathF.Pow(1 - r, 1.5f) * gullies
      + 9 * r * (1 - r) * 4 * n.Ridged(wx / 110f + 5, wz / 110f, 4);
    // Radial gullies: zero lines of noise around the cone, deepest at mid-flank.
    float g = n.Perlin(MathF.Cos(ang) * 2.5f + 0.25f * n.Perlin(wx / 90f, wz / 90f),
      MathF.Sin(ang) * 2.5f + r * 1.2f + 11);
    cone -= 5 * Smoothstep(0.05f, 0f, MathF.Abs(g)) * Smoothstep(0.2f, 0.4f, r)
      * Smoothstep(0.95f, 0.65f, r);

    // Flow lobes, max-combined so overlapping tongues stack instead of adding up.
    float lobes = 0;
    for (int i = 0; i < DoomLobes.Length; i++)
    {
      var l = DoomLobes[i];
      float from = l.From * DoomR, to = l.To * DoomR * (1 + 0.08f * n.Perlin(i * 3.1f, 7));
      if (d < from - 10 || d > to + l.HalfWidth) continue;
      // The tongue wanders as it runs down, and widens toward its snout.
      float dir = l.Deg * MathF.PI / 180f + 0.35f * n.Perlin(d / 160f + i * 5, i * 2.3f)
        * Smoothstep(from, to, d);
      float da = MathF.Atan2(MathF.Sin(ang - dir), MathF.Cos(ang - dir));
      float t = Math.Clamp((d - from) / (to - from), 0, 1);
      float w = l.HalfWidth * (0.6f + 0.6f * t)
        * (1 + 0.2f * n.Fbm(d / 40f + i, i * 1.7f, 2));
      float lat = MathF.Abs(da * d) / w;
      float snout = to - d;
      float body = Smoothstep(1f, 0.75f, lat) * Smoothstep(0f, 6f, snout)
        * Smoothstep(from - 10, from + 20, d);
      // Tip: a rounded front.
      float tip = Smoothstep(1f, 0.7f, MathF.Sqrt(lat * lat
        + Sq(MathF.Max(0, -snout) / l.HalfWidth))) * Smoothstep(-l.HalfWidth, 0, snout);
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
      float vd = Dist(wx, wz, vx, vz)
        * (1 + 0.1f * n.Perlin(wx / 20f + v.Deg, wz / 20f)) / v.Radius;
      if (vd > 1) continue;
      float vc = v.Height * MathF.Pow(1 - vd, 1.3f)
        - v.Height * 0.6f * Smoothstep(0.32f, 0.18f, vd);
      cone += vc;
    }

    // Summit caldera.
    float cr = DoomCalderaR
      * (1 + 0.12f * n.Fbm(MathF.Cos(ang) * 1.6f + 9, MathF.Sin(ang) * 1.6f - 4, 3));
    float rimH = DoomHeight * MathF.Pow(1 - DoomCalderaR / DoomR, 1.5f);
    float dc = d / cr;
    if (dc < 1.6f)
    {
      // A rim crest, broken down in one sector (toward Sotra) where the wall has slumped.
      float breach = MathF.Exp(
        -Sq(MathF.Atan2(MathF.Sin(ang - 0.75f), MathF.Cos(ang - 0.75f)) / 0.35f));
      cone += 6 * (1 - 0.7f * breach) * MathF.Exp(-Sq((dc - 1) / 0.18f));
      float floorH = rimH - DoomCalderaDepth + 2 * n.Fbm(wx / 30f, wz / 30f, 2)
        + 1.2f * n.Ridged(wx / 11f + 3, wz / 11f - 2, 2)
          * Smoothstep(0.8f, 0.3f, dc);
      // Vent pit near the western wall.
      float vx = c.x - 0.45f * DoomCalderaR, vz = c.z + 0.1f * DoomCalderaR;
      floorH -= 9 * Smoothstep(14, 6, Dist(wx, wz, vx, vz));
      cone = Lerp(cone, floorH, Smoothstep(1f, 0.86f, dc));
    }
    return h + cone;
  }

  /// Steep-sided, flat-topped pancake dome with a summit pit.
  static float ApplyDome(Noise n, float h, float wx, float wz, (float x, float z) c, float r0,
    float height, float pitR, float pitDepth)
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
  static float FlowMask(Noise n, Flow f, float wx, float wz, out float along, out float across,
    out float prog, out float w)
  {
    along = across = prog = w = 0;
    float dx = wx - f.X, dz = wz - f.Z;
    float reach = f.Length + f.HalfWidth * 1.6f;
    if (dx * dx + dz * dz > reach * reach) return 0;
    float a = f.AngleDeg * MathF.PI / 180f, ca = MathF.Cos(a), sa = MathF.Sin(a);
    along = dx * ca + dz * sa;
    across = -dx * sa + dz * ca
      + 0.25f * f.HalfWidth * n.Perlin(along / 150f + f.Id * 9, f.Id * 1.7f);
    if (along < 0) return 0;
    prog = along / f.Length;
    w = f.HalfWidth * (0.35f + 0.65f * Smoothstep(0, 0.6f, prog));
    float tip = f.Length - w;
    float m = along > tip
      ? MathF.Sqrt(Sq((along - tip) / w) + Sq(across / w))
      : MathF.Abs(across) / w;
    // Lobed margins, raggedest at the front where the flow broke out in toes
    m /= 1 + (0.15f + 0.2f * prog) * n.Fbm(along / 60f + f.Id * 3, across / 60f, 3);
    return Smoothstep(1.0f, 0.75f, m) * Smoothstep(0, 0.25f, prog);
  }

  /// How much of the Belet dune field covers a point, 0..1, in BaseHeight's warped coordinates
  /// (wpx, wpz). The Sikun maze in the south-west stands clear of it.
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
    foreach (var f in Flows)
      c = MathF.Max(c, FlowMask(n, f, wx, wz, out _, out _, out _, out _));
    return c;
  }

  static float ApplyFlow(Noise n, Flow f, float h, float wx, float wz)
  {
    float mask = FlowMask(n, f, wx, wz, out float along, out float across,
      out float prog, out float w);
    if (mask <= 0) return h;
    // Thin near the vent, thick at the front; curved pressure ridges, convex downstream
    float thick = f.Thickness * (0.35f + 0.9f * Smoothstep(0.1f, 0.9f, prog))
      * (0.85f + 0.15f * n.Fbm(wx / 80f, wz / 80f, 2));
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
    // The floor is the wreck of what fell in, not a flat sheet: rubble and boulders everywhere,
    // big slumped blocks out from the walls, talus aprons banked against their feet, and a
    // second, smaller collapse dropping below the rest (the deepest point).
    float floor = SotraPitFloor + 1.5f * n.Fbm(wx / 60f, wz / 60f, 2) + 7f
      * n.Fbm(wx / 22f + 5, wz / 22f - 3, 3) + 3f * n.Ridged(wx / 40f - 6, wz / 40f + 1, 3);
    var (f1, _, bid) = n.Worley(wx / 16f + 9, wz / 16f - 4);
    float boulder = bid % 3 == 0
      ? (1.5f + 3.5f * (bid % 5) / 4f) * Smoothstep(0.45f, 0.15f, f1)
      : 0;
    var (g1, _, sid) = n.Worley(wx / 38f - 7, wz / 38f + 2);
    float slump = sid % 2 == 0
      ? (5 + 7f * (sid % 4) / 3f + 1.5f * n.Ridged(wx / 12f, wz / 12f, 2))
        * Smoothstep(0.42f, 0.3f, g1)
      : 0;
    slump *= Smoothstep(0.25f, 0.6f, e);
    float apron = 16 * MathF.Pow(
      Smoothstep(0.45f, 0.85f, e + 0.06f * n.Fbm(wx / 30f + 2, wz / 30f, 2)), 1.6f);
    float sx = wx - SotraPit.Cx + 15 + 10 * n.Fbm(wx / 25f + 3, wz / 25f, 2),
      sz = wz - SotraPit.Cz - 8 + 10 * n.Fbm(wx / 25f, wz / 25f + 3, 2);
    float sub = 11 * Smoothstep(1f, 0.5f, MathF.Sqrt(sx * sx + sz * sz) / 24f);
    floor += MathF.Max(boulder, slump) * (1 - Smoothstep(0.3f, 0.8f, sub / 11f)) + apron - sub;
    return Lerp(h, floor, t);
  }

  static float ApplyCrater(Noise n, Crater c, float h, float wx, float wz)
  {
    float d = Dist(wx, wz, c.Cx, c.Cz);
    if (d > c.R * 2.7f) return h;
    float ang = MathF.Atan2(wz - c.Cz, wx - c.Cx);
    float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
    // The outline: broad bulges, and bites where stretches of the wall have slumped in.
    float bite = 0.4f * c.R;
    float r = c.R * (1 + 0.09f * n.Perlin(ca * 1.6f + c.Cx, sa * 1.6f + c.Cz)
      + 0.12f * n.Fbm(wx / bite + 3, wz / bite - 8, 3));
    float dr = d / r;
    // The rim crest stands higher in some stretches, worn down in others.
    float rim = c.Rim * (1 + 0.55f * n.Perlin(ca * 2.3f - c.Cz, sa * 2.3f + c.Cx)
      + 0.35f * n.Fbm(wx / 23f - 5, wz / 23f + 2, 2));
    float delta;
    if (dr < 1)
    {
      // The wall's foot runs out farther where it has slumped, and the slump stands as a bench.
      float slump = Smoothstep(0f, 0.4f, n.Perlin(ca * 2f + c.Cz, sa * 2f - c.Cx));
      float wall = MathF.Pow(Smoothstep(0.64f - 0.2f * slump, 1.0f, dr), 1.5f);
      float bench = wall < 0.4f
        ? 0.4f * Smoothstep(0.05f, 0.25f, wall)
        : 0.4f + 0.6f * Smoothstep(0.55f, 1f, wall);
      delta = -c.Depth + (c.Depth + rim) * Lerp(wall, bench, 0.6f * slump);
    }
    else
    {
      delta = rim * MathF.Exp(-(dr - 1) * 4f);
    }
    delta += c.Peak * MathF.Exp(-(dr / 0.13f) * (dr / 0.13f));
    if (c.Ejecta > 0 && dr > 1)
    {
      // Lobed blanket ending in a low rampart, streaked by rays.
      float edge = dr * (1 + 0.3f * n.Perlin(ca * 2.2f + c.Cx, sa * 2.2f + 2.3f)
        + 0.12f * n.Perlin(ca * 6f, sa * 6f + c.Cz));
      // Rays in a few bundles, not all the way round, wavering as they run out.
      float turn = 0.22f * n.Fbm(wx / 60f + 9, wz / 60f - 3, 2);
      float rx = ca - turn * sa, rz = sa + turn * ca;
      float bundle = Smoothstep(-0.15f, 0.4f, n.Perlin(rx * 1.8f - c.Cx, rz * 1.8f + 4.4f));
      float rays = 0.35f + 0.65f * Lerp(0.35f, 1f, bundle) * Smoothstep(-0.25f, 0.4f,
        n.Perlin(rx * 11f + c.Cz, rz * 11f + 0.4f * dr));
      delta += c.Ejecta * (Smoothstep(2.5f, 2.0f, edge) * rays
        + 0.5f * MathF.Exp(-Sq((edge - 2.25f) / 0.12f)));
    }
    if (dr < 1)
    {
      float b0 = BaseHeight(n, c.Cx, c.Cz, out _, out _);
      h = Lerp(h, b0, Smoothstep(1.0f, 0.6f, dr));
      // Broken rock on the floor, lower than in the blast pits: these are old and shallow.
      delta += 0.5f * PitRubble(n, wx, wz) * Smoothstep(0.85f, 0.55f, dr);
    }
    return h + delta;
  }

  // Selk's base height, cached per generation run: keyed on the run's Noise so a later run with
  // another seed in the same process doesn't reuse it (same pattern as SikunNet).
  static (Noise Noise, float Base)? _selkBase;
  static readonly object SelkBaseLock = new();

  static float SelkBase(Noise n)
  {
    lock (SelkBaseLock)
    {
      if (_selkBase?.Noise != n)
        _selkBase = (n, BaseHeight(n, Selk.Cx, Selk.Cz, out _, out _));
      return _selkBase.Value.Base;
    }
  }

  /// Relief of Selk's melt sheet (m, around 0): plates of frozen melt, each settled at its own
  /// height, between winding cracks that widen, narrow, choke with debris and heal over. Some
  /// plates are crazed by finer cracks. Rockfall lies at the foot of the walls and the peak and in
  /// a few patches between; the rest stays calm enough to build on.
  /// dr: distance from the crater's centre, 0.5 at the edge of the floor.
  static float MeltSheet(Noise n, float wx, float wz, float dr)
  {
    // Bent at two scales: cracks wander, and their edges are ragged.
    float x = wx + 20 * n.Fbm(wx / 50f + 3, wz / 50f - 8, 2)
      + 4 * n.Fbm(wx / 11f, wz / 11f + 5, 2);
    float z = wz + 20 * n.Fbm(wx / 50f - 14, wz / 50f + 6, 2)
      + 4 * n.Fbm(wx / 11f + 9, wz / 11f, 2);

    const float Plate = 50;
    var (f1, f2, id) = n.Worley(x / Plate + 70, z / Plate);
    float edge = (f2 - f1) * Plate / 2; // about the distance to the crack, in metres
    float open = Smoothstep(-0.35f, 0.1f, n.Perlin(wx / 42f + 31, wz / 42f - 12));
    float width = 2.2f + 2.6f * Smoothstep(-0.4f, 0.5f, n.Perlin(wx / 30f - 5, wz / 30f + 44));
    float depth = open * (1.3f + 0.9f * n.Perlin(wx / 24f + 60, wz / 24f + 2));
    float rel = -depth * Smoothstep(width, 0.3f * width, edge);

    // Each plate at its own level; along some edges the plates were shoved up against each other.
    rel += 0.9f * ((id >> 8) % 7 / 6f - 0.5f) * Smoothstep(0.5f, 5, edge);
    float shoved = Smoothstep(0.1f, 0.45f, n.Perlin(wx / 36f - 40, wz / 36f + 18));
    rel += 1.1f * shoved * MathF.Exp(-Sq((edge - width - 0.5f) / 2f))
      * (0.4f + n.Ridged(wx / 13f + 2, wz / 13f - 7, 2));

    // The finer network, on some plates only.
    var (g1, g2, _) = n.Worley(x / 16f - 38, z / 16f + 25);
    float crazed = Smoothstep(-0.05f, 0.3f, n.Perlin(wx / 55f + 12, wz / 55f + 27));
    rel -= 0.55f * crazed * Smoothstep(1.6f, 0.4f, (g2 - g1) * 8);

    rel += 1.3f * n.Fbm(wx / 95f, wz / 95f, 2) + 0.3f * n.Fbm(wx / 9f - 3, wz / 9f + 13, 2);

    float rubble = MathF.Max(
      MathF.Max(Smoothstep(0.42f, 0.54f, dr), Smoothstep(0.3f, 0.2f, dr)),
      0.8f * Smoothstep(0.2f, 0.5f, n.Perlin(wx / 48f + 7, wz / 48f + 51)));
    // Bent as well, or the slumped slabs lie about as round discs.
    float bx = x + 9 * n.Perlin(wx / 13f + 20, wz / 13f),
      bz = z + 9 * n.Perlin(wx / 13f, wz / 13f - 33);
    return rel + 0.4f * rubble * Rubble(n, bx, bz);
  }

  /// Selk: terraced walls, a melt sheet cracked into cooling plates, a central peak
  /// cluster, hummocky ejecta and a river gorge breaching the southern rim down to the floor.
  static float ApplySelk(Noise n, float h, float wx, float wz)
  {
    var c = Selk;
    float d = Dist(wx, wz, c.Cx, c.Cz);
    if (d > c.R * 2.3f) return h;
    float b0 = SelkBase(n), floorH = b0 - c.Depth;
    float ang = MathF.Atan2(wz - c.Cz, wx - c.Cx);
    float r = c.R * (1 + 0.05f * n.Perlin(MathF.Cos(ang) * 2.5f + c.Cx, MathF.Sin(ang) * 2.5f));
    float dr = d / r;
    float ca = MathF.Cos(ang), sa = MathF.Sin(ang);
    // The walls and the rim wander in and out: alcoves where they slumped, spurs between them.
    float dw = dr + Smoothstep(0.5f, 0.75f, dr) * Smoothstep(1.6f, 1.1f, dr)
      * (0.14f * n.Fbm(wx / 95f + 12, wz / 95f - 31, 3)
        + 0.05f * n.Perlin(wx / 24f - 9, wz / 24f + 4));
    float rim = c.Rim * (1 + 0.45f * n.Perlin(ca * 2.4f + 17, sa * 2.4f - 6)
      + 0.25f * n.Fbm(wx / 40f + 22, wz / 40f + 1, 2));

    if (dw < 1)
    {
      float rel = -c.Depth;
      if (dr >= 0.5f)
      {
        float s = MathF.Max(0, (dw - 0.5f) / 0.5f), on = Smoothstep(0f, 0.2f, s);
        // Terraces: slumped blocks, not rings. Each steps down at its own height along the wall,
        // tilts, and ends after a stretch, where plain slope runs through.
        float q = s * 3 + on * 0.9f * n.Fbm(wx / 85f - 14, wz / 85f + 37, 2);
        float k = MathF.Floor(q), f = q - k;
        float step = (k + Smoothstep(0.45f, 0.9f, f) - (q - s * 3)) / 3f;
        float block = Smoothstep(-0.4f, 0f,
          n.Perlin(ca * 3.2f + 5 * k + 3, sa * 3.2f - 7 * k));
        float prof = Lerp(MathF.Pow(s, 1.6f), s, 0.45f)
          + block * on * Smoothstep(1f, 0.85f, s) * (step - s);
        rel = Lerp(-c.Depth, rim, prof);
        // Gullies down the wall, fans and fallen rock at its foot.
        float gx = ca * 8 + 0.5f * n.Perlin(wx / 45f, wz / 45f + 9),
          gz = sa * 8 + 0.5f * n.Perlin(wx / 45f - 9, wz / 45f);
        float gully = Smoothstep(0.12f, 0f, MathF.Abs(n.Perlin(gx + 8, gz - 2)))
          * Smoothstep(-0.2f, 0.3f, n.Perlin(ca * 2.7f - 11, sa * 2.7f + 1));
        rel += on * (4 * n.Fbm(wx / 55f, wz / 55f, 3) * Smoothstep(1f, 0.8f, s)
          - 3.5f * gully * Smoothstep(0.1f, 0.4f, s) * Smoothstep(1f, 0.85f, s)
          + 1.2f * (n.Ridged(wx / 14f + 5, wz / 14f - 3, 3) - 0.4f)
          + 0.5f * PitRubble(n, wx, wz) * Smoothstep(0.45f, 0.1f, s));
      }
      // The melt laps onto the foot of the walls along an uneven shore.
      float shore = dr + 0.07f * n.Fbm(wx / 45f - 21, wz / 45f + 8, 3);
      float sheet = Smoothstep(0.6f, 0.48f, shore);
      if (sheet > 0) rel += sheet * MeltSheet(n, wx, wz, shore);
      rel += c.Peak * MathF.Exp(-Sq(dr / 0.13f))
        * (0.6f + 0.6f * n.Ridged(wx / 70f, wz / 70f, 3));
      h = Lerp(h, b0, Smoothstep(1.0f, 0.75f, dw)) + rel;
    }
    else
    {
      float edge = dr * (1 + 0.12f * n.Perlin(ang * 4 + 11, 0.7f));
      h += rim * MathF.Exp(-(dw - 1) * 4f)
        + 7 * Smoothstep(2.2f, 1.3f, edge) * Smoothstep(1.0f, 1.15f, dw)
          * (0.4f + 0.6f * n.Ridged(wx / 90f, wz / 90f, 3));
    }

    // The breach: a gorge cut through the rim, its bed ramping from the floor out to the plain.
    float ba = SelkBreachDeg * MathF.PI / 180f;
    float along = ((wx - c.Cx) * MathF.Cos(ba) + (wz - c.Cz) * MathF.Sin(ba)) / c.R;
    float across = MathF.Abs(-(wx - c.Cx) * MathF.Sin(ba) + (wz - c.Cz) * MathF.Cos(ba)
      + 35 * n.Perlin(along * 2.2f, 7.1f)
      + 10 * n.Perlin(along * 7, 1.3f));
    if (along > 0.4f && along < 2.0f)
    {
      float bed = Lerp(floorH + 3, b0 - 4, Smoothstep(0.5f, 1.8f, along));
      // Rockfall from the walls, thinning out where the gorge opens onto the floor and the plain.
      bed += 0.6f * PitRubble(n, wx, wz) * Smoothstep(0.55f, 0.75f, along)
        * Smoothstep(2.0f, 1.7f, along);
      float w = Smoothstep(80, 16, across * (1 + 0.3f * n.Perlin(along * 6, 3.3f)))
        * Smoothstep(0.4f, 0.55f, along) * Smoothstep(2.0f, 1.75f, along);
      h = Lerp(h, MathF.Min(h, bed), w);
    }
    return h;
  }

  /// Broken rock, as fell back into a blast pit: uneven ground, slumped blocks and boulders.
  static float PitRubble(Noise n, float wx, float wz)
  {
    var (bx, bz) = Bent(n, wx, wz);
    return Rubble(n, bx, bz);
  }

  /// A point pushed about by a few metres, to sample Rubble at: on straight coordinates its
  /// slabs lie about as round discs.
  static (float x, float z) Bent(Noise n, float wx, float wz) =>
    (wx + 9 * n.Perlin(wx / 13f + 20, wz / 13f) + 3 * n.Perlin(wx / 6f, wz / 6f + 11),
      wz + 9 * n.Perlin(wx / 13f, wz / 13f - 33) + 3 * n.Perlin(wx / 6f - 15, wz / 6f));

  static float Rubble(Noise n, float wx, float wz)
  {
    float ground = 5 * n.Fbm(wx / 20f + 17, wz / 20f - 9, 3)
      + 3 * (n.Ridged(wx / 15f - 6, wz / 15f + 11, 3) - 0.5f);
    var (f1, _, bid) = n.Worley(wx / 9f + 33, wz / 9f - 27);
    float boulder = bid % 3 == 0
      ? (1.2f + 0.7f * (bid % 4)) * Smoothstep(0.5f, 0.2f, f1)
      : 0;
    var (g1, _, sid) = n.Worley(wx / 24f - 12, wz / 24f + 19);
    float slump = sid % 3 == 0
      ? (2.5f + sid % 4 + n.Ridged(wx / 9f, wz / 9f, 2))
        * Smoothstep(0.42f, 0.28f, g1)
      : 0;
    return ground + MathF.Max(boulder, slump);
  }

  /// Raised-rim pit: rubble floor, steep walls, a broad, broken rampart standing above the plain.
  /// b0: the height its floor and rim are measured from; depth: down to the floor.
  static float ApplyRimmedPit(Noise n, float h, float wx, float wz, float cx, float cz, float r0,
    float b0, float depth)
  {
    float d = Dist(wx, wz, cx, cz);
    if (d > r0 * 1.8f) return h;
    float ux = (wx - cx) / MathF.Max(d, 1), uz = (wz - cz) / MathF.Max(d, 1);
    // An uneven outline: broad bulges, and bites a few metres deep where the edge broke away.
    float r = r0 * (1 + 0.07f * n.Perlin(ux * 1.7f + cx, uz * 1.7f + cz))
      + 5 * n.Fbm(wx / 17f + 13, wz / 17f - 6, 3);
    float dr = d / r;
    float rim = 0.133f * r0;
    // Where the ground falls away below the pit's own level, a rampart holds the pit up to that
    // level, so the wall never dips below the floor and the pit can hold a lake (Winnipeg
    // Lacus).
    float datum = Lerp(MathF.Max(h, b0), h, Smoothstep(1.0f, 1.5f, dr));
    datum = Lerp(datum, b0, Smoothstep(1.0f, 0.7f, dr));
    // The wall falls just under the slope limit (LimitSlope), which would otherwise wear down
    // the thin rims, and rounds over into the crest within a few metres.
    const float Round = 3.5f;
    float wall = 1.4f * Round * MathF.Log(1 + MathF.Exp(MathF.Min((r - d) / Round, 40)));
    float crest = dr < 1 ? 1 : MathF.Exp(-Sq((dr - 1) / 0.27f));
    // Shattered rock along the crest: knobs, gaps and loose blocks.
    float near = MathF.Exp(-Sq((d - r) / (6 + 0.1f * r0)));
    if (near > 0.01f)
    {
      var (f1, _, id) = n.Worley(wx / 8f + 21, wz / 8f - 15);
      float block = id % 3 == 0 ? (1.2f + 0.6f * (id % 4)) * Smoothstep(0.5f, 0.2f, f1) : 0;
      datum += near * (5 * (n.Ridged(wx / 19f + 4, wz / 19f + 8, 3) - 0.5f) + block);
    }
    return MathF.Max(b0 - depth + PitRubble(n, wx, wz), datum + rim * crest - wall);
  }
}
