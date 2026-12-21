using Assets.Scripts;
using Assets.Scripts.GridSystem;
using HarmonyLib;
using JetBrains.Annotations;
using UnityEngine;
using TerrainSystem;
using UnityEngine.Rendering;
using Weather;

namespace TitanVT
{
    /// The methane sea follows SeaLevel's height field with a finer grid of rolling waves nearby.
    /// The outermost vertices lie under the ground, so waves lap up the bank as they rise.
    /// Dark and glossy on top, with a flipped copy for the underside. See-through both ways.
    /// Two procedural normal maps break sun and sky into glints. Both travel with the
    /// rolling waves and steepen as the wind rises.
    public class SeaSurface : MonoBehaviour
    {
        // Near-black with a faint wine cast: a nod to the game's red liquid methane, dark enough that the sea
        // reads as dark glass, mostly reflection, rather than an opaque red or brown surface.
        static readonly Color Methane = new Color(0.04f, 0.02f, 0.024f, 1f);
        const string UndersideName = "TitanVT_MethaneUnderside";
        /// Keep the surface itself thin. The refraction pass obscures the seabed with distance
        /// through the liquid, using the same tint as the submerged view.
        const float TopAlpha = 0.22f, UnderAlpha = 0.3f;
        /// Metres per tile for the two ripple layers and the offshore swell.
        const float BroadTile = 6f, FineTile = 2.2f, SwellTile = 144f;
        /// At full wind both layers are at their steepest and the surface dulls a little.
        /// The sea responds over roughly the time it takes the storm haze to fade in.
        const float FullWind = 15f, WindLag = 8f;
        const float CalmBroadBump = 0.25f, WindyBroadBump = 0.7f, CalmFineBump = 0.5f, WindyFineBump = 1.1f;
        // Spread the sun across more of each ripple while keeping the crests distinct.
        const float CalmGloss = 0.74f, WindyGloss = 0.69f;
        /// Unity's shadows reach only a few hundred metres, so past them the sun glints on the sea even when a
        /// hill hides it. Every SunCheckEvery seconds: find where the glint sits (the view, mirrored in the sea,
        /// points at the sun; searched in GlintStep m steps out to GlintReach m) and ask the game's voxel terrain
        /// whether ground blocks the sun from GlintLift m above it, as solar panels do. Then the sea's layer is
        /// taken out of the sun light's culling mask: no sun glint (and no sun on the near-black albedo), sky
        /// reflections stay. The Standard shader's _SPECULARHIGHLIGHTS_OFF keyword did nothing in game (deferred
        /// lighting computes the sun's specular in its own pass, or the variant is not in the build).
        /// The answer only switches the glint once it has held for SunHoldFor seconds: near a ridge's edge, or with
        /// the camera bobbing, single checks flip back and forth, and the whole sea's glint flashed on and off.
        const float SunCheckEvery = 0.1f, SunHoldFor = 0.5f, GlintStep = 8f, GlintReach = 4000f, GlintLift = 1f;

        Material _material, _refraction, _stormDepth;
        bool _reportedRefraction;
        /// Wind strength now seen by the sea, 0..1 of FullWind.
        float _wind;
        /// Seconds to the next sun check, whether the sun's highlight is off now, and for how many seconds the
        /// checks have disagreed with that (see SunHoldFor).
        float _sunCheckIn, _sunDisagreedFor;
        bool _sunBlocked;
        /// The sea's layer: Unity's built-in Water layer, which the game leaves unused, so the sun can skip the
        /// sea alone. CheckSun makes sure the main camera draws it. -1 while not chosen; 0 (Default) when there
        /// is no such layer, and then the glint stays.
        int _seaLayer = -1;
        const string SeaLayerName = "Water";

        static SeaSurface _instance;
        MeshFilter _filter, _underFilter;
        MeshRenderer _renderer, _underRenderer;
        int _builtVersion = -1;
        SeaWaves _waves;
        Vector3[] _bent, _positions, _normals;
        struct Shading
        {
            public Vector3 Normal;
            public Vector4 Tangent;
            public Vector2 Uv;
        }
        Shading[] _above, _below;
        float _drawnTurn;
        Vector3 _bentFrom;
        float _bentProbe = float.NaN;

