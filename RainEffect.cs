using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Inventory;
using Assets.Scripts.Objects;
using UnityEngine;
using Weather;

namespace TitanVT
{
    /// <summary>
    /// Client-side particle rain for TitanMethaneTempest.
    /// The game no longer renders WeatherEvent.ParticleId, so we build our own particle system at runtime.
    /// Purely visual: driven by the (network-synced) current weather event and storm direction.
    /// </summary>
    public class RainEffect : MonoBehaviour
    {
        // --- Tunables -------------------------------------------------------
        private const float EmitterHeight = 18f;        // metres above camera
        private const float EmitterSize = 40f;          // width/depth of the spawn box
        private const float FallSpeed = 20f;            // m/s downward
        private const float WindSpeed = 7f;             // m/s horizontal drift at full storm direction
        private const float DropsPerSecond = 9000f;
        private const int MaxDrops = 14000;
        private const float DropWidth = 0.05f;
        private const float DropVelocityScale = 0.035f; // streak length per m/s
        private const float FadeInSeconds = 6f;
        private const float FadeOutSeconds = 3f;
        private const float NightBrightness = 0.2f;
        private const string BorrowedLayerName = "CharacterCreation";
        private const int DefaultLayer = 0;
        // Just after the opaque/alpha-test queues, before other transparents: indoors the drops are drawn
        // before window glass, so the glass blends over them instead of hiding them via its depth.
        private const int DropRenderQueue = 2501;
        private static readonly Color DropColor = new Color(0.95f, 0.95f, 0.75f, 0.8f);   // pale hydrocarbon tint
        private static readonly Color SplashColor = new Color(0.95f, 0.95f, 0.75f, 0.6f);

        private static readonly int MethaneTempestHash = Animator.StringToHash(Const.TitanMethaneTempestId);

        private static readonly string[] ShaderCandidates =
        {
            "Legacy Shaders/Particles/Alpha Blended",
            "Mobile/Particles/Alpha Blended",
            "Particles/Standard Unlit",
        };

        private ParticleSystem _rain;
        private ParticleSystem _splash;
        private ParticleSystemRenderer _rainRenderer;
        private ParticleSystemRenderer _splashRenderer;
        private bool _buildFailed;
        private float _intensity;

        // The game's storm haze is a full-screen pass drawn after the main camera's particles, which buries
        // the drops. So the rain lives on its own layer and is drawn by an overlay camera after the haze.
        private int _rainLayer = -1;
        private Camera _overlayCamera;

        // The overlay starts from an empty depth buffer, so on its own it would draw drops over terrain and
        // walls in front of them (e.g. rain falling above a tunnel's ceiling). The main camera's depth is
        // copied each frame and the drop shader's soft-particle test fades out drops behind it.
        internal static readonly int CameraDepthTextureId = Shader.PropertyToID("_CameraDepthTexture");
        private const float DepthFadeSharpness = 10f;   // 1/m: a drop 10 cm behind the ground is gone
        private Material _rainMaterial;
        private Material _splashMaterial;

        // Indoors the overlay can't be used: it has no depth from the main camera, so drops would be drawn
        // over walls. There the main camera draws the rain (depth-tested, so it shows through open doors
        // and windows) and drops that strayed into any room are removed.
        private bool _sheltered;
        private ParticleSystem.Particle[] _particles;
        // Frames in a row the drops have been drawn (their renderer bounds are current).
        private int _shownFrames;
        private ParticleSystem.EmitParams _splashEmit = new ParticleSystem.EmitParams { applyShapeToPosition = true };

