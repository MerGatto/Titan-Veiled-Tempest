using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using BepInEx;
using TitanVT.Shared;
using TitanVT.Tests.Shared;
using Xunit;

namespace TitanVT.GameTests.GameData;

public class PluginMetadataTests
{
  [Fact]
  public void RegistrationMatchesModMetadataAndWorldTitle()
  {
    var plugin = typeof(TitanPlugin).GetCustomAttribute<BepInPlugin>();
    Assert.NotNull(plugin);
    Assert.True(Guid.TryParseExact(plugin.GUID, "D", out _));
    Assert.Equal(TitanPlugin.PluginId, plugin.GUID);

    var about = XElement.Load(Path.Combine(Repository.Root, "About", "About.xml"));
    Assert.Equal((string)about.Element("Name"), plugin.Name);
    Assert.Equal((string)about.Element("Version"), plugin.Version.ToString());
    var infoPath = Path.Combine(Repository.Root, "TitanVeiledTempest.info");
    using var info = JsonDocument.Parse(File.ReadAllText(infoPath));
    Assert.Equal(info.RootElement.GetProperty("_version").GetString(),
      plugin.Version.ToString());

    var english = XElement.Load(Repository.GameData("Language", "english.xml"));
    var title = english.Descendants("Record")
      .Single(record => (string)record.Element("Key") == "NewWorldArea" + TitanWorld.Id);
    Assert.Equal((string)title.Element("Value"), plugin.Name);
  }

  [Theory]
  [InlineData("1.0.0+db37795", " (db37795)")]
  [InlineData("1.0.0+db37795-dirty", " (db37795-dirty)")]
  [InlineData("1.0.0", "")]
  [InlineData(null, "")]
  public void VersionLabelShowsCommitWhenStamped(string informational, string commit)
  {
    Assert.Equal(TitanPlugin.PluginVersion + commit, TitanPlugin.VersionLabel(informational));
  }
}
