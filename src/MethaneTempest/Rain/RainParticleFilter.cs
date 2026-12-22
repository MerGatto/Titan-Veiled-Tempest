using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.ParticleSystemJobs;

namespace TitanVT.MethaneTempest.Rain
{
  /// Apply the large-grid shelter snapshot in Unity's own particle buffers, after motion
  /// and before rendering. No GetParticles/SetParticles round trip for shelter.
  internal sealed class RainParticleFilter : MonoBehaviour
  {
    internal sealed class Snapshot
    {
      private NativeArray<RainShelter.Cell> _cells;
      private RainShelter.Window _area;
      private JobHandle _readers;
      private bool _active;

      internal void Pause() => _active = false;

      internal void Publish(RainShelter shelter)
      {
        _readers.Complete();
        _area = shelter.Area;
        _active = !float.IsNegativeInfinity(_area.Highest);
        if (!_active) return;
        if (!_cells.IsCreated)
          _cells = new NativeArray<RainShelter.Cell>(shelter.Cells.Length, Allocator.Persistent);
        _cells.CopyFrom(shelter.Cells);
      }

      internal void Schedule(ParticleSystem system, float clearance)
      {
        if (!_active) return;
        var job = new FilterJob { Cells = _cells, Area = _area, Clearance = clearance };
        _readers = JobHandle.CombineDependencies(_readers, job.Schedule(system));
      }

      internal void Dispose()
      {
        _active = false;
        _readers.Complete();
        if (_cells.IsCreated) _cells.Dispose();
      }
    }

    private struct FilterJob : IJobParticleSystem
    {
      [ReadOnly] public NativeArray<RainShelter.Cell> Cells;
      public RainShelter.Window Area;
      public float Clearance;

      public unsafe void Execute(ParticleSystemJobData data)
      {
        // Validate access once per stream. Unity supplies data.count elements per stream
        // and keeps them alive through Execute. Window.Index returns a grid slot or -1.
        var positions = data.positions;
        var xs = (float*)positions.x.GetUnsafeReadOnlyPtr();
        var ys = (float*)positions.y.GetUnsafeReadOnlyPtr();
        var zs = (float*)positions.z.GetUnsafeReadOnlyPtr();
        var cells = (RainShelter.Cell*)Cells.GetUnsafeReadOnlyPtr();
        var ages = (float*)data.aliveTimePercent.GetUnsafePtr();
        var colors = (Color32*)data.startColors.GetUnsafePtr();
        for (int i = 0; i < data.count; i++)
        {
          float y = ys[i];
          if (y + Clearance >= Area.Highest) continue;
          int index = Area.Index(xs[i], zs[i]);
          if (index < 0 || !cells[index].Blocks(y, Clearance)) continue;
          // Hide it now and expire it before the next simulation step.
          colors[i] = default;
          ages[i] = 100f;
        }
      }
    }

    private Snapshot _snapshot;
    private ParticleSystem _system;
    private float _clearance;

    internal static void Attach(ParticleSystem system, Snapshot snapshot, float clearance)
    {
      var filter = system.gameObject.AddComponent<RainParticleFilter>();
      filter._system = system;
      filter._snapshot = snapshot;
      filter._clearance = clearance;
    }

    private void OnParticleUpdateJobScheduled() => _snapshot.Schedule(_system, _clearance);
  }
}
