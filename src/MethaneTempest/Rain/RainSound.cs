using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Sound;
using Assets.Scripts.Util;
using Sound;
using TitanVT.Shared;
using UnityEngine;

namespace TitanVT.MethaneTempest.Rain
{
    /// <summary>
    /// Rain audio for TitanMethaneTempest. The game's shell-based rain audio
    /// (EnvironmentalAudioHandler.SpawnEmittersInShells) is now an empty, uncalled method, so we
    /// drive the RainShell1-4 sounds ourselves: one-shot emitters scattered on rings ("shells")
    /// around the listener, each re-triggered when its cooldown runs out.
    /// </summary>
    public class RainSound : MonoBehaviour
    {
        internal IRainSurface Surface;

        // --- Tunables -------------------------------------------------------
        // shell n sits (n+1) * 2 m from the listener, like the old grid
        private const float ShellSpacing = 2f;
        private const int DefaultMaxCount = 3;          // used when the game's ShellData is missing
        // seconds, used when neither ShellData nor clip length is known
        private const float DefaultCoolDown = 4f;
        // under a roof / in a room; the game also occludes the sources
        private const float EnclosedVolume = 0.35f;
        private const float FadeInSeconds = 6f;
        private const float FadeOutSeconds = 3f;
        // volume blend when entering/leaving enclosure
        private const float RoomTransitionSeconds = 0.75f;
        private const float TickInterval = 0.1f;

        private static readonly string[] ShellSoundNames = { "RainShell1", "RainShell2",
            "RainShell3", "RainShell4" };

        private readonly int[] _hashes = new int[ShellSoundNames.Length];
        private readonly int[] _maxCount = new int[ShellSoundNames.Length];
        private readonly float[] _coolDown = new float[ShellSoundNames.Length];
        private readonly List<float>[] _slotExpiry = new List<float>[ShellSoundNames.Length];

        // Every sound we started, tracked until it finishes so its volume follows fades and room
        // changes.
        private readonly List<ActiveSound> _activeSounds = new List<ActiveSound>();

        private struct ActiveSound
        {
            public PooledAudioSource Source;
            public int Hash;
        }

        private bool _initialized;
        private bool _available;
        private float _intensity;
        private float _volume;
        private float _nextTick;

        private void Update()
        {
            Camera camera = RainEffect.GetCamera();
            if (camera == null)
            {
                // Left the world: silence everything we started.
                _intensity = 0f;
                _volume = 0f;
                StopAll();
                return;
            }

            float target = RainEffect.IsMethaneTempestActive(camera.transform.position) ? 1f : 0f;
            float rate = Time.deltaTime / (target > _intensity ? FadeInSeconds : FadeOutSeconds);
            _intensity = Mathf.MoveTowards(_intensity, target, rate);

            Vector3 listener = camera.transform.position;
            bool enclosed = EnvironmentalAudioHandler.Enclosed || TitanWorld.IsSheltered(listener)
                || Surface?.Submerged(listener) == true;
            float targetVolume = _intensity * (enclosed ? EnclosedVolume : 1f);
            _volume = Mathf.MoveTowards(_volume, targetVolume,
                Time.deltaTime / RoomTransitionSeconds);

            if (Time.time < _nextTick)
                return;
            _nextTick = Time.time + TickInterval;

            if (_activeSounds.Count > 0)
                UpdateActiveSounds();

            if (_intensity <= 0f)
                return;
            if (!_initialized)
                Initialize();
            if (_available)
                SpawnEmitters(camera.transform.position);
        }

        private void UpdateActiveSounds()
        {
            for (int i = _activeSounds.Count - 1; i >= 0; i--)
            {
                ActiveSound sound = _activeSounds[i];
                if (!IsStillOurs(sound))
                {
                    _activeSounds.RemoveAt(i);
                    continue;
                }
                // Guarded by name hash inside the game: never touches a recycled source playing
                // something else.
                sound.Source.GameAudioSource.SetVolumeMultiplier(sound.Hash, _volume);
            }
        }

