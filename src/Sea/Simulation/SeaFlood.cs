using System;
using System.Collections.Generic;
using UnityEngine;

namespace TitanVT.Sea.Simulation
{
    /// A snapshot for the atmosphere workers and the renderer. Only the main thread building it
    /// reads the live world. Positions are the lower corners of the game's 1 m terrain voxels.
    internal sealed class SeaFlood
    {
        static readonly Vector3Int[] Faces =
        {
            Vector3Int.left, Vector3Int.right, Vector3Int.down, Vector3Int.up,
            new Vector3Int(0, 0, -1), new Vector3Int(0, 0, 1)
        };

        readonly Dictionary<Vector3Int, (float level,
            float floor)> _levels = new Dictionary<Vector3Int, (float, float)>();
        readonly Dictionary<Vector3Int, float> _fills = new Dictionary<Vector3Int, float>();
        readonly HashSet<Vector3Int> _above = new HashSet<Vector3Int>();
        // Overrides of the drawn height field. NaN cuts a dry opening in its buried shore margin.
        internal readonly Dictionary<Vector2Int, float> Shore = new Dictionary<Vector2Int, float>();

        // Only these samples can start a flood or expose the buried mesh. Keep the rest of
        // the mine for traversal, without retesting every inland tunnel for possible inlets.
        internal static bool NearSea(SeaGrid sea, Vector3Int p)
        {
            float mapped = sea.At(p.x + 0.5f, p.z + 0.5f);
            if (p.y < mapped && (p.y + 1 >= mapped || p.y + 1 > sea.Ground(p.x + 0.5f, p.z + 0.5f)))
                return true;
            var cell = Centre(p);
            if (sea.CellFill(cell.x, cell.y, cell.z) > 0) return true;
            foreach (var face in Faces)
                if (Source(sea, p + face) > p.y) return true;
            return false;
        }

        static float Source(SeaGrid sea, Vector3Int p)
        {
            float x = p.x + 0.5f, z = p.z + 0.5f;
            float level = sea.At(x, z);
            if (!(p.y < level)) return float.NaN;
            float ground = sea.Ground(x, z);
            return ground < level && ground < p.y + 1 ? level : float.NaN;
        }

        // The saved minimum includes the far edges of the column. Retain the original
        // atmosphere only if some part of that sea is actually open inside this cell.
        static float OriginalFill(SeaGrid sea, Vector3Int cell, Dictionary<Vector3Int, float> dug,
            Func<Vector3Int, bool> open)
        {
            float mapped = sea.CellFill(cell.x, cell.y, cell.z);
            if (mapped <= 0f) return 0f;
            for (int i = 0; i < 8; i++)
            {
                var p = cell - new Vector3Int(i & 1, (i >> 1) & 1, i >> 2);
                if (!dug.ContainsKey(p) && Source(sea, p) > p.y && open(p)) return mapped;
            }
            return 0f;
        }

