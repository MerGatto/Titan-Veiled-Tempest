using Assets.Scripts;
using TitanVT.Shared;
using UnityEngine;
using Weather;

namespace TitanVT.MethaneTempest.Rain
{
  /// <summary>
  /// Client-side particle rain for TitanMethaneTempest. The game no longer renders
  /// WeatherEvent.ParticleId, so we build our own particle system at runtime. Purely visual:
  /// driven by the (network-synced) current weather event and storm direction.
  /// </summary>
  public class RainEffect : MonoBehaviour
  {
    // --- Tunables -------------------------------------------------------
    private const float FadeInSeconds = 6f;
    private const float FadeOutSeconds = 3f;
    private const float NightBrightness = 0.2f;
    private const string BorrowedLayerName = "CharacterCreation";
    private const int DefaultLayer = 0;
    // Just after the opaque/alpha-test queues, before other transparents: indoors the drops are
    // drawn before window glass, so the glass blends over them instead of hiding them via its
    // depth.
    private const int DropRenderQueue = 2501;

    private static readonly int MethaneTempestHash = Animator.StringToHash(
      WeatherConstants.TitanMethaneTempestId);

    private const string StandardParticleShader = "Particles/Standard Unlit";
    private static readonly string[] ShaderCandidates =
    {
      "Legacy Shaders/Particles/Alpha Blended",
      "Mobile/Particles/Alpha Blended",
      StandardParticleShader,
    };

    private IRainSurface _surface;
    private RainEmitter[] _emitters;
    private bool _buildFailed;
    private float _fade;

    // The game's storm haze is a full-screen pass drawn after the main camera's particles,
    // which buries the drops. So the rain lives on its own layer and is drawn by an overlay
    // camera after the haze.
    private int _rainLayer = -1;
    private Camera _overlayCamera;

    // The overlay starts from an empty depth buffer, so on its own it would draw drops over
    // terrain and walls in front of them (e.g. rain falling above a tunnel's ceiling). The main
    // camera's depth is copied each frame and the drop shader's soft-particle test fades out
    // drops behind it.
    internal static readonly int CameraDepthTextureId = Shader.PropertyToID(
      "_CameraDepthTexture");
    private static readonly int UseSceneDepthId = Shader.PropertyToID("_UseSceneDepth");
    // 1/m: a drop 10 cm behind the ground is gone
    private const float DepthFadeSharpness = 10f;
    private Material _rainMaterial;
    private Material _splashMaterial;

    // The camera's room determines which camera draws rain. Only the particle's own
    // surroundings determine whether a roof or room keeps it dry.
    private readonly RainShelter _shelter = new RainShelter(CoverHeight);
    private ParticleSystem.Particle[] _particles;
    // Frames in a row the drops have been drawn (their renderer bounds are current).
    private int _shownFrames;
    private ParticleSystem.EmitParams _splashEmit = new ParticleSystem.EmitParams
    {
      applyShapeToPosition = true
    };

    public static void Create(IRainSurface surface = null)
    {
      var rainObject = new GameObject(TitanWorld.ObjectPrefix + nameof(RainEffect));
      DontDestroyOnLoad(rainObject);
      rainObject.AddComponent<RainEffect>()._surface = surface;
      rainObject.AddComponent<RainSound>().Surface = surface;
    }

    private void Update()
    {
      Camera camera = GetCamera();
      if (camera == null)
      {
        // Left the world / camera torn down: drop everything immediately.
        _fade = 0f;
        StopRain(ParticleSystemStopBehavior.StopEmittingAndClear);
        return;
      }

      bool shouldRain = IsMethaneTempestActive(camera.transform.position);
      if (_buildFailed || (!shouldRain && _fade <= 0f))
        return;

      float target = shouldRain ? 1f : 0f;
      float rate = Time.deltaTime / (shouldRain ? FadeInSeconds : FadeOutSeconds);
      _fade = Mathf.MoveTowards(_fade, target, rate);

      if (_fade <= 0f)
      {
        StopRain(ParticleSystemStopBehavior.StopEmitting);
        return;
      }

      if (_emitters == null && !Build(camera))
      {
        _buildFailed = true;
        return;
      }

      // Under the sea the drops would be drawn over the murk (the overlay camera even after
      // it): hide them, but keep them falling so the rain is all there again on surfacing.
      bool submerged = _surface?.Submerged(camera.transform.position) == true;
      UpdateRain(camera.transform.position, !submerged);
      _shownFrames = submerged ? 0 : _shownFrames + 1;
      if (submerged)
        SetOverlayEnabled(false);
      else
        UpdateOverlayCamera(camera, !TitanWorld.IsSheltered(camera.transform.position));
    }

