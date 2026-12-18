using Assets.Scripts;
using Assets.Scripts.GridSystem;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine;
using UnityEngine.Rendering;
using Weather;

namespace TitanVT
{
    /// The methane sea's surface: one mesh over SeaLevel's height field, built by the mod itself. Triangles whose
    /// three vertices all have a level are drawn; the outermost vertices lie just under the ground, so the
    /// terrain hides the edge. Dark and glossy on top, with a flipped copy for the underside.
    /// Ripples are two procedural normal maps on the Standard shader (main and detail), tiled in world metres
    /// and scrolled in different directions, so sun and sky break into moving glints.
    public class SeaSurface : MonoBehaviour
    {
        // Near-black with a faint wine cast: a nod to the game's red liquid methane, dark enough that the sea
        // reads as dark glass, mostly reflection, rather than an opaque red or brown surface.
        static readonly Color Methane = new Color(0.04f, 0.02f, 0.024f, 1f);
        const string UndersideName = "TitanVT_MethaneUnderside";
        /// Metres per tile of the broad ripple layer and of the fine one; their scroll speeds in tiles per second.
        /// Liquid methane is far runnier than water, so the fine, fast wavelets carry the look and the broad
        /// layer only stays faint, to keep glints scattered into small points rather than big blobs.
        const float BroadTile = 6f, FineTile = 2.2f;
        static readonly Vector2 BroadDrift = new Vector2(0.016f, 0.009f), FineDrift = new Vector2(-0.04f, 0.055f);

        Material _material;

        static SeaSurface _instance;
        MeshFilter _filter, _underFilter;
        MeshRenderer _renderer, _underRenderer;
        int _builtVersion = -1;
        /// Flat vertex positions, and the same bent down by the terrain's world curvature as seen from _bentFrom.
        Vector3[] _flat, _bent;
        Vector3 _bentFrom;
        float _bentProbe = float.NaN;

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
            var material = _material = CreateMaterial();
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
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", 0.9f);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
            if (material.HasProperty("_BumpMap"))
            {
                // Mesh UVs are world metres; the tiling turns them into ripple tiles.
                material.SetTexture("_MainTex", RippleTextures.Albedo);
                material.SetTextureScale("_MainTex", Vector2.one / BroadTile);
                material.SetTexture("_BumpMap", RippleTextures.Broad);
                material.SetFloat("_BumpScale", 0.25f);
                material.EnableKeyword("_NORMALMAP");
                if (material.HasProperty("_DetailNormalMap"))
                {
                    material.SetTexture("_DetailNormalMap", RippleTextures.Fine);
                    material.SetTextureScale("_DetailAlbedoMap", Vector2.one / FineTile);
                    material.SetFloat("_DetailNormalMapScale", 0.5f);
                    material.SetFloat("_UVSec", 0f);
                    material.EnableKeyword("_DETAIL_MULX2");
                }
            }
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
            if (show) Bend();
            if (show && _material != null && _material.HasProperty("_BumpMap"))
            {
                // Wrapped, so the offsets stay small however long the game runs.
                float t = Time.time;
                _material.SetTextureOffset("_MainTex", Wrap(BroadDrift * t));
                _material.SetTextureOffset("_DetailAlbedoMap", Wrap(FineDrift * t));
            }
        }

        static Vector2 Wrap(Vector2 v) => new Vector2(v.x - Mathf.Floor(v.x), v.y - Mathf.Floor(v.y));

        /// The terrain shader bends the world down with distance from the camera (TerrainSettings Curvature,
        /// ~215 m at 2 km for 0.25), so a flat sea would hang above the distant horizon. Bend the sea the same
        /// way, with the game's own formula (as it does for distant light flares), whenever the camera moves.
        void Bend()
        {
            if (_flat == null) return;
            TerrainCurvature.Refresh();
            var from = CameraController.CameraPosition;
            // Drop 1 km out: changes when the curvature settings do (orbital view), not only when the camera moves.
            float probe = TerrainCurvature.Drop(from + new Vector3(1000f, 0f, 0f), from);
            var moved = new Vector2(from.x - _bentFrom.x, from.z - _bentFrom.z);
            if (probe == _bentProbe && moved.sqrMagnitude < 0.25f * 0.25f) return;
            _bentFrom = from;
            _bentProbe = probe;
            for (int i = 0; i < _flat.Length; i++) _bent[i] = TerrainCurvature.Curve(_flat[i], from);
            _filter.sharedMesh.vertices = _bent;
            _underFilter.sharedMesh.vertices = _bent;
        }

