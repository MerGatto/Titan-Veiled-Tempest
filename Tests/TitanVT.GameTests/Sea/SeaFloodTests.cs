using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Assets.Scripts.Networking;
using TerrainSystem;
using TitanVT.Sea.Simulation;
using TitanVT.Tests.Shared;
using UnityEngine;
using Xunit;

namespace TitanVT.GameTests.Sea;

public class SeaFloodTests
{
  // One 8 m square. Sea from x = -8 to -4, buried margin from -4 to 0, dry beyond.
  static SeaGrid Beach(float level = 10, float rise = 0)
  {
    var file = new MemoryStream();
    using (var w = new BinaryWriter(file, System.Text.Encoding.ASCII, leaveOpen: true))
    {
      w.Write(System.Text.Encoding.ASCII.GetBytes(SeaFileFormat.Magic));
      w.Write(SeaFileFormat.Version);
      w.Write(2);
      w.Write(-8f);
      w.Write(0f);
      w.Write(8f);
      for (int i = 0; i < 4; i++) w.Write(i < 2 ? level : level + rise);
      w.Write(1);
      w.Write(0);
      for (int i = 0; i < 16; i++) w.Write((ushort)(i % 4 < 2 ? 400 : 1600));
    }
    file.Position = 0;
    return SeaGrid.Read(file);
  }

  static bool Open(Vector3Int p) => p.x < -4 && p.y >= 4;
  static Dictionary<Vector3Int, float> Floors(IEnumerable<Vector3Int> dug) =>
    dug.ToDictionary(p => p, p => (float)p.y);

  static SeaFlood Flood(HashSet<Vector3Int> dug, float level = 10)
  {
    var sea = Beach(level);
    return new SeaFlood(sea, Floors(dug), Open, (_, _) => true,
      dug.Where(p => SeaFlood.NearSea(sea, p)));
  }

  [Fact]
  public void LigeiaChannelCrossesTheBuriedMeshAndReachesDryLand()
  {
    var sea = SeaGrid.Read(File.OpenRead(Repository.World(SeaFileFormat.FileName)));
    // Along z = 1400 in Terrain45, the last open voxel just below Ligeia is x = 1147.
    // Leave the last metre intact, then mine it from the landward side.
    var inlet = new Vector3Int(1147, 98, 1400);
    var end = new Vector3(1300.5f, 98.5f, 1400.5f);
    Assert.Equal(99, sea.WetAt(inlet.x + 0.5f, inlet.z + 0.5f));
    Assert.True(float.IsNaN(sea.At(end.x, end.z)));
    var channel = Enumerable.Range(1149, 152)
      .Select(x => new Vector3Int(x, 98, 1400)).ToHashSet();
    SeaFlood Solve() => new(sea, Floors(channel), p => p == inlet, (_, _) => true,
      channel.Where(p => SeaFlood.NearSea(sea, p)));
    Assert.Equal(0, Solve().Depth(end));
    channel.Add(inlet + Vector3Int.right);
    var flood = Solve();
    Assert.Equal(0.5f, flood.Depth(end));
    Assert.Equal(0.5f, flood.CellFill(new Vector3(1301, 99, 1401)));
    Assert.True(flood.Above(new Vector3(1301, 101, 1401)));
    Assert.Equal(153, flood.Shore.Count);
    Assert.All(flood.Shore.Values, level => Assert.Equal(99, level));
  }

  static HashSet<Vector3Int> Channel(int y) =>
    Enumerable.Range(-4, 17).Select(x => new Vector3Int(x, y, 3)).ToHashSet();

  [Fact]
  public void ExcavatingTheBeachExtendsTheWaterlineAndTheAtmosphere()
  {
    var flood = Flood(Channel(9));
    foreach (int x in new[] { -4, -1, 0, 12 })
    {
      var p = new Vector3(x + 0.1f, 9.5f, 3.5f);
      Assert.Equal(0.5f, flood.Depth(p));
      Assert.True(flood.Surface(p, out float level));
      Assert.Equal(10, level);
      Assert.Equal(0, flood.Depth(p + Vector3.up));
      Assert.Equal(0, flood.Depth(p - Vector3.forward));
    }
    Assert.Equal(0.5f, flood.CellFill(new Vector3(-3, 9, 3)));
    Assert.Equal(0.5f, flood.CellFill(new Vector3(13, 9, 3)));
    Assert.Equal(0, flood.CellFill(new Vector3(13, 11, 3)));
    Assert.Equal(10,
      flood.MaxLevelIn(new Vector3(12, 0, 3), new Vector3(14, 14, 5), float.NaN));
    Assert.True(float.IsNaN(flood.MaxLevelIn(new Vector3(13, 0, 3),
      new Vector3(14, 14, 5), float.NaN)));
  }

