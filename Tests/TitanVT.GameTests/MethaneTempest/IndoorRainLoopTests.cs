using System;
using System.Linq;
using TitanVT.MethaneTempest.Rain;
using Xunit;

namespace TitanVT.GameTests.MethaneTempest
{
  public class IndoorRainLoopTests
  {
    private const int SampleRate = 24000;

    [Fact]
    public void AShortFinalAudioChunkPreservesPreviouslyReadFrames()
    {
      var recording = new[] { 1f, 2f, 3f, 0f, 0f };
      var interleaved = new[] { 10f, 12f, 20f, 22f, 30f, 32f };

      IndoorRainSound.DownmixChunk(interleaved, 2, recording, start: 2, offset: 3);

      Assert.Equal(new[] { 1f, 2f, 3f, 21f, 31f }, recording);
    }

    [Fact]
    public void RecordingsWithLargeSwellsMakeASteadyLoop()
    {
      var recordings = new[] { MakeRainRecording(27, 0), MakeRainRecording(58, 1.5) };
      float[] samples = IndoorRainLoop.CreateSamples(recordings, SampleRate);
      Assert.NotNull(samples);

      int window = SampleRate / 4;
      double quietest = double.PositiveInfinity;
      double loudest = 0;
      for (int start = -window / 2; start < samples.Length - window / 2; start += window / 2)
      {
        double energy = 0;
        for (int i = 0; i < window; i++)
        {
          float sample = samples[(samples.Length + start + i) % samples.Length];
          energy += (double)sample * sample;
        }

        double rms = Math.Sqrt(energy / window);
        quietest = Math.Min(quietest, rms);
        loudest = Math.Max(loudest, rms);
      }

      double variationDb = 20 * Math.Log10(loudest / quietest);
      Assert.InRange(quietest, 0.04, 0.06);
      Assert.InRange(loudest, 0.05, 0.065);
      Assert.InRange(variationDb, 0, 1.5);
    }

    [Fact]
    public void SilentRecordingsDoNotProduceAnIndoorLoop()
    {
      var silent = new float[SampleRate * IndoorRainLoop.TakeSeconds];
      Assert.Null(IndoorRainLoop.CreateSamples(new[] { silent }, SampleRate));
      Assert.Null(IndoorRainLoop.CreateSamples(Array.Empty<float[]>(), 0));
    }

    [Fact]
    public void QuietRecordingsReachTheIndoorMixLevel()
    {
      float[] recording = MakeRainRecording(27, 0).Select(sample => sample * 0.025f).ToArray();
      float[] loop = IndoorRainLoop.CreateSamples(new[] { recording }, SampleRate);
      Assert.NotNull(loop);

      double loopRms = Math.Sqrt(loop.Average(sample => (double)sample * sample));
      Assert.InRange(loopRms, 0.052, 0.057);
    }

    private static float[] MakeRainRecording(int seed, double phase)
    {
      var random = new Random(seed);
      var samples = new float[12 * SampleRate];
      for (int i = 0; i < samples.Length; i++)
      {
        double time = (double)i / SampleRate;
        double swell = 0.55 + 0.45 * Math.Sin(time * 2.4 + phase);
        samples[i] = (float)(swell * (2 * random.NextDouble() - 1));
      }
      return samples;
    }
  }
}
