namespace TitanVT.Tools.VanillaPackage;

public static class Program
{
  const string Usage = """
    VanillaPackage build <outDir>
        build the plugin-free TitanVTV mod into outDir
    VanillaPackage deploy
        build it into the Stationeers mods folder
    Run it from the repository root.
    """;

  public static int Main(string[] args)
  {
    string target;
    if (args.Length == 2 && args[0] == "build") target = Path.GetFullPath(args[1]);
    else if (args.Length == 1 && args[0] == "deploy") target = ModsFolder();
    else
    {
      Console.WriteLine(Usage);
      return 1;
    }
    try
    {
      Packager.Build(Directory.GetCurrentDirectory(), target);
    }
    catch (Exception e) when (e is InvalidOperationException or IOException
      or UnauthorizedAccessException)
    {
      Console.Error.WriteLine(e.Message);
      return 1;
    }
    Console.WriteLine($"{Packager.ModId} built into {target}");
    return 0;
  }

  /// The same place as build/DeployMod.targets.
  static string ModsFolder() => Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    "Documents", "My Games", "Stationeers", "mods", Packager.ModId);
}
