using System;
using System.IO;
using System.Linq;

namespace TitanVT.Tests.Shared;

internal static class Repository
{
    public static readonly string Root = FindRoot();
    public static string Source => Path.Combine(Root, "src");
    public static string GameData(params string[] parts) =>
        Path.Combine(new[] { Root, "GameData" }.Concat(parts).ToArray());

    static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "TitanVT.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException("TitanVT.sln not found above " + AppContext.BaseDirectory);
    }
}
