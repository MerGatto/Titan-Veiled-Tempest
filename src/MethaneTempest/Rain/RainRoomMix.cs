using UnityEngine;

namespace TitanVT.MethaneTempest.Rain
{
  internal struct RainRoomMix
  {
    internal const float TransitionSeconds = 0.75f;
    private const float ResumeLeadInSeconds = 1f;

    private float _resumeTime;

    internal float LoopGain { get; private set; }
    internal float EmitterGain { get; private set; }

    internal void Update(bool indoors, bool bridgeOutside, bool resumed, bool roomChanged,
      float deltaTime)
    {
      if (!bridgeOutside || roomChanged)
        _resumeTime = 0f;
      else if (resumed)
        _resumeTime = ResumeLeadInSeconds + TransitionSeconds;

      _resumeTime = Mathf.Max(0f, _resumeTime - deltaTime);
      LoopGain = indoors ? 1f : Mathf.Clamp01(_resumeTime / TransitionSeconds);
      float resumeAttenuation = Mathf.Clamp01((_resumeTime - ResumeLeadInSeconds)
        / TransitionSeconds);
      EmitterGain = indoors ? 0f : 1f - resumeAttenuation;
    }
  }
}