        /// True while the sea is drawn: sea data for the loaded world and a game in progress.
        public static bool Shown => _instance != null && _instance._renderer.enabled;

        internal static float WaveOffset(Vector3 p) => _instance != null && _instance._waves != null
            ? _instance._waves.Offset(p) : 0f;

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
            if (material != null && material.HasProperty("_SrcBlend"))
            {
                var top = new MaterialPropertyBlock();
                var colour = Methane;
                colour.a = TopAlpha;
                top.SetColor("_Color", colour);
                _renderer.SetPropertyBlock(top);
                _refraction = CreateRefraction();
            }

            var under = new GameObject(UndersideName, typeof(MeshFilter), typeof(MeshRenderer)).transform;
            under.SetParent(transform, false);
            _underFilter = under.GetComponent<MeshFilter>();
            _underRenderer = under.GetComponent<MeshRenderer>();
            Setup(_underRenderer, material, receiveShadows: false);

            var depthShader = Shader.Find("Custom/SceneDepth");
            if (depthShader != null && depthShader.isSupported)
                _stormDepth = new Material(depthShader) { name = "TitanVT_StormDepth" };
            else
                Debug.LogWarning("[TitanVT] no storm depth shader, storm haze can extend below the sea");
        }

        void OnDestroy()
        {
            if (_refraction != null) Destroy(_refraction);
            if (_stormDepth != null) Destroy(_stormDepth);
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
            if (material.HasProperty("_SrcBlend"))
            {
                material.SetFloat("_Mode", 3f);
                material.SetOverrideTag("RenderType", "Transparent");
                // Weight the surface highlights by opacity too. Standard's premultiplied
                // mode alone leaves them at full strength, clipping the sun glint to white.
                // Keep the destination factor so the refracted seabed stays just as visible.
                material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                material.SetInt("_ZWrite", 0);
                material.DisableKeyword("_ALPHATEST_ON");
                material.DisableKeyword("_ALPHABLEND_ON");
                material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
                material.renderQueue = (int)RenderQueue.Transparent;
                var c = Methane;
                c.a = UnderAlpha;
                material.color = c;
            }
            if (material.HasProperty("_Glossiness")) material.SetFloat("_Glossiness", CalmGloss);
            if (material.HasProperty("_Metallic")) material.SetFloat("_Metallic", 0f);
            if (material.HasProperty("_BumpMap"))
            {
                // Mesh UVs are world metres; the tiling turns them into ripple tiles.
                material.SetTexture("_MainTex", RippleTextures.Albedo);
                material.SetTextureScale("_MainTex", Vector2.one / BroadTile);
                material.SetTexture("_BumpMap", RippleTextures.Broad);
                material.SetFloat("_BumpScale", CalmBroadBump);
                material.EnableKeyword("_NORMALMAP");
                if (material.HasProperty("_DetailNormalMap"))
                {
                    material.SetTexture("_DetailNormalMap", RippleTextures.Fine);
                    material.SetTextureScale("_DetailAlbedoMap", Vector2.one / FineTile);
                    material.SetFloat("_DetailNormalMapScale", CalmFineBump);
                    material.SetFloat("_UVSec", 0f);
                    material.EnableKeyword("_DETAIL_MULX2");
                }
            }
            Debug.Log("[TitanVT] methane surface uses " + shader.name);
            return material;
        }

        static Material CreateRefraction()
        {
            try
            {
                var shader = ModShaders.Load("Assets/SeaRefraction.shader");
                if (shader == null || !shader.isSupported)
                {
                    Debug.LogWarning("[TitanVT] sea refraction shader unavailable, using the clear surface");
                    return null;
                }
                var pass = new Material(shader) { name = "TitanVT_SeaRefraction" };
                pass.SetColor("_Murk", MethaneTint.Murk);
                pass.SetTexture("_Broad", RippleTextures.Broad);
                pass.SetTextureScale("_Broad", Vector2.one / BroadTile);
                pass.SetTexture("_Fine", RippleTextures.Fine);
                pass.SetTextureScale("_Fine", Vector2.one / FineTile);
                return pass;
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[TitanVT] could not load sea refraction, using the clear surface: {e.Message}");
                return null;
            }
        }

