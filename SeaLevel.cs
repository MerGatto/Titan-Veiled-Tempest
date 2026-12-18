using Assets.Scripts;
using UnityEngine;

namespace TitanVT
{
    /// Where the liquid methane is: the one place the rest of the mod asks. The backend is the game's lava height
    /// field for now (world XML Lava block, texture from Tools/TerrainGen, surface in MethaneSea); it can be swapped
    /// for our own height data and mesh without touching the atmosphere or gameplay code.
    public static class SeaLevel
    {
        /// Below this a height-field level is dry ground (TerrainGen writes 0 m there).
        const float DryLevel = 1f;

        /// True on Titan when the sea data is present.
        public static bool Active =>
            WorldSetting.Current != null && WorldManager.CurrentWorldId == Const.TitanVTId && WorldManager.HasLava;

        /// Liquid surface height (m) over a point, or NaN where there is no sea. Safe from worker threads.
        public static float At(Vector3 position)
        {
            float level = WorldSetting.Current?.GetLavaHeight(position) ?? 0f;
            return level < DryLevel ? float.NaN : level;
        }

        /// How far a point lies below the surface (m); 0 when above it or where there is no sea.
        public static float Depth(Vector3 position)
        {
            float level = At(position);
            return float.IsNaN(level) ? 0f : Mathf.Max(0f, level - position.y);
        }

        public static bool IsUnder(Vector3 position) => Depth(position) > 0f;
    }
}
