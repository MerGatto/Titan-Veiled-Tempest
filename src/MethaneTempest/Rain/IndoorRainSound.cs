using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using TitanVT.Shared;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace TitanVT.MethaneTempest.Rain
{
  /// Plays a continuous, filtered rain bed independently of positional emitters and occlusion.
  internal sealed class IndoorRainSound
  {
    private const int ChunkFrames = 32768;

    private readonly float _sourceVolume;
    private AudioSource _source;
    private AudioClip _clip;
    private bool _playing;

    internal bool IsReady => _source != null;

    internal IndoorRainSound(float sourceVolume)
    {
      _sourceVolume = sourceVolume;
    }

    internal IEnumerator Load(Transform parent, AudioMixerGroup mixer, List<AudioClip> clips)
    {
      yield return null;
      var recordings = new List<float[]>(IndoorRainLoop.TakeCount);
      float[] readBuffer = null;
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

        int recordingRate = source.frequency;
        int channels = source.channels;
        int frames = Math.Min(ChunkFrames, source.samples);
        if (readBuffer == null || readBuffer.Length != frames * channels)
          readBuffer = new float[frames * channels];

        var recording = new float[source.samples];
        bool read = true;
        for (int offset = 0; offset < recording.Length; offset += frames)
        {
          // Reuse the full buffer for the tail without asking Unity to read past the clip.
          int start = Math.Min(offset, recording.Length - frames);
          if (source == null || !source.GetData(readBuffer, start))
          {
            read = false;
            break;
          }
          DownmixChunk(readBuffer, channels, recording, start, offset);
          yield return null;
        }
        if (!read)
          continue;

        sampleRate = recordingRate;
        recordings.Add(recording);
        if (recordings.Count == IndoorRainLoop.TakeCount)
          break;
      }

      readBuffer = null;
      if (recordings.Count == 0)
      {
        ModLog.Warning("RainSound: no readable RainShell clips for the indoor loop.");
        yield break;
      }

      int recordingCount = recordings.Count;
      Task<float[]> build = Task.Run(() => IndoorRainLoop.CreateSamples(recordings, sampleRate));
      while (!build.IsCompleted)
        yield return null;
      recordings.Clear();
      if (build.IsFaulted)
      {
        ModLog.Warning($"RainSound: could not build the indoor loop: {build.Exception}");
        yield break;
      }
      float[] samples = build.Result;
      if (samples == null)
      {
        ModLog.Warning("RainSound: the RainShell clips did not produce an indoor loop.");
        yield break;
      }

      _clip = AudioClip.Create(nameof(IndoorRainSound), samples.Length, 1,
        sampleRate, false);
      var uploadBuffer = new float[Math.Min(ChunkFrames, samples.Length)];
      for (int offset = 0; offset < samples.Length; offset += uploadBuffer.Length)
      {
        int start = Math.Min(offset, samples.Length - uploadBuffer.Length);
        Array.Copy(samples, start, uploadBuffer, 0, uploadBuffer.Length);
        if (!_clip.SetData(uploadBuffer, start))
        {
          ModLog.Warning("RainSound: could not upload the indoor loop.");
          Destroy();
          yield break;
        }
        yield return null;
      }

      var emitter = new GameObject(nameof(IndoorRainSound));
      emitter.transform.SetParent(parent, false);
      _source = emitter.AddComponent<AudioSource>();
      _source.playOnAwake = false;
      _source.clip = _clip;
      _source.loop = true;
      _source.spatialBlend = 0f;
      _source.bypassReverbZones = true;
      _source.outputAudioMixerGroup = mixer;
      ModLog.Info($"RainSound: using a steady loop from {recordingCount} stock RainShell clips.");
    }

    internal static void DownmixChunk(float[] interleaved, int channels, float[] recording,
      int start, int offset)
    {
      int index = (offset - start) * channels;
      int end = start + interleaved.Length / channels;
      for (int i = offset; i < end; i++)
      {
        float sum = 0f;
        for (int channel = 0; channel < channels; channel++)
          sum += interleaved[index++];
        recording[i] = sum / channels;
      }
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
      if (_clip != null)
        Object.Destroy(_clip);
      _clip = null;
    }
  }
}
