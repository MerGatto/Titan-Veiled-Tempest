using Assets.Scripts;
using Assets.Scripts.Atmospherics;
using Assets.Scripts.GridSystem;
using UnityEngine;
using Weather;

namespace TitanVT
{
    /// <summary>
    /// Client-side particle rain for TitanToxicRain.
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
        private static readonly Color DropColor = new Color(0.95f, 0.95f, 0.75f, 0.8f);   // sickly acid tint
        private static readonly Color SplashColor = new Color(0.95f, 0.95f, 0.75f, 0.6f);

        private static readonly int ToxicRainHash = Animator.StringToHash(Const.TitanToxicRainId);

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

        private void Update()
        {
            if (_buildFailed)
                return;

            Camera camera = GetCamera();
            if (camera == null)
            {
                // Left the world / camera torn down: drop everything immediately.
                _intensity = 0f;
                if (_rain != null && (_rain.isPlaying || _rain.particleCount > 0))
                    _rain.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                return;
            }

            bool shouldRain = IsToxicRainActive(camera.transform.position);
            float target = shouldRain ? 1f : 0f;

            if (_rain == null)
            {
                if (!shouldRain)
                    return;
                if (!Build())
                {
                    _buildFailed = true;
                    return;
                }
            }

            float rate = Time.deltaTime / (target > _intensity ? FadeInSeconds : FadeOutSeconds);
            _intensity = Mathf.MoveTowards(_intensity, target, rate);

            if (_intensity <= 0f)
            {
                if (_rain.isPlaying)
                    _rain.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                return;
            }

            if (!_rain.isPlaying)
                _rain.Play(true);

            UpdateRain(camera);
        }

        internal static Camera GetCamera()
        {
            CameraController controller = CameraController.Instance;
            return controller != null ? controller.MainCamera : null;
        }

        internal static bool IsToxicRainActive(Vector3 cameraPosition)
        {
            if (GameManager.IsBatchMode || WorldManager.CurrentWorldId != Const.TitanVTId)
                return false;
            if (!WeatherManager.IsWeatherEventRunning)
                return false;
            WeatherEvent weatherEvent = WeatherManager.CurrentWeatherEvent;
            if (weatherEvent == null || weatherEvent.IdHash != ToxicRainHash)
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

            // Hide while the camera is inside a room, same rule the game uses for the storm post effect.
            Atmosphere atmosphere = AtmosphericsManager.Find(new WorldGrid(cameraPosition));
            bool indoors = atmosphere?.Room != null;
            _rainRenderer.enabled = !indoors;
            _splashRenderer.enabled = !indoors;
        }

        // --- Construction ---------------------------------------------------

        private bool Build()
        {
            Shader shader = FindShader();
            if (shader == null)
            {
                Debug.LogError("[TitanVT] RainEffect: no usable particle shader found, rain particles disabled.");
                return false;
            }
            Debug.Log($"[TitanVT] RainEffect: using shader '{shader.name}'.");

            Material rainMaterial = CreateMaterial(shader, CreateStreakTexture());
            Material splashMaterial = CreateMaterial(shader, CreateSplashTexture());

            var rainObject = new GameObject("TitanVT_Rain");
            rainObject.transform.SetParent(transform, false);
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
            material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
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
}
