using System.Diagnostics;

namespace TitanVT.Tools.ShaderBuilder;

internal static class Program
{
    const string UnityVersion = "2022.3.7f1";
    const string BundleName = "shaders.bundle";

    static int Main(string[] args)
    {
        if (args is not ([] or ["--unity", _]))
        {
            Console.Error.WriteLine("Usage: ShaderBuilder [--unity <path to Unity.exe>]");
            return 1;
        }

        var unity = args.Length == 2 ? args[1] : Environment.GetEnvironmentVariable("UNITY_EDITOR_PATH")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                            "Unity", "Hub", "Editor", UnityVersion, "Editor", "Unity.exe");
        if (!File.Exists(unity))
        {
            Console.Error.WriteLine($"Unity editor not found at {unity}. Set UNITY_EDITOR_PATH or pass --unity.");
            return 1;
        }

        // dotnet run starts in Tools/ShaderBuilder. Keep Unity's generated files under the repository's obj.
        var project = Path.GetFullPath("../../obj/ShaderBuilder");
        PrepareProject(project);

        var log = Path.Combine(project, "Build.log");
        Console.WriteLine($"Building {BundleName} with {unity}");
        using var editor = Process.Start(new ProcessStartInfo(unity)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "-batchmode", "-quit", "-projectPath", project, "-logFile", log,
                             "-executeMethod", "TitanVT.Tools.ShaderBuilder.Editor.BuildShaders.Build" }
        })!;
        editor.WaitForExit();
        if (editor.ExitCode != 0)
        {
            Console.Error.WriteLine($"Shader build failed. See {log}");
            return editor.ExitCode;
        }

        var output = Path.GetFullPath(Path.Combine("../../src/Shared", BundleName));
        File.Copy(Path.Combine(project, "Bundles", BundleName), output, true);
        Console.WriteLine($"Built {output}");
        return 0;
    }

    static void PrepareProject(string project)
    {
        var assets = Path.Combine(project, "Assets");
        Directory.CreateDirectory(Path.Combine(assets, "Editor"));
        Directory.CreateDirectory(Path.Combine(project, "Packages"));
        Directory.CreateDirectory(Path.Combine(project, "ProjectSettings"));
        // Without the version file Unity replaces the manifest with the full default project template.
        File.WriteAllText(Path.Combine(project, "ProjectSettings", "ProjectVersion.txt"), $"m_EditorVersion: {UnityVersion}\n");
        File.WriteAllText(Path.Combine(project, "Packages", "manifest.json"),
                          """{"dependencies":{"com.unity.modules.assetbundle":"1.0.0"}}""");
        foreach (var source in new[] { "../../src/Sea/Rendering/SeaRefraction.shader", "../../src/MethaneTempest/Rain/Rain.shader" })
        {
            var destination = Path.Combine(assets, Path.GetFileName(source));
            File.Copy(source, destination, true);
            File.Copy(source + ".meta", destination + ".meta", true);
        }
        File.Copy("Editor/BuildShaders.cs", Path.Combine(assets, "Editor", "BuildShaders.cs"), true);
    }
}