        public SeaFlood(SeaGrid sea, Dictionary<Vector3Int, float> dug, Func<Vector3Int, bool> open,
            Func<Vector3Int, Vector3Int, bool> canPass,
            IEnumerable<Vector3Int> nearSea = null)
        {
            // An inlet needs an actual open neighbour in the original sea. The ground saved in
            // SeaGrid is a minimum across a whole 2 m column and cannot rule out a thin rock wall.
            var inlets = new List<(Vector3Int point, float level)>();
            foreach (var p in nearSea ?? dug.Keys)
            {
                float floor = dug[p];
                var cell = Centre(p);
                if (!_fills.ContainsKey(cell)) _fills.Add(cell, OriginalFill(sea, cell, dug, open));
                float mapped = sea.At(p.x + 0.5f, p.z + 0.5f);
                if (floor < mapped && p.y + 1 >= mapped)
                    Shore[new Vector2Int(p.x, p.z)] = float.NaN;

                float best = float.NegativeInfinity;
                foreach (var face in Faces)
                {
                    var q = p + face;
                    if (dug.ContainsKey(q) || (q.y < p.y && floor > p.y)) continue;
                    float level = Source(sea, q);
                    if (level > best && floor < level && open(q) && canPass(p, q)) best = level;
                }
                if (best > p.y) inlets.Add((p, best));
            }

            // Higher inlets can cross every sill a lower one could. Visit them first so each
            // excavated voxel is flooded at most once, independent of mining order.
            inlets.Sort((a, b) => b.level.CompareTo(a.level));
            var pending = new Queue<Vector3Int>();
            foreach (var inlet in inlets)
            {
                if (_levels.ContainsKey(inlet.point)) continue;
                float level = inlet.level;
                _levels.Add(inlet.point, (level, dug[inlet.point]));
                pending.Enqueue(inlet.point);
                while (pending.Count != 0)
                {
                    var p = pending.Dequeue();
                    var cell = Centre(p);
                    float floor = dug[p];
                    float fill = SeaGrid.FillUnder(level, floor, cell.y);
                    if (!_fills.TryGetValue(cell, out float old) || fill > old) _fills[cell] = fill;
                    if (p.y + 1 >= level)
                    {
                        // Only the highest surface in a column belongs on the mesh. Inlets
                        // are processed highest first, and a dry cut has a NaN placeholder.
                        var column = new Vector2Int(p.x, p.z);
                        if (Shore.TryGetValue(column, out float top))
                        {
                            if (float.IsNaN(top)) Shore[column] = level;
                        }
                        else if (!(sea.WetAt(p.x + 0.5f, p.z + 0.5f) > level))
                            Shore.Add(column, level);
                        _above.Add(cell + Vector3Int.up * 2);
                    }
                    foreach (var face in Faces)
                    {
                        var q = p + face;
                        if (q.y >= level || !dug.TryGetValue(q, out float bottom) || bottom >= level
                            || _levels.ContainsKey(q))
                            continue;
                        // A sloping shelf admits flow over the top, but still seals the rock
                        // underneath.
                        if ((q.y < p.y && floor > p.y) || (q.y > p.y && bottom > q.y)
                            || !canPass(p, q))
                            continue;
                        _levels.Add(q, (level, bottom));
                        pending.Enqueue(q);
                    }
                }
            }

            // A steep bank can share a ground minimum with open water in the other half of
            // the same column. A known dry excavation there takes precedence for point tests.
            foreach (var p in nearSea ?? dug.Keys)
                if (!_levels.ContainsKey(p) && Source(sea, p) > p.y) _levels.Add(p, (0f, p.y));
        }

        // WorldGrid centres are odd metres, including on the negative side of the origin.
        internal static Vector3Int Centre(Vector3Int p) =>
            new Vector3Int(p.x | 1, p.y | 1, p.z | 1);

        internal bool Touches(Vector3Int p)
        {
            if (_levels.ContainsKey(p)) return true;
            foreach (var face in Faces)
                if (_levels.ContainsKey(p + face)) return true;
            return false;
        }

        // Door positions are on 2 m cell boundaries. Test both sides, including a
        // currently blocked inlet where the dry cell has an explicit fill of zero.
        internal bool TouchesFace(Vector3 face)
        {
            var p = Vector3Int.RoundToInt(face);
            return _fills.ContainsKey(Centre(p)) || _fills.ContainsKey(Centre(p - Vector3Int.one));
        }

        public float Depth(Vector3 position, float original = 0f)
        {
            if (!_levels.TryGetValue(Vector3Int.FloorToInt(position), out var water))
                return original;
            return position.y >= water.floor ? Math.Max(0, water.level - position.y) : 0f;
        }

        public bool Above(Vector3 centre) => _above.Contains(Vector3Int.RoundToInt(centre));

        public float CellFill(Vector3 centre, float original = 0f) =>
            _fills.TryGetValue(Vector3Int.RoundToInt(centre), out float fill) ? fill : original;

        public bool Surface(Vector3 p, out float level) =>
            Shore.TryGetValue(new Vector2Int(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z)),
                out level);

        public float MaxLevelIn(Vector3 min, Vector3 max, float level)
        {
            foreach (var pair in Shore)
            {
                var p = pair.Key;
                if (p.x <= max.x && p.x + 1 > min.x && p.y <= max.z && p.y + 1 > min.z &&
                    !float.IsNaN(pair.Value) && !(pair.Value <= level)) level = pair.Value;
            }
            return level;
        }
    }
}