  [Fact]
  public void MinedBankCarriesWaterOverSeveralPartlySolidSamples()
  {
    // A row through the square gaps on a mined beach, ordered from the sea inland.
    byte[] lower = { 70, 159, 186, 170, 129, 64 };
    byte[] upper = { 0, 20, 32, 0, 0, 0 };
    byte Current(Vector3Int p) => (p.y == 9 ? lower : upper)[p.x + 4];
    var dug = new Dictionary<Vector3Int, float>();
    for (int x = -4; x <= 1; x++)
    {
      var p = new Vector3Int(x, 9, 3);
      float floor = SeaMining.Opening(p, Current, _ => 255);
      if (!float.IsNaN(floor)) dug.Add(p, floor);
    }
    var flood = new SeaFlood(Beach(), dug, Open, (_, _) => true);
    for (int x = -4; x <= 1; x++) Assert.Equal(10, flood.Shore[new Vector2Int(x, 3)]);
    Assert.Equal(0.5f, flood.Depth(new Vector3(1.5f, 9.5f, 3.5f)));
    var shelf = new Vector3(-1.5f, 9.5f, 3.5f);
    Assert.Equal(0, flood.Depth(shelf, 0.5f));
    Assert.Equal(0.0625f, flood.Depth(shelf + Vector3.up * 0.4375f));
    float bottom = 9.5f + (170f - 127f) / 170f;
    Assert.Equal((10 - bottom) / 2, flood.CellFill(new Vector3(-1, 9, 3)));
  }

  [Fact]
  public void AShallowShelfBlocksWaterAtOrBelowItsCrestAndSealsTheTunnelUnderIt()
  {
    var shelf = new Vector3Int(-4, 9, 3);
    var pit = shelf + Vector3Int.right;
    var tunnel = shelf + Vector3Int.down;
    var floors = new Dictionary<Vector3Int, float> { [shelf] = 9.75f, [pit] = 9, [tunnel] = 8 };
    SeaFlood Flow(float level, int inletY) =>
      new(Beach(level), floors, p => Open(p) && p.y == inletY, (_, _) => true);
    Assert.Equal(0, Flow(9.7f, 9).Depth(pit));
    Assert.Equal(0, Flow(9.75f, 9).Depth(pit));
    var over = Flow(10, 9);
    Assert.Equal(1, over.Depth(pit));
    Assert.Equal(0, over.Depth(tunnel));
    var under = Flow(10, 8);
    Assert.Equal(2, under.Depth(tunnel));
    Assert.Equal(0, under.Depth(pit));
    Assert.Equal(0, under.Depth(shelf + Vector3.up * 0.875f));

    // Even a direct inlet from the original sea below the shelf must stay sealed.
    var ledge = shelf + Vector3Int.left;
    var cut = new Dictionary<Vector3Int, float> { [ledge] = 9.75f, [shelf] = 9 };
    SeaFlood FromBelow() =>
      new(Beach(), cut, p => p == ledge + Vector3Int.down, (_, _) => true);
    Assert.Equal(0, FromBelow().Depth(shelf));
    cut[ledge] = 9;
    Assert.Equal(1, FromBelow().Depth(shelf));
  }

  [Theory]
  [InlineData(255, 0)]
  [InlineData(254, 0)]
  [InlineData(180, 74)]
  [InlineData(128, 127)]
  public void RockReachingTheTopFaceDoesNotOpen(byte lower, byte upper)
  {
    float floor = SeaMining.Opening(new(0, 9, 0), p => p.y == 9 ? lower : upper, _ => 255);
    Assert.True(float.IsNaN(floor));
  }

