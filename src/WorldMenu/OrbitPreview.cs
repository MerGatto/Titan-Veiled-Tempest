using TitanVT.Shared;
using UnityEngine;
using UnityEngine.Rendering;

namespace TitanVT.WorldMenu
{
  /// Titan and Saturn in the new-game menu. The game has no Titan among its menu planets, so
  /// the PreviewScene in TitanVT.xml has to make do with Venus. This draws both bodies with a
  /// shader of our own instead.
  public static class OrbitPreview
  {
    // The shader needs only directions, but the quad has to be nearer than the menu's stars for
    // its depth to hide them.
    private const float QuadDistance = 100f;
    // Wide enough for the menu's 60 degree field of view on a 32:9 screen.
    private const float QuadWidth = 480f, QuadHeight = 140f;

    /// Adds the bodies for a camera at the scene's origin looking along +z. False if the
    /// shader can't be used, in which case nothing was added.
    public static bool Add(Transform scene, int layer)
    {
      Shader shader = ModShaders.Load(ShaderAssets.OrbitPreview);
      if (shader == null || !shader.isSupported)
        return false;

      var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
      quad.name = TitanWorld.ObjectPrefix + "OrbitPreview";
      quad.layer = layer;
      Object.Destroy(quad.GetComponent<Collider>());
      quad.transform.SetParent(scene, false);
      quad.transform.SetPositionAndRotation(Vector3.forward * QuadDistance, Quaternion.identity);
      quad.transform.localScale = new Vector3(QuadWidth, QuadHeight, 1f);

      var material = new Material(shader);
      material.SetFloat("_LinearOutput",
        QualitySettings.activeColorSpace == ColorSpace.Linear ? 1f : 0f);
      var renderer = quad.GetComponent<MeshRenderer>();
      renderer.sharedMaterial = material;
      renderer.shadowCastingMode = ShadowCastingMode.Off;
      renderer.receiveShadows = false;
      return true;
    }
  }
}
