using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace TitanVT.GameTests;

/// The installed game, as this build was compiled against it.
static class Game
{
    public static readonly string Directory = typeof(Game).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .First(a => a.Key == "StationeersDirectory").Value;

    public static string ModData(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "TitanVT.sln")))
                return Path.Combine(new[] { dir.FullName, "GameData" }.Concat(parts).ToArray());
        throw new DirectoryNotFoundException("TitanVT.sln not found above " + AppContext.BaseDirectory);
    }

    /// The game's other assemblies (what Assembly-CSharp references) load from its folders on demand.
    [ModuleInitializer]
    internal static void ResolveFromGame()
    {
        string[] folders =
        {
            Path.Combine(Directory, "rocketstation_Data", "Managed"),
            Path.Combine(Directory, "BepInEx", "core"),
        };
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            foreach (var folder in folders)
            {
                string path = Path.Combine(folder, name.Name + ".dll");
                if (File.Exists(path)) return context.LoadFromAssemblyPath(path);
            }
            return null;
        };
    }

    static readonly Lazy<bool> Chemistry = new(() =>
    {
        Assets.Scripts.Atmospherics.MoleHelper.Initialize();
        return true;
    });

    /// What the game sets up at start for its chemistry: the in-world liquid volume multipliers (MoleHelper), which
    /// a world (World mode) atmosphere's liquid volume needs. Once per test run: the game adds them to a dictionary.
    public static void InitializeChemistry() => _ = Chemistry.Value;
}
