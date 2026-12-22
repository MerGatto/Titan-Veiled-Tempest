using TitanVT.Sea.Simulation;
using TitanVT.Shared;
using UnityEngine;
using UnityEngine.Rendering;

namespace TitanVT.Sea.Rendering
{
    /// Murky red view while the camera is below the methane surface: an unlit, alpha-blended quad
    /// just beyond the main camera's near plane, thicker the deeper the camera is.
    public class MethaneTint : MonoBehaviour
    {
        const string TintName = TitanWorld.ObjectPrefix + nameof(MethaneTint);
        internal static readonly Color Murk = new Color(0.2f, 0.1f, 0.05f, 1f);
        const float SurfaceAlpha = 0.6f, DeepAlpha = 0.88f, DeepAt = 12f;

        static MethaneTint _instance;
        MeshRenderer _renderer;
        Material _material;

        /// True when a camera at this point sees the underwater view. Weather effects (storm haze,
        /// rain) hide exactly then: drawn after the tint, they would otherwise show through it. Not
        /// in a room (a seabed base), a crew module or the landing capsule: the sea is outside, as
        /// for swimming and IsUnderGlobalLiquid.
        public static bool Submerged(Vector3 cameraPosition) =>
            SeaSurface.Shown && SeaLevel.IsUnder(cameraPosition)
                && !TitanWorld.IsSheltered(cameraPosition);

        public static void Ensure()
        {
            if (_instance != null) return;
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = TintName;
            Object.DestroyImmediate(go.GetComponent<Collider>());
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<MethaneTint>();
        }

        void Awake()
        {
            _renderer = GetComponent<MeshRenderer>();
            // Unity objects: compare with ==, not ??, so a destroyed/missing shader counts as null.
            var shader = Shader.Find("Sprites/Default");
            if (shader == null) shader = Shader.Find("UI/Default");
            if (shader == null)
            {
                ModLog.Warning("no unlit transparent shader found, no underwater tint");
                enabled = false;
                _renderer.enabled = false;
                return;
            }
            ModLog.Info("underwater tint uses " + shader.name);
            _material = new Material(shader) { name = TintName, renderQueue = 4000 };
            _renderer.sharedMaterial = _material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.enabled = false;
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            float depth = 0;
            if (cam != null && Submerged(cam.transform.position))
            {
                depth = SeaLevel.Depth(cam.transform.position);
            }
            if (depth <= 0)
            {
                _renderer.enabled = false;
                return;
            }

            // Cover the whole view just past the near plane.
            var t = cam.transform;
            float d = cam.nearClipPlane * 1.5f;
            float h = 2.2f * d * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            transform.SetPositionAndRotation(t.position + t.forward * d, t.rotation);
            transform.localScale = new Vector3(h * cam.aspect, h, 1);
            gameObject.layer = cam.gameObject.layer;

            var c = Murk;
            c.a = Mathf.Lerp(SurfaceAlpha, DeepAlpha, depth / DeepAt);
            _material.color = c;
            _renderer.enabled = true;
        }
    }
}