        private void Update()
        {
            Camera camera = GetCamera();
            if (camera == null)
            {
                // Left the world / camera torn down: drop everything immediately.
                _intensity = 0f;
                SetOverlayEnabled(false);
                if (_rain != null && (_rain.isPlaying || _rain.particleCount > 0))
                    _rain.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                return;
            }

            bool shouldRain = IsMethaneTempestActive(camera.transform.position);
            float target = shouldRain ? 1f : 0f;
            float rate = Time.deltaTime / (target > _intensity ? FadeInSeconds : FadeOutSeconds);
            _intensity = Mathf.MoveTowards(_intensity, target, rate);

            if (_buildFailed)
                return;

            if (_rain == null)
            {
                if (!shouldRain)
                    return;
                if (!Build(camera))
                {
                    _buildFailed = true;
                    return;
                }
            }

            if (_intensity <= 0f)
            {
                if (_rain.isPlaying)
                    _rain.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                SetOverlayEnabled(false);
                return;
            }

            if (!_rain.isPlaying)
                _rain.Play(true);

            UpdateRain(camera);

            // Under the sea the drops would be drawn over the murk (the overlay camera even after it): hide
            // them, but keep them falling so the rain is all there again on surfacing.
            bool submerged = MethaneTint.Submerged(camera.transform.position);
            _rainRenderer.enabled = !submerged;
            _splashRenderer.enabled = !submerged;
            _shownFrames = submerged ? 0 : _shownFrames + 1;
            if (submerged)
                SetOverlayEnabled(false);
            else
                UpdateOverlayCamera(camera, !_sheltered);
        }

        private void UpdateOverlayCamera(Camera main, bool visible)
        {
            if (_rainLayer < 0)
                return; // no free layer: rain stays on the main camera

            // The game rewrites the main camera's mask (e.g. first/third person), so re-apply every frame.
            main.cullingMask &= ~(1 << _rainLayer);

            // Outside, the overlay draws the rain above the storm haze. When sheltered (no haze indoors) the
            // drops move to the Default layer so the main camera draws them, depth-tested against the walls.
            // Moving the drops is more reliable than adding our layer to the main camera's mask, which the
            // game may overwrite later in the frame.
            int dropLayer = visible ? _rainLayer : DefaultLayer;
            if (_rain.gameObject.layer != dropLayer)
            {
                _rain.gameObject.layer = dropLayer;
                _splash.gameObject.layer = dropLayer;
                Debug.Log($"[TitanVT] RainEffect: {(visible ? "outdoors, overlay camera" : "sheltered, main camera")} draws the rain (layer {dropLayer}, main mask 0x{main.cullingMask:X8}).");
            }

            if (_overlayCamera == null || _overlayCamera.transform.parent != main.transform)
            {
                if (_overlayCamera != null)
                    Destroy(_overlayCamera.gameObject);
                _overlayCamera = CreateOverlayCamera(main);
            }

            _overlayCamera.enabled = visible;
            // Indoors the main camera depth-tests the drops itself; the copy would only be a frame late there.
            UpdateDepthTest(main, visible);
            if (!visible)
                return;

            _overlayCamera.fieldOfView = main.fieldOfView;
            // Same clip planes as the main camera: the depth test decodes the main camera's depth with the
            // overlay's _ZBufferParams. The drops are all within EmitterSize anyway.
            _overlayCamera.nearClipPlane = main.nearClipPlane;
            _overlayCamera.farClipPlane = main.farClipPlane;
            _overlayCamera.rect = main.rect;
            _overlayCamera.targetTexture = main.targetTexture;
            _overlayCamera.depth = main.depth + 0.01f; // right after the main camera, before UI/helmet cameras
        }

        private Camera CreateOverlayCamera(Camera main)
        {
            // Child of the main camera so it moves in the same frame without any lag.
            var cameraObject = new GameObject("TitanVT_RainCamera");
            cameraObject.transform.SetParent(main.transform, false);
            var overlay = cameraObject.AddComponent<Camera>();
            overlay.clearFlags = CameraClearFlags.Depth; // keep the finished frame, draw drops on top
            overlay.cullingMask = 1 << _rainLayer;
            overlay.renderingPath = RenderingPath.Forward;
            overlay.allowHDR = false;
            overlay.allowMSAA = false;
            overlay.useOcclusionCulling = false;
            overlay.enabled = false;
            return overlay;
        }