        private void SpawnEmitters(Vector3 listener)
        {
            AudioManager audioManager = Singleton<AudioManager>.Instance;
            if (audioManager == null)
                return;

            float now = Time.time;
            for (int shell = 0; shell < _hashes.Length; shell++)
            {
                List<float> slots = _slotExpiry[shell];
                for (int i = slots.Count - 1; i >= 0; i--)
                {
                    if (slots[i] <= now)
                        slots.RemoveAt(i);
                }

                float radius = (shell + 1) * ShellSpacing;
                while (slots.Count < _maxCount[shell])
                {
                    // Random point on the shell, biased to the upper hemisphere: rain comes from
                    // above and around.
                    Vector3 direction = Random.onUnitSphere;
                    direction.y = Mathf.Abs(direction.y);
                    PooledAudioSource source = audioManager.PlayAudioClipsData(_hashes[shell],
                        listener + direction * radius, _volume, 1f);
                    if (source != null)
                        _activeSounds.Add(new ActiveSound
                        {
                            Source = source,
                            Hash = _hashes[shell]
                        });
                    slots.Add(now + _coolDown[shell] * Random.Range(0.85f, 1.2f));
                }
            }
        }

        private static bool IsStillOurs(ActiveSound sound)
        {
            // Pooled sources are recycled once a clip ends; only keep ones still playing our rain
            // sound.
            return sound.Source != null
                && sound.Source.IsPlaying
                && sound.Source.GameAudioSource.CurrentClips?.NameHash == sound.Hash;
        }

        private void StopAll()
        {
            foreach (ActiveSound sound in _activeSounds)
            {
                if (sound.Source != null)
                    // no-op if the source now plays a different sound
                    sound.Source.Stop(sound.Hash);
            }
            _activeSounds.Clear();
            foreach (List<float> slots in _slotExpiry)
                slots?.Clear();
        }

        private void Initialize()
        {
            AudioManager audioManager = Singleton<AudioManager>.Instance;
            if (audioManager == null)
                return; // try again next tick

            _initialized = true;
            EnvironmentalAudioHandler.ShellData[] shellDatas =
                EnvironmentalAudioHandler.Instance?.ShellDatas;

            int found = 0;
            for (int shell = 0; shell < ShellSoundNames.Length; shell++)
            {
                _hashes[shell] = Animator.StringToHash(ShellSoundNames[shell]);
                _slotExpiry[shell] = new List<float>();

                GameAudioClipsData clipsData = audioManager.GetClipData(_hashes[shell]);
                if (clipsData == null)
                {
                    _maxCount[shell] = 0;
                    ModLog.Warning($"RainSound: sound '{ShellSoundNames[shell]}' not found.");
                    continue;
                }
                if (clipsData.IsLooping)
                {
                    // We re-trigger emitters on a cooldown; a looping clip would never end and
                    // would pile up.
                    _maxCount[shell] = 0;
                    ModLog.Warning(
                        $"RainSound: sound '{ShellSoundNames[shell]}' is looping, skipped.");
                    continue;
                }
                found++;

                // Prefer the game's own shell tuning; fall back to the clip length, then to
                // defaults.
                EnvironmentalAudioHandler.ShellData shellData =
                    shellDatas != null && shell < shellDatas.Length ? shellDatas[shell] : null;
                float clipLength = clipsData.Clips != null && clipsData.Clips.Count > 0
                    ? clipsData.Clips.Where(c => c != null).Select(c => c.length)
                        .DefaultIfEmpty(0f).Max()
                    : 0f;

                _maxCount[shell] = shellData != null && shellData.MaxCount > 0
                    ? shellData.MaxCount
                    : DefaultMaxCount;
                _coolDown[shell] = shellData != null
                    && shellData.CoolDownTime > 0f ? shellData.CoolDownTime
                    : clipLength > 0f ? clipLength * 0.9f
                    : DefaultCoolDown;

                ModLog.Info(
                    $"RainSound: {ShellSoundNames[shell]} clips={clipsData.Clips?.Count ?? 0} " +
                    $"length={clipLength:0.0}s maxCount={_maxCount[shell]} " +
                    $"coolDown={_coolDown[shell]:0.0}s " +
                    $"(shellData={(shellData != null ? "game" : "default")})");
            }

            _available = found > 0;
            if (!_available)
                ModLog.Error("RainSound: no RainShell sounds found, rain audio disabled.");
        }
    }
}
