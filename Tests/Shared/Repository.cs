using System;
using System.IO;
using System.Linq;
using TitanVT.Shared;

namespace TitanVT.Tests.Shared;

internal static class Repository
{
    public static readonly string Root = FindRoot();
    public static string Source => Path.Combine(Root, "src");
    public static string WorldXml => World(TitanWorld.Id + ".xml");
    public static string World(params string[] parts) =>
        Path.Combine(GameData("Worlds", TitanWorld.Id), Path.Combine(parts));
    public static string GameData(params string[] parts) =>
        Path.Combine(new[] { Root, "GameData" }.Concat(parts).ToArray());

    static string FindRoot()
    {
        const string solution = "TitanVT.slnx";
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, solution))) return dir.FullName;
        throw new DirectoryNotFoundException(
            $"{solution} not found above {AppContext.BaseDirectory}");
    }
}
