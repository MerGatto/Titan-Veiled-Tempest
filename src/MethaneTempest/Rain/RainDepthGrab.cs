using TitanVT.Shared;
using UnityEngine;

namespace TitanVT.MethaneTempest.Rain
{
    /// <summary>
    /// On the main camera: copies its depth texture into Target during its image effects, the one
    /// point where the deferred camera's _CameraDepthTexture is certain to be bound (the storm haze
    /// reads it there). RainEffect enables it only while the overlay camera draws the rain.
    /// </summary>
    public class RainDepthGrab : MonoBehaviour
    {
        public RenderTexture Target { get; private set; }
        public int LastCopyFrame { get; private set; } = -10;
        private bool _reportedMissing;

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            Texture depth = Shader.GetGlobalTexture(RainEffect.CameraDepthTextureId);
            if (depth != null)
            {
                if (Target == null || Target.width != source.width
                    || Target.height != source.height)
                    CreateTarget(source.width, source.height);
                Graphics.Blit(depth, Target);
                LastCopyFrame = Time.frameCount;
            }
            else if (!_reportedMissing)
            {
                _reportedMissing = true;
                ModLog.Warning(
                    "RainEffect: the main camera has no depth texture, rain is not depth-tested.");
            }
            Graphics.Blit(source, destination);
        }

        private void CreateTarget(int width, int height)
        {
            ReleaseTarget();
            Target = new RenderTexture(width, height, 0, RenderTextureFormat.RFloat)
            {
                name = TitanWorld.ObjectPrefix + "RainDepth",
                filterMode = FilterMode.Point,
                useMipMap = false,
            };
            Target.Create();
        }

        private void ReleaseTarget()
        {
            if (Target == null)
                return;
            Target.Release();
            Destroy(Target);
            Target = null;
        }

        private void OnDestroy() => ReleaseTarget();
    }
}