        void LateUpdate()
        {
            var state = GameManager.GameState;
            bool show = SeaLevel.Active && (state == GameState.Running || state == GameState.Paused);
            if (show && _builtVersion != SeaLevel.Version) Build();
            show &= _filter.sharedMesh != null && _renderer.sharedMaterial != null;
            _renderer.enabled = show;
            _underRenderer.enabled = show;
            if (!show) return;
            float dt = state == GameState.Paused ? 0f : Time.deltaTime;
            UpdateWind(dt);
            Bend(dt);
            DrawStormDepth();
            CheckSun(Time.deltaTime);
            DrawRefraction();
        }

        /// Only the top mesh, after the game's opaque terrain fog and before the transparent surface.
        /// Leave the storm camera and the underwater view alone. The shader needs perspective depth.
        void DrawRefraction()
        {
            var camera = Camera.main;
            if (_refraction == null || camera == null || camera.orthographic ||
                SeaLevel.IsUnder(camera.transform.position)) return;
            if (camera.actualRenderingPath != RenderingPath.DeferredShading &&
                (camera.depthTextureMode & DepthTextureMode.Depth) == 0) return;

            var draw = new RenderParams(_refraction)
            {
                camera = camera,
                layer = gameObject.layer,
                worldBounds = _renderer.bounds,
            };
            Graphics.RenderMesh(draw, _filter.sharedMesh, 0, _renderer.localToWorldMatrix);
            if (!_reportedRefraction)
            {
                Debug.Log($"[TitanVT] submitted sea refraction and methane tint to {camera.name} " +
                          $"({camera.actualRenderingPath}, {camera.pixelWidth}x{camera.pixelHeight})");
                _reportedRefraction = true;
            }
        }

        /// The storm marches to the nearer of the main camera's depth and the storm card camera's room
        /// boundaries. The transparent sea leaves the seabed in the main depth buffer. Draw the same bent
        /// surface into the storm camera alone so the haze stops at the water while the seabed stays visible.
        void DrawStormDepth()
        {
            var cameras = CameraController.Instance;
            if (_stormDepth == null || cameras == null || cameras.MainCamera == null) return;
            var storm = cameras.StormCardCamera;
            if (storm == null || !storm.isActiveAndEnabled) return;
            if (!cameras.MainCamera.TryGetComponent<StormPostEffect>(out var haze) || !haze.isActiveAndEnabled) return;

            // Custom/SceneDepth culls front faces. The underside's reversed triangles survive from above.
            var draw = new RenderParams(_stormDepth)
            {
                camera = storm,
                layer = storm.gameObject.layer,
                worldBounds = _underRenderer.bounds,
            };
            Graphics.RenderMesh(draw, _underFilter.sharedMesh, 0, _underRenderer.localToWorldMatrix);
        }

        void CheckSun(float dt)
        {
            if (_seaLayer < 0 && !ChooseLayer()) return;
            if (_seaLayer == 0) return;
            int bit = 1 << _seaLayer;
            // Every frame, so the sea never drops out of view should the game reset the camera's mask.
            var camera = Camera.main;
            if (camera != null && (camera.cullingMask & bit) == 0) camera.cullingMask |= bit;

            if ((_sunCheckIn -= dt) > 0f) return;
            _sunCheckIn = SunCheckEvery;
            var sun = OrbitalSimulation.WorldSun;
            if (sun == null) return;
            if (SunBlockedAtGlint() == _sunBlocked)
                _sunDisagreedFor = 0f;
            else if ((_sunDisagreedFor += SunCheckEvery) >= SunHoldFor - 1e-4f)
            {
                _sunBlocked = !_sunBlocked;
                _sunDisagreedFor = 0f;
                Debug.Log("[TitanVT] sea sun glint " + (_sunBlocked ? "hidden: terrain blocks the sun" : "shown"));
            }
            // Every check, not only on a change: the game sets the sun's mask anew when a world loads.
            int mask = _sunBlocked ? sun.cullingMask & ~bit : sun.cullingMask | bit;
            if (mask != sun.cullingMask) sun.cullingMask = mask;
        }

