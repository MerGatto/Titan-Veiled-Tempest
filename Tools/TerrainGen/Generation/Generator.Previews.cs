using System.Text;
using TitanVT.Shared;
using TitanVT.Tools.TerrainGen.Imaging;
using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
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
                img[px, py, 0] = v * (0.75f + 0.25f * elev);
                img[px, py, 1] = v * (0.8f + 0.1f * elev);
                img[px, py, 2] = v * (1.0f - 0.2f * elev);
            }
        return img;
    }

    /// Relief with the liquid the game will draw: dark where its surface is above the ground,
    /// deeper = darker.
    static Image WaterRelief(float[,] h, float[,] water, float cx, float cz, float extent, int size)
    {
        var img = Relief(h, cx, cz, extent, size);
        float m = extent / size;
        for (int py = 0; py < size; py++)
            for (int px = 0; px < size; px++)
            {
                float wx = cx - extent / 2 + px * m, wz = cz + extent / 2 - py * m;
                int x = Math.Clamp((int)wx + Half, 0, N - 1),
                    z = Math.Clamp((int)wz + Half, 0, N - 1);
                float depth = Water.SurfaceAt(water, wx, wz) - h[x, z];
                if (depth <= 0) continue;
                float a = 0.55f + 0.4f * Math.Clamp(depth / 15f, 0, 1);
                float[] liquid = { 0.16f, 0.11f, 0.05f };
                for (int c = 0; c < 3; c++)
                    img[px, py, c] = img[px, py, c] * (1 - a) + liquid[c] * a;
            }
        return img;
    }

    /// Minimap tinted by named region; liquid methane in solid blue (darker = deeper) with a white
    /// shoreline; POIs yellow and numbered, spawns red as S1.., with a legend naming each on the
    /// right.
    static Image Overview(float[,] h, float[,] water, Image named, List<Poi> pois,
        List<Spawn> spawns)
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
                    foreach (var (nx, ny) in new[] { (x + 1, y), (x - 1, y),
                        (x, y + 1), (x, y - 1) })
                        if (nx >= 0 && ny >= 0 && nx < 512 && ny < 512 && depth[nx, ny] <= 0)
                            shore = true;
                    float t = Math.Clamp(d / 20f, 0, 1);
                    float[] col = shore
                        ? new[] { 0.92f, 0.97f, 1f }
                        : new[] { Lerp(0.25f, 0.04f, t), Lerp(0.55f, 0.16f, t),
                            Lerp(0.95f, 0.5f, t) };
                    for (int c = 0; c < 3; c++) img[x, y, c] = col[c];
                    continue;
                }
                for (int c = 0; c < 3; c++)
                    img[x, y, c] = mini[x, y, c] * 0.7f + named[x, y, c] * 0.3f;
            }
        // Doubled map with numbered markers (spawns S1.., POIs 1..) and a legend panel on the
        // right.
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
                    outImg[x, y, 0] = rim ? 0.05f : col.r;
                    outImg[x, y, 1] = rim ? 0.05f : col.g; outImg[x, y, 2] = rim ? 0.05f : col.b;
                }
        }
        (int x, int y) ToPx(float wx, float wz) =>
            ((int)((wx + Half) / 8 * scale), mapPx - 1 - (int)((wz + Half) / 8 * scale));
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
        for (int i = 0; i < spawns.Count; i++)
            OnMap(spawns[i].X, spawns[i].Z, $"S{i + 1}", spawnCol, 6);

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
        // the map is tinted by the named region colour; a swatch of each tint, over the mean ground
        // colour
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
        PixelFont.Draw(outImg, lx0, Math.Max(ly, mapPx - 30), "BLUE: LIQUID METHANE", 2,
            (0.4f, 0.65f, 1f));
        return outImg;
    }

    /// The named region image split back into regions: region index per pixel (named regions, then
    /// outlands), liquid methane per pixel, pixel count per region, and each pixel's distance in
    /// pixels to another region.
    static (NamedRegion[] regions, int[,] idx, bool[,] wet, int[] count,
        float[,] dist) RegionLayout(float[,] h, float[,] water, Image named)
    {
        const int size = RegionTexSize;
        var regions = NamedRegions.Concat(Outlands).ToArray();
        int Index(int x, int y)
        {
            int r = (int)MathF.Round(named[x, y, 0] * 255), g = (int)MathF.Round(
                named[x, y, 1] * 255), b = (int)MathF.Round(named[x, y, 2] * 255);
            for (int i = 0; i < regions.Length; i++)
                if (regions[i].R == r && regions[i].G == g && regions[i].B == b) return i;
            throw new InvalidOperationException(
                $"named region colour {r},{g},{b} is not in the region list");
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
                wet[x, y] = Water.SurfaceAt(water, wx, wz)
                    - h[(int)wx + Half, (int)wz + Half] > 0.3f;
            }

        // distance of each pixel to the nearest other region (chamfer distance, two passes)
        var dist = new float[size, size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool border = x == 0 || y == 0 || x == size - 1 || y == size - 1
                    || idx[x - 1, y] != idx[x, y] || idx[x + 1, y] != idx[x, y]
                        || idx[x, y - 1] != idx[x, y] || idx[x, y + 1] != idx[x, y];
                dist[x, y] = border ? 0 : float.MaxValue;
            }
        for (int y = 1; y < size; y++)
            for (int x = 1; x < size - 1; x++)
                dist[x, y] = MathF.Min(dist[x, y],
                    MathF.Min(MathF.Min(dist[x - 1, y], dist[x, y - 1]) + 1,
                    MathF.Min(dist[x - 1, y - 1], dist[x + 1, y - 1]) + 1.414f));
        for (int y = size - 2; y >= 0; y--)
            for (int x = size - 2; x > 0; x--)
                dist[x, y] = MathF.Min(dist[x, y],
                    MathF.Min(MathF.Min(dist[x + 1, y], dist[x, y + 1]) + 1,
                    MathF.Min(dist[x + 1, y + 1], dist[x - 1, y + 1]) + 1.414f));
        return (regions, idx, wet, count, dist);
    }

    /// Teleport target in the middle of each named region: the dry point farthest from its borders.
    static List<(string Name, float X, float Z)> RegionCentres(float[,] h,
        float[,] water, Image named)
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
            if (best[i].d < 0)
                throw new InvalidOperationException($"named region {r.Name} has no dry ground");
            var (wx, wz) = RegionPixelToWorld(best[i].x, best[i].y, size);
            return (r.Name, wx + 4, wz + 4); // pixel centre
        }).ToList();
    }

    /// Named region map: the minimap shaded in each region's colour, region borders dark, the
    /// shoreline of the liquid methane white, the area outside the mission boundary (the outlands)
    /// dimmed, each region numbered at the point deepest inside it, spawns marked, and a legend of
    /// numbers, names and shares of the playable area.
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
                int nx = Math.Min(size - 1, sx + (x % scale == scale - 1 ? 1 : 0)),
                    ny = Math.Min(size - 1, sy + (y % scale == scale - 1 ? 1 : 0));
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
            PixelFont.Draw(img, spot[i].x * scale - w / 2,
                spot[i].y * scale - PixelFont.GlyphH * 3 / 2, label, 3, white, outline: true);
        }
        for (int i = 0; i < spawns.Count; i++)
        {
            int px = (int)((spawns[i].X + Half) / 8 * scale),
                py = mapPx - 1 - (int)((spawns[i].Z + Half) / 8 * scale);
            for (int dy = -5; dy <= 5; dy++)
                for (int dx = -5; dx <= 5; dx++)
                {
                    int x = px + dx, y = py + dy;
                    if (x < 0 || y < 0 || x >= mapPx || y >= mapPx) continue;
                    bool rim = Math.Abs(dx) > 4 || Math.Abs(dy) > 4;
                    img[x, y, 0] = rim ? 0.05f : 1f;
                    img[x, y, 1] = rim ? 0.05f : 0.25f; img[x, y, 2] = rim ? 0.05f : 0.2f;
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
                for (int x = lx0 + 36; x < lx0 + 60; x++)
                {
                    img[x, y, 0] = r.R / 255f;
                    img[x, y, 1] = r.G / 255f;
                    img[x, y, 2] = r.B / 255f;
                }
        }
        PixelFont.Draw(img, lx0, ly, "NAMED REGIONS", 2, white); ly += line + 6;
        for (int i = 0; i < NamedRegions.Length; i++)
        {
            var r = NamedRegions[i];
            PixelFont.Draw(img, lx0, ly, $"{i + 1}", 2, white);
            Swatch(r);
            PixelFont.Draw(img, lx0 + 70, ly,
                $"{r.Name} {100f * count[i] / playable:F0} PCT", 2, white);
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
    static Image DeepMiningPreview(float[,] h, Image deep, int[,] ores, Image named, Image mission,
        List<Poi> pois, List<Spawn> spawns)
    {
        var mini = Minimap(h);
        const int scale = 2, mapPx = RegionTexSize * scale, panelW = 470, line = 19;
        var img = new Image(mapPx + panelW, mapPx, 3);
        bool Differs(Image src, int x0, int y0, int x1, int y1)
        {
            if (x1 < 0 || y1 < 0 || x1 >= RegionTexSize || y1 >= RegionTexSize) return false;
            for (int c = 0; c < 3; c++)
                if (MathF.Abs(src[x0, y0, c] - src[x1, y1, c]) > 0.01f) return true;
            return false;
        }
        for (int y = 0; y < mapPx; y++)
            for (int x = 0; x < mapPx + panelW; x++)
            {
                if (x >= mapPx) { for (int c = 0; c < 3; c++) img[x, y, c] = 0.12f; continue; }
                int sx = x / scale, sy = y / scale;
                // borders on the right and bottom edge of each source pixel
                int nx = (x % scale == scale - 1)
                    ? sx + 1
                    : sx, ny = (y % scale == scale - 1) ? sy + 1 : sy;
                bool edge = (nx != sx || ny != sy)
                    && (Differs(deep, sx, sy, nx, sy) || Differs(deep, sx, sy, sx, ny));
                bool namedEdge = (nx != sx || ny != sy)
                    && (Differs(named, sx, sy, nx, sy) || Differs(named, sx, sy, sx, ny));
                for (int c = 0; c < 3; c++)
                    img[x, y, c] = edge
                        ? 0.02f
                        : namedEdge ? 0.85f : mini[sx, sy, c] * 0.45f + deep[sx, sy, c] * 0.55f;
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
                    img[x, y, 0] = rim ? 0.05f : col.r;
                    img[x, y, 1] = rim ? 0.05f : col.g; img[x, y, 2] = rim ? 0.05f : col.b;
                }
        }
        void OnMap(float wx, float wz, string label, (float r, float g, float b) col, int size)
        {
            int px = (int)((wx + Half) / 8 * scale),
                py = mapPx - 1 - (int)((wz + Half) / 8 * scale);
            Marker(px, py, col, size);
            int w = PixelFont.Measure(label, 2);
            int lx = px + size + 4 + w < mapPx ? px + size + 4 : px - size - 4 - w;
            PixelFont.Draw(img, lx, py - PixelFont.GlyphH, label, 2, col, outline: true);
        }
        for (int i = 0; i < pois.Count; i++) OnMap(pois[i].X, pois[i].Z, $"{i + 1}", poiCol, 3);
        for (int i = 0; i < spawns.Count; i++)
            OnMap(spawns[i].X, spawns[i].Z, $"S{i + 1}", spawnCol, 5);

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
            PixelFont.Draw(img, lx0 + 42, ly,
                $"{d.Id.ToUpperInvariant()} {100f * area[k] / total:F0} PCT X{patches[k]}", 2,
                white);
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
        static string SpawnId(Spawn s) => TitanWorld.Id + "Spawn" + s.Key;
        static string RegionId(NamedRegion r) => TitanWorld.Id + "NamedRegion" + r.Key;
        static string PoiId(Poi p) => TitanWorld.Id + "Poi" + p.Key;
        static string PoiRegionId(Poi p) => TitanWorld.Id + "PoiRegion" + p.Key;

        var sb = new StringBuilder();
        sb.AppendLine("<!-- start locations -->");
        foreach (var s in spawns)
        {
            sb.AppendLine($"<!-- roughness {s.Roughness:F1} m, ground {s.Height:F0} m -->");
            sb.AppendLine($"<StartLocation Id=\"{SpawnId(s)}\">");
            sb.AppendLine($"  <Name Key=\"{SpawnId(s)}Name\"/>");
            sb.AppendLine($"  <Description Key=\"{SpawnId(s)}Description\"/>");
            sb.AppendLine($"  <Position x=\"{s.X}\" y=\"{s.Z}\"/>");
            sb.AppendLine("</StartLocation>");
        }
        sb.AppendLine("<!-- named regions -->");
        foreach (var r in NamedRegions.Concat(Outlands))
            sb.AppendLine($"<Region Id=\"{RegionId(r)}\" R=\"{r.R}\" G=\"{r.G}\" B=\"{r.B}\">" +
                $"<Name Key=\"{RegionId(r)}Name\"/></Region>");
        sb.AppendLine("<!-- poi regions -->");
        foreach (var p in pois)
            sb.AppendLine($"<Region Id=\"{PoiRegionId(p)}\" R=\"{p.R}\" G=\"{p.G}\" B=\"{p.B}\"/>");
        foreach (var p in pois)
        {
            sb.AppendLine($"<!-- {p.Name}: teleport {p.X} {p.Z} -->");
            sb.AppendLine($"<PointOfInterest Id=\"{PoiId(p)}\">");
            sb.AppendLine($"  <Region Id=\"{PoiRegionId(p)}\"/>");
            sb.AppendLine($"  <Name Key=\"{PoiId(p)}Name\"/>");
            sb.AppendLine($"  <Description Key=\"{PoiId(p)}Description\"/>");
            sb.AppendLine("</PointOfInterest>");
        }
        sb.AppendLine("<!-- language -->");
        void Rec(string k, string v) =>
            sb.AppendLine($"<Record><Key>{k}</Key><Value>{v}</Value></Record>");
        void Describe(string id, string name, string description)
        {
            Rec(id + "Name", name);
            Rec(id + "Description", description);
        }
        foreach (var s in spawns) Describe(SpawnId(s), s.Name, s.Description);
        foreach (var r in NamedRegions.Concat(Outlands)) Rec(RegionId(r) + "Name", r.Name);
        foreach (var p in pois) Describe(PoiId(p), p.Name, p.Description);
        return sb.ToString();
    }

    /// Console commands to jump to each POI and spawn, numbered as on overview.png, each in its own
    /// code block so it copies in one click. The game's teleport takes world x and z (it calls the
    /// second one y) and finds the ground itself.
    static string Teleports(List<Poi> pois, List<Spawn> spawns,
        List<(string Name, float X, float Z)> regions)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {TitanWorld.Id} teleports");
        sb.AppendLine();
        sb.AppendLine("Paste into the game console. Spawn and POI numbers match `overview.png`, " +
            "region numbers `named_regions.png`.");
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
        Section("Named regions (middle, on dry ground)",
            regions.Select((r, i) => ($"{i + 1}", r.Name, r.X, r.Z)));
        return sb.ToString();
    }

    /// 1024 px grayscale preview, north (+z) at the top.
    internal static Image HeightPreview(float[,] h)
    {
        const int size = 1024;
        int step = Voxel.WorldSize / size;
        float min = float.MaxValue, max = float.MinValue;
        foreach (float v in h)
            if (!float.IsNaN(v)) { min = Math.Min(min, v); max = Math.Max(max, v); }
        var img = new Image(size, size, 1);
        for (int py = 0; py < size; py++)
            for (int px = 0; px < size; px++)
            {
                float v = h[px * step, (size - 1 - py) * step];
                img[px, py, 0] = float.IsNaN(v) ? 0 : (v - min) / (max - min);
            }
        return img;
    }
}
