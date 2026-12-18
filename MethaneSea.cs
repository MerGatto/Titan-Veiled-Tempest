using Assets.Scripts;
using Assets.Scripts.Objects;
using Assets.Scripts.Objects.Entities;
using HarmonyLib;
using JetBrains.Annotations;
using TerrainSystem;
using UnityEngine;
using UnityEngine.Rendering;

namespace TitanVT
{
    /// Liquid methane seas, drawn by the game's lava system (the world XML's Lava block, height texture
    /// from Tools/TerrainGen). These patches strip the lava behaviour: no burning, no glow, no lava sound,
    /// no fire view when submerged, and a dark glossy surface in place of the lava material.
    public static class MethaneSea
    {
        public static bool Active => WorldManager.CurrentWorldId == Const.TitanVTId && WorldManager.HasLava;

        static Material _material;

        public static Material GetMaterial(Material lava)
        {
            if (_material != null) return _material;
            var standard = Shader.Find("Standard");
            if (standard != null)
            {
                _material = new Material(standard) { name = "TitanVT_Methane" };
                _material.SetColor("_Color", new Color(0.075f, 0.055f, 0.03f, 1f));
                _material.SetFloat("_Glossiness", 0.93f);
                _material.SetFloat("_Metallic", 0f);
                Debug.Log("[TitanVT] methane surface uses the Standard shader");
            }
            else
            {
                // No Standard shader in the build: keep the lava shader, but dark and without glow.
                _material = new Material(lava) { name = "TitanVT_Methane" };
                _material.SetColor(Thing.EMISSION_COLOR, Color.black);
                _material.DisableKeyword("_EMISSION");
                if (_material.HasProperty("_Color")) _material.SetColor("_Color", new Color(0.075f, 0.055f, 0.03f, 1f));
                Debug.Log("[TitanVT] Standard shader not found, methane surface uses a dimmed copy of " + lava.shader.name);
            }
            return _material;
        }

        const string UndersideName = "TitanVT_MethaneUnderside";

        /// The Standard shader culls back faces, so from below the surface would vanish. A child renderer
        /// draws a copy with reversed winding and downward normals: the underside, seen from the seabed.
        public static void UpdateUnderside(MeshRenderer top, Mesh mesh)
        {
            var parent = top.transform;
            var child = parent.Find(UndersideName);
            if (mesh == null)
            {
                if (child != null) Object.Destroy(child.gameObject);
                return;
            }
            if (child == null)
            {
                child = new GameObject(UndersideName, typeof(MeshFilter), typeof(MeshRenderer)).transform;
                child.SetParent(parent, false);
                child.gameObject.layer = parent.gameObject.layer;
            }

            var flipped = Object.Instantiate(mesh);
            flipped.name = UndersideName;
            var tris = flipped.triangles;
            for (int i = 0; i < tris.Length; i += 3)
                (tris[i + 1], tris[i + 2]) = (tris[i + 2], tris[i + 1]);
            flipped.triangles = tris;
            var normals = flipped.normals;
            for (int i = 0; i < normals.Length; i++) normals[i] = -normals[i];
            flipped.normals = normals;

            var filter = child.GetComponent<MeshFilter>();
            if (filter.sharedMesh != null) Object.Destroy(filter.sharedMesh);
            filter.sharedMesh = flipped;
            var renderer = child.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = top.sharedMaterial;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.localBounds = top.localBounds;
        }

        public static void LogShader(Material m)
        {
            var s = m.shader;
            var names = new System.Text.StringBuilder();
            for (int i = 0; i < s.GetPropertyCount(); i++)
                names.Append(s.GetPropertyName(i)).Append(' ');
            Debug.Log($"[TitanVT] lava material '{m.name}', shader '{s.name}', properties: {names}");
        }
    }

    [HarmonyPatch(typeof(VoxelTerrain), nameof(VoxelTerrain.CreateLavaMesh))]
    [UsedImplicitly]
    public static class VoxelTerrain_CreateLavaMesh_Patch
    {
        public static void Postfix(LavaData lavaData)
        {
            if (lavaData == null || WorldManager.CurrentWorldId != Const.TitanVTId) return;
            var renderer = Traverse.Create(VoxelTerrain.Instance.LavaMesh).Field("_meshRenderer").GetValue<MeshRenderer>();
            if (renderer == null)
            {
                Debug.LogWarning("[TitanVT] lava mesh renderer not found, methane keeps the lava look");
                return;
            }
            if (renderer.sharedMaterial != null && renderer.sharedMaterial.name != "TitanVT_Methane")
            {
                MethaneSea.LogShader(renderer.sharedMaterial);
                renderer.sharedMaterial = MethaneSea.GetMaterial(renderer.sharedMaterial);
            }
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            var filter = Traverse.Create(VoxelTerrain.Instance.LavaMesh).Field("_meshFilter").GetValue<MeshFilter>();
            MethaneSea.UpdateUnderside(renderer, filter?.sharedMesh);

            MethaneTint.Ensure();

            // Spot checks: southern Kraken should read its sea level (50 m), dry ground the minimum.
            foreach (var p in new[] { new Vector3(-430, 0, -600), new Vector3(-1020, 0, -120), new Vector3(0, 0, 0) })
                Debug.Log($"[TitanVT] methane level at ({p.x}, {p.z}): {WorldSetting.Current.GetLavaHeight(p)} m");
        }
    }

    /// Murky brown view while the camera is below the methane surface: an unlit, alpha-blended quad just
    /// beyond the main camera's near plane, thicker the deeper the camera is. The lava world's own
    /// submerged view (a night-vision filter) is not used; the game ties other behaviour to it.
    public class MethaneTint : MonoBehaviour
    {
        static readonly Color Murk = new Color(0.17f, 0.11f, 0.045f, 1f);
        const float SurfaceAlpha = 0.6f, DeepAlpha = 0.88f, DeepAt = 12f;

        static MethaneTint _instance;
        MeshRenderer _renderer;
        Material _material;

        public static void Ensure()
        {
            if (_instance != null) return;
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "TitanVT_MethaneTint";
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
                Debug.LogWarning("[TitanVT] no unlit transparent shader found, no underwater tint");
                enabled = false;
                _renderer.enabled = false;
                return;
            }
            Debug.Log("[TitanVT] underwater tint uses " + shader.name);
            _material = new Material(shader) { name = "TitanVT_MethaneTint", renderQueue = 4000 };
            _renderer.sharedMaterial = _material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.enabled = false;
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            float depth = 0;
            if (cam != null && MethaneSea.Active)
            {
                var p = cam.transform.position;
                depth = WorldSetting.Current.GetLavaHeight(p) - p.y;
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

    /// Every frame on a lava world: lava sound, glow light, particles and the fire view underneath. None on Titan.
    [HarmonyPatch(typeof(CursorManager), nameof(CursorManager.HandleLavaBehaviour))]
    [UsedImplicitly]
    public static class CursorManager_HandleLavaBehaviour_Patch
    {
        public static bool Prefix() => !MethaneSea.Active;
    }

    [HarmonyPatch(typeof(DynamicThing), nameof(DynamicThing.ApplyLavaDamage))]
    [UsedImplicitly]
    public static class DynamicThing_ApplyLavaDamage_Patch
    {
        public static bool Prefix() => !MethaneSea.Active;
    }

    [HarmonyPatch(typeof(Human), nameof(Human.ApplyLavaDamage))]
    [UsedImplicitly]
    public static class Human_ApplyLavaDamage_Patch
    {
        public static bool Prefix() => !MethaneSea.Active;
    }
}
