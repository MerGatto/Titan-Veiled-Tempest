using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Assets.Scripts;
using UnityEngine;

namespace TitanVT.MethaneTempest.Rain
{
  /// One roof height per 2 m wall footprint and one room bit per 2 m cube. All drop sizes
  /// and their splashes use the same snapshot. Only the main thread queries the game.
  internal sealed class RainShelter
  {
    // The shader fades out at 21 m. Include a margin for the camera's fractional cell,
    // streaks and splash particles. A 32-cell ring accommodates the 25-cell window.
    private const int Radius = 12;
    private const int Size = 32;
    internal const int RayBudget = 48;
    private static readonly Vector2Int[] Columns = NearestFirst();
    private readonly Func<Vector3, float> _sample;
    private readonly Column[] _columns = new Column[Size * Size];
    internal readonly Cell[] Cells = new Cell[Size * Size];
    private RoomController _rooms;

    private struct Column
    {
      public int X, Z;
      public float Expires, RoomsExpire;
    }

    internal struct Cell
    {
      public float Height;
      public int Bottom;
      public uint Rooms;

      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      public bool Blocks(float y, float clearance)
      {
        if (y + clearance < Height) return true;
        if (Rooms == 0) return false;
        int layer = Grid(y) - Bottom;
        return (uint)layer < 32 && (Rooms & (1u << layer)) != 0;
      }
    }

    internal struct Window
    {
      public int X, Z;
      public float Highest;

      [MethodImpl(MethodImplOptions.AggressiveInlining)]
      public int Index(float x, float z)
      {
        int i = Grid(x), j = Grid(z);
        return (uint)(i - X + Radius) <= 2 * Radius && (uint)(j - Z + Radius) <= 2 * Radius
          ? Slot(i, j) : -1;
      }
    }

    internal Window Area { get; private set; }

    internal RainShelter(Func<Vector3, float> sample) => _sample = sample;

    // Stationeers' large grid has odd-metre centres, also west and south of the origin.
    // Keep this hot path in single precision. A cast truncates towards zero, so correct
    // the negative half of the grid to round down as well.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Grid(float metres)
    {
      float scaled = metres * 0.5f;
      int cell = (int)scaled;
      return scaled < cell ? cell - 1 : cell;
    }

    private static int Slot(int x, int z) => (x & (Size - 1)) * Size + (z & (Size - 1));

    private static Vector2Int[] NearestFirst()
    {
      var offsets = new List<Vector2Int>();
      for (int z = -Radius; z <= Radius; z++)
        for (int x = -Radius; x <= Radius; x++)
          offsets.Add(new Vector2Int(x, z));
      offsets.Sort((a, b) => a.sqrMagnitude.CompareTo(b.sqrMagnitude));
      return offsets.ToArray();
    }

    internal void BeginFrame(Vector3 camera, RoomController rooms, float now)
    {
      if (!ReferenceEquals(_rooms, rooms))
      {
        _rooms = rooms;
        Array.Clear(_columns, 0, _columns.Length);
      }
      bool hasRooms = rooms?.RoomLookup?.IsEmpty == false;
      var area = new Window
      {
        X = Grid(camera.x), Z = Grid(camera.z), Highest = float.NegativeInfinity
      };
      int remaining = RayBudget, newRoomColumns = RayBudget;
      foreach (var offset in Columns)
      {
        int x = area.X + offset.x, z = area.Z + offset.y;
        int index = Slot(x, z);
        ref Column column = ref _columns[index];
        ref Cell cell = ref Cells[index];
        bool known = column.Expires > 0 && column.X == x && column.Z == z;
        var centre = new Vector3(x * 2 + 1, camera.y, z * 2 + 1);
        // Spread refreshes over multiple frames without consuming the game's random sequence.
        float stagger = ((index * 157) & 255) / 256f;
        if ((!known || column.Expires <= now) && remaining > 0)
        {
          remaining--;
          if (!known)
          {
            column.RoomsExpire = 0;
            cell.Rooms = 0;
          }
          column.X = x;
          column.Z = z;
          cell.Height = _sample(centre);
          column.Expires = now + 1f + stagger;
        }
        else if (!known)
        {
          // A rapid move can bring in more cells than the budget allows. Keep them dry
          // until sampled. Never use a height from the other side of the ring.
          cell.Height = area.Highest = float.PositiveInfinity;
          column.Expires = 0;
          continue;
        }

        if (!hasRooms)
        {
          cell.Rooms = 0;
          column.RoomsExpire = 0;
        }
        else if (column.RoomsExpire <= now && (column.RoomsExpire > 0 || newRoomColumns > 0))
        {
          // Building the first room can activate the entire grid at once. Spread that
          // initial work, then let the staggered timers refresh even at low frame rates.
          if (column.RoomsExpire == 0) newRoomColumns--;
          // The emitter is 18 m up. Include the longest drop's travel below eye level.
          cell.Bottom = Grid(camera.y) - 7;
          cell.Rooms = 0;
          for (int layer = 0; layer < 18; layer++)
          {
            centre.y = (cell.Bottom + layer) * 2 + 1;
            if (centre.y + 1 > cell.Height && rooms.GetRoom(centre) != null)
              cell.Rooms |= 1u << layer;
          }
          column.RoomsExpire = now + 0.25f * (1f + stagger);
        }
        if (cell.Rooms != 0) area.Highest = float.PositiveInfinity;
        else if (cell.Height > area.Highest) area.Highest = cell.Height;
      }
      Area = area;
    }
  }
}
