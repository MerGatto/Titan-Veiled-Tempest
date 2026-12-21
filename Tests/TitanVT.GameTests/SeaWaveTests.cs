using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Xunit;

namespace TitanVT.GameTests;

public class SeaWaveTests
{
    const int N = 13;
    const float Cell = 8, Edge = (N - 1) * Cell / 2;
    readonly Vector3 _eye = new(0, 2, 0);

    static SeaWaves Ocean()
    {
        var points = new Vector3[N * N];
        var triangles = new List<int>();
        for (int z = 0; z < N; z++)
            for (int x = 0; x < N; x++)
            {
                int i = z * N + x;
                points[i] = new Vector3(x * Cell - Edge, 0, z * Cell - Edge);
                if (x + 1 == N || z + 1 == N) continue;
                triangles.AddRange(new[] { i, i + N, i + N + 1, i, i + N + 1, i + 1 });
            }
        return new SeaWaves(points, Enumerable.Repeat(Vector3.up, points.Length).ToArray(), triangles.ToArray(), Cell);
    }

    [Fact]
    public void FineGridJoinsTheCoarseSeaWithoutGapsOrOverdraw()
    {
        var sea = Ocean();
        sea.Recentre(_eye);
        var edges = new HashSet<(Vector3, Vector3)>();
        void EdgeOfTriangle(Vector3 a, Vector3 b)
        {
            if (!edges.Remove((b, a))) Assert.True(edges.Add((a, b)));
        }
        double area = 0;
        var indices = sea.Triangles;
        for (int i = 0; i < indices.Count; i += 3)
        {
            Vector3 a = sea.Flat[indices[i]], b = sea.Flat[indices[i + 1]], c = sea.Flat[indices[i + 2]];
            float twice = Vector3.Cross(b - a, c - a).y;
            Assert.True(twice > 0);
            area += twice / 2;
            EdgeOfTriangle(a, b);
            EdgeOfTriangle(b, c);
            EdgeOfTriangle(c, a);
        }
        Assert.Equal(4 * Edge * Edge, area, 2);
        Assert.Equal(4 * (N - 1), edges.Count);
        Assert.All(edges, edge => Assert.True(Math.Abs(edge.Item1.x) == Edge || Math.Abs(edge.Item1.z) == Edge));
    }

    [Fact]
    public void SlopedHalfCellStaysOnTheSameSideOfTheShore()
    {
        var sea = new SeaWaves(new[] { Vector3.zero, new Vector3(0, 2, 8), new Vector3(8, 3, 8) },
            new[] { Vector3.up, Vector3.up, Vector3.up }, new[] { 0, 1, 2 }, Cell);
        sea.Recentre(_eye);
        foreach (int i in sea.Triangles)
        {
            var p = sea.Flat[i];
            Assert.InRange(p.x, 0, p.z);
            Assert.Equal((p.x + 2 * p.z) / 8, p.y, 5);
        }
    }

