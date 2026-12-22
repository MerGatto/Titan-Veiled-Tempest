using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Inventory;
using Assets.Scripts.Objects;
using UnityEngine;

namespace TitanVT.Shared
{
    public static class TitanWorld
    {
        public const string Id = "TitanVT";

        /// Both rain and underwater tint stop at a sealed room. Crew modules and the landing
        /// capsule carry their own atmosphere, so they have no room at the camera's cell.
        public static bool IsSheltered(Vector3 cameraPosition)
        {
            if (InventoryManager.ParentHuman?.ParentSlot?.Parent is LanderCapsule)
                return true;
            var grid = new WorldGrid(cameraPosition);
            if (GridController.World != null && Cell.IsInCrewModule(grid, out _))
                return true;
            return AtmosphericsManager.Find(grid)?.Room != null;
        }
    }
}
