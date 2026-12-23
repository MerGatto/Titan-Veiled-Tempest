using System;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using JetBrains.Annotations;
using LaunchPadBooster;
using TitanVT.MethaneTempest.Rain;
using TitanVT.Sea.Rendering;
using TitanVT.Shared;
using UnityEngine;

namespace TitanVT
{
  /// The mod's entry point. StationeersLaunchPad finds it by its OnLoaded method, which it calls
  /// on the splash screen, before there is any world.
  internal sealed class TitanPlugin : MonoBehaviour
  {
    /// The ModID in About.xml, which also names the config file. Other mods and multiplayer
    /// joins know the mod by it, so it must never change.
    internal const string ModId = "TitanVeiledTempest";
    internal const string PluginName = "Titan: Veiled Tempest";
    internal const string PluginVersion = "1.0.0";

    [UsedImplicitly]
    void OnLoaded(ConfigFile config)
    {
      RequireInMultiplayer();
      SeaSurface.BindConfig(config);
      PatchEach(new Harmony(ModId));

      RainEffect.Create(new SeaRainSurface());
      string build = typeof(TitanPlugin).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
      ModLog.Info($"{PluginName} {VersionLabel(build)} loaded!");
    }

    /// The seas and storms change the simulation, so server and players need the same mod: a join
    /// is refused with a message if one side lacks it or has another version (Booster's default
    /// is an exact match).
    static void RequireInMultiplayer() =>
      new Mod(ModId, PluginVersion).Networking.Required = true;

    /// The plugin version, followed by the git commit that build/BuildCommit.targets put behind
    /// the '+' of the assembly's informational version, if there is one: "1.0.0 (db37795)".
    internal static string VersionLabel(string informationalVersion)
    {
      int plus = informationalVersion?.IndexOf('+') ?? -1;
      return plus < 0
        ? PluginVersion
        : $"{PluginVersion} ({informationalVersion.Substring(plus + 1)})";
    }

    /// Applies the patch classes one by one: Harmony's PatchAll stops at the first class that
    /// fails (a game update renamed its target), leaving every later one and the rest of
    /// OnLoaded undone. Here a broken patch costs only its own feature, and the log names it.
    static void PatchEach(Harmony harmony)
    {
      int failed = 0;
      // The plugin and both features currently share a DLL. Scan each assembly once even if
      // they split.
      var assemblies = new[]
      {
        typeof(TitanPlugin).Assembly, typeof(SeaRainSurface).Assembly,
        typeof(RainEffect).Assembly
      };
      foreach (Type type in assemblies.Distinct()
        .SelectMany(AccessTools.GetTypesFromAssembly))
      {
        if (type.GetCustomAttributes(typeof(HarmonyPatch), false).Length == 0)
          continue;
        try
        {
          harmony.CreateClassProcessor(type).Patch();
        }
        catch (Exception e)
        {
          failed++;
          ModLog.Error($"patch {type.Name} failed, its feature is off: {e}");
        }
      }
      if (failed > 0)
        ModLog.Error($"{failed} patch(es) failed to apply; see the errors above");
    }
  }
}
