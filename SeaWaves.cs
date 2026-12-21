using System;
using System.Collections.Generic;
using UnityEngine;

namespace TitanVT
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
        public static readonly Vector2 WindUv = new Vector2(Mathf.Cos(RippleTextures.Prevailing), Mathf.Sin(RippleTextures.Prevailing));
        Vector2 _downwind = WindUv;
        bool _started, _refreshAngles = true;
        public bool StormDriven { get; private set; }
        public float UvTurn { get; private set; }
        public float Shown { get; private set; } = 1f;

        readonly int[] _original, _near;
        readonly Vector3[] _normal;
        readonly Vector4[] _angles = new Vector4[Width * Width];
        readonly float _cell;
        int _centreX = int.MinValue, _centreZ = int.MinValue;
        // Shared distance in metres. Keep sub-frame precision through long sessions.
        double _travel;
        readonly float[] _heights = new float[Width * Width];

        public readonly Vector3[] Flat;
        public readonly List<int> Triangles;
        public int CoarseCount => _near.Length;
        public bool Active { get; private set; }
        // World-space wave vector (x,z), phase in radians, amplitude in metres. Reflections
        // continue the same two waves beyond the reach of the subdivided mesh.
        public Vector4 WaveA { get; private set; }
        public Vector4 WaveB { get; private set; }

        public SeaWaves(Vector3[] vertices, Vector3[] normals, int[] indices, float cell)
        {
            _original = indices;
            _cell = cell;
            _near = new int[vertices.Length];
            Flat = new Vector3[vertices.Length + Width * Width];
            _normal = new Vector3[Flat.Length];
            vertices.CopyTo(Flat, 0);
            normals.CopyTo(_normal, 0);
            Triangles = new List<int>(indices.Length + 6 * Width * Width);
        }

        /// Reuse the original triangles everywhere except in the square. Keep the existing
        /// diagonal, sloping river levels and missing half-cells at the edges of the sea.
        public bool Recentre(Vector3 eye)
        {
            float cx = eye.x / _cell, cz = eye.z / _cell;
            if (Mathf.Abs(cx - _centreX) < ShiftAt && Mathf.Abs(cz - _centreZ) < ShiftAt) return false;
            _centreX = Mathf.RoundToInt(cx);
            _centreZ = Mathf.RoundToInt(cz);
            bool wasActive = Active;
            Active = false;
            for (int i = 0; i < CoarseCount; i++)
            {
                int x = Mathf.RoundToInt(Flat[i].x / _cell) - _centreX + Radius;
                int z = Mathf.RoundToInt(Flat[i].z / _cell) - _centreZ + Radius;
                bool inside = x >= 0 && x <= Radius * 2 && z >= 0 && z <= Radius * 2;
                _near[i] = inside ? CoarseCount + (z * Width + x) * Steps : -1;
                Active |= inside;
            }
            if (!Active)
            {
                if (!wasActive && Triangles.Count > 0) return false;
                Triangles.Clear();
                Triangles.AddRange(_original);
                return true;
            }
            _refreshAngles = true;
            Array.Clear(_normal, CoarseCount, Width * Width);
            Array.Clear(_heights, 0, _heights.Length);
            Triangles.Clear();
            for (int i = 0; i < _original.Length; i += 3)
            {
                int a = _original[i], b = _original[i + 1], c = _original[i + 2];
                if (_near[a] >= 0 && _near[b] >= 0 && _near[c] >= 0) Refine(a, b, c);
                else if (_near[a] >= 0 && _near[b] >= 0) Stitch(a, b, c);
                else if (_near[b] >= 0 && _near[c] >= 0) Stitch(b, c, a);
                else if (_near[c] >= 0 && _near[a] >= 0) Stitch(c, a, b);
                else Add(a, b, c);
            }
            return true;
        }

        void Add(int a, int b, int c)
        {
            Triangles.Add(a);
            Triangles.Add(b);
            Triangles.Add(c);
        }

        void Refine(int a, int b, int c)
        {
            int start = _near[a], du = (_near[b] - start) / Steps, dv = (_near[c] - start) / Steps;
            for (int u = 0; u <= Steps; u++)
                for (int v = 0; v <= Steps - u; v++)
                {
                    int i = start + u * du + v * dv;
                    float s = (float)u / Steps, t = (float)v / Steps;
                    Flat[i] = Flat[a] + (Flat[b] - Flat[a]) * s + (Flat[c] - Flat[a]) * t;
                    _normal[i] = _normal[a] + (_normal[b] - _normal[a]) * s + (_normal[c] - _normal[a]) * t;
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
                float t = (float)u / Steps;
                Flat[i] = Vector3.Lerp(Flat[a], Flat[b], t);
                _normal[i] = Vector3.Lerp(_normal[a], _normal[b], t);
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
                UvTurn = (RippleTextures.Prevailing - Mathf.Atan2(target.y, target.x)) * Mathf.Rad2Deg;
                _refreshAngles = true;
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
            if (!Active) return;
            float reach = (Radius - ShiftAt) * _cell;
            // sin(k.p - phase) and its derivative by angle subtraction. The spatial
            // terms only change when the grid moves or the wind turns.
            bool refresh = _refreshAngles;
            _refreshAngles = false;
            float sinA = Mathf.Sin(phaseA), cosA = Mathf.Cos(phaseA);
            float sinB = Mathf.Sin(phaseB), cosB = Mathf.Cos(phaseB);
            for (int i = CoarseCount; i < Flat.Length; i++)
            {
                Vector3 n = _normal[i], p = Flat[i];
                if (n.y == 0) continue;
                int j = i - CoarseCount;
                if (refresh)
                {
                    float a = ax * p.x + az * p.z, b = bx * p.x + bz * p.z;
                    _angles[j] = new Vector4(Mathf.Sin(a), Mathf.Cos(a), Mathf.Sin(b), Mathf.Cos(b));
                }
                float x = p.x - eye.x, y = p.y - eye.y, z = p.z - eye.z;
                float distance = Mathf.Sqrt(x * x + y * y + z * z);
                // Taper to zero before the nearest possible join with the coarse mesh.
                float fade = distance >= reach ? 0 : Mathf.SmoothStep(0, 1, (reach - distance) / (2 * _cell));
                // Keep the triangle under a swimmer's eyes at simulation level so the
                // waterline matches the underwater tint. Its longest side is sqrt(2) m.
                if (distance < 2.5f)
                    fade *= Mathf.SmoothStep(0, 1, Mathf.Max(distance - 1.5f, Mathf.Abs(y) - MaxHeight));
                float h = 0;
                if (fade > 0)
                {
                    Vector4 w = _angles[j];
                    float sa = WaveA.w * fade, sb = WaveB.w * fade;
                    h = sa * (w.x * cosA - w.y * sinA) + sb * (w.z * cosB - w.w * sinB);
                    float da = sa * (w.y * cosA + w.x * sinA), db = sb * (w.w * cosB + w.z * sinB);
                    // The slope moves the sky and sun reflections with the crest.
                    n.x -= n.y * (ax * da + bx * db);
                    n.z -= n.y * (az * da + bz * db);
                }
                _heights[j] = h;
                positions[i] = bent[i];
                positions[i].y += h;
                float inv = 1f / Mathf.Sqrt(n.x * n.x + n.y * n.y + n.z * n.z);
                normals[i] = new Vector3(n.x * inv, n.y * inv, n.z * inv);
            }
        }

        /// Sample the two drawn triangles in a fine cell for rain splashes. Called only
        /// where the original sea exists. The outer edge of the square has zero displacement.
        public float Offset(Vector3 p)
        {
            if (!Active) return 0;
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
