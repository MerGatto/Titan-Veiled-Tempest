using Assets.Scripts;
using Assets.Scripts.GridSystem;
using TitanVT.MethaneTempest.Rain;
using UnityEngine;
using Xunit;

namespace TitanVT.GameTests.MethaneTempest;

public class RainShelterTests
{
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
      Assert.True(shelter.Blocks(new Vector3(-1, 1, 0)));
      Assert.True(shelter.Blocks(new Vector3(-1, 0, 0), 0.05f));
      Assert.False(shelter.Blocks(new Vector3(1, 1, 0)));
      Assert.False(shelter.Blocks(new Vector3(-1, roof + 1, 0)));
      Assert.False(shelter.Blocks(new Vector3(-1, roof - 0.01f, 0), 0.05f));
      Assert.False(shelter.Blocks(new Vector3(1, -2, 0), 0.05f));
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
    Assert.True(shelter.Blocks(inside));
    Assert.False(shelter.Blocks(outside));

    rooms.RemoveRoomLookup(grid);
    rooms.AddOrUpdateRoomLookup(new WorldGrid(outside), new Room());
    shelter.BeginFrame(outside, rooms, 1.6f);
    Assert.False(shelter.Blocks(inside));
    Assert.True(shelter.Blocks(outside));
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
    Assert.True(shelter.Blocks(roomPoint));
    Assert.True(shelter.Blocks(roofPoint));

    var newWorld = new RoomController(null);
    newWorld.AddOrUpdateRoomLookup(new WorldGrid(new Vector3(11, 1, 1)), new Room());
    roof = -1;
    shelter.BeginFrame(Vector3.zero, newWorld, 1.1f);
    Assert.False(shelter.Blocks(roomPoint));
    Assert.False(shelter.Blocks(roofPoint));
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
      Assert.True(shelter.Blocks(new Vector3(20, 18, 0)));
      Assert.False(shelter.Blocks(Vector3.zero));
      Assert.InRange(probes, 0, RainShelter.RayBudget);
    }
    Assert.Equal(0, probes);
    Assert.False(shelter.Blocks(new Vector3(18, 1, 0)));
    Assert.False(shelter.MayBlock(26));
    Assert.True(shelter.MayBlock(18));
  }

  [Fact]
  public void RoofEditsAndMovingByARingWidthRefreshColumnHeights()
  {
    float roof = 20;
    var shelter = new RainShelter(p => p.x < 0 ? roof : -1f);
    var point = new Vector3(-1, 0, -1);
    shelter.BeginFrame(point, null, 1f);
    Assert.True(shelter.Blocks(point));
    roof = -1;
    shelter.BeginFrame(point, null, 3f);
    Assert.False(shelter.Blocks(point));
    roof = 20;
    shelter.BeginFrame(point, null, 5f);
    Assert.True(shelter.Blocks(point));
    var elsewhere = point + 64 * Vector3.right;
    shelter.BeginFrame(elsewhere, null, 5.1f);
    Assert.False(shelter.Blocks(elsewhere));
  }
}