        /// Puts the sea on its own layer once the main camera exists; false while it does not.
        bool ChooseLayer()
        {
            var camera = Camera.main;
            if (camera == null) return false;
            _seaLayer = Mathf.Max(0, LayerMask.NameToLayer(SeaLayerName));
            gameObject.layer = _seaLayer;
            _underFilter.gameObject.layer = _seaLayer;
            if (_seaLayer == 0)
            {
                Debug.Log($"[TitanVT] no '{SeaLayerName}' layer, the sea's sun glint shows even behind hills");
                return true;
            }
            // The game's code never uses the layer; should a prefab sit on it, it loses the sun with the glint.
            int others = 0;
            foreach (var renderer in FindObjectsOfType<Renderer>())
                if (renderer.gameObject.layer == _seaLayer && renderer != _renderer && renderer != _underRenderer) others++;
            Debug.Log($"[TitanVT] sea on layer {_seaLayer} ('{SeaLayerName}'), {others} other renderers there; camera renders " +
                      $"{camera.actualRenderingPath}, mask 0x{camera.cullingMask:X8}, sun mask 0x{OrbitalSimulation.WorldSun?.cullingMask ?? 0:X8}");
            return true;
        }

        /// True when terrain hides the sun from the spot where it glints on the sea. False when unsure (no
        /// terrain, sun down, no sea along the mirrored view).
        static bool SunBlockedAtGlint()
        {
            var terrain = VoxelTerrain.Instance;
            if (terrain == null || VoxelTerrain.Octree == null) return false;
            var sun = OrbitalSimulation.WorldSunVector;
            if (sun.y <= 0f) return false;
            sun.Normalize();

            // The mirrored view: down at the sun's elevation, toward the sun. TerrainCurvature is fresh (Bend).
            var from = CameraController.CameraPosition;
            float horizontal = Mathf.Sqrt(sun.x * sun.x + sun.z * sun.z);
            var toward = horizontal > 1e-4f ? new Vector2(sun.x / horizontal, sun.z / horizontal) : Vector2.zero;
            float fall = horizontal > 1e-4f ? sun.y / horizontal : 0f;   // m down per m out
            for (float r = 0f; r <= GlintReach; r += GlintStep)
            {
                var flat = new Vector3(from.x + toward.x * r, 0f, from.z + toward.y * r);
                float level = SeaLevel.At(flat);
                if (float.IsNaN(level)) continue;
                flat.y = level;
                // The sea there is drawn bent down; the view ray meets it once it is no higher than the ray.
                if (level - TerrainCurvature.Drop(flat, from) < from.y - fall * r)
                {
                    if (toward == Vector2.zero) break;   // sun overhead: only the spot below counts
                    continue;
                }
                flat.y += GlintLift;
                return terrain.OctreeRaycast(flat, sun);
            }
            return false;
        }

        /// The weather's wind, 0..1 of FullWind, while an event is running; 0 between events.
        static float WeatherWind()
        {
            var weather = WeatherManager.CurrentWeatherEvent;
            if (!WeatherManager.IsWeatherEventRunning || weather?.WindStrength == null) return 0f;
            return Mathf.Clamp01(weather.WindStrength.Value / FullWind);
        }

        void UpdateWind(float dt)
        {
            _wind = Mathf.Lerp(_wind, WeatherWind(), 1f - Mathf.Exp(-dt / WindLag));
            _waves.Steer(dt, WeatherManager.IsWeatherEventRunning, WeatherManager.StormDirectionVector);
        }

