using System;
using System.Collections.Generic;

namespace TitanVT.MethaneTempest.Rain
{
  internal static class IndoorRainLoop
  {
    internal const int TakeCount = 6;
    internal const int TakeSeconds = 8;
    private const int LevelWindowsPerSecond = 16;
    private const float FilterCutoffHz = 4300f;
    private const float TargetRms = 0.055f;
    private const float PeakLimit = 0.9f;

    internal static float[] CreateSamples(IReadOnlyList<float[]> recordings, int sampleRate)
    {
      if (recordings.Count == 0)
        return null;

      int hop = sampleRate * TakeSeconds / 2;
      var fade = new float[hop + 1];
      for (int i = 0; i <= hop; i++)
        fade[i] = (float)Math.Sin(0.5 * Math.PI * i / hop);

      var samples = new float[hop * TakeCount];
      var random = new Random(5273);
      for (int take = 0; take < TakeCount; take++)
      {
        float[] recording = recordings[take % recordings.Count];
        int extra = recording.Length - 2 * hop;
        // Take different excerpts when a recording is reused and leave its ends out when possible.
        int margin = Math.Min(extra / 2, sampleRate / 4);
        int offset = random.Next(margin, extra - margin + 1);
        int head = take * hop;
        int tail = (take + 1) % TakeCount * hop;
        for (int i = 0; i < hop; i++)
        {
          samples[head + i] += recording[offset + i] * fade[i];
          samples[tail + i] += recording[offset + hop + i] * fade[hop - i];
        }
      }

      FilterRoomTone(samples, sampleRate);
      return LevelLoop(samples, sampleRate) ? samples : null;
    }

    private static void FilterRoomTone(float[] samples, int sampleRate)
    {
      float step = 1f - (float)Math.Exp(-2 * Math.PI * FilterCutoffHz / sampleRate);
      float first = 0f, second = 0f;
      // Prime both filter stages with the end of the loop to keep its seam continuous.
      for (int i = -sampleRate / 20; i < samples.Length; i++)
      {
        float input = samples[i < 0 ? i + samples.Length : i];
        first += step * (input - first);
        second += step * (first - second);
        if (i >= 0)
          samples[i] = second;
      }
    }

    private static bool LevelLoop(float[] samples, int sampleRate)
    {
      int count = samples.Length / sampleRate * LevelWindowsPerSecond;
      var power = new double[count];
      double sum = 0;
      for (int window = 0; window < count; window++)
      {
        int start = (int)((long)window * samples.Length / count);
        int end = (int)((long)(window + 1) * samples.Length / count);
        double energy = 0;
        for (int i = start; i < end; i++)
          energy += (double)samples[i] * samples[i];
        power[window] = energy / (end - start);
        sum += power[window];
      }

      double rms = Math.Sqrt(sum / count);
      if (!(rms > 0.0001))
        return false;

      // Measure across each gain point and interpolate between them, including at the seam.
      var gains = new float[count];
      double minRms = rms / 8;
      for (int window = 0; window < count; window++)
      {
        int previous = (window + count - 1) % count;
        double localRms = Math.Sqrt((power[previous] + power[window]) / 2);
        gains[window] = (float)(TargetRms / Math.Max(localRms, minRms));
      }

      float peak = 0f;
      for (int window = 0; window < count; window++)
      {
        int start = (int)((long)window * samples.Length / count);
        int end = (int)((long)(window + 1) * samples.Length / count);
        float gain = gains[window];
        float step = (gains[(window + 1) % count] - gain) / (end - start);
        for (int i = start; i < end; i++)
        {
          float sample = samples[i] * gain;
          samples[i] = sample;
          peak = Math.Max(peak, Math.Abs(sample));
          gain += step;
        }
      }

      if (peak > PeakLimit)
      {
        float gain = PeakLimit / peak;
        for (int i = 0; i < samples.Length; i++)
          samples[i] *= gain;
      }
      return true;
    }
  }
}
