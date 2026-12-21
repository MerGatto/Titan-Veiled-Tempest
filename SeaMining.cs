using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Objects;
using Assets.Scripts.Objects.Structures;
using HarmonyLib;
using JetBrains.Annotations;
using TerrainSystem;
using UnityEngine;

namespace TitanVT
{
    /// Keep the floor of each mined opening. Saves and multiplayer joins already carry
    /// the changes to the terrain octree, so both can rebuild the same openings.
    internal static class SeaMining
    {
        // IsVoxelFaceOpen tests density < 127/255. The game decodes the byte in steps of
        // 1/256, so 127 is still open. Use the same cutoff for saved and live voxels.
        const byte Surface = 127;
        static readonly Func<Vector3Int, byte> Density = p => VoxelTerrain.GetNodeInfoWorldSpace(p).Density;
        static readonly Func<Vector3Int, byte> BaseDensity = VoxelTerrain.GetReadonlyDensityWorldSpace;
        static readonly Dictionary<Vector3Int, float> Dug = new Dictionary<Vector3Int, float>();
        static readonly HashSet<Vector3Int> NearSea = new HashSet<Vector3Int>();
        static readonly ConcurrentQueue<Vector3Int> Changes = new ConcurrentQueue<Vector3Int>();
        static readonly HashSet<Vector3Int> Dirty = new HashSet<Vector3Int>();
        static Node _root;
        static float _highest;
        static volatile bool _structuresChanged;

        public static void Clear()
        {
            _root = null;
            Dug.Clear();
            NearSea.Clear();
            Dirty.Clear();
            while (Changes.TryDequeue(out _)) { }
            SeaLevel.Flood = null;
        }

        public static void Changed(Vector3 point)
        {
            // The first sample above the waterline can lower the sloping bank below it.
            if (SeaLevel.Active && Mathf.FloorToInt(point.y) - 1 < _highest)
                Changes.Enqueue(Vector3Int.FloorToInt(point));
        }

        public static void StructureChanged() => _structuresChanged = true;

        public static void DoorChanged(Door door)
        {
            var flood = SeaLevel.Flood;
            if (flood == null || _structuresChanged) return;
            var faces = door.BlockingGrids;
            if (faces == null || faces.Length == 0)
            {
                StructureChanged();
                return;
            }
            foreach (var face in faces)
                if (flood.TouchesFace(face.ToVector3()))
                {
                    StructureChanged();
                    return;
                }
        }

        // Coalesce a whole drill stroke on the main thread. This also runs on dedicated servers.
        public static void Update()
        {
            if (!SeaLevel.Active || GameManager.GameState != GameState.Running) return;
            var tree = VoxelTerrain.Octree;
            if (tree?.Root == null || tree.MasterTree == null) return;
            var sea = SeaLevel.GridData;
            bool rebuild = _structuresChanged && NearSea.Count != 0;
            _structuresChanged = false;
            if (tree.Root != _root)
            {
                Clear();
                _root = tree.Root;
                float span = sea.Cell * (sea.Size - 1);
                _highest = sea.MaxLevelIn(sea.OriginX, sea.OriginZ, sea.OriginX + span, sea.OriginZ + span);
                ReadEdits(_root, -VoxelConstants.OriginOffsetInt, tree.MaxDepth, 0, _highest, Original, MarkDirty);
                rebuild = true;
            }
            while (Changes.TryDequeue(out var p)) MarkDirty(p);
            if (Dirty.Count != 0)
            {
                foreach (var point in Dirty) rebuild |= Refresh(sea, point);
                Dirty.Clear();
            }
            if (!rebuild) return;
            SeaLevel.Flood = NearSea.Count == 0 ? null : new SeaFlood(sea, Dug, Open, CanPass, NearSea);
        }

        static NodeInfo Original(Vector3Int p) =>
            VoxelTerrain.ReadOnlyOctree.Get(VoxelTerrain.WorldToOctreeSpace(p), (sbyte)VoxelTerrain.MaxDepth);

        static bool Open(Vector3Int p) => Density(p) <= Surface;

        static void MarkDirty(Vector3Int p)
        {
            if (p.y < _highest) Dirty.Add(p);
            if (p.y > 0 && p.y - 1 < _highest) Dirty.Add(p + Vector3Int.down);
        }

        static bool Refresh(SeaGrid sea, Vector3Int p)
        {
            float floor = Opening(p, Density, BaseDensity);
            bool near = SeaFlood.NearSea(sea, p);
            if (float.IsNaN(floor)) Dug.Remove(p);
            else Dug[p] = floor;
            if (near && !float.IsNaN(floor)) NearSea.Add(p);
            else NearSea.Remove(p);
            // A plug can also close the original sea side of an inlet.
            return near || SeaLevel.Flood?.Touches(p) == true;
        }