    private void StopRain(ParticleSystemStopBehavior behavior)
    {
      _shownFrames = 0;
      SetOverlayEnabled(false);
      if (_emitters == null)
        return;
      foreach (var emitter in _emitters)
      {
        if (emitter.Rain.isPlaying || emitter.Rain.particleCount > 0
          || emitter.Splash.particleCount > 0)
          emitter.Rain.Stop(true, behavior);
      }
    }

    private void UpdateOverlayCamera(Camera main, bool visible)
    {
      if (_rainLayer < 0)
        return; // no free layer: rain stays on the main camera

      // The game rewrites the main camera's mask (e.g. first/third person), so re-apply every
      // frame.
      main.cullingMask &= ~(1 << _rainLayer);

      // Outside, the overlay draws the rain above the storm haze. When sheltered (no haze
      // indoors) the drops move to the Default layer so the main camera draws them,
      // depth-tested against the walls. Moving the drops is more reliable than adding our
      // layer to the main camera's mask, which the game may overwrite later in the frame.
      int dropLayer = visible ? _rainLayer : DefaultLayer;
      if (_emitters[0].Rain.gameObject.layer != dropLayer)
      {
        foreach (var emitter in _emitters)
        {
          emitter.Rain.gameObject.layer = dropLayer;
          emitter.Splash.gameObject.layer = dropLayer;
        }
        var location = visible ? "outdoors, overlay camera" : "sheltered, main camera";
        ModLog.Info($"RainEffect: {location} draws the rain " +
          $"(layer {dropLayer}, main mask 0x{main.cullingMask:X8}).");
      }

      if (_overlayCamera == null || _overlayCamera.transform.parent != main.transform)
      {
        if (_overlayCamera != null)
          Destroy(_overlayCamera.gameObject);
        _overlayCamera = CreateOverlayCamera(main);
      }

      _overlayCamera.enabled = visible;
      // Indoors the main camera depth-tests the drops itself; the copy would only be a frame
      // late there.
      UpdateDepthTest(main, visible);
      if (!visible)
        return;

      _overlayCamera.fieldOfView = main.fieldOfView;
      // Same clip planes as the main camera: the depth test decodes the main camera's depth
      // with the overlay's _ZBufferParams.
      _overlayCamera.nearClipPlane = main.nearClipPlane;
      _overlayCamera.farClipPlane = main.farClipPlane;
      _overlayCamera.rect = main.rect;
      _overlayCamera.targetTexture = main.targetTexture;
      // right after the main camera, before UI/helmet cameras
      _overlayCamera.depth = main.depth + 0.01f;
    }

    private Camera CreateOverlayCamera(Camera main)
    {
      // Child of the main camera so it moves in the same frame without any lag.
      var cameraObject = new GameObject(TitanWorld.ObjectPrefix + "RainCamera");
      cameraObject.transform.SetParent(main.transform, false);
      var overlay = cameraObject.AddComponent<Camera>();
      // keep the finished frame, draw drops on top
      overlay.clearFlags = CameraClearFlags.Depth;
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
    /// While the overlay draws the rain, has the drop materials fade out drops behind the main
    /// camera's depth. RainDepthGrab copies that depth during the main camera's image effects
    /// (where the storm haze reads it too); a command buffer on the overlay binds the copy as
    /// _CameraDepthTexture right before the drops are drawn, replacing whatever the overlay
    /// camera bound under that name. The fade is only on while the copy works, so if it ever
    /// fails the rain is drawn as it was without it.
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
        _depthBindCommands = new UnityEngine.Rendering.CommandBuffer
        {
          name = TitanWorld.Id + " rain depth bind"
        };
        _depthBindCommands.SetGlobalTexture(CameraDepthTextureId, depth);
        _overlayCamera.AddCommandBuffer(DepthBindEvent, _depthBindCommands);
        _depthBindCamera = _overlayCamera;
        _depthBindTarget = depth;
        ModLog.Info(
          "RainEffect: depth-testing the overlay rain against the main camera's depth.");
      }

      // Copied this frame or the last (this runs before the frame is rendered).
      bool copied = depth != null && _depthGrab.LastCopyFrame >= Time.frameCount - 2;
      SetDepthFade(copied);
    }