  [Fact]
  public void ASealedTunnelFloodsOnlyOnBreakthroughAndLosesItsSourceWhenPlugged()
  {
    var dug = Channel(1);
    dug.Add(new(-5, 1, 3));
    dug.Add(new(-5, 2, 3));
    var tunnel = new Vector3(-4.5f, 1.5f, 3.5f);
    var end = new Vector3(12.5f, 1.5f, 3.5f);
    var sealedTunnel = Flood(dug);
    Assert.Equal(0, Beach().Depth(tunnel.x, tunnel.y, tunnel.z));
    Assert.Equal(0, sealedTunnel.Depth(tunnel));
    Assert.Equal(0, sealedTunnel.Depth(end));

    dug.Add(new(-5, 3, 3));
    var wet = Flood(dug);
    Assert.Equal(8.5f, wet.Depth(tunnel));
    Assert.Equal(8.5f, wet.Depth(end));
    Assert.Equal(1, wet.CellFill(new Vector3(13, 1, 3)));
    Assert.Equal(0, wet.Depth(end + Vector3.up * 3));
    Assert.Empty(wet.Shore);
    Assert.False(wet.Above(new Vector3(13, 3, 3)));
    Assert.Equal(0, sealedTunnel.Depth(tunnel)); // old snapshot still in use on a worker

    dug.Remove(new(0, 1, 3));
    Assert.Equal(0, Flood(dug).Depth(end));
    Assert.Equal(8.5f, wet.Depth(end));
  }

  [Fact]
  public void TheBuriedMeshEdgeAndDiagonalContactCannotSupplyAnIsolatedPit()
  {
    var dug = Channel(9);
    dug.Remove(new(-3, 9, 3));
    dug.Add(new(-3, 9, 4));
    var flood = Flood(dug);
    Assert.Equal(1, flood.Depth(new Vector3(-4, 9, 3)));
    var pit = new Vector3(-2, 9, 3);
    Assert.Equal(0, flood.Depth(pit));
    Assert.True(flood.Surface(pit, out float level));
    Assert.True(float.IsNaN(level));
    Assert.Equal(0, flood.CellFill(new Vector3(-1, 9, 3)));
  }

  static HashSet<Vector2Int> Cut(SeaFlood flood) =>
    flood.Shore.Where(p => float.IsNaN(p.Value)).Select(p => p.Key).ToHashSet();

  static HashSet<Vector2Int> Block(int x0, int x1, int z0, int z1) =>
    (from x in Enumerable.Range(x0, x1 - x0 + 1)
     from z in Enumerable.Range(z0, z1 - z0 + 1)
     select new Vector2Int(x, z)).ToHashSet();

  /// y = 9: the voxel under the waterline. y = 10: only a floor level with it, which the waves
  /// wash over.
  [Theory]
  [InlineData(9)]
  [InlineData(10)]
  public void ADryOpeningCutsTheBuriedMeshInTheColumnsAroundItToo(int y)
  {
    var flood = Flood(new() { new(-2, y, 3), new(-2, y, 4) });
    Assert.Equal(Block(-3, -1, 2, 5), Cut(flood));
    Assert.Equal(flood.Shore.Count, Cut(flood).Count);
  }

  [Fact]
  public void AnOpeningBeyondTheMeshCutsItsEdge()
  {
    Assert.Equal(Block(-1, -1, 2, 4), Cut(Flood(new() { new(0, 9, 3) })));
  }

  [Theory]
  [InlineData(8)]
  [InlineData(11)]
  public void AnOpeningClearOfTheWaterlineLeavesTheMeshAlone(int y)
  {
    Assert.Empty(Flood(new() { new(-2, y, 3) }).Shore);
  }

  [Fact]
  public void TheMeshStillReachesTheRockBesideOpenAndMinedWater()
  {
    // A dry pocket one column behind the original bank: x = -4 meets the sea.
    var pocket = Cut(Flood(new() { new(-3, 9, 3) }));
    Assert.Equal(Block(-3, -2, 2, 4), pocket);
    // A flooded channel keeps its walls.
    Assert.Empty(Cut(Flood(Channel(9))));
  }