        private void SetOverlayEnabled(bool on)
        {
            if (_overlayCamera != null)
                _overlayCamera.enabled = on;
            if (!on)
                UpdateDepthTest(null, false);
        }

        /// <summary>
        /// While the overlay draws the rain, has the drop materials fade out drops behind the main camera's
        /// depth. RainDepthGrab copies that depth during the main camera's image effects (where the storm
        /// haze reads it too); a command buffer on the overlay binds the copy as _CameraDepthTexture right
        /// before the drops are drawn, replacing whatever the overlay camera bound under that name. The fade
        /// is only on while the copy works, so if it ever fails the rain is drawn as it was without it.
        /// </summary>
        private void UpdateDepthTest(Camera main, bool on)
        {
            if (!on || main == null || _overlayCamera == null)
            {
                if (_depthGrab != null)
                    _depthGrab.enabled = false;
                SetDepthFade(false);
                return;
            }

            main.depthTextureMode |= DepthTextureMode.Depth;
            if (_depthGrab == null || _depthGrab.gameObject != main.gameObject)
            {
                if (_depthGrab != null)
                    Destroy(_depthGrab);
                _depthGrab = main.gameObject.AddComponent<RainDepthGrab>();
            }
            _depthGrab.enabled = true;

            RenderTexture depth = _depthGrab.Target;
            if (depth != null && (_depthBindCamera != _overlayCamera || _depthBindTarget != depth))
            {
                if (_depthBindCamera != null && _depthBindCommands != null)
                    _depthBindCamera.RemoveCommandBuffer(DepthBindEvent, _depthBindCommands);
                _depthBindCommands?.Release();
                _depthBindCommands = new UnityEngine.Rendering.CommandBuffer { name = "TitanVT rain depth bind" };
                _depthBindCommands.SetGlobalTexture(CameraDepthTextureId, depth);
                _overlayCamera.AddCommandBuffer(DepthBindEvent, _depthBindCommands);
                _depthBindCamera = _overlayCamera;
                _depthBindTarget = depth;
                Debug.Log("[TitanVT] RainEffect: depth-testing the overlay rain against the main camera's depth.");
            }

            // Copied this frame or the last (this runs before the frame is rendered).
            bool copied = depth != null && _depthGrab.LastCopyFrame >= Time.frameCount - 2;
            SetDepthFade(copied);
        }

        private const UnityEngine.Rendering.CameraEvent DepthBindEvent = UnityEngine.Rendering.CameraEvent.BeforeForwardAlpha;
        private RainDepthGrab _depthGrab;
        private UnityEngine.Rendering.CommandBuffer _depthBindCommands;
        private Camera _depthBindCamera;
        private RenderTexture _depthBindTarget;
        private bool _depthFadeOn;
        private RenderTexture _depthFadeTarget;

        private void SetDepthFade(bool on)
        {
            // The target is recreated when the screen size changes, so compare it too.
            RenderTexture depth = on ? _depthGrab.Target : null;
            if (on == _depthFadeOn && depth == _depthFadeTarget)
                return;
            _depthFadeOn = on;
            _depthFadeTarget = depth;
            foreach (Material material in new[] { _rainMaterial, _splashMaterial })
            {
                if (material == null)
                    continue;
                // Legacy particle shaders use SOFTPARTICLES_ON, Particles/Standard Unlit uses _FADING_ON.
                SetKeyword(material, "SOFTPARTICLES_ON", on);
                SetKeyword(material, "_FADING_ON", on);
                material.SetTexture(CameraDepthTextureId, depth);
            }
        }

        private static void SetKeyword(Material material, string keyword, bool on)
        {
            if (on)
                material.EnableKeyword(keyword);
            else
                material.DisableKeyword(keyword);
        }

        private void OnDestroy()
        {
            if (_depthBindCamera != null && _depthBindCommands != null)
                _depthBindCamera.RemoveCommandBuffer(DepthBindEvent, _depthBindCommands);
            _depthBindCommands?.Release();
            if (_depthGrab != null)
                Destroy(_depthGrab);
        }