        void ApplyRipples()
        {
            if (!_material.HasProperty("_BumpMap")) return;

            Vector2 broadOffset = _waves.TextureOffset(BroadTile);
            Vector2 fineOffset = _waves.TextureOffset(FineTile);
            _material.SetTextureOffset("_MainTex", broadOffset);
            _material.SetTextureOffset("_DetailAlbedoMap", fineOffset);
            float broad = _waves.Shown * Mathf.Lerp(CalmBroadBump, WindyBroadBump, _wind);
            float fine = _waves.Shown * Mathf.Lerp(CalmFineBump, WindyFineBump, _wind);
            _material.SetFloat("_BumpScale", broad);
            _material.SetFloat("_DetailNormalMapScale", fine);
            _material.SetFloat("_Glossiness", Mathf.Lerp(CalmGloss, WindyGloss, _wind));
            if (_refraction != null)
            {
                Vector2 swell = _waves.TextureOffset(SwellTile);
                _refraction.SetVector("_SwellUV", new Vector4(1f / SwellTile, 1f / SwellTile, swell.x, swell.y));
                _refraction.SetTextureOffset("_Broad", broadOffset);
                _refraction.SetTextureOffset("_Fine", fineOffset);
                _refraction.SetVector("_Strength", new Vector4(broad, fine, 0, 0));
            }
        }

        /// The terrain shader bends the world down with distance from the camera (TerrainSettings Curvature,
        /// ~215 m at 2 km for 0.25), so a flat sea would hang above the distant horizon. Bend the sea the same
        /// way whenever the camera moves.
        void Bend(float dt)
        {
            TerrainCurvature.Refresh();
            var from = CameraController.CameraPosition;
            _waves.SetShore(SeaLevel.Flood?.Shore);
            if (_positions.Length != _waves.Flat.Length) ConfigureBuffers(_renderer.localBounds);
            bool changed = _waves.Recentre(from);
            // Drop 1 km out: changes when the curvature settings do (orbital view), not only when the camera moves.
            float probe = TerrainCurvature.Drop(from + new Vector3(1000f, 0f, 0f), from);
            var moved = new Vector2(from.x - _bentFrom.x, from.z - _bentFrom.z);
            bool bend = changed || probe != _bentProbe || moved.sqrMagnitude >= 0.25f * 0.25f;
            if (!bend && dt == 0 && _drawnTurn == _waves.UvTurn && from == _bentFrom) return;
            int count = _waves.VertexCount;
            if (bend)
            {
                _bentFrom = from;
                _bentProbe = probe;
                BendVertices(_waves.Flat, _bent, count, from);
                System.Array.Copy(_bent, _positions, _waves.CoarseCount);
            }
            _waves.Advance(dt, _wind, from, _bent, _positions, _normals);
            ApplyRipples();
            if (_refraction != null)
            {
                _refraction.SetVector("_WaveA", _waves.WaveA);
                _refraction.SetVector("_WaveB", _waves.WaveB);
            }

            // Separate streams so a moving camera can bend the distant sea without redoing
            // its shading. While stationary only the fine vertices need uploading.
            Mesh top = _filter.sharedMesh, under = _underFilter.sharedMesh;
            int first = bend ? 0 : _waves.FirstAnimated;
            if (first < count)
            {
                top.SetVertexBufferData(_positions, first, first, count - first);
                under.SetVertexBufferData(_positions, first, first, count - first);
            }
            bool turned = _drawnTurn != _waves.UvTurn;
            first = turned ? 0 : _waves.FirstAnimated;
            if (first < count)
            {
                _drawnTurn = _waves.UvTurn;
                Shade(first, count, changed || turned);
                top.SetVertexBufferData(_above, first, first, count - first, 1);
                under.SetVertexBufferData(_below, first, first, count - first, 1);
            }
            if (changed)
            {
                SetIndices(top, _waves.Triangles);
                SetIndices(under, _waves.Underside);
            }
        }

