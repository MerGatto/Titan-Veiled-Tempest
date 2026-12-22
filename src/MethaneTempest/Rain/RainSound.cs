using System.Collections.Generic;
using System.Linq;
using Assets.Scripts;
using Assets.Scripts.GridSystem;
using Assets.Scripts.Inventory;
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
    private const float EnclosedVolume = 0.35f;
    private const float SubmergedVolume = 0.35f;
    // The game's weather sounds cut out below 1 kPa; positional audio reaches full gain at 3 kPa.
    private const float MinSoundPressureKPa = 1f;
    private const float FullSoundPressureKPa = 3f;
    private const float FadeInSeconds = 6f;
    private const float FadeOutSeconds = 3f;
    private const float OutdoorPressureFadeInSeconds = 0.25f;
    private const float CeilingCheckDistance = 25f;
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
      public Vector3 Offset;
    }

    private bool _initialized;
    private bool _available;
    private bool _paused;
    private bool _enclosed;
    private IndoorRainSound _indoorSound;
    private RainRoomMix _roomMix;
    private float _pressureGain;
    private float _targetPressureGain;
    private float _intensity;
    private float _volume;
    private float _nextTick;

    private void Update()
    {
      Camera camera = RainEffect.GetCamera();
      if (camera == null)
      {
        ResetAudio();
        return;
      }

      if (WorldManager.IsGamePaused)
      {
        // The game mutes its mixer and freezes scaled time, but the one-shots can still finish.
        if (!_paused)
          StopEmitters(immediate: true);
        _paused = true;
        return;
      }

      bool resumed = _paused;
      _paused = false;
      Vector3 listener = camera.transform.position;
      float target = RainEffect.IsMethaneTempestActive(listener) ? 1f : 0f;
      float rate = Time.deltaTime / (target > _intensity ? FadeInSeconds : FadeOutSeconds);
      _intensity = Mathf.MoveTowards(_intensity, target, rate);

      bool submerged = Surface?.Submerged(listener) == true;
      bool enclosed = !submerged && IsEnclosed(listener);
      bool roomChanged = enclosed != _enclosed;
      _enclosed = enclosed;
      bool audioTick = resumed || roomChanged || Time.time >= _nextTick;
      if (audioTick)
      {
        _nextTick = Time.time + TickInterval;
        _targetPressureGain = submerged ? 1f
          : PressureGain(GetListenerPressure(listener, enclosed));
        if (_intensity > 0f && !_initialized)
          Initialize();
      }

      bool playIndoor = enclosed && _indoorSound != null && _intensity > 0f;
      bool bridgeOutside = !enclosed && !submerged && _indoorSound != null
        && _available && _intensity > 0f;
      _roomMix.Update(playIndoor, bridgeOutside, resumed, roomChanged, Time.deltaTime);

      float transitionStep = Time.deltaTime / RainRoomMix.TransitionSeconds;
      float pressureStep = !enclosed && !submerged && _targetPressureGain > _pressureGain
        ? Time.deltaTime / OutdoorPressureFadeInSeconds
        : transitionStep;
      _pressureGain = roomChanged ? _targetPressureGain
        : Mathf.MoveTowards(_pressureGain, _targetPressureGain, pressureStep);
      if (_intensity > 0f)
        _indoorSound?.Update(_intensity * EnclosedVolume * _roomMix.LoopGain * _pressureGain);
      else
        _indoorSound?.Stop();

      float environmentVolume = 1f;
      if (submerged)
        environmentVolume = SubmergedVolume;
      else if (enclosed && _indoorSound == null)
        environmentVolume = EnclosedVolume;
      float targetVolume = _intensity * environmentVolume;
      _volume = roomChanged ? targetVolume
        : Mathf.MoveTowards(_volume, targetVolume, transitionStep);

      if (!audioTick)
        return;

      float shellVolume = _volume * _roomMix.EmitterGain * _pressureGain;
      if (_activeSounds.Count > 0)
        UpdateActiveSounds(shellVolume, listener, roomChanged && !enclosed);

      // Keep positional playback running silently indoors so it is ready at the doorway.
      if (_available && _intensity > 0f)
        SpawnEmitters(listener, shellVolume);
    }

    private static bool IsEnclosed(Vector3 listener) =>
      TitanWorld.IsSheltered(listener) || (EnvironmentalAudioHandler.Enclosed
        && Physics.Raycast(listener, Vector3.up, CeilingCheckDistance,
          GameAudioSource.OcclusionLayerMask, QueryTriggerInteraction.Ignore));

    private static float GetListenerPressure(Vector3 listener, bool enclosed)
    {
      var playerAtmosphere = InventoryManager.Parent?.WorldAtmosphere;
      var controller = GridController.World?.AtmosphericsController;
      var atmosphere = (enclosed ? playerAtmosphere : null)
        ?? controller?.SampleGlobalAtmosphere(new WorldGrid(listener)) ?? playerAtmosphere;
      return atmosphere?.PressureGasses.ToFloat() ?? 0f;
    }

    internal static float PressureGain(float pressureKPa) =>
      Mathf.InverseLerp(MinSoundPressureKPa, FullSoundPressureKPa, pressureKPa);

    private void UpdateActiveSounds(float volume, Vector3 listener, bool reanchor)
    {
      for (int i = _activeSounds.Count - 1; i >= 0; i--)
      {
        ActiveSound sound = _activeSounds[i];
        if (!IsStillOurs(sound))
        {
          _activeSounds.RemoveAt(i);
          continue;
        }
        GameAudioSource audio = sound.Source.GameAudioSource;
        if (reanchor)
        {
          // Muted emitters can be left behind as the listener moves through the room.
          sound.Source.Position = listener + sound.Offset;
          audio.ManageOcclusion(onPlayOrResume: true);
          audio.CalculateAndSetAtmosphericVolume(onPlay: true);
        }
        audio.SetVolumeMultiplier(sound.Hash, volume);
      }
    }

    private void SpawnEmitters(Vector3 listener, float volume)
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
          Vector3 offset = direction * radius;
          PooledAudioSource source = audioManager.PlayAudioClipsData(_hashes[shell],
            listener + offset, volume, 1f);
          if (source == null)
            break;

          _activeSounds.Add(new ActiveSound
          {
            Source = source,
            Hash = _hashes[shell],
            Offset = offset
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

    private void OnDisable() => ResetAudio();

    private void OnDestroy() => _indoorSound?.Destroy();

    private void ResetAudio()
    {
      _intensity = 0f;
      _volume = 0f;
      _roomMix = default;
      _paused = false;
      _enclosed = false;
      _pressureGain = 0f;
      _targetPressureGain = 0f;
      _indoorSound?.Stop();
      StopEmitters();
    }

    private void StopEmitters(bool immediate = false)
    {
      foreach (ActiveSound sound in _activeSounds)
      {
        if (sound.Source != null)
          // no-op if the source now plays a different sound
          sound.Source.GameAudioSource?.Stop(sound.Hash, immediate);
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
      float indoorSourceVolume = ChannelData.Default.Volume;
      var indoorClips = new List<AudioClip>();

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

        int channelHash = Animator.StringToHash(clipsData.ChannelName);
        ChannelData channel = audioManager.GetChannelData(channelHash);
        if (channel != null)
          indoorSourceVolume = channel.Volume;
        // Prefer the distant shells for the room ambience, with the closer shells as fallbacks.
        if (clipsData.Clips != null)
          indoorClips.InsertRange(0, clipsData.Clips);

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

      int mixerHash = Animator.StringToHash("LocalPlayer");
      if (audioManager.MixerGroups.TryGetValue(mixerHash, out var mixer) && mixer != null)
        _indoorSound = IndoorRainSound.Create(transform, mixer, indoorSourceVolume, indoorClips);
      if (_indoorSound == null)
        ModLog.Warning("RainSound: indoor rain mix unavailable, using positional rain indoors.");

      _available = found > 0;
      if (!_available && _indoorSound == null)
        ModLog.Error("RainSound: no RainShell sounds found, rain audio disabled.");
    }
  }
}