        void Build()
        {
            _builtVersion = SeaLevel.Version;
            var top = CreateMesh();
            Replace(_filter, top);
            Replace(_underFilter, top != null ? Flip(top) : null);
            _flat = top?.vertices;
            _bent = _flat != null ? new Vector3[_flat.Length] : null;
            _bentProbe = float.NaN;
            if (top == null) return;
            top.MarkDynamic();
            _underFilter.sharedMesh.MarkDynamic();
            // Generous bounds, so the sea is never culled while any part of it is in view; deep below too, for
            // the curvature drop.
            var bounds = top.bounds;
            bounds.Expand(new Vector3(bounds.size.x, 0f, bounds.size.z));
            bounds.Encapsulate(bounds.min - new Vector3(0f, 3000f, 0f));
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
            var uvs = new Vector2[grid * grid];
            for (int z = 0; z < grid; z++)
                for (int x = 0; x < grid; x++)
                {
                    float level = SeaLevel.Vertex(x, z);
                    float wx = ox + x * cell, wz = oz + z * cell;
                    vertices[z * grid + x] = new Vector3(wx, float.IsNaN(level) ? 0f : level, wz); // NaN: never used
                    uvs[z * grid + x] = new Vector2(wx, wz);
                }

            var triangles = new System.Collections.Generic.List<int>();
            for (int z = 0; z < grid - 1; z++)
                for (int x = 0; x < grid - 1; x++)
                {
                    int i = z * grid + x;
                    bool a = !float.IsNaN(SeaLevel.Vertex(x, z)), d = !float.IsNaN(SeaLevel.Vertex(x + 1, z + 1));
                    if (!a || !d) continue;
                    // Clockwise seen from above: the front faces up. Each triangle only where all its corners have a level
                    // (SeaLevel.At splits the cell the same way).
                    if (!float.IsNaN(SeaLevel.Vertex(x, z + 1))) { triangles.Add(i); triangles.Add(i + grid); triangles.Add(i + grid + 1); }
                    if (!float.IsNaN(SeaLevel.Vertex(x + 1, z))) { triangles.Add(i); triangles.Add(i + grid + 1); triangles.Add(i + 1); }
                }
            if (triangles.Count == 0)
            {
                Debug.Log("[TitanVT] sea data has no wet vertices, nothing to draw");
                return null;
            }

            // Keep only the vertices the triangles use: the dry grid is most of it, and the curvature bend
            // rewrites every vertex whenever the camera moves.
            var remap = new int[vertices.Length];
            for (int i = 0; i < remap.Length; i++) remap[i] = -1;
            var usedVertices = new System.Collections.Generic.List<Vector3>();
            var usedUvs = new System.Collections.Generic.List<Vector2>();
            for (int t = 0; t < triangles.Count; t++)
            {
                int v = triangles[t];
                if (remap[v] < 0)
                {
                    remap[v] = usedVertices.Count;
                    usedVertices.Add(vertices[v]);
                    usedUvs.Add(uvs[v]);
                }
                triangles[t] = remap[v];
            }

            var mesh = new Mesh { name = "TitanVT_Methane", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(usedVertices);
            mesh.SetUVs(0, usedUvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            Debug.Log($"[TitanVT] methane surface: {triangles.Count / 3} triangles");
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
            flipped.RecalculateTangents();
            return flipped;
        }
    }

    /// Tileable ripple textures, made once: normal maps from a sum of sine waves with whole wave numbers per
    /// tile (so they wrap seamlessly), and a faint albedo mottle from the same heights.
    static class RippleTextures
    {
        const int Size = 512;
        static Texture2D _broad, _fine, _albedo;
        static float[] _broadHeights;

        public static Texture2D Broad => _broad ? _broad : (_broad = Normals("TitanVT_RippleBroad", 1234, 24, 3, 14, out _broadHeights));
        public static Texture2D Fine => _fine ? _fine : (_fine = Normals("TitanVT_RippleFine", 987, 24, 5, 20, out _));

        public static Texture2D Albedo
        {
            get
            {
                if (_albedo) return _albedo;
                if (_broadHeights == null) _ = Broad;
                var h = _broadHeights;
                float min = float.MaxValue, max = float.MinValue;
                foreach (var v in h) { min = Mathf.Min(min, v); max = Mathf.Max(max, v); }
                var pixels = new Color32[h.Length];
                for (int i = 0; i < h.Length; i++)
                {
                    // Crests a touch lighter than troughs: 0.86..1.
                    byte b = (byte)(255 * (0.86f + 0.14f * (h[i] - min) / (max - min)));
                    pixels[i] = new Color32(b, b, b, 255);
                }
                _albedo = Create("TitanVT_RippleAlbedo", false);
                _albedo.SetPixels32(pixels);
                _albedo.Apply(true, true);
                return _albedo;
            }
        }

        static Texture2D Create(string name, bool linear) =>
            new Texture2D(Size, Size, TextureFormat.RGBA32, true, linear)
            {
                name = name, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8,
            };

        /// waves sine waves with wave numbers minK..maxK cycles per tile, mostly along a prevailing direction.
        static Texture2D Normals(string name, int seed, int waves, int minK, int maxK, out float[] heights)
        {
            var rng = new System.Random(seed);
            var kx = new int[waves];
            var ky = new int[waves];
            var amp = new float[waves];
            var phase = new float[waves];
            for (int w = 0; w < waves; w++)
            {
                int x, y;
                do
                {
                    float angle = 0.6f + (float)(rng.NextDouble() - 0.5) * (w % 3 == 0 ? Mathf.PI * 2f : 1.6f);
                    float k = minK + (float)rng.NextDouble() * (maxK - minK);
                    x = Mathf.RoundToInt(Mathf.Cos(angle) * k);
                    y = Mathf.RoundToInt(Mathf.Sin(angle) * k);
                } while (x == 0 && y == 0);
                kx[w] = x;
                ky[w] = y;
                // Slope of each wave ~ amp * |k|: equal slopes, with some spread.
                amp[w] = (0.5f + (float)rng.NextDouble()) / Mathf.Sqrt(x * x + y * y);
                phase[w] = (float)(rng.NextDouble() * Mathf.PI * 2);
            }

            heights = new float[Size * Size];
            var dx = new float[Size * Size];
            var dy = new float[Size * Size];
            float maxSlope = 0;
            const float Tau = Mathf.PI * 2f;
            for (int py = 0; py < Size; py++)
                for (int px = 0; px < Size; px++)
                {
                    float u = (float)px / Size, v = (float)py / Size, h = 0, gx = 0, gy = 0;
                    for (int w = 0; w < waves; w++)
                    {
                        float a = Tau * (kx[w] * u + ky[w] * v) + phase[w];
                        // Sharpened crests: sin -> sin - 0.25 sin(2a).
                        h += amp[w] * (Mathf.Sin(a) - 0.25f * Mathf.Sin(2 * a));
                        float d = amp[w] * Tau * (Mathf.Cos(a) - 0.5f * Mathf.Cos(2 * a));
                        gx += d * kx[w];
                        gy += d * ky[w];
                    }
                    int i = py * Size + px;
                    heights[i] = h;
                    dx[i] = gx;
                    dy[i] = gy;
                    maxSlope = Mathf.Max(maxSlope, Mathf.Sqrt(gx * gx + gy * gy));
                }

            // Steepest point tilts ~45 degrees before _BumpScale.
            var pixels = new Color32[Size * Size];
            for (int i = 0; i < pixels.Length; i++)
            {
                var n = new Vector3(-dx[i] / maxSlope, -dy[i] / maxSlope, 1f).normalized;
                byte x = (byte)Mathf.RoundToInt((n.x * 0.5f + 0.5f) * 255);
                byte y = (byte)Mathf.RoundToInt((n.y * 0.5f + 0.5f) * 255);
                byte z = (byte)Mathf.RoundToInt((n.z * 0.5f + 0.5f) * 255);
                // X in alpha with red at 1 and Y in green: reads right both as DXT5nm (AG) and as RG-or-AG.
                pixels[i] = new Color32(255, y, z, x);
            }
            var texture = Create(name, true);
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }
    }

    /// Murky red view while the camera is below the methane surface: an unlit, alpha-blended quad just
    /// beyond the main camera's near plane, thicker the deeper the camera is.
    public class MethaneTint : MonoBehaviour
    {
        static readonly Color Murk = new Color(0.2f, 0.1f, 0.05f, 1f);
        const float SurfaceAlpha = 0.6f, DeepAlpha = 0.88f, DeepAt = 12f;

        static MethaneTint _instance;
        MeshRenderer _renderer;
        Material _material;

        /// True when a camera at this point sees the underwater view. Weather effects (storm haze, rain) hide
        /// exactly then: drawn after the tint, they would otherwise show through it.
        public static bool Submerged(Vector3 cameraPosition) => SeaSurface.Shown && SeaLevel.IsUnder(cameraPosition);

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

    /// The storm haze is a full-screen pass drawn after everything else, the underwater tint included, so under
    /// the sea it painted the storm over the murk. The game switches it on every frame outside rooms
    /// (WeatherManager.ManagerUpdate); switch it off again while the camera is under the sea.
    [HarmonyPatch(typeof(WeatherManager), nameof(WeatherManager.ManagerUpdate))]
    [UsedImplicitly]
    public static class WeatherManager_ManagerUpdate_UnderwaterPatch
    {
        /// Read by name (checked by Tests/TitanVT.GameTests).
        internal const string PostEffectField = "stormPostEffect";
        static readonly AccessTools.FieldRef<WeatherManager, StormPostEffect> PostEffect =
            AccessTools.FieldRefAccess<WeatherManager, StormPostEffect>(PostEffectField);

        public static void Postfix(WeatherManager __instance)
        {
            if (GameManager.IsBatchMode) return;
            var haze = PostEffect(__instance);
            if (haze != null && haze.enabled && MethaneTint.Submerged(CameraController.CameraPosition))
                haze.enabled = false;
        }
    }
}
