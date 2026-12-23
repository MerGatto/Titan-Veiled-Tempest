using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;
using BepInEx.Configuration;
using TitanVT.Shared;
using TitanVT.Tests.Shared;
using UnityEngine;
using Xunit;

namespace TitanVT.GameTests.GameData;

public class PluginMetadataTests
{
  [Fact]
  public void RegistrationMatchesModMetadataAndWorldTitle()
  {
    var about = XElement.Load(Path.Combine(Repository.Root, "About", "About.xml"));
    Assert.Equal(TitanPlugin.ModId, (string)about.Element("ModID"));
    Assert.Equal(TitanPlugin.PluginName, (string)about.Element("Name"));
    Assert.Equal(TitanPlugin.PluginVersion, (string)about.Element("Version"));
    var infoPath = Path.Combine(Repository.Root, "TitanVeiledTempest.info");
    using var info = JsonDocument.Parse(File.ReadAllText(infoPath));
    Assert.Equal(TitanPlugin.PluginVersion,
      info.RootElement.GetProperty("_version").GetString());

    var english = XElement.Load(Repository.GameData("Language", "english.xml"));
    var title = english.Descendants("Record")
      .Single(record => (string)record.Element("Key") == "NewWorldArea" + TitanWorld.Id);
    Assert.Equal(TitanPlugin.PluginName, (string)title.Element("Value"));
  }

  /// StationeersLaunchPad only recognizes a MonoBehaviour whose OnLoaded takes nothing but the
  /// parameters it can inject. Without one the mod's code silently never runs.
  [Fact]
  public void LaunchPadFindsTheEntryPoint()
  {
    Assert.True(typeof(MonoBehaviour).IsAssignableFrom(typeof(TitanPlugin)));
    var onLoaded = typeof(TitanPlugin).GetMethod("OnLoaded",
      BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    Assert.NotNull(onLoaded);
    var parameter = Assert.Single(onLoaded.GetParameters());
    Assert.Equal(typeof(ConfigFile), parameter.ParameterType);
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