        private static int FindRainLayer(Camera main)
        {
            // 1. A layer without a name is unused by the game (Unity's built-in layers 0-2, 4, 5 are always named;
            //    3, 6 and 7 are user layers and unnamed in Stationeers).
            for (int layer = 31; layer >= 0; layer--)
            {
                if (string.IsNullOrEmpty(LayerMask.LayerToName(layer)))
                    return layer;
            }

            // 2. Stationeers names all 32 layers. CharacterCreation is only used for the character-creation
            //    model, which is never on screen in-world, so we borrow it and strip it from the main camera.
            var skipped = new System.Collections.Generic.List<string>();
            for (int layer = 0; layer < 32; layer++)
            {
                if ((main.cullingMask & (1 << layer)) == 0)
                    skipped.Add($"{layer}:{LayerMask.LayerToName(layer)}");
            }
            Debug.Log($"[TitanVT] RainEffect: main camera skips layers [{string.Join(", ", skipped)}].");

            return LayerMask.NameToLayer(BorrowedLayerName);
        }

        internal static Camera GetCamera()
        {
            CameraController controller = CameraController.Instance;
            return controller != null ? controller.MainCamera : null;
        }

        /// <summary>
        /// True when the camera is somewhere the rain can't reach: a sealed room (same rule the game
        /// uses for the storm post effect), a rocket crew module, or seated inside the landing capsule.
        /// The capsule and crew modules carry their own atmosphere, so no room exists at that cell.
        /// </summary>
        internal static bool IsSheltered(Vector3 cameraPosition)
        {
            if (InventoryManager.ParentHuman?.ParentSlot?.Parent is LanderCapsule)
                return true;
            var grid = new WorldGrid(cameraPosition);
            if (GridController.World != null && Cell.IsInCrewModule(grid, out _))
                return true;
            return AtmosphericsManager.Find(grid)?.Room != null;
        }

        internal static bool IsMethaneTempestActive(Vector3 cameraPosition)
        {
            if (GameManager.IsBatchMode || WorldManager.CurrentWorldId != Const.TitanVTId)
                return false;
            if (!WeatherManager.IsWeatherEventRunning)
                return false;
            WeatherEvent weatherEvent = WeatherManager.CurrentWeatherEvent;
            if (weatherEvent == null || weatherEvent.IdHash != MethaneTempestHash)
                return false;
            return !WeatherManager.IsAboveStormHeight(cameraPosition.y);
        }

        private void UpdateRain(Camera camera)
        {
            Vector3 cameraPosition = camera.transform.position;

            // Horizontal drift follows the storm direction (the same vector that pushes players around).
            Vector3 stormDir = WeatherManager.StormDirectionVector;
            Vector3 wind = new Vector3(stormDir.x, 0f, stormDir.z) * WindSpeed;
            Vector3 velocity = wind + Vector3.down * FallSpeed;

            // Spawn upwind so drops land centred on the camera.
            float fallTime = EmitterHeight / FallSpeed;
            _rain.transform.position = cameraPosition + Vector3.up * EmitterHeight - wind * fallTime;

            var vol = _rain.velocityOverLifetime;
            vol.x = new ParticleSystem.MinMaxCurve(velocity.x);
            vol.y = new ParticleSystem.MinMaxCurve(velocity.y);
            vol.z = new ParticleSystem.MinMaxCurve(velocity.z);

            var emission = _rain.emission;
            emission.rateOverTime = DropsPerSecond * _intensity;

            // Dim drops at night; unlit particles would otherwise glow in the dark.
            float brightness = Mathf.Lerp(NightBrightness, 1f, Mathf.Clamp01(OrbitalSimulation.SolarIntensity));
            // Colour goes through particle vertex colour so it works with every candidate shader.
            var rainMain = _rain.main;
            rainMain.startColor = Dim(DropColor, brightness);
            var splashMain = _splash.main;
            splashMain.startColor = Dim(SplashColor, brightness);

            _sheltered = IsSheltered(cameraPosition);
            CullDrops(_sheltered ? RoomController.World : null, SeaSurface.Shown, IsCovered(cameraPosition));
        }

