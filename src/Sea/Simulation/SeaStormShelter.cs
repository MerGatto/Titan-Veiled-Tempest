using Assets.Scripts.Objects;
using UnityEngine;

namespace TitanVT.Sea.Simulation
{
    /// The game decides what a storm reaches by "outside a room, below storm height" and never asks
    /// about liquid, so on the seabed a dust storm pushed and slowed the player, wore down loose
    /// items, the lander, solar panels and radiators, drove wind turbines and lit solar panels as
    /// on open ground. Anything wholly under the sea is sheltered here the way a room shelters it.
    ///
    /// Positions come from the things' cached fields (Position, Rotation, Bounds), not their
    /// transforms: some of these checks run on worker threads.
    public static class SeaStormShelter
    {
        /// Top of a thing's bounds: a thing is under the sea only when all of it is, so a player
        /// wading waist-deep still feels the storm.
        static Vector3 Top(Thing thing) =>
            thing.CenterPosition + Vector3.up * thing.Bounds.extents.y;

        public static bool Submerged(Thing thing) =>
            (object)thing != null && SeaAtmosphere.IsUnder(Top(thing));
    }
}