    private const UnityEngine.Rendering.CameraEvent DepthBindEvent =
      UnityEngine.Rendering.CameraEvent.BeforeForwardAlpha;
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
        if (material.HasProperty(UseSceneDepthId))
          material.SetFloat(UseSceneDepthId, on ? 1f : 0f);
        else
        {
          // Legacy particle shaders use SOFTPARTICLES_ON, Particles/Standard Unlit uses
          // _FADING_ON.
          SetKeyword(material, "SOFTPARTICLES_ON", on);
          SetKeyword(material, "_FADING_ON", on);
        }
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
      // 1. A layer without a name is unused by the game (Unity's built-in layers 0-2, 4, 5
      // are always named;
      //    3, 6 and 7 are user layers and unnamed in Stationeers).
      for (int layer = 31; layer >= 0; layer--)
      {
        if (string.IsNullOrEmpty(LayerMask.LayerToName(layer)))
          return layer;
      }

      // 2. Stationeers names all 32 layers. CharacterCreation is only used for the
      // character-creation
      //    model, which is never on screen in-world, so we borrow it and strip it from the
      //    main camera.
      var skipped = new System.Collections.Generic.List<string>();
      for (int layer = 0; layer < 32; layer++)
      {
        if ((main.cullingMask & (1 << layer)) == 0)
          skipped.Add($"{layer}:{LayerMask.LayerToName(layer)}");
      }
      ModLog.Info($"RainEffect: main camera skips layers [{string.Join(", ", skipped)}].");

