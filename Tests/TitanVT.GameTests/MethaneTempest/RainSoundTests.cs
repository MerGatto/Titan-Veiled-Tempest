using TitanVT.MethaneTempest.Rain;
using Xunit;

namespace TitanVT.GameTests.MethaneTempest
{
  public class RainSoundTests
  {
    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1f, 0f)]
    [InlineData(2f, 0.5f)]
    [InlineData(3f, 1f)]
    [InlineData(101.3f, 1f)]
    public void RainFadesAsTheListenersAtmosphereApproachesVacuum(float pressure, float gain)
    {
      Assert.Equal(gain, RainSound.PressureGain(pressure));
    }

    [Fact]
    public void RoomTransitionsSwitchBothGainsImmediately()
    {
      var mix = new RainRoomMix();
      mix.Update(indoors: true, bridgeOutside: false, resumed: false, roomChanged: true, 0f);
      Assert.Equal(1f, mix.LoopGain);
      Assert.Equal(0f, mix.EmitterGain);

      mix.Update(indoors: false, bridgeOutside: true, resumed: false, roomChanged: true, 0f);
      Assert.Equal(0f, mix.LoopGain);
      Assert.Equal(1f, mix.EmitterGain);

      mix.Update(indoors: true, bridgeOutside: false, resumed: false, roomChanged: true, 0f);
      Assert.Equal(1f, mix.LoopGain);
      Assert.Equal(0f, mix.EmitterGain);
    }

    [Fact]
    public void ResumingOutdoorsBridgesTheRestartWithTheLoop()
    {
      var mix = new RainRoomMix();
      mix.Update(indoors: false, bridgeOutside: true, resumed: false, roomChanged: false, 0.75f);
      Assert.Equal(0f, mix.LoopGain);
      Assert.Equal(1f, mix.EmitterGain);

      mix.Update(indoors: false, bridgeOutside: true, resumed: true, roomChanged: false, 0.25f);
      Assert.Equal(1f, mix.LoopGain);
      Assert.InRange(mix.EmitterGain, 0.3f, 0.4f);

      mix.Update(indoors: false, bridgeOutside: true, resumed: false, roomChanged: false, 1.5f);
      Assert.Equal(0f, mix.LoopGain);
      Assert.Equal(1f, mix.EmitterGain);
    }

    [Fact]
    public void LeavingARoomAfterResumingDoesNotRestartTheBridge()
    {
      var mix = new RainRoomMix();
      mix.Update(indoors: false, bridgeOutside: true, resumed: true, roomChanged: false, 0.25f);
      mix.Update(indoors: true, bridgeOutside: false, resumed: false, roomChanged: true, 0f);
      mix.Update(indoors: false, bridgeOutside: true, resumed: false, roomChanged: true, 0f);

      Assert.Equal(0f, mix.LoopGain);
      Assert.Equal(1f, mix.EmitterGain);
    }
  }
}
