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
    /// The methane sea's surface: one mesh over SeaLevel's height field, built by the mod itself. Triangles whose
    /// three vertices all have a level are drawn; the outermost vertices lie just under the ground, so the
    /// terrain hides the edge. Dark and glossy on top, with a flipped copy for the underside. Around the camera
    /// the top is see-through, over murk sheets that hide the seabed within a few metres (see ClearRadius).
    /// Ripples are two procedural normal maps on the Standard shader (main and detail), tiled in world metres
    /// and scrolled in different directions, so sun and sky break into moving glints. The weather's wind
    /// steepens them and drives them downwind: glassy between storms, choppy in Strong Winds and the dust storm.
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
        /// Wind roughens the sea: at full wind (FullWind m/s and up, the dust storm) both layers are at their
        /// steepest and the surface dulls a little. They run downwind at a share of the wind's own speed, the
        /// broad (longer) ripples faster than the fine ones, as longer waves are: ~3 and ~2 m/s in Strong Winds
        /// (7 m/s), ~7 and ~4.5 m/s in the dust storm. Calm, the sea keeps the values above; the calm drift is
        /// gone once the wind reaches CalmDriftGone. The look follows the weather's wind over WindLag seconds,
        /// about as long as the game takes to fade the storm haze in.
        const float FullWind = 15f, WindLag = 8f, CalmDriftGone = 0.35f;
        const float CalmBroadBump = 0.25f, WindyBroadBump = 0.7f, CalmFineBump = 0.5f, WindyFineBump = 1.1f;
        const float CalmGloss = 0.9f, WindyGloss = 0.78f;
        const float BroadWindShare = 0.45f, FineWindShare = 0.3f;
        /// The ripple crests mostly lie across one direction of the texture (RippleTextures.Prevailing), and crests
        /// only show motion across themselves: so the mesh UVs are turned to lay that direction along the wind.
        /// UVs are world metres turned about the world origin, so any turn reshuffles the whole pattern: the
        /// ripples flatten over SwapTime seconds, the UVs turn, and they come back. Only for a change of more
        /// than TurnAbove degrees, which is in practice a new weather event's direction.
        const float SwapTime = 1.5f, TurnAbove = 10f;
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
        /// Near the camera the sea is see-through for a few metres. The game's terrain fog (AtmosphericScattering)
        /// is an [ImageEffectOpaque] pass, so it never fogs transparent things: the far sea stays opaque and
        /// fogged, and only triangles within ClearRadius m of the camera (their centre) use a transparent copy of
        /// the material (premultiplied: reflections and glints stay, the dark body covers only ClearAlpha of what
        /// lies below). The split is redone when the camera has moved ClearRedoAfter m.
        /// Under the clear patch lie MurkLayers lit, translucent murk sheets, MurkStep m apart from MurkTop m
        /// down, each hiding MurkAlpha of what lies below, and under them an opaque murk floor FloorDepth m down.
        /// The seabed cuts through them, so the deeper it is the more of them cover it: sharp in the shallows,
        /// gone below the floor. Being opaque, the floor is fogged like the far sea; toward the patch's edge (from
        /// ClearFadeFrom of its radius) it rises to FloorEdgeDepth, hiding the unfogged sheets, so the patch meets
        /// the far sea without a dark band. Lit (Standard), so the sun, the helmet light and lamps light them.
        const float ClearRadius = 40f, ClearFadeFrom = 0.3f, ClearRedoAfter = 4f, ClearAlpha = 0.15f;
        const int MurkLayers = 7;
        const float MurkTop = 0.25f, MurkStep = 0.5f, MurkAlpha = 0.3f, FloorDepth = 3.75f, FloorEdgeDepth = 0.15f;
        /// Colour of the murk in the light.
        internal static readonly Color Murk = new Color(0.3f, 0.17f, 0.08f, 1f);
        const string MurkName = "TitanVT_MethaneMurk", FloorName = "TitanVT_MethaneFloor";

        Material _material, _clearMaterial;
        BentMesh _murk, _floor;
        /// All triangles of the top mesh (vertex indices), the flat centre of each, and the camera position the
        /// clear patch was split around (NaN: not yet).
        int[] _triangles;
        Vector3[] _centres;
        Vector3 _clearAround = new Vector3(float.NaN, float.NaN, float.NaN);
        /// Wind now seen by the sea, 0..1 of FullWind, and its last direction (where it blows to, horizontal, unit).
        float _wind;
        Vector2 _windTo = new Vector2(Mathf.Cos(RippleTextures.Prevailing), Mathf.Sin(RippleTextures.Prevailing));
        /// Degrees the mesh UVs are turned by, the turn waiting for the ripples to flatten (NaN: none), and how
        /// much of the ripples shows (0 flat, 1 full).
        float _uvTurn, _pendingTurn = float.NaN, _shown = 1f;
        /// Scrolled texture offsets of the two layers, integrated since the drift speed changes with the wind.
        Vector2 _broadOffset, _fineOffset;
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
            _clearMaterial = CreateClearMaterial(material);
            // Submesh 0 the far, opaque sea; submesh 1 the clear patch around the camera (see Split).
            if (_clearMaterial != null) _renderer.sharedMaterials = new[] { material, _clearMaterial };

            var under = new GameObject(UndersideName, typeof(MeshFilter), typeof(MeshRenderer)).transform;
            under.SetParent(transform, false);
            _underFilter = under.GetComponent<MeshFilter>();
            _underRenderer = under.GetComponent<MeshRenderer>();
            // See-through from below as well, so a swimmer sees out of the sea (MethaneTint murks the water only).
            Setup(_underRenderer, _clearMaterial != null ? _clearMaterial : material, receiveShadows: false);

            var sheets = Matte("TitanVT_MethaneMurk", new Color(Murk.r, Murk.g, Murk.b, MurkAlpha), RenderQueue.Transparent);
            var floor = Matte("TitanVT_MethaneFloor", Murk, null);
            if (_clearMaterial != null && sheets != null && floor != null)
            {
                _murk = new BentMesh(transform, MurkName, sheets, receiveShadows: false);
                _floor = new BentMesh(transform, FloorName, floor, receiveShadows: true);
            }
        }

        /// A matte Standard material: opaque (deferred, fogged) without a queue, else transparent in that queue.
        internal static Material Matte(string name, Color colour, RenderQueue? queue)
        {
            var shader = Shader.Find("Standard");
            if (shader == null) return null;
            var material = new Material(shader) { name = name, color = colour };
            material.SetFloat("_Glossiness", 0f);
            material.SetFloat("_Metallic", 0f);
            material.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
            material.SetFloat("_SpecularHighlights", 0f);
            material.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
            material.SetFloat("_GlossyReflections", 0f);
            if (queue != null) MakeTransparent(material, (int)queue.Value);
            return material;
        }

        /// The Standard shader's Transparent mode: premultiplied alpha, so reflections stay whole.
        static void MakeTransparent(Material material, int queue)
        {
            material.SetFloat("_Mode", 3f);
            material.SetOverrideTag("RenderType", "Transparent");
            material.SetInt("_SrcBlend", (int)BlendMode.One);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_ZWrite", 0);
            material.DisableKeyword("_ALPHATEST_ON");
            material.DisableKeyword("_ALPHABLEND_ON");
            material.EnableKeyword("_ALPHAPREMULTIPLY_ON");
            material.renderQueue = queue;
        }

        /// The surface material in the Standard shader's Transparent mode (premultiplied alpha), drawn after the
        /// murk sheets. Null when the shader is not Standard: then the whole sea stays opaque.
        static Material CreateClearMaterial(Material opaque)
        {
            if (opaque == null || !opaque.HasProperty("_SrcBlend")) return null;
            var clear = new Material(opaque) { name = "TitanVT_MethaneClear" };
            MakeTransparent(clear, (int)RenderQueue.Transparent + 1);
            var c = Methane;
            c.a = ClearAlpha;
            clear.color = c;
            return clear;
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

        void LateUpdate()
        {
            var state = GameManager.GameState;
            bool show = SeaLevel.Active && (state == GameState.Running || state == GameState.Paused);
            if (show && _builtVersion != SeaLevel.Version) Build();
            show &= _filter.sharedMesh != null && _renderer.sharedMaterial != null;
            _renderer.enabled = show;
            _underRenderer.enabled = show;
            if (show) Bend();
            if (show && _material != null && _material.HasProperty("_BumpMap")) Ripple(Time.deltaTime);
            if (show && _material != null) CheckSun(Time.deltaTime);
            // Seen from below, the floor would wall in the underwater view: MethaneTint murks the water then.
            bool murk = show && _murk != null && !MethaneTint.Submerged(CameraController.CameraPosition);
            _murk?.Show(murk);
            _floor?.Show(murk);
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

        void Ripple(float dt)
        {
            _wind = Mathf.Lerp(_wind, WeatherWind(), 1f - Mathf.Exp(-dt / WindLag));
            // The direction only while an event runs (the game keeps the last one in between): where things are
            // pushed (DynamicThing.GetStormWindVector) and the rain drifts.
            var to = WeatherManager.StormDirectionVector;
            var dir = new Vector2(to.x, to.z);
            if (WeatherManager.IsWeatherEventRunning && dir.sqrMagnitude > 1e-4f)
            {
                _windTo = dir.normalized;
                float turn = RippleTextures.Prevailing * Mathf.Rad2Deg - Mathf.Atan2(_windTo.y, _windTo.x) * Mathf.Rad2Deg;
                if (Mathf.Abs(Mathf.DeltaAngle(turn, _uvTurn)) > TurnAbove) _pendingTurn = turn;
                else _pendingTurn = float.NaN;
            }
            if (!float.IsNaN(_pendingTurn))
            {
                _shown -= dt / SwapTime;
                if (_shown <= 0f)
                {
                    _shown = 0f;
                    _uvTurn = _pendingTurn;
                    _pendingTurn = float.NaN;
                    TurnUvs();
                }
            }
            else _shown = Mathf.Min(1f, _shown + dt / SwapTime);

            // The wind in UV space, and a texture offset moves the pattern the other way: subtract to run
            // downwind. Wrapped, so the offsets stay small however long the game runs.
            var windUv = Turn(_windTo, _uvTurn);
            float calm = 1f - Mathf.SmoothStep(0f, 1f, _wind / CalmDriftGone);
            float windSpeed = _wind * FullWind;   // m/s; offsets are in tiles
            _broadOffset = Wrap(_broadOffset + (BroadDrift * calm - windUv * (BroadWindShare * windSpeed / BroadTile)) * dt);
            _fineOffset = Wrap(_fineOffset + (FineDrift * calm - windUv * (FineWindShare * windSpeed / FineTile)) * dt);
            foreach (var material in new[] { _material, _clearMaterial })
            {
                if (material == null) continue;
                material.SetTextureOffset("_MainTex", _broadOffset);
                material.SetTextureOffset("_DetailAlbedoMap", _fineOffset);
                material.SetFloat("_BumpScale", _shown * Mathf.Lerp(CalmBroadBump, WindyBroadBump, _wind));
                material.SetFloat("_DetailNormalMapScale", _shown * Mathf.Lerp(CalmFineBump, WindyFineBump, _wind));
                material.SetFloat("_Glossiness", Mathf.Lerp(CalmGloss, WindyGloss, _wind));
            }
        }

        /// v turned counter-clockwise (x toward z) by degrees.
        static Vector2 Turn(Vector2 v, float degrees)
        {
            float r = degrees * Mathf.Deg2Rad, c = Mathf.Cos(r), s = Mathf.Sin(r);
            return new Vector2(c * v.x - s * v.y, s * v.x + c * v.y);
        }

        /// Mesh UVs: world metres (x, z) turned by _uvTurn; tangents follow, for the normal maps.
        void TurnUvs()
        {
            if (_flat == null) return;
            var uvs = new Vector2[_flat.Length];
            for (int i = 0; i < uvs.Length; i++) uvs[i] = Turn(new Vector2(_flat[i].x, _flat[i].z), _uvTurn);
            foreach (var mesh in new[] { _filter.sharedMesh, _underFilter.sharedMesh })
            {
                if (mesh == null) continue;
                mesh.uv = uvs;
                mesh.RecalculateTangents();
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
            // NaN (not split yet) compares false: split.
            bool split = _murk != null &&
                         !((from - _clearAround).sqrMagnitude < ClearRedoAfter * ClearRedoAfter);
            if (split) Split(from);
            var moved = new Vector2(from.x - _bentFrom.x, from.z - _bentFrom.z);
            if (!split && probe == _bentProbe && moved.sqrMagnitude < 0.25f * 0.25f) return;
            _bentFrom = from;
            _bentProbe = probe;
            for (int i = 0; i < _flat.Length; i++) _bent[i] = TerrainCurvature.Curve(_flat[i], from);
            _filter.sharedMesh.vertices = _bent;
            _underFilter.sharedMesh.vertices = _bent;
            _murk?.Bend(from);
            _floor?.Bend(from);
        }

        readonly System.Collections.Generic.List<int> _near = new System.Collections.Generic.List<int>(),
            _far = new System.Collections.Generic.List<int>(), _murkTriangles = new System.Collections.Generic.List<int>(),
            _floorTriangles = new System.Collections.Generic.List<int>();
        readonly System.Collections.Generic.List<Vector3> _murkVertices = new System.Collections.Generic.List<Vector3>(),
            _floorVertices = new System.Collections.Generic.List<Vector3>();
        int[] _murkRemap;

        /// Splits the top mesh into the far, opaque sea (submesh 0) and the clear patch within ClearRadius of the
        /// camera (submesh 1), and lays the murk sheets under the patch. Flat positions: Bend bends them after.
        void Split(Vector3 from)
        {
            _clearAround = from;
            var top = _filter.sharedMesh;
            _near.Clear();
            _far.Clear();
            for (int t = 0; t < _centres.Length; t++)
            {
                var list = (_centres[t] - from).sqrMagnitude < ClearRadius * ClearRadius ? _near : _far;
                list.Add(_triangles[3 * t]);
                list.Add(_triangles[3 * t + 1]);
                list.Add(_triangles[3 * t + 2]);
            }
            top.subMeshCount = 2;
            top.SetTriangles(_far, 0, false);
            top.SetTriangles(_near, 1, false);

            // The patch's vertices, once per sheet.
            if (_murkRemap == null || _murkRemap.Length != _flat.Length)
            {
                _murkRemap = new int[_flat.Length];
                for (int i = 0; i < _murkRemap.Length; i++) _murkRemap[i] = -1;
            }
            var used = new System.Collections.Generic.List<int>();
            foreach (int v in _near)
                if (_murkRemap[v] < 0)
                {
                    _murkRemap[v] = used.Count;
                    used.Add(v);
                }
            _murkVertices.Clear();
            _murkTriangles.Clear();
            _floorVertices.Clear();
            _floorTriangles.Clear();
            if (used.Count > 0)
            {
                for (int layer = 0; layer < MurkLayers; layer++)
                {
                    int first = _murkVertices.Count;
                    var down = new Vector3(0f, MurkTop + layer * MurkStep, 0f);
                    foreach (int v in used) _murkVertices.Add(_flat[v] - down);
                    foreach (int v in _near) _murkTriangles.Add(first + _murkRemap[v]);
                }
                foreach (int v in used)
                {
                    float edge = Mathf.InverseLerp(ClearFadeFrom * ClearRadius, ClearRadius, Vector3.Distance(_flat[v], from));
                    float depth = Mathf.Lerp(FloorDepth, FloorEdgeDepth, Mathf.SmoothStep(0f, 1f, edge));
                    _floorVertices.Add(_flat[v] - new Vector3(0f, depth, 0f));
                }
                foreach (int v in _near) _floorTriangles.Add(_murkRemap[v]);
            }
            foreach (int v in used) _murkRemap[v] = -1;
            _murk.Set(_murkVertices, _murkTriangles);
            _floor.Set(_floorVertices, _floorTriangles);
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
            _clearAround = new Vector3(float.NaN, float.NaN, float.NaN);
            _murk?.Clear();
            _floor?.Clear();
            if (top == null) return;
            _triangles = top.triangles;
            _centres = new Vector3[_triangles.Length / 3];
            for (int t = 0; t < _centres.Length; t++)
                _centres[t] = (_flat[_triangles[3 * t]] + _flat[_triangles[3 * t + 1]] + _flat[_triangles[3 * t + 2]]) / 3f;
            if (_uvTurn != 0f) TurnUvs();
            top.MarkDynamic();
            _underFilter.sharedMesh.MarkDynamic();
            // Generous bounds, so the sea is never culled while any part of it is in view; deep below too, for
            // the curvature drop.
            var bounds = top.bounds;
            bounds.Expand(new Vector3(bounds.size.x, 0f, bounds.size.z));
            bounds.Encapsulate(bounds.min - new Vector3(0f, 3000f, 0f));
            _renderer.localBounds = bounds;
            _underRenderer.localBounds = bounds;
            _murk?.SetBounds(bounds);
            _floor?.SetBounds(bounds);
            gameObject.layer = Mathf.Max(0, _seaLayer);
            _underFilter.gameObject.layer = Mathf.Max(0, _seaLayer);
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

    /// A mesh of the sea's own, under the surface, bent with the world's curvature like it.
    sealed class BentMesh
    {
        readonly MeshFilter _filter;
        readonly MeshRenderer _renderer;
        readonly Mesh _mesh;
        Vector3[] _flat = new Vector3[0], _bent = new Vector3[0];

        public BentMesh(Transform parent, string name, Material material, bool receiveShadows)
        {
            var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            go.transform.SetParent(parent, false);
            _filter = go.GetComponent<MeshFilter>();
            _renderer = go.GetComponent<MeshRenderer>();
            _renderer.sharedMaterial = material;
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = receiveShadows;
            _renderer.enabled = false;
            _mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            _mesh.MarkDynamic();
            _filter.sharedMesh = _mesh;
        }

        public void Show(bool show) => _renderer.enabled = show && _flat.Length > 0;

        public void SetBounds(Bounds bounds) => _renderer.localBounds = bounds;

        public void Clear()
        {
            _mesh.Clear();
            _flat = _bent = new Vector3[0];
        }

        /// Flat positions; Bend bends them. Front faces up, like the surface.
        public void Set(System.Collections.Generic.List<Vector3> vertices, System.Collections.Generic.List<int> triangles)
        {
            _mesh.Clear();
            _mesh.SetVertices(vertices);
            _mesh.SetTriangles(triangles, 0, false);
            _mesh.RecalculateNormals();
            _flat = vertices.ToArray();
            _bent = new Vector3[_flat.Length];
        }

        public void Bend(Vector3 from)
        {
            if (_flat.Length == 0) return;
            for (int i = 0; i < _flat.Length; i++) _bent[i] = TerrainCurvature.Curve(_flat[i], from);
            _mesh.vertices = _bent;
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

    /// Murky view while the camera is below the methane surface: camera-facing quads covering the view, in
    /// matte, lit (Standard) murk, so the sun, the helmet light and lamps light the murk in front of them. The
    /// first lies just beyond the near plane and tints everything, thicker the deeper the camera is. Behind it
    /// ViewLayers more, ViewStep m apart, each hide ViewAlpha of what lies beyond them; the farthest, at
    /// ViewLayers * ViewStep m, is opaque. Depth-tested against the scene, so the farther something is the more
    /// of them cover it. Each quad is cut off at the sea's surface: only the water murks the view, and the land
    /// and sky beyond the surface (seen through the see-through underside) stay in sight from shallow water.
    /// (The game's fog cannot do this: deferred shading ignores Unity's fog.)
    public class MethaneTint : MonoBehaviour
    {
        const float SurfaceAlpha = 0.25f, DeepAlpha = 0.5f, DeepAt = 12f;
        const int ViewLayers = 8;
        const float ViewStep = 0.5f, ViewAlpha = 0.3f;
        /// Quad normals lean this far toward the camera from straight up: lit by the sun from above, and by
        /// the helmet light shining away from the camera.
        const float FacingShare = 0.6f;

        static MethaneTint _instance;
        MeshRenderer _renderer;
        Material _far, _middle, _near;
        Mesh _mesh;
        readonly System.Collections.Generic.List<Vector3> _vertices = new System.Collections.Generic.List<Vector3>(),
            _normals = new System.Collections.Generic.List<Vector3>(), _polygon = new System.Collections.Generic.List<Vector3>(),
            _clipped = new System.Collections.Generic.List<Vector3>();
        readonly System.Collections.Generic.List<int>[] _triangles =
            { new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int>(), new System.Collections.Generic.List<int>() };

        /// True when a camera at this point sees the underwater view. Weather effects (storm haze, rain) hide
        /// exactly then: drawn after the tint, they would otherwise show through it. Not in a room (a seabed
        /// base), a crew module or the landing capsule: the sea is outside, as for swimming and IsUnderGlobalLiquid.
        public static bool Submerged(Vector3 cameraPosition) =>
            SeaSurface.Shown && SeaLevel.IsUnder(cameraPosition) && !RainEffect.IsSheltered(cameraPosition);

        public static void Ensure()
        {
            if (_instance != null) return;
            var go = new GameObject("TitanVT_MethaneTint", typeof(MeshFilter), typeof(MeshRenderer));
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<MethaneTint>();
        }

        void Awake()
        {
            _renderer = GetComponent<MeshRenderer>();
            // Drawn after everything, farthest first: the order sets the queues.
            _far = SeaSurface.Matte("TitanVT_MethaneTintFar", SeaSurface.Murk, RenderQueue.Overlay);
            _middle = SeaSurface.Matte("TitanVT_MethaneTintMiddle", new Color(SeaSurface.Murk.r, SeaSurface.Murk.g, SeaSurface.Murk.b, ViewAlpha), RenderQueue.Overlay + 1);
            _near = SeaSurface.Matte("TitanVT_MethaneTintNear", SeaSurface.Murk, RenderQueue.Overlay + 2);
            if (_far == null)
            {
                Debug.LogWarning("[TitanVT] no Standard shader found, no underwater murk");
                enabled = false;
                _renderer.enabled = false;
                return;
            }
            _renderer.sharedMaterials = new[] { _far, _middle, _near };
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.enabled = false;
            _mesh = new Mesh { name = "TitanVT_MethaneTint" };
            _mesh.MarkDynamic();
            GetComponent<MeshFilter>().sharedMesh = _mesh;
        }

        void LateUpdate()
        {
            var cam = Camera.main;
            float depth = 0;
            if (cam != null && Submerged(cam.transform.position))
            {
                depth = SeaLevel.Depth(cam.transform.position);
            }
            float level = cam != null ? SeaLevel.At(cam.transform.position) : float.NaN;
            if (depth <= 0 || float.IsNaN(level))
            {
                _renderer.enabled = false;
                return;
            }

            // World-space quads, at the origin's transform; quad 0 just past the near plane.
            var t = cam.transform;
            transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            transform.localScale = Vector3.one;
            gameObject.layer = cam.gameObject.layer;
            var normal = (Vector3.up * (1f - FacingShare) - t.forward * FacingShare).normalized;
            float tan = 1.1f * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            _vertices.Clear();
            _normals.Clear();
            foreach (var list in _triangles) list.Clear();
            for (int q = ViewLayers; q >= 0; q--)
            {
                float d = q == 0 ? cam.nearClipPlane * 1.5f : Mathf.Min(q * ViewStep, cam.farClipPlane * 0.9f);
                float h = d * tan, w = h * cam.aspect;
                var centre = t.position + t.forward * d;
                _polygon.Clear();
                // Clockwise as seen from the camera: the front faces it.
                _polygon.Add(centre - t.right * w - t.up * h);
                _polygon.Add(centre - t.right * w + t.up * h);
                _polygon.Add(centre + t.right * w + t.up * h);
                _polygon.Add(centre + t.right * w - t.up * h);
                ClipBelow(_polygon, level, _clipped);
                if (_clipped.Count < 3) continue;
                var triangles = _triangles[q == ViewLayers ? 0 : q == 0 ? 2 : 1];
                int first = _vertices.Count;
                foreach (var v in _clipped)
                {
                    _vertices.Add(v);
                    _normals.Add(normal);
                }
                for (int i = 1; i + 1 < _clipped.Count; i++)
                {
                    triangles.Add(first);
                    triangles.Add(first + i);
                    triangles.Add(first + i + 1);
                }
            }
            _mesh.Clear();
            _mesh.SetVertices(_vertices);
            _mesh.SetNormals(_normals);
            _mesh.subMeshCount = 3;
            for (int i = 0; i < 3; i++) _mesh.SetTriangles(_triangles[i], i, false);
            _mesh.bounds = new Bounds(t.position, Vector3.one * 1e4f);

            var c = SeaSurface.Murk;
            c.a = Mathf.Lerp(SurfaceAlpha, DeepAlpha, depth / DeepAt);
            _near.color = c;
            _renderer.enabled = true;
        }

        /// The part of a convex polygon at or below height level (Sutherland-Hodgman, one plane).
        static void ClipBelow(System.Collections.Generic.List<Vector3> polygon, float level, System.Collections.Generic.List<Vector3> result)
        {
            result.Clear();
            for (int i = 0; i < polygon.Count; i++)
            {
                Vector3 a = polygon[i], b = polygon[(i + 1) % polygon.Count];
                bool aIn = a.y <= level, bIn = b.y <= level;
                if (aIn) result.Add(a);
                if (aIn != bIn) result.Add(Vector3.Lerp(a, b, (level - a.y) / (b.y - a.y)));
            }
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
