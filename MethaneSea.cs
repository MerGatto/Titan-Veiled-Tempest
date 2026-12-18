using Assets.Scripts;
using Assets.Scripts.GridSystem;
using UnityEngine;
using UnityEngine.Rendering;

namespace TitanVT
{
    /// The methane sea's surface: one mesh over SeaLevel's height field, built by the mod itself. Quads with at
    /// least one wet vertex are drawn; dry vertices sit at the dry level, so the shore slopes down under the
    /// bank and the terrain hides the edge. Dark and glossy on top, with a flipped copy for the underside.
    public class SeaSurface : MonoBehaviour
    {
        static readonly Color Methane = new Color(0.075f, 0.055f, 0.03f, 1f);
        const string UndersideName = "TitanVT_MethaneUnderside";

        static SeaSurface _instance;
        MeshFilter _filter, _underFilter;
        MeshRenderer _renderer, _underRenderer;
        int _builtVersion = -1;

        /// True while the sea is drawn: sea data for the loaded world and a game in progress.
        public static bool Shown => _instance != null && _instance._renderer.enabled;

        /// Creates the surface and the underwater tint once there is a sea to draw (not on a dedicated server).
        public static void Ensure()
        {
            if (GameManager.IsBatchMode || !SeaLevel.Active) return;
            if (_instance == null)
            {
                var go = new GameObject("TitanVT_MethaneSea", typeof(MeshFilter), typeof(MeshRenderer));
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<SeaSurface>();
            }
            MethaneTint.Ensure();
        }

        void Awake()
        {
            var material = CreateMaterial();
            _filter = GetComponent<MeshFilter>();
            _renderer = GetComponent<MeshRenderer>();
            Setup(_renderer, material, receiveShadows: true);

            var under = new GameObject(UndersideName, typeof(MeshFilter), typeof(MeshRenderer)).transform;
            under.SetParent(transform, false);
            _underFilter = under.GetComponent<MeshFilter>();
            _underRenderer = under.GetComponent<MeshRenderer>();
            Setup(_underRenderer, material, receiveShadows: false);
        }

        static void Setup(MeshRenderer renderer, Material material, bool receiveShadows)
        {
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = receiveShadows;
            renderer.enabled = false;
        }

        static Material CreateMaterial()
        {
            var shader = Shader.Find("Standard");
            if (shader == null) shader = Shader.Find("Legacy Shaders/Specular");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null)
            {
                Debug.LogWarning("[TitanVT] no shader found for the methane surface, the sea is invisible");
                return null;
            }
            var material = new Material(shader) { name = "TitanVT_Methane" };
            material.color = Methane;
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", 0.93f);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
            Debug.Log("[TitanVT] methane surface uses " + shader.name);
            return material;
        }

        void LateUpdate()
        {
            var state = GameManager.GameState;
            bool show = SeaLevel.Active && (state == GameState.Running || state == GameState.Paused);
            if (show && _builtVersion != SeaLevel.Version) Build();
            show &= _filter.sharedMesh != null && _renderer.sharedMaterial != null;
            _renderer.enabled = show;
            _underRenderer.enabled = show;
        }

        void Build()
        {
            _builtVersion = SeaLevel.Version;
            var top = CreateMesh();
            Replace(_filter, top);
            Replace(_underFilter, top != null ? Flip(top) : null);
            if (top == null) return;
            // Generous bounds, so the sea is never culled while any part of it is in view.
            var bounds = top.bounds;
            bounds.Expand(new Vector3(bounds.size.x, 0f, bounds.size.z));
            _renderer.localBounds = bounds;
            _underRenderer.localBounds = bounds;
            gameObject.layer = 0;
            _underFilter.gameObject.layer = 0;
        }

        static void Replace(MeshFilter filter, Mesh mesh)
        {
            if (filter.sharedMesh != null) Destroy(filter.sharedMesh);
            filter.sharedMesh = mesh;
        }

        static Mesh CreateMesh()
        {
            int grid = SeaLevel.Grid;
            float cell = SeaLevel.Cell, ox = SeaLevel.OriginX, oz = SeaLevel.OriginZ;
            var vertices = new Vector3[grid * grid];
            for (int z = 0; z < grid; z++)
                for (int x = 0; x < grid; x++)
                {
                    float level = SeaLevel.Vertex(x, z);
                    vertices[z * grid + x] = new Vector3(ox + x * cell, float.IsNaN(level) ? 0f : level, oz + z * cell);
                }

            var triangles = new System.Collections.Generic.List<int>();
            for (int z = 0; z < grid - 1; z++)
                for (int x = 0; x < grid - 1; x++)
                {
                    int i = z * grid + x;
                    if (float.IsNaN(SeaLevel.Vertex(x, z)) && float.IsNaN(SeaLevel.Vertex(x + 1, z))
                        && float.IsNaN(SeaLevel.Vertex(x, z + 1)) && float.IsNaN(SeaLevel.Vertex(x + 1, z + 1))) continue;
                    // Clockwise seen from above: the front faces up.
                    triangles.Add(i); triangles.Add(i + grid); triangles.Add(i + grid + 1);
                    triangles.Add(i); triangles.Add(i + grid + 1); triangles.Add(i + 1);
                }
            if (triangles.Count == 0)
            {
                Debug.Log("[TitanVT] sea data has no wet vertices, nothing to draw");
                return null;
            }

            var mesh = new Mesh { name = "TitanVT_Methane", indexFormat = IndexFormat.UInt32 };
            mesh.vertices = vertices;
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            Debug.Log($"[TitanVT] methane surface: {triangles.Count / 6} quads");
            return mesh;
        }

        /// The Standard shader culls back faces, so from below the surface would vanish: the underside is a copy
        /// with reversed winding and downward normals, seen from the seabed.
        static Mesh Flip(Mesh mesh)
        {
            var flipped = Instantiate(mesh);
            flipped.name = UndersideName;
            var tris = flipped.triangles;
            for (int i = 0; i < tris.Length; i += 3)
                (tris[i + 1], tris[i + 2]) = (tris[i + 2], tris[i + 1]);
            flipped.triangles = tris;
            var normals = flipped.normals;
            for (int i = 0; i < normals.Length; i++) normals[i] = -normals[i];
            flipped.normals = normals;
            return flipped;
        }
    }

    /// Murky brown view while the camera is below the methane surface: an unlit, alpha-blended quad just
    /// beyond the main camera's near plane, thicker the deeper the camera is.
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
            if (cam != null && SeaSurface.Shown)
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
