using TitanVT.Shared;
using UnityEngine;

namespace TitanVT.MethaneTempest.Rain
{
    /// <summary>
    /// One size range of methane rain. Unity samples each drop's width, speed and opacity within
    /// its range and simulates its motion without a per-particle loop in the mod.
    /// </summary>
    internal sealed class RainEmitter
    {
        private const float EmitterHeight = 18f;
        private const float EmitterSize = 40f;
        private const float WindSpeed = 7f;
        private const float DropVelocityScale = 0.035f;
        private const int MaxDrops = 14000;
        private const int MaxSplashes = 5000;

        private readonly string _name;
        private readonly float _share;
        private readonly Vector2 _speed;
        private readonly Vector2 _width;
        private readonly Vector2 _opacity;
        private readonly float _drift;
        private readonly float _lifetime;

        internal ParticleSystem Rain { get; private set; }
        internal ParticleSystem Splash { get; private set; }
        internal ParticleSystemRenderer RainRenderer { get; private set; }
        private ParticleSystemRenderer _splashRenderer;

        private RainEmitter(string name, float share, Vector2 speed, Vector2 width,
            Vector2 opacity, float drift)
        {
            _name = name;
            _share = share;
            _speed = speed;
            _width = width;
            _opacity = opacity;
            _drift = drift;
            // Even the slowest drop clears the camera and reaches the ground beneath a standing
            // player.
            _lifetime = (EmitterHeight + 4f) / speed.x;
        }

        internal static RainEmitter[] Create(Transform parent, int layer, Material rainMaterial,
            Material splashMaterial)
        {
            var emitters = new[]
            {
                // Spawn share, fall speed (m/s), width (m), opacity, response to the wind.
                new RainEmitter("Fine",   0.35f, new Vector2(14f, 18f), new Vector2(0.020f, 0.035f),
                    new Vector2(0.42f, 0.65f), 1.18f),
                new RainEmitter("Normal", 0.50f, new Vector2(18f, 22f), new Vector2(0.035f, 0.055f),
                    new Vector2(0.65f, 0.85f), 1.00f),
                new RainEmitter("Heavy",  0.15f, new Vector2(22f, 26f), new Vector2(0.055f, 0.080f),
                    new Vector2(0.85f, 0.97f), 0.78f),
            };

            // Fine drops stay in flight longer. Split the particle budget by occupancy at peak
            // rain.
            float meanLifetime = 0f;
            foreach (var emitter in emitters)
                meanLifetime += emitter._share * emitter._lifetime;
            foreach (var emitter in emitters)
            {
                int capacity = Mathf.FloorToInt(MaxDrops * emitter._share * emitter._lifetime
                    / meanLifetime);
                emitter.Build(parent, layer, rainMaterial, splashMaterial, capacity);
            }
            return emitters;
        }

        // Separate time scales keep the rain from getting heavier with every gust. Sample once per
        // frame for the whole storm so all three sizes lean together and the storm fade stays
        // independent.
        internal static float RateAt(float time)
        {
            float density = Mathf.PerlinNoise(time / 15f, 31.7f);
            return Mathf.SmoothStep(6000f, 10000f, Mathf.InverseLerp(0.24f, 0.67f, density));
        }

        internal static Vector3 WindAt(Vector3 direction, float time)
        {
            float gust = Mathf.PerlinNoise(time / 3.5f, 8.3f);
            float strength = Mathf.SmoothStep(0.66f, 1.38f, Mathf.InverseLerp(0.2f, 0.8f, gust));
            float veer = Mathf.SmoothStep(-0.18f, 0.18f, Mathf.PerlinNoise(time / 5f, 19.2f));
            var along = new Vector3(direction.x, 0f, direction.z);
            var across = new Vector3(-direction.z, 0f, direction.x);
            return (along + across * veer) * (WindSpeed * strength);
        }

