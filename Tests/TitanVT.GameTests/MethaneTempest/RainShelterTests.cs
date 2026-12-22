using Assets.Scripts;
using Assets.Scripts.GridSystem;
using TitanVT.MethaneTempest.Rain;
using UnityEngine;
using Xunit;

namespace TitanVT.GameTests.MethaneTempest;

public class RainShelterTests
{
  static bool Blocks(RainShelter shelter, Vector3 position, float clearance = 0f)
  {
    int index = shelter.Area.Index(position.x, position.z);
    Assert.InRange(index, 0, shelter.Cells.Length - 1);
    return shelter.Cells[index].Blocks(position.y, clearance);
  }

  [Theory]
  [InlineData(-4)]
  [InlineData(0)]
  [InlineData(2)]
  public void AllDropsInOneWallFootprintReuseOneCentreProbe(int left)
  {
    int samples = 0;
    var eye = new Vector3(left + 1, 0, -1);
    var shelter = new RainShelter(centre =>
    {
      if (centre != eye) return -1;
      samples++;
      return 25;
    });

    for (int frame = 0; frame < 20; frame++)
    {
      shelter.BeginFrame(eye, null, frame / 60f);
      foreach (float dx in new[] { 0f, 0.1f, 1f, 1.99f })
        foreach (float z in new[] { -2f, -1.7f, -0.01f })
          Assert.True(Blocks(shelter, new Vector3(left + dx, 3f, z)));
      Assert.False(Blocks(shelter, new Vector3(left - 0.01f, 3f, -1)));
      Assert.False(Blocks(shelter, new Vector3(left + 2, 3f, -1)));
      Assert.False(Blocks(shelter, new Vector3(left + 1, 3f, 0)));
    }
    Assert.Equal(1, samples);
  }

  [Fact]
  public void StackedRoomCellsDoNotHideTheExposedSpaceBetweenThem()
  {
    var rooms = new RoomController(null);
    foreach (float y in new[] { -3f, 1f, 17f })
      rooms.AddOrUpdateRoomLookup(new WorldGrid(new Vector3(1, y, -1)), new Room());
    var shelter = new RainShelter(_ => float.NegativeInfinity);
    shelter.BeginFrame(Vector3.zero, rooms, 1f);
    foreach (float y in new[] { -3.9f, -2.01f, 0f, 1.99f, 17.5f })
      Assert.True(Blocks(shelter, new Vector3(0.1f, y, -1.9f)));
    foreach (float y in new[] { -5f, -2f, -0.01f, 2f, 15.9f, 18f, 65f })
      Assert.False(Blocks(shelter, new Vector3(0.1f, y, -1.9f)));
  }

  [Fact]
  public void WindowRejectsDistantCellsInsteadOfWrappingToANearbySlot()
  {
    var shelter = new RainShelter(_ => 20f);
    shelter.BeginFrame(Vector3.zero, null, 0f);
    Assert.Equal(-1, shelter.Area.Index(-64, 0));
    Assert.Equal(-1, shelter.Area.Index(1f, 64));
    Assert.Equal(-1, shelter.Area.Index(26f, 0));
    Assert.Equal(-1, shelter.Area.Index(0, -24.01f));
    Assert.True(Blocks(shelter, new Vector3(-24, 1, 25.99f)));
  }

  [Theory]
  [InlineData(4f)]  // Open-sided hangar
  [InlineData(25f)] // Roof above the 18 m emitter
  [InlineData(80f)] // Tunnel
  public void CrossingTheEntranceDoesNotChangeWhichDropsSurvive(float roof)
  {
    var shelter = new RainShelter(p => p.x < 0 ? roof : -2f);
    foreach (float eye in new[] { 1f, -1f, 1f })
    {
      shelter.BeginFrame(new Vector3(eye, 0, 0), null, 1f);
      Assert.True(Blocks(shelter, new Vector3(-1, 1, 0)));
      Assert.True(Blocks(shelter, new Vector3(-1, 0, 0), 0.05f));
      Assert.False(Blocks(shelter, new Vector3(1, 1, 0)));
      Assert.False(Blocks(shelter, new Vector3(-1, roof + 1, 0)));
      Assert.False(Blocks(shelter, new Vector3(-1, roof - 0.01f, 0), 0.05f));
      Assert.False(Blocks(shelter, new Vector3(1, -2, 0), 0.05f));
    }
  }

