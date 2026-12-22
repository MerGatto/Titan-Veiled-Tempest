using System;
using System.Collections.Generic;
using Assets.Scripts;
using UnityEngine;

namespace TitanVT.MethaneTempest.Rain
{
  /// Shelter belongs to the particle's world position. Moving the camera through a doorway
  /// changes how the rain is drawn, but never whether a drop under the roof survives.
  internal sealed class RainShelter
  {
    // Rain.shader fades to zero at 21 m. Allow for the fractional camera cell and streaks.
    private const int Radius = 23;
    private const int Size = 64; // Power of two spanning the entire diameter.
    internal const int RayBudget = 96;
    private static readonly Vector2Int[] Columns = NearestFirst();
    private readonly Func<Vector3, float> _sample;
    private readonly Column[] _columns = new Column[Size * Size];

    private struct Column
    {
      public int X, Z;
      public float Height, Expires;
    }

    // The game's 2 m room cells, cached for half a second as rooms open and close.
    private const int SizeXZ = 32, SizeY = 16;
    private readonly long[] _keys = new long[SizeXZ * SizeY * SizeXZ];
    private readonly float[] _expires = new float[SizeXZ * SizeY * SizeXZ];
    private readonly bool[] _inRoom = new bool[SizeXZ * SizeY * SizeXZ];
    private RoomController _rooms;
    private float _now;
    private int _x, _z;
    private bool _hasRooms;
    private float _highest;

    internal RainShelter(Func<Vector3, float> sample) => _sample = sample;

    private static Vector2Int[] NearestFirst()
    {
      var offsets = new List<Vector2Int>();
      for (int z = -Radius; z <= Radius; z++)
        for (int x = -Radius; x <= Radius; x++)
          if (x * x + z * z <= Radius * Radius)
            offsets.Add(new Vector2Int(x, z));
      offsets.Sort((a, b) => a.sqrMagnitude.CompareTo(b.sqrMagnitude));
      return offsets.ToArray();
    }

    private static int Index(int x, int z) => (x & (Size - 1)) * Size + (z & (Size - 1));

    /// Share a bounded set of downward rays across all drop sizes and splashes. Warm the
    /// nearest columns first, including during fade-in before drops reach eye level.
    internal void BeginFrame(Vector3 camera, RoomController rooms, float now)
    {
      if (!ReferenceEquals(_rooms, rooms))
      {
        _rooms = rooms;
        Array.Clear(_expires, 0, _expires.Length);
        Array.Clear(_columns, 0, _columns.Length);
      }
      _hasRooms = rooms?.RoomLookup?.IsEmpty == false;
      _now = now;
      _x = Mathf.FloorToInt(camera.x);
      _z = Mathf.FloorToInt(camera.z);
      _highest = float.NegativeInfinity;
      int remaining = RayBudget;
      foreach (var offset in Columns)
      {
        int x = _x + offset.x, z = _z + offset.y;
        int index = Index(x, z);
        ref Column column = ref _columns[index];
        bool known = column.Expires > 0 && column.X == x && column.Z == z;
        if ((!known || column.Expires <= now) && remaining > 0)
        {
          remaining--;
          column.X = x;
          column.Z = z;
          column.Height = _sample(new Vector3(x + 0.5f, camera.y, z + 0.5f));
          // Stagger refreshes without consuming the game's random sequence.
          column.Expires = now + 1f + ((index * 157) & 255) / 256f;
        }
        else if (!known)
        {
          // Keep the particle checks active until the last column has been sampled.
          _highest = float.PositiveInfinity;
          continue;
        }
        if (column.Height > _highest) _highest = column.Height;
      }
    }

    internal bool MayBlock(float lowest) => _hasRooms || lowest < _highest;

    internal bool Blocks(Vector3 position, float clearance = 0f)
    {
      // On flat terrain most drops are still above every hit. Skip column lookups for them.
      if (position.y + clearance >= _highest) return _hasRooms && InRoom(position);
      int x = Mathf.FloorToInt(position.x), z = Mathf.FloorToInt(position.z);
      int dx = x - _x, dz = z - _z;
      if (dx * dx + dz * dz <= Radius * Radius)
      {
        ref Column column = ref _columns[Index(x, z)];
        // Never show drops under an unprobed roof or reuse a different column after a move.
        if (column.Expires <= 0 || column.X != x || column.Z != z
          || position.y + clearance < column.Height)
          return true;
      }
      return _hasRooms && InRoom(position);
    }

    private bool InRoom(Vector3 position)
    {
      int x = Mathf.RoundToInt((position.x - 1f) * 0.5f);
      int y = Mathf.RoundToInt((position.y - 1f) * 0.5f);
      int z = Mathf.RoundToInt((position.z - 1f) * 0.5f);
      long key = ((long)(x & 0x1FFFFF) << 42) | ((long)(y & 0x1FFFFF) << 21)
        | (long)(z & 0x1FFFFF);
      int index = ((x & (SizeXZ - 1)) * SizeY + (y & (SizeY - 1))) * SizeXZ
        + (z & (SizeXZ - 1));
      if (_keys[index] == key && _expires[index] > _now)
        return _inRoom[index];
      bool inRoom = _rooms.GetRoom(position) != null;
      _keys[index] = key;
      _expires[index] = _now + 0.5f;
      _inRoom[index] = inRoom;
      return inRoom;
    }
  }
}