        // TerrainCurvature.Curve also supplies the orbital view's horizontal shift. Read
        // the shader parameters once per batch instead of calling Curve for every vertex.
        static void BendVertices(Vector3[] flat, Vector3[] bent, int count, Vector3 eye)
        {
            var curve = new Curvature
            {
                Origin = TerrainCurvature.Curve(Vector3.zero, eye),
                Start = Shader.GetGlobalFloat("_GlobalSphereStart"),
                Amount = Shader.GetGlobalFloat("_GlobalSphereAmount"),
                FoldStart = Shader.GetGlobalFloat("_GlobalSphereFoldStart"),
                Fold = Shader.GetGlobalFloat("_GlobalSphereFold"),
                Lift = Shader.GetGlobalFloat("_GlobalSphereLift"),
            };
            curve.Apply(flat, bent, count, eye);

            // Keep the game's path if a future terrain shader changes the projection.
            if (bent[0] == TerrainCurvature.Curve(flat[0], eye) &&
                bent[count / 2] == TerrainCurvature.Curve(flat[count / 2], eye)) return;
            for (int i = 0; i < count; i++) bent[i] = TerrainCurvature.Curve(flat[i], eye);
        }

        internal struct Curvature
        {
            public Vector3 Origin;
            public float Start, Amount, FoldStart, Fold, Lift;

            public void Apply(Vector3[] flat, Vector3[] bent, int count, Vector3 eye)
            {
                for (int i = 0; i < count; i++)
                {
                    ref Vector3 p = ref flat[i];
                    float x = p.x + Origin.x, z = p.z + Origin.z;
                    float dx = x - eye.x, dz = z - eye.z;
                    float distance = Mathf.Sqrt(dx * dx + dz * dz);
                    float bend = distance > Start ? (distance - Start) * Amount : 0f;
                    float fold = distance > FoldStart ? (distance - FoldStart) * Fold : 0f;
                    float drop = bend * bend * 0.001f + fold * fold * 0.001f - Lift;
                    ref Vector3 result = ref bent[i];
                    result.x = x;
                    result.y = p.y - drop;
                    result.z = z;
                }
            }
        }

