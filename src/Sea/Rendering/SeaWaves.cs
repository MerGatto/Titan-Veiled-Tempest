using System;
using System.Collections.Generic;
using UnityEngine;

namespace TitanVT.Sea.Rendering
{
    /// The original sea vertices followed by space for a reusable, finer square around the camera.
    /// Only the square rolls. The same vertices feed both faces, refraction and storm depth.
    internal sealed class SeaWaves
    {
        // Subdivide the 8 m cells into 1 m steps. Allow a metre past the halfway point
        // before shifting the square so a bobbing camera won't repeatedly rebuild it.
        const int Radius = 4, Steps = 8, Width = 2 * Radius * Steps + 1;
        const float ShiftAt = 0.625f;
        const float Calm = 0.045f;
        public const float MaxHeight = 0.24f;
        const float Tau = 2f * Mathf.PI;
        const float TurnFade = 1.5f;

        // The UVs rotate so the ripple texture's preferred axis always points downwind.
        public static readonly Vector2 WindUv = new Vector2(Mathf.Cos(RippleTextures.Prevailing),
            Mathf.Sin(RippleTextures.Prevailing));
        Vector2 _downwind = WindUv;
        bool _started;
        public bool StormDriven { get; private set; }
        public float UvTurn { get; private set; }
        public float Shown { get; private set; } = 1f;

        // CreateMesh emits triangles in (z, x) cell order, starting at the cell's low corner.
        // Keep their slots stable. A subdivided triangle uses its own slot plus a shared tail.
        readonly int[] _original, _near;
        int[] _top, _under;
        readonly Vector2Int[] _grid;
        // At most two triangles per cell, including one ring of neighbours for the seam.
        const int PatchSide = 2 * Radius + 2;
        readonly int[] _patch = new int[2 * PatchSide * PatchSide];
        int _patchCount, _indexCount, _shoreEnd, _shoreCount;
        readonly HashSet<int> _replaced = new HashSet<int>();
        Dictionary<Vector2Int, float> _shore;
        float _lowest, _highest;
        Vector3[] _normal;
        Vector4[] _angles = new Vector4[Width * Width];
        readonly float _cell, _reach;
        int _centreX = int.MinValue, _centreZ = int.MinValue;
        // Shared distance in metres. Keep sub-frame precision through long sessions.
        double _travel;
        float[] _heights = new float[Width * Width];
        float[] _fade = new float[Width * Width];
        Vector3 _fadeFrom;
        bool _fadeValid;

        public Vector3[] Flat;
        int ShoreStart => CoarseCount + Width * Width;
        public int FirstAnimated => Active ? CoarseCount : ShoreStart;
        public int VertexCount => _shoreCount > 0
            ? ShoreStart + _shoreCount
            : Active ? ShoreStart : CoarseCount;
        public ArraySegment<int> Triangles => new ArraySegment<int>(_top, 0, _indexCount);
        public ArraySegment<int> Underside => new ArraySegment<int>(_under, 0, _indexCount);
        public int CoarseCount => _near.Length;
        public int CoarseIndexCount => _original.Length;
        // Only this range of coarse indices and the fine tail need uploading after a move.
        public int FirstChanged { get; private set; }
        public int EndChanged { get; private set; }
        public bool Active { get; private set; }
        // World-space wave vector (x,z), phase in radians, amplitude in metres. Reflections
        // continue the same two waves beyond the reach of the subdivided mesh.
        public Vector4 WaveA { get; private set; }
        public Vector4 WaveB { get; private set; }