  [Theory]
  [InlineData(10, 200, 0, true)]
  [InlineData(10, 255, 0, false)]
  [InlineData(9.75f, 160, 0, true)]
  [InlineData(9.5f, 128, 0, false)]
  public void ClearComparesTheGroundWithTheWaterline(float level, byte lower, byte upper,
    bool clear)
  {
    Assert.Equal(clear, SeaMining.Clear(0, 0, level, p => p.y == 9 ? lower : upper));
  }

  [Fact]
  public void SteepSeabedDoesNotMakeAnIsolatedOpeningWetFromTheColumnMinimum()
  {
    var sea = Beach();
    var p = new Vector3(-5.5f, 4.5f, 3.5f);
    float original = sea.Depth(p.x, p.y, p.z);
    Assert.True(original > 0);
    var dug = new HashSet<Vector3Int> { Vector3Int.FloorToInt(p) };
    var flood = new SeaFlood(sea, Floors(dug), _ => false, (_, _) => true);
    Assert.Equal(0, flood.Depth(p, original));
    Assert.Equal(original, flood.Depth(p + Vector3.right, original));
  }

  [Fact]
  public void IsolatedOpeningDoesNotAcquireASeaAtmosphereFromTheColumnMinimum()
  {
    var sea = Beach();
    var p = new Vector3Int(-6, 4, 3);
    var cell = SeaFlood.Centre(p);
    var dug = new HashSet<Vector3Int> { p };
    float mapped = sea.CellFill(cell.x, cell.y, cell.z);
    Assert.Equal(1, mapped);
    var dry = new SeaFlood(sea, Floors(dug), q => q == p, (_, _) => true);
    Assert.Equal(0, SeaLevel.CellFill(sea, dry, cell));

    // A genuine patch of the original sea can share the 2 m cell, across a diagonal.
    var shared = new SeaFlood(sea, Floors(dug), q => q == p || q == cell, (_, _) => true);
    Assert.Equal(0, shared.Depth(p, 6));
    Assert.Equal(mapped, SeaLevel.CellFill(sea, shared, cell));
  }

  [Fact]
  public void LowerTunnelCannotReplaceTheShorelineAboveIt()
  {
    // Two separate cuts into a sloping river cross at different heights inland.
    var sea = Beach(10, 4);
    var dug = new HashSet<Vector3Int>();
    for (int x = -4; x <= 1; x++)
    {
      dug.Add(new(x, 10, 0));
      dug.Add(new(x, 13, 7));
    }
    for (int z = 0; z < 7; z++) dug.Add(new(1, 13, z));
    var flood = new SeaFlood(sea, Floors(dug), Open, (_, _) => true);
    Assert.Equal(0.25f, flood.Depth(new Vector3(1, 10, 0)));
    Assert.Equal(0.75f, flood.Depth(new Vector3(1, 13, 0)));
    Assert.Equal(13.75f, flood.Shore[new Vector2Int(1, 0)]);
  }

  [Fact]
  public void AHighSillOrClosedFaceStopsTheSea()
  {
    var dug = Channel(9);
    var end = new Vector3(12, 9, 3);
    var wall = new SeaFlood(Beach(), Floors(dug), Open, (a, b) => !(a.x == -1 && b.x == 0));
    Assert.Equal(0, wall.Depth(end));
    Assert.True(wall.TouchesFace(new Vector3(0, 9, 3)));
    Assert.False(wall.TouchesFace(new Vector3(100, 9, 3)));
    Assert.Equal(1, Flood(dug).Depth(end));
    var plug = new SeaFlood(Beach(), Floors(dug), _ => false, (_, _) => true);
    Assert.Equal(0, plug.Depth(end));
    Assert.True(plug.TouchesFace(new Vector3(-4, 9, 3)));
    dug.Remove(new(0, 9, 3));
    for (int x = -1; x <= 1; x++) dug.Add(new(x, 10, 3));
    Assert.Equal(0, Flood(dug).Depth(end));
    Assert.Equal(1.25f, Flood(dug, 10.25f).Depth(end));
  }

  // Exercise Stationeers' two different formats using its protected node serializers.
  // Those methods only need the root. Setting up a whole terrain requires Unity.
  sealed class TerrainCodec : VoxelOctree
  {
    TerrainCodec() : base(2) { }
    delegate Span<byte> PacketBytes(RocketBinaryWriter writer);

