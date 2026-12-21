using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Xml.Serialization;
using Objects.Rockets;
using Objects.Rockets.Scanning;
using Xunit;

namespace TitanVT.GameTests;

public class SpaceMapTests
{
    static readonly XElement Stock = XElement.Load(Path.Combine(Game.Directory, "rocketstation_Data",
        "StreamingAssets", "Data", "rocketlocations.xml"));
    static readonly XElement Titan = XElement.Load(Game.ModData("rocketlocations.xml")).Element("SpaceMap");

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
        var definitions = Titan.DescendantsAndSelf().Where(e => e.Name != "Connection" && e.Name != "Icon");
        foreach (var id in definitions.Attributes("Id"))
            Assert.True(registered.Add(id.Value), $"Duplicate rocket template {id.Value}");
    }

    // The game assigns addresses in connection order. Walk both maps together, using the
    // installed game's global nodes for the branches that Titan shares with Mimas.
    [Fact]
    public void ExistingRocketsAndSitesKeepTheirRoutes()
    {
        var old = ReadMap(Stock.Elements("SpaceMap").Single(m => (string)m.Attribute("Id") == "MimasSpaceMap"));
        var map = ReadMap(Titan);
        Assert.True(map.IsValid());
        Assert.Equal(old.DistanceToOrbit, map.DistanceToOrbit);
        Assert.Equal(old.EntryNodeData.Code, map.EntryNodeData.Code);
        Assert.Contains(map.EntryNodeData.AvailableActions, a => a is SurfaceScanData);
        Assert.Contains(map.EntryNodeData.AvailableActions, a => a is DeployData { DeployType: DeployType.DeliveryPayload });

        var nodes = old.NodeDatas.Concat(map.NodeDatas).ToDictionary(n => n.Id);
        var visited = new HashSet<string>();
        var save = new SpaceMapSaveData { Id = old.Id, Nodes = new List<MapNodeReference>() };
        var expected = new List<string>();
        void Visit(SpaceMapNodeData before, SpaceMapNodeData after)
        {
            Assert.True(visited.Add(after.Id), $"Repeated location {after.Id}");
            save.Nodes.Add(new StaticNodeReference { TemplateId = before.Id, Id = save.Nodes.Count + 1 });
            expected.Add(after.Id);
            Assert.Equal((before.MapDisplay.X, before.MapDisplay.Y), (after.MapDisplay.X, after.MapDisplay.Y));
            Assert.Equal(before.Children.Count, after.Children.Count);
            for (int i = 0; i < before.Children.Count; i++)
            {
                var from = before.Children[i];
                var to = after.Children[i];
                Assert.Equal(from.ChartDifficulty, to.ChartDifficulty);
                Assert.Equal(from.DistanceMultiplier, to.DistanceMultiplier);
                Visit(nodes[from.ConnectedNodeId], nodes[to.ConnectedNodeId]);
            }
            if (before == old.EntryNodeData || before == old.LowOrbitHubNodeData) return;
            var original = before.AvailableActions.OfType<DiscoverSiteData>().Single();
            var current = after.AvailableActions.OfType<DiscoverSiteData>().Single();
            Assert.Equal(original.Difficulty, current.Difficulty);
            Assert.Equal(original.SiteGenerations.Count, current.SiteGenerations.Count);
            foreach (var (site, replacement) in original.SiteGenerations.Zip(current.SiteGenerations))
            {
                Assert.Equivalent(site.DepositData, replacement.DepositData, strict: true);
                save.Nodes.Add(new SiteNodeReference { TemplateId = site.Id, Id = save.Nodes.Count + 1 });
                expected.Add(replacement.Id);
            }
        }

        Visit(old.EntryNodeData, map.EntryNodeData);
        Visit(old.LowOrbitHubNodeData, map.LowOrbitHubNodeData);
        Assert.Equal(10, visited.Count); // entry, hub and eight destinations
        Assert.Equal(30, save.Nodes.OfType<SiteNodeReference>().Count());
        var originalIds = save.Nodes.Cast<TemplateNodeReference>().Select(n => n.TemplateId).ToArray();
        SpaceMapSavePatch.Prefix(old, save);
        Assert.Equal(originalIds, save.Nodes.Cast<TemplateNodeReference>().Select(n => n.TemplateId));
        SpaceMapSavePatch.Prefix(map, save);
        Assert.Equal(expected, save.Nodes.Cast<TemplateNodeReference>().Select(n => n.TemplateId));
        Assert.True(save.GetSavedStaticNodeReferenceId(map.EntryNodeData.Id, out long entryId));
        Assert.Equal(1, entryId);
    }
}