    [Theory]
    [InlineData(0, 0.045f)]
    [InlineData(7f / 15, 0.136f)]
    [InlineData(1, SeaWaves.MaxHeight)]
    public void WindRaisesCrestsAndSplashesFollowTheDrawnTriangles(float wind, float limit)
    {
        var sea = Ocean();
        sea.Recentre(_eye);
        var positions = (Vector3[])sea.Flat.Clone();
        var normals = new Vector3[positions.Length];
        sea.Steer(0, wind > 0, new Vector3(3, 0, 4));
        // Parallel wave trains can reinforce one another at the crest and cancel at
        // the trough in a single frame. Sample both extremes as the crests pass.
        float high = 0, low = 0;
        for (int step = 0; step < 32; step++)
        {
            sea.Advance(0.25f, wind, _eye, sea.Flat, positions, normals);
            high = Math.Max(high, positions.Max(p => p.y));
            low = Math.Min(low, positions.Min(p => p.y));
        }
        Assert.InRange(high, limit * 0.95f, limit + 1e-6f);
        Assert.InRange(low, -limit - 1e-6f, -limit * 0.95f);
        Assert.Contains(normals, n => Math.Abs(n.x) > limit * 0.25f);
        var indices = sea.Triangles;
        for (int i = 0; i < indices.Count; i += 3)
        {
            Vector3 p = (positions[indices[i]] + positions[indices[i + 1]] + positions[indices[i + 2]]) / 3;
            Assert.InRange(Math.Abs(p.y - sea.Offset(p)), 0, 2e-6f);
        }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    [InlineData(0, 1)]
    [InlineData(0, -1)]
    [InlineData(3, -4)]
    public void StormWavesAndRippleTexturesRunDownwind(float x, float z)
    {
        var sea = Ocean();
        sea.Recentre(_eye);
        var positions = new Vector3[sea.Flat.Length];
        var normals = new Vector3[positions.Length];
        var downwind = new Vector2(x, z).normalized;
        sea.Steer(0, true, new Vector3(downwind.x, -0.6f, downwind.y).normalized);
        sea.Advance(0, 2f / 15, _eye, sea.Flat, positions, normals);
        var a = sea.WaveA;
        var b = sea.WaveB;
        sea.Advance(0.25f, 2f / 15, _eye, sea.Flat, positions, normals);

        Assert.Equal(1, sea.Shown);
        Assert.True(sea.WaveA.z > a.z && sea.WaveB.z > b.z);
        foreach (var wave in new[] { sea.WaveA, sea.WaveB })
            Assert.Equal(1, Vector2.Dot(downwind, new Vector2(wave.x, wave.y).normalized), 6);
        // Undo the mesh UV rotation to recover the texture's world-space motion.
        float angle = sea.UvTurn * Mathf.Deg2Rad, c = Mathf.Cos(angle), s = Mathf.Sin(angle);
        Vector2 uv = (Vector2.one - sea.TextureOffset(6f)).normalized;
        var drift = new Vector2(uv.x * c + uv.y * s, uv.y * c - uv.x * s);
        Assert.Equal(1, Vector2.Dot(downwind, drift), 6);
    }

    [Theory]
    [InlineData(0, 1.2f)]
    [InlineData(0.25f, 1.4f)]
    [InlineData(1, 2f)]
    public void RipplesAndBothWavePatternsMoveTheSameDistance(float wind, float speed)
    {
        var sea = Ocean();
        sea.Recentre(_eye);
        var positions = new Vector3[sea.Flat.Length];
        var normals = new Vector3[positions.Length];
        var heading = wind == 0 ? SeaWaves.WindUv : new Vector2(-0.6f, 0.8f);
        sea.Steer(0, wind > 0, new Vector3(heading.x, -0.5f, heading.y));
        // Follow a point on the moving surface across repeated phase and texture wraps.
        var tiles = new[] { 6f, 2.2f, 144f };
        var step = heading * (speed * 0.25f);
        float angle = sea.UvTurn * Mathf.Deg2Rad, c = Mathf.Cos(angle), s = Mathf.Sin(angle);
        var uvStep = new Vector2(c * step.x - s * step.y, s * step.x + c * step.y);
        sea.Advance(0, wind, _eye, sea.Flat, positions, normals);
        for (int i = 0; i < 40; i++)
        {
            var a = sea.WaveA;
            var b = sea.WaveB;
            var offsets = tiles.Select(sea.TextureOffset).ToArray();
            sea.Advance(0.25f, wind, _eye, sea.Flat, positions, normals);
            Assert.Equal(a.x * step.x + a.y * step.y, Mathf.Repeat(sea.WaveA.z - a.z, 2 * Mathf.PI), 1e-6f);
            Assert.Equal(b.x * step.x + b.y * step.y, Mathf.Repeat(sea.WaveB.z - b.z, 2 * Mathf.PI), 1e-6f);
            for (int j = 0; j < tiles.Length; j++)
            {
                var delta = offsets[j] - sea.TextureOffset(tiles[j]);
                var moved = new Vector2(delta.x - Mathf.Round(delta.x), delta.y - Mathf.Round(delta.y)) * tiles[j];
                Assert.InRange((moved - uvStep).magnitude, 0, 0.00002f);
            }
        }
    }

    [Fact]
    public void StormChainKeepsItsHeadingAndEvenASmallTurnUpdatesTheMesh()
    {
        var sea = Ocean();
        sea.Recentre(_eye);
        var positions = new Vector3[sea.Flat.Length];
        var normals = new Vector3[positions.Length];
        sea.Steer(0, true, Vector3.right);
        sea.Advance(0, 1, _eye, sea.Flat, positions, normals);
        sea.Steer(0.5f, true, new Vector3(1, -0.6f, 0).normalized);
        sea.Steer(0.5f, true, Vector3.zero);
        Assert.Equal(1, sea.Shown);

        var turn = new Vector3(1, 0, 0.1f).normalized;
        sea.Steer(0.75f, true, turn);
        Assert.Equal(0.5f, sea.Shown);
        sea.Steer(0.75f, true, turn);
        Assert.Equal(0, sea.Shown);
        sea.Steer(1.5f, true, turn);
        sea.Advance(0, 1, _eye, sea.Flat, positions, normals);
        Assert.Equal(turn.z, new Vector2(sea.WaveA.x, sea.WaveA.y).normalized.y, 6);
        float Height(Vector4 wave) => wave.w * Mathf.Sin(wave.x * 2 + wave.y * 8 - wave.z);
        Assert.Equal(Height(sea.WaveA) + Height(sea.WaveB), sea.Offset(new Vector3(2, 0, 8)), 6);

        sea.Steer(1.5f, false, turn);
        sea.Steer(1.5f, false, turn);
        sea.Advance(0, 0, _eye, sea.Flat, positions, normals);
        Assert.False(sea.StormDriven);
        Assert.True(Math.Abs(sea.WaveA.x * sea.WaveB.y - sea.WaveA.y * sea.WaveB.x) > 0.1f);
    }

    [Fact]
    public void ReflectionsFollowTheMeshAndKeepRollingBeyondItsFineGrid()
    {
        var sea = Ocean();
        var positions = new Vector3[sea.Flat.Length];
        var normals = new Vector3[positions.Length];
        var p = new Vector3(6, 0, 3);
        float Height(Vector4 wave) => wave.w * Mathf.Sin(wave.x * p.x + wave.y * p.z - wave.z);

        sea.Recentre(_eye);
        sea.Steer(0, false, Vector3.zero);
        sea.Advance(1, 0, _eye, sea.Flat, positions, normals);
        Assert.Equal(sea.Offset(p), Height(sea.WaveA) + Height(sea.WaveB), 6);
        var a = sea.WaveA;
        var b = sea.WaveB;

        var distant = _eye + Vector3.right * 100;
        sea.Recentre(distant);
        Assert.False(sea.Active);
        sea.Advance(0, 0, distant, sea.Flat, positions, normals);
        Assert.Equal(a, sea.WaveA);
        Assert.Equal(b, sea.WaveB);
        sea.Advance(1, 0, distant, sea.Flat, positions, normals);
        Assert.NotEqual(a.z, sea.WaveA.z);
        Assert.NotEqual(b.z, sea.WaveB.z);
        sea.Steer(1.5f, true, Vector3.left);
        sea.Advance(0, 1, distant, sea.Flat, positions, normals);
        Assert.Equal(0f, sea.WaveA.w);
        Assert.Equal(0f, sea.WaveB.w);
    }

    [Fact]
    public void ShiftingTheGridDoesNotMoveTheWaveAndWalkingAwayRestoresTheCoarseMesh()
    {
        var sea = Ocean();
        var positions = new Vector3[sea.Flat.Length];
        var normals = new Vector3[positions.Length];
        var shore = new Vector3(9, 0, 4);
        float AtShore(float dt, Vector3 eye)
        {
            sea.Recentre(eye);
            sea.Advance(dt, 0, eye, sea.Flat, positions, normals);
            return sea.Offset(shore);
        }
        float original = AtShore(0, _eye);
        Assert.Equal(original, AtShore(0, _eye + Vector3.right * 8), 6);
        Assert.NotEqual(original, AtShore(1, _eye));
        Assert.Equal(0, AtShore(1, _eye + Vector3.right * 100));
        Assert.False(sea.Active);
        Assert.Equal((N - 1) * (N - 1) * 6, sea.Triangles.Count);
    }

    [Fact]
    public void CameraBobbingAtACellBoundaryDoesNotKeepRebuildingTheGrid()
    {
        var sea = Ocean();
        Assert.True(sea.Recentre(_eye));
        Assert.False(sea.Recentre(_eye + Vector3.right * 4.1f));
        Assert.True(sea.Recentre(_eye + Vector3.right * 5.1f));
        Assert.False(sea.Recentre(_eye + Vector3.right * 3.9f));
    }

    [Fact]
    public void CalmWavesWashUpAndRecedeFromAShallowBank()
    {
        var sea = Ocean();
        sea.Recentre(_eye);
        var positions = new Vector3[sea.Flat.Length];
        var normals = new Vector3[positions.Length];
        // A 1 in 10 bank meets the still sea at x = 6. Check a point 10 cm each way.
        bool advanced = false, receded = false;
        sea.Steer(0, false, Vector3.zero);
        for (int step = 0; step < 32; step++)
        {
            sea.Advance(0.25f, 0, _eye, sea.Flat, positions, normals);
            advanced |= sea.Offset(new Vector3(6.1f, 0, 3)) > 0.01f;
            receded |= sea.Offset(new Vector3(5.9f, 0, 3)) < -0.01f;
        }
        Assert.True(advanced && receded);
        sea.Steer(1.5f, true, Vector3.left);
        sea.Advance(0, 1, _eye, sea.Flat, positions, normals);
        Assert.Equal(0f, sea.Offset(new Vector3(6, 0, 3)));
    }

    [Fact]
    public void PassingCrestsDoNotMoveTheWaterLevelAtTheSwimmersEyes()
    {
        var sea = Ocean();
        var positions = new Vector3[sea.Flat.Length];
        var normals = new Vector3[positions.Length];
        var eye = new Vector3(0.35f, 0, 1.1f);
        sea.Recentre(eye);
        sea.Advance(1, 1, eye, sea.Flat, positions, normals);
        Assert.Equal(0f, sea.Offset(eye));
    }
}
