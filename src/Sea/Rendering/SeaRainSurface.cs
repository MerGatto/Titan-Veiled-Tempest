using TitanVT.Sea.Simulation;
using TitanVT.Shared;
using UnityEngine;

namespace TitanVT.Sea.Rendering
{
    public sealed class SeaRainSurface : IRainSurface
    {
        public bool Shown => SeaSurface.Shown;
        public bool Submerged(Vector3 cameraPosition) => MethaneTint.Submerged(cameraPosition);
        public float MaxHeightIn(Bounds bounds) => SeaLevel.MaxLevelIn(bounds) + SeaWaves.MaxHeight;

        public bool TryGetSplashHeight(Vector3 drop, out float height)
        {
            // The drawn surface extends under the shore, where terrain catches drops first.
            // Sampling it directly saves a ground lookup per drop.
            height = SeaLevel.At(drop);
            if (drop.y < height + SeaWaves.MaxHeight)
                height += SeaSurface.WaveOffset(drop);
            return drop.y < height;
        }
    }
}