        internal void Update(Vector3 cameraPosition, Vector3 wind, float rate,
            float brightness, bool visible)
        {
            // Centre each range upwind according to its own typical flight time.
            wind *= _drift;
            float fallTime = EmitterHeight / ((_speed.x + _speed.y) * 0.5f);
            Rain.transform.position = cameraPosition + Vector3.up * EmitterHeight - wind * fallTime;

            // All three velocity axes must use the same curve mode. Each drop keeps its vertical
            // speed.
            var vol = Rain.velocityOverLifetime;
            vol.x = new ParticleSystem.MinMaxCurve(wind.x, wind.x);
            vol.z = new ParticleSystem.MinMaxCurve(wind.z, wind.z);
            var emission = Rain.emission;
            emission.rateOverTime = rate * _share;

            // Dim the pale hydrocarbon tint at night, preserving the alpha range on each shader.
            var faint = new Color(0.95f * brightness, 0.95f * brightness,
                0.75f * brightness, _opacity.x);
            var bright = faint;
            bright.a = _opacity.y;
            var rainMain = Rain.main;
            rainMain.startColor = new ParticleSystem.MinMaxGradient(faint, bright);
            var splashMain = Splash.main;
            splashMain.startColor = new Color(faint.r, faint.g, faint.b, 0.6f);

            if (!Rain.isPlaying)
                Rain.Play(true);
            RainRenderer.enabled = visible;
            _splashRenderer.enabled = visible;
        }

        private void Build(Transform parent, int layer, Material rainMaterial,
            Material splashMaterial, int capacity)
        {
            var rainObject = new GameObject(TitanWorld.ObjectPrefix + "Rain_" + _name);
            rainObject.transform.SetParent(parent, false);
            if (layer >= 0)
                rainObject.layer = layer;
            Rain = rainObject.AddComponent<ParticleSystem>();
            Rain.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            var main = Rain.main;
            main.loop = true;
            main.playOnAwake = false;
            main.duration = 1f;
            main.startLifetime = _lifetime;
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(_width.x, _width.y);
            main.gravityModifier = 0f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = capacity;

            var emission = Rain.emission;
            emission.rateOverTime = 0f;

            var shape = Rain.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = new Vector3(EmitterSize, 0.5f, EmitterSize);

            var vol = Rain.velocityOverLifetime;
            vol.enabled = true;
            vol.space = ParticleSystemSimulationSpace.World;
            vol.x = new ParticleSystem.MinMaxCurve(0f, 0f);
            vol.y = new ParticleSystem.MinMaxCurve(-_speed.y, -_speed.x);
            vol.z = new ParticleSystem.MinMaxCurve(0f, 0f);

            // Small lateral eddies only. Keep the vertical motion and the streaks steady.
            var noise = Rain.noise;
            noise.enabled = true;
            noise.separateAxes = true;
            noise.strengthX = noise.strengthZ = 0.35f * _drift;
            noise.strengthY = 0f;
            noise.frequency = 0.10f;
            noise.scrollSpeed = 0.3f;
            noise.damping = false;
            noise.quality = ParticleSystemNoiseQuality.Medium;

            // Drops die on terrain, roofs and structures.
            var collision = Rain.collision;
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

            RainRenderer = rainObject.GetComponent<ParticleSystemRenderer>();
            RainRenderer.renderMode = ParticleSystemRenderMode.Stretch;
            RainRenderer.lengthScale = 1f;
            RainRenderer.velocityScale = DropVelocityScale;
            RainRenderer.cameraVelocityScale = 0f;
            RainRenderer.sharedMaterial = rainMaterial;
            RainRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            RainRenderer.receiveShadows = false;

            Splash = BuildSplash(rainObject.transform, splashMaterial);
            var subEmitters = Rain.subEmitters;
            subEmitters.enabled = true;
            subEmitters.AddSubEmitter(Splash, ParticleSystemSubEmitterType.Collision,
                ParticleSystemSubEmitterProperties.InheritNothing);
        }

        private ParticleSystem BuildSplash(Transform parent, Material material)
        {
            var splashObject = new GameObject(TitanWorld.ObjectPrefix + "RainSplash");
            splashObject.transform.SetParent(parent, false);
            splashObject.layer = parent.gameObject.layer;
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
            main.maxParticles = Mathf.RoundToInt(MaxSplashes * _share);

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
    }
}
