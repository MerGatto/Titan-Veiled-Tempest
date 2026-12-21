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
    /// Keep a sparse set of the terrain samples that changed from rock to air. The save and
    /// the multiplayer join already carry the delta octree, so neither needs a new data file.
    internal static class SeaMining
    {
        // IsVoxelFaceOpen tests density < 127/255. The game decodes the byte in steps of
        // 1/256, so 127 is still open. Use the same cutoff for saved and live voxels.
        const byte Solid = 128;
        static readonly HashSet<Vector3Int> Dug = new HashSet<Vector3Int>();
        static readonly HashSet<Vector3Int> NearSea = new HashSet<Vector3Int>();
        static readonly ConcurrentQueue<Vector3Int> Changes = new ConcurrentQueue<Vector3Int>();
        static Node _root;
        static float _highest;
        static volatile bool _structuresChanged;

        public static void Clear()
        {
            _root = null;
            Dug.Clear();
            NearSea.Clear();
            while (Changes.TryDequeue(out _)) { }
            SeaLevel.Flood = null;
        }

        public static void Changed(Vector3 point)
        {
            if (SeaLevel.Active && Mathf.FloorToInt(point.y) < _highest)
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
                ReadDug(_root, -VoxelConstants.OriginOffsetInt, tree.MaxDepth, 0, _highest, Original, Dug);
                foreach (var point in Dug)
                    if (SeaFlood.NearSea(sea, point)) NearSea.Add(point);
                rebuild = true;
            }
            while (Changes.TryDequeue(out var p))
            {
                bool dug = Open(p) && VoxelTerrain.GetReadonlyDensityWorldSpace(p) >= Solid;
                if (dug) Dug.Add(p);
                else Dug.Remove(p);
                bool near = SeaFlood.NearSea(sea, p);
                if (dug && near) NearSea.Add(p);
                else NearSea.Remove(p);
                // A plug can also close the original sea side of an inlet.
                rebuild = rebuild || near || SeaLevel.Flood?.Touches(p) == true;
            }
            if (!rebuild) return;
            SeaLevel.Flood = NearSea.Count == 0 ? null : new SeaFlood(sea, Dug, Open, CanPass, NearSea);
        }

        static NodeInfo Original(Vector3Int p) =>
            VoxelTerrain.ReadOnlyOctree.Get(VoxelTerrain.WorldToOctreeSpace(p), (sbyte)VoxelTerrain.MaxDepth);

        static bool Open(Vector3Int p) => VoxelTerrain.GetDensityWorldSpace(p) < 127f / 255f;

        // Subdivision can mark unchanged, very large siblings as modified. Skip a whole air
        // subtree when the original leaf covers it. Conversely eight mined voxels can collapse
        // into one larger empty leaf, so a saved leaf need not represent a single edit.
        internal static void ReadDug(Node node, Vector3Int p, int maxDepth, int depth, float highest,
                                     Func<Vector3Int, NodeInfo> original, HashSet<Vector3Int> dug)
        {
            if (!node.IsModified || p.y >= highest) return;
            if (node.IsLeaf)
            {
                if (node.Density >= Solid) return;
                var before = original(p);
                if (before.Density < Solid && before.Depth <= depth) return;
                if (depth == maxDepth)
                {
                    dug.Add(p);
                    return;
                }
            }

            int half = 1 << (maxDepth - depth - 1);
            for (int i = 0; i < 8; i++)
            {
                var offset = new Vector3Int(i & 1, (i >> 1) & 1, i >> 2) * half;
                ReadDug(node.IsLeaf ? node : node.Children[i], p + offset, maxDepth, depth + 1, highest, original, dug);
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