        // MarchingCubes crosses density 127 between samples centred half a metre
        // above each integer. A solid lower sample can still have an open sliver
        // above the slope. Only the part below the next metre belongs to this voxel.
        internal static float Opening(Vector3Int p, Func<Vector3Int, byte> density, Func<Vector3Int, byte> original)
        {
            byte lower = density(p);
            if (lower >= 2 * Surface) return float.NaN;
            byte before = original(p);
            if (before <= Surface) return float.NaN;
            if (lower <= Surface) return p.y;
            var up = p + Vector3Int.up;
            byte upper = density(up);
            // At the top face, halfway between samples, the density must be below the threshold.
            if (lower + upper >= 2 * Surface || (lower >= before && upper >= original(up))) return float.NaN;
            return p.y + 0.5f + (float)(lower - Surface) / (lower - upper);
        }

        // Subdivision can mark unchanged, very large siblings as modified. Skip a whole air
        // subtree when the original leaf covers it. Conversely eight mined voxels can collapse
        // into one larger empty leaf, so a saved leaf need not represent a single edit.
        internal static void ReadEdits(Node node, Vector3Int p, int maxDepth, int depth, float highest,
                                       Func<Vector3Int, NodeInfo> original, Action<Vector3Int> changed)
        {
            if (!node.IsModified || p.y - 1 >= highest) return;
            if (node.IsLeaf)
            {
                if (node.Density == byte.MaxValue) return;
                var before = original(p);
                if (before.Depth <= depth && node.Density >= before.Density) return;
                if (depth == maxDepth)
                {
                    changed(p);
                    return;
                }
            }

            int half = 1 << (maxDepth - depth - 1);
            for (int i = 0; i < 8; i++)
            {
                var offset = new Vector3Int(i & 1, (i >> 1) & 1, i >> 2) * half;
                ReadEdits(node.IsLeaf ? node : node.Children[i], p + offset, maxDepth, depth + 1, highest, original, changed);
            }
        }

        // Atmosphere.DoOpenNeighbours tests both centres and both sides of the shared
        // face. IsOpen checks gravity instead, which can stay blocked on an open door.
        static bool CanPass(Vector3Int a, Vector3Int b)
        {
            var grid = GridController.World;
            if (grid == null) return true;
            var ca = SeaFlood.Centre(a);
            var cb = SeaFlood.Centre(b);
            var from = grid.GetCell(new Grid3(ca));
            if (from != null && !from.IsOpenAir()) return false;
            if (ca == cb) return true;
            var to = grid.GetCell(new Grid3(cb));
            if (from == null && to == null) return true;
            var face = new Grid3((Vector3)(ca + cb) * 0.5f);
            return (from == null || from.IsOpenAir(face)) && (to == null || to.IsOpenAir() && to.IsOpenAir(face));
        }
    }

    // Both local edits and the client's VoxelChangeEvent call this after changing density.
    [HarmonyPatch(typeof(VoxelTerrain), nameof(VoxelTerrain.ApplyVoxelWorldEffects))]
    [UsedImplicitly]
    internal static class VoxelTerrain_ApplyVoxelWorldEffects_Patch
    {
        public static void Postfix(Vector3 worldVoxelPosition) => SeaMining.Changed(worldVoxelPosition);
    }

    [HarmonyPatch(typeof(VoxelTerrain), "Update")]
    [UsedImplicitly]
    internal static class VoxelTerrain_Update_Patch
    {
        public static void Postfix() => SeaMining.Update();
    }

    [HarmonyPatch(typeof(VoxelTerrain), nameof(VoxelTerrain.ClearAll))]
    [UsedImplicitly]
    internal static class VoxelTerrain_ClearAll_Patch
    {
        public static void Prefix() => SeaMining.Clear();
    }

    // Called after placement, build-state changes and removal, including frame and wall checks.
    [HarmonyPatch(typeof(Structure), "WorldChangeChecks")]
    [UsedImplicitly]
    internal static class Structure_WorldChangeChecks_Patch
    {
        public static void Postfix() => SeaMining.StructureChanged();
    }

    // Operating a door changes CanAirPass without changing the construction stage.
    [HarmonyPatch(typeof(GridController), nameof(GridController.UpdateAirState))]
    [UsedImplicitly]
    internal static class GridController_UpdateAirState_Patch
    {
        public static void Postfix(Structure structure)
        {
            if (structure is Door door) SeaMining.DoorChanged(door);
        }
    }
}
