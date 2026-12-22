using TitanVT.Tools.TerrainGen.Terrain;
using static TitanVT.Tools.TerrainGen.Terrain.Noise;

namespace TitanVT.Tools.TerrainGen.Generation;

public static partial class Generator
{
    /// How far into Sikun Labyrinthus a point is, 0 outside to 1 deep in the labyrinth, in
    /// BaseHeight's warped coordinates. Its edges wander, so the plateau does not end in a ruled
    /// line.
    static float SikunMask(Noise n, float wpx, float wpz) =>
        Smoothstep(-380, -800, wpx + 170 * n.Fbm(wpz / 420f + 17, 4.2f, 3))
            * Smoothstep(-760, -1100, wpz + 170 * n.Fbm(wpx / 420f - 9, 7.7f, 3));

    /// The same at a world point, for passes that work on the height grid.
    static float SikunMaskAt(Noise n, float wx, float wz) =>
        SikunMask(n, wx + 140 * n.Fbm(wx / 900f, wz / 900f, 3),
            wz + 140 * n.Fbm(wx / 900f + 50, wz / 900f - 30, 3));

    static SikunDrainage sikunNet;
    static readonly object sikunLock = new();

    static SikunDrainage SikunNet(Noise n)
    {
        lock (sikunLock)
        {
            if (sikunNet?.Noise != n) sikunNet = new SikunDrainage(n);
            return sikunNet;
        }
    }

    /// The valley network of Sikun Labyrinthus: a drainage tree grown over the plateau, the way
    /// rain run-off dissects it. Every valley leads out to the plains at the plateau's edge; small
    /// gullies join into tributaries and trunks that widen and deepen downstream.
    sealed class SikunDrainage
    {
        public readonly Noise Noise;
        const float G = 26;                   // node spacing (m)
        const float X0 = -2048, Z0 = -2048, X1 = -150, Z1 = -500;
        const int MinFlow = 2;  // nodes draining through an edge before it is cut as a valley
        readonly int nx, nz;
        readonly float[] px, pz;
        readonly int[] recv, flow;
        readonly bool[] head;

        public SikunDrainage(Noise n)
        {
            Noise = n;
            nx = (int)((X1 - X0) / G) + 1;
            nz = (int)((Z1 - Z0) / G) + 1;
            int count = nx * nz;
            px = new float[count];
            pz = new float[count]; recv = new int[count]; flow = new int[count];
            var e = new float[count];
            var active = new bool[count];
            var rng = new Random(7177);
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    int k = j * nx + i;
                    px[k] = X0 + i * G + 0.7f * G * ((float)rng.NextDouble() - 0.5f);
                    pz[k] = Z0 + j * G + 0.7f * G * ((float)rng.NextDouble() - 0.5f);
                    float sw = SikunMaskAt(n, px[k], pz[k]);
                    active[k] = sw > 0.02f;
                    // Run-off heads away from the high south-west toward the plains, wandering on
                    // the way.
                    e[k] = 30 * sw + 0.012f * (-px[k] - pz[k])
                        + 38 * n.Fbm(px[k] / 380f + 4, pz[k] / 380f - 11, 4)
                           + 12 * (float)rng.NextDouble();
                    recv[k] = -1;
                }

            // Priority flood from the edge of the plateau: each node drains to the neighbour it was
            // reached from, so the whole plateau forms one forest of trees rooted at the plains.
            var done = new bool[count];
            var order = new List<int>(count);
            var heap = new PriorityQueue<int, float>();
            for (int j = 0; j < nz; j++)
                for (int i = 0; i < nx; i++)
                {
                    int k = j * nx + i;
                    if (!active[k]) continue;
                    bool edge = false;
                    for (int dj = -1; dj <= 1 && !edge; dj++)
                        for (int di = -1; di <= 1; di++)
                        {
                            int a = i + di, b = j + dj;
                            if (a >= 0 && b >= 0 && a < nx && b < nz && !active[b * nx + a])
                            {
                                edge = true;
                                break;
                            }
                        }
                    if (edge) { heap.Enqueue(k, e[k]); done[k] = true; }
                }
            while (heap.TryDequeue(out int k, out float key))
            {
                order.Add(k);
                int i = k % nx, j = k / nx;
                for (int dj = -1; dj <= 1; dj++)
                    for (int di = -1; di <= 1; di++)
                    {
                        int a = i + di, b = j + dj;
                        if (a < 0 || b < 0 || a >= nx || b >= nz) continue;
                        int m = b * nx + a;
                        if (done[m] || !active[m]) continue;
                        done[m] = true;
                        recv[m] = k;
                        heap.Enqueue(m, MathF.Max(e[m], key + 0.01f));
                    }
            }
            for (int q = order.Count - 1; q >= 0; q--)
            {
                int k = order[q];
                flow[k] += 1;
                if (recv[k] >= 0) flow[recv[k]] += flow[k];
            }

