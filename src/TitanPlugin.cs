using System;
using System.Linq;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using TitanVT.MethaneTempest.Rain;
using TitanVT.Sea.Rendering;
using TitanVT.Shared;

namespace TitanVT
{
  [BepInPlugin(PluginId, PluginName, PluginVersion)]
  internal sealed class TitanPlugin : BaseUnityPlugin
  {
    internal const string PluginId = "648f5c3d-8e5e-4563-b5ed-d38b24528485";
    internal const string PluginName = "Titan: Veiled Tempest";
    internal const string PluginVersion = "1.0.0";

    void Awake()
    {
      SeaSurface.BindConfig(Config);
      PatchEach(new Harmony(PluginId));

      RainEffect.Create(new SeaRainSurface());
      string build = typeof(TitanPlugin).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
      ModLog.Info($"{PluginName} {VersionLabel(build)} loaded!");
    }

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
    /// fails (a game update renamed its target), leaving every later one and the rest of Awake
    /// undone. Here a broken patch costs only its own feature, and the log names it.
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