  [Fact]
  public void ASealedRoomStaysDryWhenSeenFromOutsideEvenWithoutARoofHit()
  {
    var rooms = new RoomController(null);
    var inside = new Vector3(-1, 1, 1);
    var outside = new Vector3(1, 1, 1);
    var grid = new WorldGrid(inside);
    rooms.AddOrUpdateRoomLookup(grid, new Room());
    var shelter = new RainShelter(_ => float.NegativeInfinity);
    shelter.BeginFrame(outside, rooms, 1f);
    Assert.True(Blocks(shelter, inside));
    Assert.False(Blocks(shelter, outside));

    rooms.RemoveRoomLookup(grid);
    rooms.AddOrUpdateRoomLookup(new WorldGrid(outside), new Room());
    shelter.BeginFrame(outside, rooms, 1.6f);
    Assert.False(Blocks(shelter, inside));
    Assert.True(Blocks(shelter, outside));
  }

  [Fact]
  public void ChangingWorldsDiscardsBothRoomAndRoofResults()
  {
    var roomPoint = new Vector3(1, 1, 1);
    var roofPoint = new Vector3(-1, 1, 1);
    var oldWorld = new RoomController(null);
    oldWorld.AddOrUpdateRoomLookup(new WorldGrid(roomPoint), new Room());
    float roof = 20;
    var shelter = new RainShelter(p => p.x < 0 ? roof : -1f);
    shelter.BeginFrame(Vector3.zero, oldWorld, 1f);
    Assert.True(Blocks(shelter, roomPoint));
    Assert.True(Blocks(shelter, roofPoint));

    var newWorld = new RoomController(null);
    newWorld.AddOrUpdateRoomLookup(new WorldGrid(new Vector3(11, 1, 1)), new Room());
    roof = -1;
    shelter.BeginFrame(Vector3.zero, newWorld, 1.1f);
    Assert.False(Blocks(shelter, roomPoint));
    Assert.False(Blocks(shelter, roofPoint));
  }

  [Fact]
  public void RayBudgetIsSharedAndAdjacentColumnsAreEventuallyCovered()
  {
    int probes = 0;
    var shelter = new RainShelter(p =>
    {
      probes++;
      return p.x > 19 ? 25 : -2;
    });
    for (int frame = 0; frame < 20; frame++)
    {
      probes = 0;
      shelter.BeginFrame(Vector3.zero, null, frame / 60f);
      Assert.True(Blocks(shelter, new Vector3(20, 18, 0)));
      Assert.False(Blocks(shelter, Vector3.zero));
      Assert.InRange(probes, 0, RainShelter.RayBudget);
    }
    Assert.Equal(0, probes);
    Assert.False(Blocks(shelter, new Vector3(18, 1, 0)));
    Assert.Equal(25f, shelter.Area.Highest);
  }

  [Fact]
  public void RoofEditsAndMovingByARingWidthRefreshColumnHeights()
  {
    float roof = 20;
    var shelter = new RainShelter(p => p.x < 0 ? roof : -1f);
    var point = new Vector3(-1, 0, -1);
    shelter.BeginFrame(point, null, 1f);
    Assert.True(Blocks(shelter, point));
    roof = -1;
    shelter.BeginFrame(point, null, 3f);
    Assert.False(Blocks(shelter, point));
    roof = 20;
    shelter.BeginFrame(point, null, 5f);
    Assert.True(Blocks(shelter, point));
    var elsewhere = point + 64 * Vector3.right;
    shelter.BeginFrame(elsewhere, null, 5.1f);
    Assert.False(Blocks(shelter, elsewhere));
  }
}