            // Smooth each valley along its course (toward the node downstream and the main one
            // upstream), so it winds in curves instead of zigzagging from node to node.
            var main = new int[count];
            Array.Fill(main, -1);
            foreach (int k in order)
                if (recv[k] >= 0 && (main[recv[k]] < 0 || flow[k] > flow[main[recv[k]]]))
                    main[recv[k]] = k;
            // A valley head: no valley comes in from above it.
            head = new bool[count];
            for (int k = 0; k < count; k++) head[k] = main[k] < 0 || flow[main[k]] < MinFlow;
            for (int it = 0; it < 3; it++)
            {
                var sx = (float[])px.Clone(); var sz = (float[])pz.Clone();
                for (int k = 0; k < count; k++)
                {
                    if (recv[k] < 0 || main[k] < 0) continue;
                    int a = recv[k], b = main[k];
                    sx[k] = 0.5f * px[k] + 0.25f * (px[a] + px[b]);
                    sz[k] = 0.5f * pz[k] + 0.25f * (pz[a] + pz[b]);
                }
                Array.Copy(sx, px, count); Array.Copy(sz, pz, count);
            }
        }

        /// How deep the valleys cut at (x, z), 0 on the plateau to 1 on a trunk valley's floor, and
        /// how much of that is floor rather than wall. wide (0..1) opens the valleys up toward the
        /// plateau's edge; relief is the plateau's height over the trunk floors (m), which sets how
        /// far the walls reach back. jag (m) pushes the walls in and out, for spurs and alcoves
        /// along them; the valley's middle stays where it is.
        public (float cut, float floor) At(float x, float z, float wide, float relief, float jag)
        {
            int ci = (int)MathF.Round((x - X0) / G), cj = (int)MathF.Round((z - Z0) / G);
            float cut = 0, floor = 0;
            for (int j = cj - 6; j <= cj + 6; j++)
            {
                if (j < 0 || j >= nz) continue;
                for (int i = ci - 6; i <= ci + 6; i++)
                {
                    if (i < 0 || i >= nx) continue;
                    int k = j * nx + i, r = recv[k];
                    if (r < 0 || flow[k] < MinFlow) continue;
                    // Width and depth grow smoothly along the segment toward the flow below it, so
                    // floors and walls run on without a step at every node.
                    float ax = px[r] - px[k], az = pz[r] - pz[k];
                    float t = Math.Clamp(((x - px[k]) * ax + (z - pz[k]) * az)
                        / MathF.Max(ax * ax + az * az, 1e-3f), 0, 1);
                    float dx = x - (px[k] + t * ax), dz = z - (pz[k] + t * az);
                    float d = MathF.Sqrt(dx * dx + dz * dz);
                    float f = Lerp(flow[k], flow[r], t);
                    d = MathF.Max(0, d + jag * Smoothstep(0, 12, d));
                    // Valley heads taper to a point.
                    float taper = head[k] ? Smoothstep(-0.2f, 0.9f, t) : 1;
                    float hw = MathF.Min(1.5f + 1.3f * MathF.Sqrt(f), 30)
                        * (1 + 1.4f * wide) * taper;
                    // Gully heads hang high on the slopes; valleys deepen downstream.
                    float depth = Math.Clamp(0.3f + 0.24f * MathF.Log2(f / MinFlow), 0.3f, 1)
                        * (0.4f + 0.6f * taper);
                    // Walls drawn somewhat steeper than the 55 degree slope limit, which trims them
                    // into rugged faces.
                    float wall = 2 + 0.6f * relief * depth;
                    if (d >= hw + wall) continue;
                    float p = Smoothstep(hw + wall, hw, d);
                    if (depth * p > cut) { cut = depth * p; floor = Smoothstep(hw, hw * 0.6f, d); }
                }
            }
            return (cut, floor);
        }
    }
}
