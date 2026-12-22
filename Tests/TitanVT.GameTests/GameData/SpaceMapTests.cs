using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Xml.Serialization;
using Objects.Rockets;
using Objects.Rockets.Scanning;
using TitanVT.Tests.Shared;
using Xunit;

namespace TitanVT.GameTests.GameData;

public class SpaceMapTests
{
    static readonly XElement Stock = XElement.Load(
        Path.Combine(Game.Directory, "rocketstation_Data",
        "StreamingAssets", "Data", "rocketlocations.xml"));
    static readonly XElement Titan = XElement.Load(Repository.GameData("rocketlocations.xml"))
        .Element("SpaceMap");

    static SpaceMapData ReadMap(XElement xml)
    {
        var serializer = new XmlSerializer(typeof(SpaceMapData), new XmlRootAttribute("SpaceMap"));
        using var reader = xml.CreateReader();
        return (SpaceMapData)serializer.Deserialize(reader);
    }

    [Fact]
    public void TitanUsesRegisteredIconsAndDoesNotReplaceGameData()
    {
        var icons = Stock.Elements("Icon").Select(i => (string)i.Attribute("Id")).ToHashSet();
        foreach (var icon in Titan.Descendants("Icon"))
            Assert.Contains((string)icon.Attribute("Id"), icons);

        var registered = Stock.Descendants().Attributes("Id").Select(a => a.Value).ToHashSet();
        var definitions = Titan.DescendantsAndSelf()
            .Where(e => e.Name != "Connection" && e.Name != "Icon");
        foreach (var id in definitions.Attributes("Id"))
            Assert.True(registered.Add(id.Value), $"Duplicate rocket template {id.Value}");
    }

    // The game assigns addresses in connection order. Walk both maps together, using the
    // installed game's global nodes for the branches that Titan shares with Mimas.
    [Fact]
    public void TitanRoutesAndDepositsMatchTheSaturnSystem()
    {
        var mimas = ReadMap(Stock.Elements("SpaceMap")
            .Single(m => (string)m.Attribute("Id") == "MimasSpaceMap"));
        var map = ReadMap(Titan);
        Assert.True(map.IsValid());
        Assert.Equal(mimas.DistanceToOrbit, map.DistanceToOrbit);
        Assert.Equal(mimas.EntryNodeData.Code, map.EntryNodeData.Code);
        Assert.Contains(map.EntryNodeData.AvailableActions, a => a is SurfaceScanData);
        Assert.Contains(map.EntryNodeData.AvailableActions,
            a => a is DeployData { DeployType: DeployType.DeliveryPayload });

        var nodes = mimas.NodeDatas.Concat(map.NodeDatas).ToDictionary(n => n.Id);
        var visited = new HashSet<string>();
        int siteCount = 0;
        void Visit(SpaceMapNodeData stock, SpaceMapNodeData titan)
        {
            Assert.True(visited.Add(titan.Id), $"Repeated location {titan.Id}");
            Assert.Equal((stock.MapDisplay.X, stock.MapDisplay.Y),
                (titan.MapDisplay.X, titan.MapDisplay.Y));
            Assert.Equal(stock.Children.Count, titan.Children.Count);
            for (int i = 0; i < stock.Children.Count; i++)
            {
                var from = stock.Children[i];
                var to = titan.Children[i];
                Assert.Equal(from.ChartDifficulty, to.ChartDifficulty);
                Assert.Equal(from.DistanceMultiplier, to.DistanceMultiplier);
                Visit(nodes[from.ConnectedNodeId], nodes[to.ConnectedNodeId]);
            }
            if (stock == mimas.EntryNodeData || stock == mimas.LowOrbitHubNodeData) return;
            var stockSites = stock.AvailableActions.OfType<DiscoverSiteData>().Single();
            var titanSites = titan.AvailableActions.OfType<DiscoverSiteData>().Single();
            Assert.Equal(stockSites.Difficulty, titanSites.Difficulty);
            Assert.Equal(stockSites.SiteGenerations.Count, titanSites.SiteGenerations.Count);
            siteCount += titanSites.SiteGenerations.Count;
            foreach (var (expected, actual) in stockSites.SiteGenerations.Zip(
                titanSites.SiteGenerations))
                Assert.Equivalent(expected.DepositData, actual.DepositData, strict: true);
        }

        Visit(mimas.EntryNodeData, map.EntryNodeData);
        Visit(mimas.LowOrbitHubNodeData, map.LowOrbitHubNodeData);
        Assert.Equal(10, visited.Count); // entry, hub and eight destinations
        Assert.Equal(30, siteCount);
    }
}