        private static int _coverMask;

        /// Terrain and structures: what a drop may slip through and then fall on under.
        private static int CoverMask
        {
            get
            {
                if (_coverMask == 0)
                {
                    foreach (string name in new[] { "Terrain", "Default" })
                    {
                        int layer = LayerMask.NameToLayer(name);
                        if (layer >= 0)
                            _coverMask |= 1 << layer;
                    }
                    if (_coverMask == 0)
                        _coverMask = Physics.DefaultRaycastLayers;
                }
                return _coverMask;
            }
        }

        /// True when there is terrain or a structure straight above the camera: in a tunnel or cave, under an
        /// overhang or a roof. Only then can drops that slipped through it be seen.
        private static bool IsCovered(Vector3 cameraPosition)
        {
            return Physics.Raycast(cameraPosition, Vector3.up, CoverColumnCache.RayHeight, CoverMask,
                QueryTriggerInteraction.Ignore);
        }

        /// <summary>
        /// Removes drops that have no business being drawn:
        /// - in a room, when sheltered: the roof doesn't always catch them (particle collision skips checks),
        ///   and indoors the main camera draws them, so they would be seen through open doors. Outside every
        ///   room is the open world, where drops belong.
        /// - below the sea surface, which has no collider: the overlay camera ignores depth, so drops falling
        ///   on through the liquid would show through it. Those splash on the surface instead.
        /// - under the first surface above them, when the camera is under cover itself: particle collision
        ///   misses some of the fast drops, which then fall on through the rock or roof, in front of it.
        /// </summary>
        private void CullDrops(RoomController rooms, bool sea, bool covered)
        {
            int count = _rain.particleCount;
            if (count == 0)
                return;
            // Only the sea under the drops matters: the highest surface below where they are now (the bounds
            // are from the last simulation step, so pad them by more than a drop falls in a frame). Off the sea,
            // and outdoors, the drops are not read back at all.
            float seaTop = float.NaN;
            if (sea)
            {
                Bounds drops = _rainRenderer.bounds;
                drops.Expand(2f * DropBoundsPadding);
                // A hidden renderer may not keep its bounds up to date: until it has been drawn for a frame
                // again, check every drop against the sea.
                bool boundsValid = _shownFrames >= 2;
                seaTop = boundsValid ? SeaLevel.MaxLevelIn(drops) : float.PositiveInfinity;
                if (boundsValid && drops.min.y >= seaTop)
                    seaTop = float.NaN;
            }
            bool checkSea = !float.IsNaN(seaTop);
            if (rooms == null && !checkSea && !covered)
                return;
            if (_particles == null || _particles.Length < _rain.main.maxParticles)
                _particles = new ParticleSystem.Particle[_rain.main.maxParticles];
            count = _rain.GetParticles(_particles, count);

            float now = Time.time;
            bool changed = false;
            for (int i = 0; i < count; i++)
            {
                Vector3 position = _particles[i].position;
                // SeaLevel.At, not WetAt: it runs flat a little onto the shore, but there the ground stops the
                // drop first, and it skips the ground lookup for each of thousands of drops.
                float level = checkSea && position.y < seaTop ? SeaLevel.At(position) : float.NaN;
                if (position.y < level)
                {
                    position.y = level;
                    _splashEmit.position = position;
                    _splash.Emit(_splashEmit, Random.Range(1, 4));
                }
                else if (covered && position.y < _coverColumns.CoverAt(position, now))
                {
                    // Slipped through the cover above it: gone without a splash.
                }
                else if (rooms == null || !_roomCells.InRoom(rooms, position, now))
                    continue;
                _particles[i].remainingLifetime = -1f;
                changed = true;
            }
            if (changed)
                _rain.SetParticles(_particles, count);
        }