        void SetIndices(Mesh mesh, System.ArraySegment<int> indices)
        {
            int first = _waves.FirstChanged, tail = _waves.CoarseIndexCount;
            mesh.SetIndexBufferData(indices.Array, first, first, _waves.EndChanged - first);
            if (indices.Count > tail)
                mesh.SetIndexBufferData(indices.Array, tail, tail, indices.Count - tail);
            if (mesh.GetIndexCount(0) == indices.Count) return;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indices.Count)
            {
                bounds = mesh.bounds,
                vertexCount = mesh.vertexCount,
            }, MeshUpdateFlags.DontRecalculateBounds);
        }

        // UVs in world metres. The tangent follows increasing U up the face of the wave.
        // Reverse both the normal and the handedness underneath to keep V pointing the same way.
        void Shade(int first, int count, bool refreshUv)
        {
            float r = _waves.UvTurn * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            for (int i = first; i < count; i++)
            {
                Vector3 n = _normals[i];
                if (n.y == 0) continue;
                ref Shading above = ref _above[i];
                ref Shading below = ref _below[i];
                // World UVs only change on a grid shift or a wind turn. Beyond the fade
                // even the normal stays fixed, so the entire shading record can stay.
                if (refreshUv)
                {
                    Vector3 p = _waves.Flat[i];
                    above.Uv = below.Uv = new Vector2(c * p.x - s * p.z, s * p.x + c * p.z);
                }
                else if (above.Normal.Equals(n)) continue;
                float slope = s * n.z - c * n.x;
                float inv = 1f / Mathf.Sqrt(n.y * n.y + slope * slope);
                float tx = c * n.y * inv, ty = slope * inv, tz = -s * n.y * inv;
                above.Normal = n;
                below.Normal = -n;
                above.Tangent = new Vector4(tx, ty, tz, -1);
                below.Tangent = new Vector4(tx, ty, tz, 1);
            }
        }

        void Build()
        {
            _builtVersion = SeaLevel.Version;
            var top = CreateMesh();
            Replace(_filter, top);
            Replace(_underFilter, top != null ? new Mesh { name = UndersideName } : null);
            _waves = null;
            if (top == null) return;
            _normals = top.normals;
            _waves = new SeaWaves(top.vertices, _normals, top.triangles, SeaLevel.Cell);
            _waves.SetShore(SeaLevel.Flood?.Shore);
            // Generous bounds, so the sea is never culled while any part of it is in view; deep below too, for
            // the curvature drop.
            var bounds = top.bounds;
            bounds.Expand(new Vector3(bounds.size.x, 2 * SeaWaves.MaxHeight, bounds.size.z));
            bounds.Encapsulate(bounds.min - new Vector3(0f, 3000f, 0f));
            ConfigureBuffers(bounds);
            gameObject.layer = Mathf.Max(0, _seaLayer);
            _underFilter.gameObject.layer = Mathf.Max(0, _seaLayer);
        }

        void ConfigureBuffers(Bounds bounds)
        {
            int count = _waves.Flat.Length;
            System.Array.Resize(ref _normals, count);
            _bent = new Vector3[count];
            _positions = new Vector3[count];
            _above = new Shading[count];
            _below = new Shading[count];
            _drawnTurn = _bentProbe = float.NaN;
            var top = _filter.sharedMesh;
            foreach (var mesh in new[] { top, _underFilter.sharedMesh })
            {
                mesh.Clear(false);
                mesh.MarkDynamic();
                mesh.SetIndexBufferParams(_waves.Triangles.Array.Length, IndexFormat.UInt32);
                mesh.subMeshCount = 1;
                mesh.SetVertexBufferParams(count,
                    new VertexAttributeDescriptor(VertexAttribute.Position),
                    new VertexAttributeDescriptor(VertexAttribute.Normal, stream: 1),
                    new VertexAttributeDescriptor(VertexAttribute.Tangent, dimension: 4, stream: 1),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, dimension: 2, stream: 1));
                mesh.bounds = bounds;
            }
            _renderer.localBounds = bounds;
            _underRenderer.localBounds = bounds;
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
                    float wx = ox + x * cell, wz = oz + z * cell;
                    vertices[z * grid + x] = new Vector3(wx, float.IsNaN(level) ? 0f : level, wz); // NaN: never used
                }

            // SeaWaves looks up rows by the first vertex of each triangle. Emit in (z, x)
            // order with the low corner first, even for cells with only one wet half.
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
            for (int t = 0; t < triangles.Count; t++)
            {
                int v = triangles[t];
                if (remap[v] < 0)
                {
                    remap[v] = usedVertices.Count;
                    usedVertices.Add(vertices[v]);
                }
                triangles[t] = remap[v];
            }

            var mesh = new Mesh { name = "TitanVT_Methane", indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(usedVertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            Debug.Log($"[TitanVT] methane surface: {triangles.Count / 3} triangles");
            return mesh;
        }
    }

    /// Tileable ripple textures, made once: normal maps from a sum of sine waves with whole wave numbers per
    /// tile (so they wrap seamlessly), and a faint albedo mottle from the same heights.
    static class RippleTextures
    {
        const int Size = 512;
        /// Radians from u toward v: most wave vectors lie near it, so most crests lie across it.
        public const float Prevailing = 0.6f;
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
                    float angle = Prevailing + (float)(rng.NextDouble() - 0.5) * (w % 3 == 0 ? Mathf.PI * 2f : 1.6f);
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
        internal static readonly Color Murk = new Color(0.2f, 0.1f, 0.05f, 1f);
        const float SurfaceAlpha = 0.6f, DeepAlpha = 0.88f, DeepAt = 12f;

        static MethaneTint _instance;
        MeshRenderer _renderer;
        Material _material;

        /// True when a camera at this point sees the underwater view. Weather effects (storm haze, rain) hide
        /// exactly then: drawn after the tint, they would otherwise show through it. Not in a room (a seabed
        /// base), a crew module or the landing capsule: the sea is outside, as for swimming and IsUnderGlobalLiquid.
        public static bool Submerged(Vector3 cameraPosition) =>
            SeaSurface.Shown && SeaLevel.IsUnder(cameraPosition) && !RainEffect.IsSheltered(cameraPosition);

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