      return LayerMask.NameToLayer(BorrowedLayerName);
    }

    internal static Camera GetCamera()
    {
      CameraController controller = CameraController.Instance;
      return controller != null ? controller.MainCamera : null;
    }

    internal static bool IsMethaneTempestActive(Vector3 cameraPosition)
    {
      if (GameManager.IsBatchMode || WorldManager.CurrentWorldId != TitanWorld.Id)
        return false;
      if (!WeatherManager.IsWeatherEventRunning)
        return false;
      WeatherEvent weatherEvent = WeatherManager.CurrentWeatherEvent;
      if (weatherEvent == null || weatherEvent.IdHash != MethaneTempestHash)
        return false;
      return !WeatherManager.IsAboveStormHeight(cameraPosition.y);
    }

    private void UpdateRain(Vector3 cameraPosition, bool visible)
    {
      float now = Time.time;
      Vector3 wind = RainEmitter.WindAt(WeatherManager.StormDirectionVector, now);
      float rate = _fade * RainEmitter.RateAt(now);
      float brightness = Mathf.Lerp(NightBrightness, 1f,
        Mathf.Clamp01(OrbitalSimulation.SolarIntensity));
      foreach (var emitter in _emitters)
        emitter.Update(cameraPosition, wind, rate, brightness, visible);
    }

    // Cull after Unity advances the particles so newly spawned drops below tall roofs and
    // collision splashes inside tunnels are removed before their first visible frame.
    private void LateUpdate()
    {
      if (_emitters == null || _fade <= 0f) return;
      Camera camera = GetCamera();
      if (camera == null) return;
      bool visible = _shownFrames > 0;
      if (visible)
        _shelter.BeginFrame(camera.transform.position, RoomController.World, Time.time);
      var surface = _surface?.Shown == true ? _surface : null;
      foreach (var emitter in _emitters)
      {
        CullParticles(emitter.Rain, emitter.RainRenderer, emitter.Splash, surface);
        if (visible)
          CullParticles(emitter.Splash, emitter.SplashRenderer, null, null);
      }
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

    // Cast from above the hill or building, even if a drop was born below the roof.
    private static float CoverHeight(Vector3 centre)
    {
      const float rayHeight = 400f;
      return Physics.Raycast(centre + Vector3.up * rayHeight, Vector3.down,
        out RaycastHit hit, 2f * rayHeight, CoverMask, QueryTriggerInteraction.Ignore)
        ? hit.point.y
        : float.NegativeInfinity;
    }

    // Renderer bounds may lag the simulation. Pad by over 100 ms of travel at 26 m/s.
    private const float DropBoundsPadding = 3f;

    private void CullParticles(ParticleSystem system, ParticleSystemRenderer renderer,
      ParticleSystem splash, IRainSurface surface)
    {
      int count = system.particleCount;
      if (count == 0) return;
      Bounds bounds = renderer.bounds;
      bounds.Expand(2f * DropBoundsPadding);
      bool boundsValid = _shownFrames > 2;
      bool checkShelter = _shownFrames > 0 && (!boundsValid || _shelter.MayBlock(bounds.min.y));
      float surfaceTop = float.NaN;
      if (surface != null)
      {
        surfaceTop = boundsValid ? surface.MaxHeightIn(bounds) : float.PositiveInfinity;
        if (boundsValid && bounds.min.y >= surfaceTop)
          surfaceTop = float.NaN;
      }
      if (!checkShelter && float.IsNaN(surfaceTop)) return;

      if (_particles == null || _particles.Length < count)
        _particles = new ParticleSystem.Particle[system.main.maxParticles];
      count = system.GetParticles(_particles, count);
      // A collision burst starts in a hemisphere of radius 5 cm on the hit surface.
      float clearance = splash == null ? 0.05f : 0f;
      bool changed = false;
      for (int i = 0; i < count; i++)
      {
        Vector3 position = _particles[i].position;
        if (!checkShelter || !_shelter.Blocks(position, clearance))
        {
          // A sheltered drop must never make a sea splash.
          if (surface == null || !(position.y < surfaceTop)
            || !surface.TryGetSplashHeight(position, out float level))
            continue;
          position.y = level;
          _splashEmit.position = position;
          splash.Emit(_splashEmit, Random.Range(1, 4));
        }
        _particles[i].remainingLifetime = -1f;
        changed = true;
      }
      if (changed)
        system.SetParticles(_particles, count);
    }

    // --- Construction ---------------------------------------------------

    private bool Build(Camera camera)
    {
      Shader splashShader = FindShader();
      if (splashShader == null)
      {
        ModLog.Error(
          "RainEffect: no usable particle shader found, rain particles disabled.");
        return false;
      }
      Shader dropShader = LoadDropShader(splashShader);
      ModLog.Info($"RainEffect: using '{dropShader.name}' for drops " +
        $"and '{splashShader.name}' for splashes.");

      _rainLayer = FindRainLayer(camera);
      if (_rainLayer < 0)
        ModLog.Warning("RainEffect: no usable layer, drawing rain with the main camera " +
          "(storm haze will cover it).");
      else
        ModLog.Info($"RainEffect: drawing rain on layer {_rainLayer} " +
          $"('{LayerMask.LayerToName(_rainLayer)}') with an overlay camera.");

      _rainMaterial = CreateMaterial(dropShader, CreateStreakTexture());
      _splashMaterial = CreateMaterial(splashShader, CreateSplashTexture());
      _emitters = RainEmitter.Create(transform, _rainLayer, _rainMaterial, _splashMaterial);
      return true;
    }

    private static Shader LoadDropShader(Shader fallback)
    {
      try
      {
        Shader shader = ModShaders.Load(ShaderAssets.Rain);
        if (shader != null && shader.isSupported)
          return shader;
        ModLog.Warning("Rain shader unavailable, distance fading disabled.");
      }
      catch (System.Exception e)
      {
        ModLog.Warning(
          $"Rain shader could not load, distance fading disabled: {e.Message}");
      }
      return fallback;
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
      if (shader.name == StandardParticleShader)
      {
        // Configure the standard particle shader for alpha-blended ("Fade") rendering.
        ModShaders.SetTransparentBlend(material, mode: 2f);
        material.EnableKeyword(ModShaders.AlphaBlendKeyword);
        material.SetVector("_SoftParticleFadeParams",
          new Vector4(0f, DepthFadeSharpness, 0f, 0f));
      }
      // Both the bundled and legacy shaders use _InvFade * distance in front of the scene.
      material.SetFloat("_InvFade", DepthFadeSharpness);
      material.renderQueue = DropRenderQueue;
      return material;
    }

    private static Texture2D CreateStreakTexture()
    {
      // Fade all the way to transparent on all four edges. Even a wide, stretched drop
      // passing close to the camera should have soft tips.
      const int size = 32;
      var texture = new Texture2D(size, size, TextureFormat.RGBA32, false)
      {
        wrapMode = TextureWrapMode.Clamp,
        filterMode = FilterMode.Bilinear,
      };
      for (int y = 0; y < size; y++)
      {
        float fadeY = Mathf.Sin(y * Mathf.PI / (size - 1));
        for (int x = 0; x < size; x++)
        {
          float fadeX = Mathf.Sin(x * Mathf.PI / (size - 1));
          texture.SetPixel(x, y, new Color(1f, 1f, 1f, fadeX * fadeY));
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
}
