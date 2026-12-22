using System.Collections.Generic;
using TitanVT.Shared;
using UnityEngine;
using UnityEngine.Audio;

namespace TitanVT.MethaneTempest.Rain
{
  /// Plays a continuous, filtered rain bed independently of positional emitters and occlusion.
  internal sealed class IndoorRainSound
  {
    private readonly AudioSource _source;
    private readonly AudioClip _clip;
    private readonly float _sourceVolume;
    private bool _playing;

    private IndoorRainSound(Transform parent, AudioMixerGroup mixer, AudioClip clip,
      float sourceVolume)
    {
      _sourceVolume = sourceVolume;
      _clip = clip;

      var emitter = new GameObject(nameof(IndoorRainSound));
      emitter.transform.SetParent(parent, false);
      _source = emitter.AddComponent<AudioSource>();
      _source.playOnAwake = false;
      _source.clip = _clip;
      _source.loop = true;
      _source.spatialBlend = 0f;
      _source.bypassReverbZones = true;
      _source.outputAudioMixerGroup = mixer;
    }

    internal static IndoorRainSound Create(Transform parent, AudioMixerGroup mixer,
      float sourceVolume, IEnumerable<AudioClip> clips)
    {
      var recordings = new List<float[]>(IndoorRainLoop.TakeCount);
      int sampleRate = 0;
      foreach (AudioClip source in clips)
      {
        if (source == null || source.loadType != AudioClipLoadType.DecompressOnLoad
          || source.channels <= 0 || source.frequency <= 0
          || source.samples < source.frequency * IndoorRainLoop.TakeSeconds
          || (sampleRate != 0 && source.frequency != sampleRate))
          continue;

        if (source.loadState == AudioDataLoadState.Unloaded)
          source.LoadAudioData();
        if (source.loadState != AudioDataLoadState.Loaded)
          continue;

        float[] recording = ReadMono(source);
        if (recording == null)
          continue;

        sampleRate = source.frequency;
        recordings.Add(recording);
        if (recordings.Count == IndoorRainLoop.TakeCount)
          break;
      }

      float[] samples = IndoorRainLoop.CreateSamples(recordings, sampleRate);
      if (samples == null)
        return null;

      AudioClip loop = AudioClip.Create(nameof(IndoorRainSound), samples.Length, 1,
        sampleRate, false);
      if (!loop.SetData(samples, 0))
      {
        Object.Destroy(loop);
        return null;
      }

      ModLog.Info($"RainSound: using a steady loop from {recordings.Count} stock RainShell clips.");
      return new IndoorRainSound(parent, mixer, loop, sourceVolume);
    }

    private static float[] ReadMono(AudioClip source)
    {
      int channels = source.channels;
      var interleaved = new float[source.samples * channels];
      if (!source.GetData(interleaved, 0))
        return null;
      if (channels == 1)
        return interleaved;

      var samples = new float[source.samples];
      int index = 0;
      for (int i = 0; i < samples.Length; i++)
      {
        float sum = 0f;
        for (int channel = 0; channel < channels; channel++)
          sum += interleaved[index++];
        samples[i] = sum / channels;
      }
      return samples;
    }

    internal void Update(float volume)
    {
      _source.volume = volume * _sourceVolume;
      if (_playing)
        return;
      _source.Play();
      _playing = true;
    }

    internal void Stop()
    {
      if (!_playing)
        return;
      if (_source != null)
        _source.Stop();
      _playing = false;
    }

    internal void Destroy()
    {
      if (_source != null)
        Object.Destroy(_source.gameObject);
      Object.Destroy(_clip);
    }
  }
}