        /// Metres the drop bounds are padded by on every side: well over a frame's fall at FallSpeed.
        private const float DropBoundsPadding = 2f;

        private readonly RoomCellCache _roomCells = new RoomCellCache();
        private readonly CoverColumnCache _coverColumns = new CoverColumnCache();

        /// <summary>
        /// The height of the first surface (terrain or structure) in each 1 m column near the camera, for
        /// culling drops that slipped through it. Each column is ray-cast straight down from high above, so
        /// the first hit is the outer surface (the top of the hill or roof, not a tunnel's floor), and kept for
        /// RefreshSeconds, so mining and building show within that time. Only used while under cover.
        /// </summary>
        private sealed class CoverColumnCache
        {
            public const float RayHeight = 400f;      // metres above the drop the ray starts: above any hill
            private const float RefreshSeconds = 2f;
            private const int Size = 64;               // 64 x 64 m: all of the falling rain

            private readonly long[] _keys = new long[Size * Size];
            private readonly float[] _expires = new float[Size * Size];
            private readonly float[] _cover = new float[Size * Size];

            public float CoverAt(Vector3 position, float now)
            {
                int x = Mathf.FloorToInt(position.x);
                int z = Mathf.FloorToInt(position.z);
                long key = ((long)x << 32) | (uint)z;
                int index = (x & (Size - 1)) * Size + (z & (Size - 1));
                if (_keys[index] == key && _expires[index] > now)
                    return _cover[index];
                var top = new Vector3(x + 0.5f, position.y + RayHeight, z + 0.5f);
                float cover = Physics.Raycast(top, Vector3.down, out RaycastHit hit, 2f * RayHeight, CoverMask,
                    QueryTriggerInteraction.Ignore)
                    ? hit.point.y
                    : float.NegativeInfinity;
                _keys[index] = key;
                // Jittered, so the columns filled together on taking cover don't all expire in one frame.
                _expires[index] = now + RefreshSeconds * Random.Range(0.5f, 1f);
                _cover[index] = cover;
                return cover;
            }
        }

        /// Which 2 m cells near the camera are in a room, for the thousands of drops tested each frame while
        /// sheltered: each cell is looked up in the game's room table once per RefreshSeconds, not once per drop
        /// per frame. A room that is built or opened shows in the rain within that time.
        /// Cells are the game's (WorldGrid: round((p - 1) / 2) per axis), kept in a ring around the camera
        /// indexed by cell; an entry from another cell or out of date is looked up again.
        private sealed class RoomCellCache
        {
            private const float RefreshSeconds = 0.5f;
            private const int SizeXZ = 32, SizeY = 16;   // 64 x 32 x 64 m: all of the falling rain

            private readonly long[] _keys = new long[SizeXZ * SizeY * SizeXZ];
            private readonly float[] _expires = new float[SizeXZ * SizeY * SizeXZ];
            private readonly bool[] _inRoom = new bool[SizeXZ * SizeY * SizeXZ];
            private RoomController _rooms;

            public bool InRoom(RoomController rooms, Vector3 position, float now)
            {
                if (!ReferenceEquals(rooms, _rooms))
                {
                    // Another world: forget every cell.
                    _rooms = rooms;
                    System.Array.Clear(_expires, 0, _expires.Length);
                }
                int x = Mathf.RoundToInt((position.x - 1f) * 0.5f);
                int y = Mathf.RoundToInt((position.y - 1f) * 0.5f);
                int z = Mathf.RoundToInt((position.z - 1f) * 0.5f);
                long key = ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21) | (long)(z & 0x1FFFFF);
                int index = ((x & (SizeXZ - 1)) * SizeY + (y & (SizeY - 1))) * SizeXZ + (z & (SizeXZ - 1));
                if (_keys[index] == key && _expires[index] > now)
                    return _inRoom[index];
                bool inRoom = rooms.GetRoom(position) != null;
                _keys[index] = key;
                _expires[index] = now + RefreshSeconds;
                _inRoom[index] = inRoom;
                return inRoom;
            }
        }

