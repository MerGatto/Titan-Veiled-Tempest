using UnityEngine;

namespace TitanVT.Shared
{
    /// A liquid surface that catches drops and muffles rain for submerged listeners.
    public interface IRainSurface
    {
        bool Shown { get; }
        bool Submerged(Vector3 cameraPosition);

        /// Upper bound including waves, or NaN if the footprint is dry.
        float MaxHeightIn(Bounds bounds);

        /// When a drop has crossed the surface, return the height of the splash including waves.
        bool TryGetSplashHeight(Vector3 drop, out float height);
    }
}
