using System.Text;
using System.Xml.Linq;
using TitanVT.Sea.Simulation;
using TitanVT.Shared;

namespace TitanVT.Tools.VanillaPackage;

/// Builds TitanVTV, the version of the mod that is only data: no DLL, so it needs neither BepInEx
/// nor StationeersLaunchPad. It starts from the main mod's GameData, so both share one map, and
/// then:
///
///   - gives every ID, text key and file path of the mod a name of its own. The game keeps the
///     last of two entries with one ID and the first of two files with one path, so with both
///     mods installed any shared name would mix the two worlds.
///   - leaves out the sea data, which only the plugin reads. The sea floors are ordinary terrain.
///   - applies the overrides in Vanilla/: whole files in GameData/ and About/, elements of the
///     World entry in world.xml, texts in english.xml. They use the new names.
public static class Packager
{
  public const string WorldId = "TitanVTV";
  public const string ModId = "TitanVeiledTempestVanilla";

  /// Old name, new name. The first one also covers every ID that contains the world's.
  static readonly (string from, string to)[] Renames =
  {
    (TitanWorld.Id, WorldId),
    ("TitanMethaneTempest", WorldId + "MethaneTempest"),
    ("TitanDustStorm", WorldId + "DustStorm"),
    ("TitanStrongWinds", WorldId + "StrongWinds"),
    ("TitanWarningArea", WorldId + "WarningArea"),
    ("TitanInvalidArea", WorldId + "InvalidArea"),
    ("preview_titan.png", "preview_titanvtv.png")
  };

  public static string Rename(string text)
  {
    foreach (var (from, to) in Renames) text = text.Replace(from, to);
    return text;
  }

  /// Builds next to the target and swaps it in at the end, so a failed run leaves the old
  /// package as it was.
  public static void Build(string root, string target)
  {
    string gameData = Path.Combine(root, "GameData");
    string vanilla = Path.Combine(root, "Vanilla");
    if (!Directory.Exists(gameData) || !Directory.Exists(vanilla))
      throw new InvalidOperationException($"{root} is not the root of the mod's repository");
    RequireReplaceable(target);

    string staging = target.TrimEnd('/', '\\') + ".staging";
    if (Directory.Exists(staging)) Directory.Delete(staging, true);
    try
    {
      CopyGameData(gameData, Path.Combine(staging, "GameData"));
      foreach (string image in new[] { "Preview.png", "thumb.png" })
        CopyFile(Path.Combine(root, "About", image), Path.Combine(staging, "About", image));
      foreach (string part in new[] { "GameData", "About" })
        foreach (string file in Files(Path.Combine(vanilla, part)))
          CopyFile(file, Path.Combine(staging, Path.GetRelativePath(vanilla, file)));

      OverrideWorld(Path.Combine(vanilla, "world.xml"),
        Path.Combine(staging, "GameData", "Worlds", WorldId, WorldId + ".xml"));
      OverrideTexts(Path.Combine(vanilla, "english.xml"),
        Path.Combine(staging, "GameData", "Language", "english.xml"));

      if (Directory.Exists(target)) Directory.Delete(target, true);
      Directory.Move(staging, target);
    }
    finally
    {
      if (Directory.Exists(staging)) Directory.Delete(staging, true);
    }
  }

  /// Only an earlier build of this package may be replaced.
  static void RequireReplaceable(string target)
  {
    if (!Directory.Exists(target) || !Directory.EnumerateFileSystemEntries(target).Any()) return;
    string about = Path.Combine(target, "About", "About.xml");
    if (!File.Exists(about) || (string)XDocument.Load(about).Root.Element("ModID") != ModId)
      throw new InvalidOperationException($"{target} holds something else than {ModId}");
  }

  static IEnumerable<string> Files(string dir) =>
    Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories);

  static void CopyGameData(string from, string to)
  {
    foreach (string file in Files(from))
    {
      if (Path.GetFileName(file) == SeaFileFormat.FileName) continue;
      string copy = Path.Combine(to, Rename(Path.GetRelativePath(from, file)));
      if (Path.GetExtension(file) == ".xml")
      {
        Directory.CreateDirectory(Path.GetDirectoryName(copy));
        File.WriteAllText(copy, Rename(File.ReadAllText(file)));
      }
      else CopyFile(file, copy);
    }
  }

  static void CopyFile(string from, string to)
  {
    RequireLfs(from);
    Directory.CreateDirectory(Path.GetDirectoryName(to));
    File.Copy(from, to, true);
  }

  /// Without `git lfs pull` the textures and terrain are small pointer files.
  static void RequireLfs(string file)
  {
    using var s = File.OpenRead(file);
    var head = new byte[24];
    int n = s.ReadAtLeast(head, head.Length, false);
    if (Encoding.ASCII.GetString(head, 0, n).StartsWith("version https://git-lfs"))
      throw new InvalidOperationException(
        $"{file} is a Git LFS pointer, not the file: run git lfs pull");
  }

  /// Each kind of element in the override replaces all of that kind in the World entry.
  static void OverrideWorld(string overrides, string file)
  {
    var doc = XDocument.Load(file, LoadOptions.PreserveWhitespace);
    var world = doc.Descendants("World").Single();
    foreach (var kind in XDocument.Load(overrides).Root.Elements().GroupBy(e => e.Name))
    {
      var old = world.Elements(kind.Key).ToList();
      if (old.Count == 0)
        throw new InvalidOperationException($"{overrides}: the world has no {kind.Key} to replace");
      old[0].AddBeforeSelf(kind);
      old.Remove();
    }
    doc.Save(file, SaveOptions.DisableFormatting);
  }

  static void OverrideTexts(string overrides, string file)
  {
    var doc = XDocument.Load(file, LoadOptions.PreserveWhitespace);
    var values = doc.Descendants("Record")
      .ToDictionary(r => r.Element("Key").Value.Trim(), r => r.Element("Value"));
    foreach (var record in XDocument.Load(overrides).Descendants("Record"))
    {
      string key = record.Element("Key").Value.Trim();
      if (!values.TryGetValue(key, out var value))
        throw new InvalidOperationException($"{overrides}: there is no text {key} to replace");
      value.Value = record.Element("Value").Value.Trim();
    }
    doc.Save(file, SaveOptions.DisableFormatting);
  }
}