        // --- Construction ---------------------------------------------------

        private bool Build(Camera camera)
        {
            Shader shader = FindShader();
            if (shader == null)
            {
                Debug.LogError("[TitanVT] RainEffect: no usable particle shader found, rain particles disabled.");
                return false;
            }
            Debug.Log($"[TitanVT] RainEffect: using shader '{shader.name}'.");

            _rainLayer = FindRainLayer(camera);
            if (_rainLayer < 0)
                Debug.LogWarning("[TitanVT] RainEffect: no usable layer, drawing rain with the main camera (storm haze will cover it).");
            else
                Debug.Log($"[TitanVT] RainEffect: drawing rain on layer {_rainLayer} ('{LayerMask.LayerToName(_rainLayer)}') with an overlay camera.");

            Material rainMaterial = _rainMaterial = CreateMaterial(shader, CreateStreakTexture());
            Material splashMaterial = _splashMaterial = CreateMaterial(shader, CreateSplashTexture());

            var rainObject = new GameObject("TitanVT_Rain");
            rainObject.transform.SetParent(transform, false);
            if (_rainLayer >= 0)
                rainObject.layer = _rainLayer;
            _rain = rainObject.AddComponent<ParticleSystem>();
            _rain.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = _rain.main;
            main.loop = true;
            main.playOnAwake = false;
            main.duration = 1f;
            main.startLifetime = (EmitterHeight / FallSpeed) * 1.6f;
            main.startSpeed = 0f;
            main.startSize = DropWidth;
            main.startColor = Color.white;
            main.gravityModifier = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = MaxDrops;

            var emission = _rain.emission;
            emission.rateOverTime = 0f;

            var shape = _rain.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(EmitterSize, 0.5f, EmitterSize);

            var vol = _rain.velocityOverLifetime;
            vol.enabled = true;
            vol.space = ParticleSystemSimulationSpace.World;
            vol.x = new ParticleSystem.MinMaxCurve(0f);
            vol.y = new ParticleSystem.MinMaxCurve(-FallSpeed);
            vol.z = new ParticleSystem.MinMaxCurve(0f);

            // Drops die on terrain, roofs and structures.
            var collision = _rain.collision;
            collision.enabled = true;
            collision.type = ParticleSystemCollisionType.World;
            collision.mode = ParticleSystemCollisionMode.Collision3D;
            collision.quality = ParticleSystemCollisionQuality.Medium;
            collision.collidesWith = Physics.DefaultRaycastLayers;
            collision.enableDynamicColliders = false;
            collision.bounce = 0f;
            collision.dampen = 1f;
            collision.lifetimeLoss = 1f;
            collision.radiusScale = 0.5f;
            collision.colliderForce = 0f;
            collision.sendCollisionMessages = false;

            _rainRenderer = rainObject.GetComponent<ParticleSystemRenderer>();
            _rainRenderer.renderMode = ParticleSystemRenderMode.Stretch;
            _rainRenderer.lengthScale = 1f;
            _rainRenderer.velocityScale = DropVelocityScale;
            _rainRenderer.cameraVelocityScale = 0f;
            _rainRenderer.sharedMaterial = rainMaterial;
            _rainRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _rainRenderer.receiveShadows = false;

            _splash = BuildSplash(rainObject.transform, splashMaterial);
            var subEmitters = _rain.subEmitters;
            subEmitters.enabled = true;
            subEmitters.AddSubEmitter(_splash,ParticleSystemSubEmitterType.Collision, ParticleSystemSubEmitterProperties.InheritNothing);

            return true;
        }

        private ParticleSystem BuildSplash(Transform parent, Material material)
        {
            var splashObject = new GameObject("TitanVT_RainSplash");
            splashObject.transform.SetParent(parent, false);
            if (_rainLayer >= 0)
                splashObject.layer = _rainLayer;
            var splash = splashObject.AddComponent<ParticleSystem>();
            splash.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = splash.main;
            main.loop = false;
            main.playOnAwake = false;
            main.duration = 0.2f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.15f, 0.3f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.8f, 2f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.03f, 0.07f);
            main.startColor = Color.white;
            main.gravityModifier = 1f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 5000;