        public SeaWaves(Vector3[] vertices, Vector3[] normals, int[] indices, float cell)
        {
            _original = indices;
            _cell = cell;
            _reach = (Radius - ShiftAt) * cell;
            _near = new int[vertices.Length];
            _grid = new Vector2Int[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
                _grid[i] = new Vector2Int(Mathf.RoundToInt(vertices[i].x / cell),
                    Mathf.RoundToInt(vertices[i].z / cell));
            Flat = new Vector3[vertices.Length + Width * Width];
            _normal = new Vector3[Flat.Length];
            vertices.CopyTo(Flat, 0);
            normals.CopyTo(_normal, 0);
            // Enough for two triangles per fine cell and the fans around all four edges.
            _top = new int[indices.Length + 6 * Width * Width];
            _under = new int[_top.Length];
            for (int i = 0; i < indices.Length; i += 3)
                Write(i, indices[i], indices[i + 1], indices[i + 2]);
            _indexCount = _shoreEnd = indices.Length;
        }

        // A cut into the buried mesh can expose dry ground as well as new sea. Replace just
        // the touched 8 m tiles, at terrain resolution, in both the near and distant mesh.
        // Their triangles live between the fixed indices and the moving patch. The original
        // slots stay in place as zero-area triangles so the row lookup still works.
        public void SetShore(Dictionary<Vector2Int, float> shore)
        {
            if (ReferenceEquals(_shore, shore)) return;
            var old = _shore;
            _shore = shore;
            if (SameShore(old, shore)) return;
            if (Active) RestorePatch();
            Active = false;
            _fadeValid = false;
            _centreX = _centreZ = int.MinValue; // next Recentre refreshes both buffers
            foreach (int i in _replaced) Write(i, _original[i], _original[i + 1], _original[i + 2]);
            _replaced.Clear();
            _shoreCount = 0;
            _shoreEnd = _indexCount = _original.Length;
            if (shore == null || shore.Count == 0) return;

            var tiles = new HashSet<Vector2Int>();
            foreach (var p in shore.Keys)
                tiles.Add(new Vector2Int(Mathf.FloorToInt(p.x / _cell),
                    Mathf.FloorToInt(p.y / _cell)));
            ReserveShore(tiles.Count);

            // Share the waterline vertices with the unchanged parts of each tile.
            var points = new Dictionary<Vector2Int, int>();
            int Point(Vector3 p, Vector3 normal, bool mined = false)
            {
                var key = new Vector2Int((int)p.x, (int)p.z);
                if (points.TryGetValue(key, out int index))
                {
                    // Live edits and the join octree can visit sloping shores in opposite
                    // orders. Use the higher mined edge regardless of which arrived first.
                    if (mined && p.y > Flat[index].y) Flat[index].y = p.y;
                    return index;
                }
                index = ShoreStart + _shoreCount++;
                points.Add(key, index);
                Flat[index] = p;
                _normal[index] = normal;
                _angles[index - CoarseCount] = default;
                return index;
            }

            int Mined(Vector3 p) => Point(p, Vector3.up, mined: true);
            foreach (var pair in shore)
            {
                if (float.IsNaN(pair.Value)) continue;
                var p = new Vector3(pair.Key.x, pair.Value, pair.Key.y);
                int a = Mined(p), b = Mined(p + Vector3.right);
                int c = Mined(p + Vector3.forward), d = Mined(p + Vector3.forward + Vector3.right);
                Add(a, c, d);
                Add(a, d, b);
            }

            void Keep(Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
            {
                var corner = Vector3.Min(a, Vector3.Min(b, c));
                if (!shore.ContainsKey(new Vector2Int((int)corner.x, (int)corner.z)))
                    Add(Point(a, normal), Point(b, normal), Point(c, normal));
            }
            foreach (var tile in tiles)
                for (int i = FirstTriangle(tile.x, tile.y); i < _original.Length
                    && _grid[_original[i]] == tile; i += 3)
                {
                    _replaced.Add(i);
                    Write(i, 0, 0, 0);
                    Vector3 a = Flat[_original[i]];
                    Vector3 du = (Flat[_original[i + 1]] - a) / Steps,
                        dv = (Flat[_original[i + 2]] - a) / Steps;
                    Vector3 normal = Vector3.Cross(du, dv).normalized;
                    for (int u = 0; u < Steps; u++)
                        for (int v = 0; v < Steps - u; v++)
                        {
                            Vector3 p = a + u * du + v * dv;
                            Keep(p, p + du, p + dv, normal);
                            if (u + v < Steps - 1) Keep(p + du, p + du + dv, p + dv, normal);
                        }
                }
            _shoreEnd = _indexCount;
        }

        static bool SameShore(Dictionary<Vector2Int, float> a, Dictionary<Vector2Int, float> b)
        {
            if ((a?.Count ?? 0) != (b?.Count ?? 0)) return false;
            if (a == null || a.Count == 0) return true;
            foreach (var p in a)
                if (!b.TryGetValue(p.Key, out float value) || !value.Equals(p.Value)) return false;
            return true;
        }

        void ReserveShore(int tiles)
        {
            int capacity = (Flat.Length - ShoreStart) / ((Steps + 1) * (Steps + 1));
            if (tiles <= capacity) return;
            capacity = Math.Max(tiles, Math.Max(8, capacity * 2));
            int vertices = ShoreStart + capacity * (Steps + 1) * (Steps + 1);
            Array.Resize(ref Flat, vertices);
            Array.Resize(ref _normal, vertices);
            Array.Resize(ref _angles, vertices - CoarseCount);
            Array.Resize(ref _fade, vertices - CoarseCount);
            Array.Resize(ref _heights, vertices - CoarseCount);
            Array.Resize(ref _top, _original.Length
                + 6 * (Width * Width + capacity * Steps * Steps));
            Array.Resize(ref _under, _top.Length);
        }

        /// Reuse the original triangles everywhere except in the square. Keep the existing
        /// diagonal, sloping river levels and missing half-cells at the edges of the sea.
        public bool Recentre(Vector3 eye)
        {
            float cx = eye.x / _cell, cz = eye.z / _cell;
            int oldX = _centreX, oldZ = _centreZ;
            bool moved = Mathf.Abs(cx - _centreX) >= ShiftAt || Mathf.Abs(cz - _centreZ) >= ShiftAt;
            if (!moved && Active == InReach(eye.y)) return false;
            bool wasActive = Active, first = oldX == int.MinValue;
            FirstChanged = first ? 0 : _original.Length;
            EndChanged = first ? _original.Length : 0;
            if (wasActive)
            {
                IncludePatch();
                RestorePatch();
            }
            if (moved)
            {
                _centreX = Mathf.RoundToInt(cx);
                _centreZ = Mathf.RoundToInt(cz);
                FindPatch();
            }
            Active = InReach(eye.y);
            if (!Active) return wasActive || first;
            IncludePatch();
            if (wasActive) Slide((_centreX - oldX) * Steps, (_centreZ - oldZ) * Steps);
            else Array.Clear(_normal, CoarseCount, Width * Width);
            Array.Clear(_heights, 0, _heights.Length);
            _fadeValid = false;
            RefinePatch();
            return true;
        }

        void IncludePatch()
        {
            FirstChanged = Math.Min(FirstChanged, _patch[0]);
            EndChanged = Math.Max(EndChanged, _patch[_patchCount - 1] + 3);
        }

        void RestorePatch()
        {
            for (int k = 0; k < _patchCount; k++)
            {
                int i = _patch[k];
                Write(i, _original[i], _original[i + 1], _original[i + 2]);
            }
            _indexCount = _shoreEnd;
        }

        void RefinePatch()
        {
            for (int k = 0; k < _patchCount; k++)
            {
                int i = _patch[k];
                int a = _original[i], b = _original[i + 1], c = _original[i + 2];
                if (_near[a] >= 0 && _near[b] >= 0 && _near[c] >= 0) Refine(a, b, c);
                else if (_near[a] >= 0 && _near[b] >= 0) Stitch(a, b, c);
                else if (_near[b] >= 0 && _near[c] >= 0) Stitch(b, c, a);
                else Stitch(c, a, b);
                // Move the last new triangle into the slot of the one it replaced.
                _indexCount -= 3;
                Write(i, _top[_indexCount], _top[_indexCount + 1], _top[_indexCount + 2]);
            }
        }

        // A one-cell shift keeps 57 of the 65 rows or columns. Move their world-space
        // samples together, then invalidate the exposed strips (including row wrap).
        // A zero normal marks a vertex that still needs interpolating, or is dry.
        void Slide(int dx, int dz)
        {
            if (Math.Abs(dx) >= Width || Math.Abs(dz) >= Width)
            {
                Array.Clear(_normal, CoarseCount, Width * Width);
                return;
            }
            int offset = dz * Width + dx;
            int src = Math.Max(0, offset), dst = Math.Max(0, -offset);
            int count = Width * Width - Math.Abs(offset);
            Array.Copy(Flat, CoarseCount + src, Flat, CoarseCount + dst, count);
            Array.Copy(_normal, CoarseCount + src, _normal, CoarseCount + dst, count);
            Array.Copy(_angles, src, _angles, dst, count);
            int row = dz > 0 ? Width - dz : 0;
            Array.Clear(_normal, CoarseCount + row * Width, Math.Abs(dz) * Width);
            if (dx == 0) return;
            int column = dx > 0 ? Width - dx : 0;
            for (int z = 0; z < Width; z++)
                Array.Clear(_normal, CoarseCount + z * Width + column, Math.Abs(dx));
        }

        // Wave displacement has already faded to zero a metre before switching off.
        // Check every frame so a vertical descent also brings the fine grid back.
        bool InReach(float y)
        {
            float limit = _reach + (Active ? 1f : 0f);
            return _patchCount != 0 && y < _highest + limit && y > _lowest - limit;
        }

        void FindPatch()
        {
            _patchCount = 0;
            _lowest = float.PositiveInfinity;
            _highest = float.NegativeInfinity;
            for (int z = _centreZ - Radius - 1; z <= _centreZ + Radius; z++)
            {
                int start = FirstTriangle(_centreX - Radius - 1, z);
                for (int i = start; i < _original.Length; i += 3)
                {
                    var cell = _grid[_original[i]];
                    if (cell.y != z || cell.x > _centreX + Radius) break;
                    if (_replaced.Contains(i)) continue;
                    int inside = Map(_original[i]) + Map(_original[i + 1]) + Map(_original[i + 2]);
                    if (inside >= 2) _patch[_patchCount++] = i;
                }
            }
        }

        int FirstTriangle(int x, int z)
        {
            int lo = 0, hi = _original.Length / 3;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                var cell = _grid[_original[3 * mid]];
                if (cell.y < z || (cell.y == z && cell.x < x)) lo = mid + 1;
                else hi = mid;
            }
            return 3 * lo;
        }

        int Map(int i)
        {
            int x = _grid[i].x - _centreX + Radius, z = _grid[i].y - _centreZ + Radius;
            if (x < 0 || x > 2 * Radius || z < 0 || z > 2 * Radius)
            {
                _near[i] = -1;
                return 0;
            }
            _near[i] = CoarseCount + (z * Width + x) * Steps;
            float y = Flat[i].y;
            if (y < _lowest) _lowest = y;
            if (y > _highest) _highest = y;
            return 1;
        }

        void Write(int i, int a, int b, int c)
        {
            _top[i] = _under[i + 2] = a;
            _top[i + 1] = _under[i + 1] = b;
            _top[i + 2] = _under[i] = c;
        }

        void Add(int a, int b, int c)
        {
            Write(_indexCount, a, b, c);
            _indexCount += 3;
        }

        void Refine(int a, int b, int c)
        {
            int start = _near[a], du = (_near[b] - start) / Steps, dv = (_near[c] - start) / Steps;
            for (int u = 0; u <= Steps; u++)
                for (int v = 0; v <= Steps - u; v++)
                {
                    int i = start + u * du + v * dv;
                    if (_normal[i].y == 0)
                    {
                        float s = (float)u / Steps, t = (float)v / Steps;
                        Flat[i] = Flat[a] + (Flat[b] - Flat[a]) * s + (Flat[c] - Flat[a]) * t;
                        _normal[i] = _normal[a] + (_normal[b] - _normal[a]) * s
                            + (_normal[c] - _normal[a]) * t;
                        _angles[i - CoarseCount] = default;
                    }
                    if (u + v < Steps) Add(i, i + du, i + dv);
                    if (u + v < Steps - 1) Add(i + du, i + du + dv, i + dv);
                }
        }

        // Split a neighbouring triangle into a fan along the fine edge. This keeps it
        // watertight even after world curvature bends the intermediate points.
        void Stitch(int a, int b, int c)
        {
            int step = (_near[b] - _near[a]) / Steps;
            for (int u = 0; u <= Steps; u++)
            {
                int i = _near[a] + u * step;
                if (_normal[i].y == 0)
                {
                    float t = (float)u / Steps;
                    Flat[i] = Vector3.Lerp(Flat[a], Flat[b], t);
                    _normal[i] = Vector3.Lerp(_normal[a], _normal[b], t);
                    _angles[i - CoarseCount] = default;
                }
                if (u < Steps) Add(i, i + step, c);
            }
        }

        // Use the same horizontal direction as the storm and rain. Ignore the rain's downward
        // slant and round-off when the direction carries over between links of a storm.
        public void Steer(float dt, bool storm, Vector3 wind)
        {
            var target = new Vector2(wind.x, wind.z);
            if (!storm) target = _downwind;
            else if (target.sqrMagnitude > 1e-4f) target.Normalize();
            else
            {
                // A missing direction between events must not leave the sea faded out.
                target = _downwind;
                storm = StormDriven;
            }

            if (storm != StormDriven || (target - _downwind).sqrMagnitude > 1e-8f)
            {
                // Changing a world-space direction rotates the pattern about the map origin.
                // Switch both the mesh and the textures together while the waves are flat.
                if (_started)
                {
                    Shown = Mathf.Max(0, Shown - dt / TurnFade);
                    if (Shown > 0) return;
                }
                StormDriven = storm;
                _downwind = target;
                UvTurn = (RippleTextures.Prevailing - Mathf.Atan2(target.y, target.x))
                    * Mathf.Rad2Deg;
                Array.Clear(_angles, 0, _angles.Length);
            }
            else Shown = Mathf.Min(1, Shown + dt / TurnFade);
            _started = true;
        }

        // Mesh UVs rotate with the heading. Subtract travel in that frame because
        // increasing the sample offset moves a texture in the opposite direction.
        public Vector2 TextureOffset(float tileMetres)
        {
            double tiles = -_travel / tileMetres;
            double u = tiles * WindUv.x, v = tiles * WindUv.y;
            return new Vector2((float)(u - Math.Floor(u)), (float)(v - Math.Floor(v)));
        }

        public void Advance(float dt, float wind, Vector3 eye,
                            Vector3[] bent, Vector3[] positions, Vector3[] normals)
        {
            const float kA = Tau / 8.8f, kB = Tau / 6.1f;
            _travel += dt * (1.2f + 0.8f * wind);
            // In calm weather the two trains cross around the last heading.
            Vector2 aDir = _downwind, bDir = _downwind;
            if (!StormDriven)
            {
                float direction = RippleTextures.Prevailing - UvTurn * Mathf.Deg2Rad;
                aDir = new Vector2(Mathf.Cos(direction - 0.19f), Mathf.Sin(direction - 0.19f));
                bDir = new Vector2(Mathf.Cos(direction + 0.51f), Mathf.Sin(direction + 0.51f));
            }
            float ax = kA * aDir.x, az = kA * aDir.y, bx = kB * bDir.x, bz = kB * bDir.y;
            // Project the same displacement onto both wave vectors so even the
            // crossed pattern travels with the ripples without sliding sideways.
            float phaseA = (float)(_travel * (ax * _downwind.x + az * _downwind.y) % Tau);
            float phaseB = (float)((1.7 + _travel * (bx * _downwind.x + bz * _downwind.y)) % Tau);
            float amplitude = Shown * Mathf.Lerp(Calm, MaxHeight, wind);
            WaveA = new Vector4(ax, az, phaseA, amplitude * 0.65f);
            WaveB = new Vector4(bx, bz, phaseB, amplitude * 0.35f);
            if (!Active && _shoreCount == 0) return;
            // The fade follows the camera, independent of wave motion and wind direction.
            bool moved = !_fadeValid || !_fadeFrom.Equals(eye);
            _fadeFrom = eye;
            _fadeValid = true;
            // sin(k.p - phase) and its derivative by angle subtraction.
            float sinA = Mathf.Sin(phaseA), cosA = Mathf.Cos(phaseA);
            float sinB = Mathf.Sin(phaseB), cosB = Mathf.Cos(phaseB);
            for (int i = FirstAnimated; i < VertexCount; i++)
            {
                Vector3 n = _normal[i], p = Flat[i];
                if (n.y == 0) continue;
                int j = i - CoarseCount;
                if (moved) _fade[j] = Fade(p, eye);
                float fade = _fade[j];
                float h = 0;
                if (fade > 0)
                {
                    // Most newly exposed vertices are still outside the fade. Cache their
                    // spatial terms only when needed. A sine/cosine pair is never both zero.
                    Vector4 w = _angles[j];
                    if (w.x == 0 && w.y == 0)
                    {
                        float a = ax * p.x + az * p.z, b = bx * p.x + bz * p.z;
                        _angles[j] = w = new Vector4(Mathf.Sin(a), Mathf.Cos(a),
                            Mathf.Sin(b), Mathf.Cos(b));
                    }
                    float sa = WaveA.w * fade, sb = WaveB.w * fade;
                    h = sa * (w.x * cosA - w.y * sinA) + sb * (w.z * cosB - w.w * sinB);
                    float da = sa * (w.y * cosA + w.x * sinA), db = sb * (w.w * cosB + w.z * sinB);
                    // The slope moves the sky and sun reflections with the crest.
                    n.x -= n.y * (ax * da + bx * db);
                    n.z -= n.y * (az * da + bz * db);
                }
                _heights[j] = h;
                if (i >= ShoreStart)
                {
                    // Keep the splash sampler on the same 1 m grid, even beyond the old shore.
                    int x = (int)p.x - (_centreX - Radius) * Steps,
                        z = (int)p.z - (_centreZ - Radius) * Steps;
                    if ((uint)x < Width && (uint)z < Width) _heights[x + z * Width] = h;
                }
                positions[i] = bent[i];
                positions[i].y += h;
                float inv = 1f / Mathf.Sqrt(n.x * n.x + n.y * n.y + n.z * n.z);
                normals[i] = new Vector3(n.x * inv, n.y * inv, n.z * inv);
            }
        }

        float Fade(Vector3 p, Vector3 eye)
        {
            float x = p.x - eye.x, y = p.y - eye.y, z = p.z - eye.z;
            float distance2 = x * x + y * y + z * z;
            // Taper to zero before the nearest possible join with the coarse mesh.
            if (distance2 >= _reach * _reach) return 0f;
            float distance = Mathf.Sqrt(distance2);
            float fade = Mathf.SmoothStep(0, 1, (_reach - distance) / (2 * _cell));
            // Keep the triangle under a swimmer's eyes at simulation level so the
            // waterline matches the underwater tint. Its longest side is sqrt(2) m.
            if (distance < 2.5f)
                fade *= Mathf.SmoothStep(0, 1,
                    Mathf.Max(distance - 1.5f, Mathf.Abs(y) - MaxHeight));
            return fade;
        }

        /// Sample the two drawn triangles in a fine cell for rain splashes. Called only
        /// where there is a surface. The outer edge of the square has zero displacement.
        public float Offset(Vector3 p)
        {
            if (!Active && _shoreCount == 0) return 0;
            float u = (p.x / _cell - _centreX + Radius) * Steps;
            float v = (p.z / _cell - _centreZ + Radius) * Steps;
            if (u < 0 || v < 0 || u >= Width - 1 || v >= Width - 1) return 0;
            int x = (int)u, z = (int)v, i = x + z * Width;
            float s = u - x, t = v - z;
            return _heights[i] * (1 - Mathf.Max(s, t)) + _heights[i + Width + 1] * Mathf.Min(s, t)
                + (t >= s ? _heights[i + Width] * (t - s) : _heights[i + 1] * (s - t));
        }
    }
}