    public Node RoundTrip(Node root, bool join)
    {
      int depth = -1;
      if (join)
      {
        using var packet = new RocketBinaryWriter(1024);
        WriteNode(root, packet);
        // Unity declares Span in mscorlib. Bind at runtime across that framework boundary.
        var bytes = typeof(RocketBinaryWriter)
          .GetMethod(nameof(RocketBinaryWriter.AsSpan)).CreateDelegate<PacketBytes>();
        using var reader = new RocketBinaryReader(
          new MemoryStream(bytes(packet).ToArray()));
        return ReadNode(reader, ref depth, null);
      }
      using var stream = new MemoryStream();
      using var writer = new BinaryWriter(stream);
      int checksum = 0, count = 0;
      SerializeNode(root, writer, ref checksum);
      stream.Position = 0;
      using var input = new BinaryReader(stream);
      return DeserializeNode(input, ref count, ref depth);
    }
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void SaveAndJoinRestoreAShelfWhenOnlyTheSampleAboveTheSeaChanged(bool join)
  {
    var root = new Node
    {
      IsModified = true,
      Children = Enumerable.Range(0, 8).Select(_ => new Node()).ToArray()
    };
    root.Children[2] = new Node { IsModified = true, Density = 20 };
    var codec = (TerrainCodec)RuntimeHelpers.GetUninitializedObject(typeof(TerrainCodec));
    var restored = codec.RoundTrip(root, join);
    var edits = new List<Vector3Int>();
    byte Before(Vector3Int p) => p.y == 9 ? (byte)159 : (byte)150;
    SeaMining.ReadEdits(restored, new Vector3Int(-4, 9, 3), 1, 0, 10,
      p => new NodeInfo(Before(p), default, 1), edits.Add);
    var top = Assert.Single(edits);
    Assert.Equal(new Vector3Int(-4, 10, 3), top);
    var shelf = top + Vector3Int.down;
    Assert.True(float.IsNaN(SeaMining.Opening(shelf, Before, Before)));
    float floor = SeaMining.Opening(shelf, p => p == top ? (byte)20 : Before(p), Before);
    Assert.Equal(9.5f + 32f / 139, floor);
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void SaveAndJoinRestoreCollapsedLeavesButSkipUntouchedAir(bool join)
  {
    var root = new Node
    {
      IsModified = true,
      Children = Enumerable.Range(0, 8).Select(_ => new Node()).ToArray()
    };
    root.Children[0] = new Node { IsModified = true, Density = 0 };
    root.Children[1] = new Node { IsModified = true, Density = 0 };
    root.Children[2] = new Node { IsModified = true, Density = 255 };
    int reads = 0;
    NodeInfo Before(Vector3Int p)
    {
      reads++;
      if (p.x >= -2) return new NodeInfo(0, default, 1);
      return new NodeInfo((byte)(p.x == -4 ? 128 : 127), default, 2);
    }
    var edits = new HashSet<Vector3Int>();
    var codec = (TerrainCodec)RuntimeHelpers.GetUninitializedObject(typeof(TerrainCodec));
    var restored = codec.RoundTrip(root, join);
    SeaMining.ReadEdits(restored, new Vector3Int(-4, 8, 2), 2, 0, 11, Before,
      p => edits.Add(p));
    Assert.Equal(10, reads);
    Assert.Equal(8, edits.Count);
    byte Current(Vector3Int p) => edits.Contains(p) ? (byte)0 : (byte)255;
    var dug = edits.Where(
      p => !float.IsNaN(SeaMining.Opening(p, Current, q => Before(q).Density))).ToHashSet();
    Assert.Equal(4, dug.Count);
    Assert.All(dug, p => Assert.Equal(-4, p.x));
    Assert.Contains(new Vector3Int(-4, 9, 3), dug);
    var flood = Flood(dug);
    Assert.Equal(1, flood.CellFill(new Vector3(-3, 9, 3)));
    Assert.Equal(1.5f, flood.Depth(new Vector3(-3.5f, 8.5f, 3.5f)));
    Assert.Equal(10, flood.Shore[new Vector2Int(-4, 3)]);
  }
}