            var emission = splash.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, 1, 3) });

            var shape = splash.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Hemisphere;
            shape.radius = 0.05f;
            shape.rotation = new Vector3(-90f, 0f, 0f); // hemisphere emits along +Z; point it up

            _splashRenderer = splashObject.GetComponent<ParticleSystemRenderer>();
            _splashRenderer.renderMode = ParticleSystemRenderMode.Billboard;
            _splashRenderer.sharedMaterial = material;
            _splashRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _splashRenderer.receiveShadows = false;

            return splash;
        }

        private static Shader FindShader()
        {
            foreach (string name in ShaderCandidates)
            {
                Shader shader = Shader.Find(name);
                if (shader != null && shader.isSupported)
                    return shader;
            }
            return null;
        }

        private static Material CreateMaterial(Shader shader, Texture2D texture)
        {
            var material = new Material(shader) { mainTexture = texture };
            if (shader.name == "Particles/Standard Unlit")
            {
                // Configure the standard particle shader for alpha-blended ("Fade") rendering.
                material.SetFloat("_Mode", 2f);
                material.SetOverrideTag("RenderType", "Transparent");
                material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                material.SetInt("_ZWrite", 0);
                material.EnableKeyword("_ALPHABLEND_ON");
            }
            // Depth-fade strength for when the overlay depth-tests the drops (see UpdateDepthTest). The legacy
            // shaders fade by _InvFade * distance in front of the scene; Standard Unlit by (near, 1/range).
            material.SetFloat("_InvFade", DepthFadeSharpness);
            material.SetVector("_SoftParticleFadeParams", new Vector4(0f, DepthFadeSharpness, 0f, 0f));
            material.renderQueue = DropRenderQueue;
            return material;
        }

        private static Color Dim(Color color, float brightness)
        {
            return new Color(color.r * brightness, color.g * brightness, color.b * brightness, color.a);
        }

        private static Texture2D CreateStreakTexture()
        {
            const int width = 8;
            const int height = 64;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            for (int y = 0; y < height; y++)
            {
                float v = y / (height - 1f);
                float lengthFade = Mathf.Sin(v * Mathf.PI);           // soft head and tail
                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width * 2f - 1f;
                    float widthFade = Mathf.Clamp01(1f - u * u);       // soft edges
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, lengthFade * widthFade));
                }
            }
            texture.Apply();
            return texture;
        }

        private static Texture2D CreateSplashTexture()
        {
            const int size = 16;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f) / size * 2f - 1f;
                    float dy = (y + 0.5f) / size * 2f - 1f;
                    float alpha = Mathf.Clamp01(1f - Mathf.Sqrt(dx * dx + dy * dy));
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha * alpha));
                }
            }
            texture.Apply();
            return texture;
        }
    }

    /// <summary>
    /// On the main camera: copies its depth texture into Target during its image effects, the one point
    /// where the deferred camera's _CameraDepthTexture is certain to be bound (the storm haze reads it there).
    /// RainEffect enables it only while the overlay camera draws the rain.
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
                if (Target == null || Target.width != source.width || Target.height != source.height)
                    CreateTarget(source.width, source.height);
                Graphics.Blit(depth, Target);
                LastCopyFrame = Time.frameCount;
            }
            else if (!_reportedMissing)
            {
                _reportedMissing = true;
                Debug.LogWarning("[TitanVT] RainEffect: the main camera has no depth texture, rain is not depth-tested.");
            }
            Graphics.Blit(source, destination);
        }

        private void CreateTarget(int width, int height)
        {
            ReleaseTarget();
            Target = new RenderTexture(width, height, 0, RenderTextureFormat.RFloat)
            {
                name = "TitanVT_RainDepth",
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
    }}
