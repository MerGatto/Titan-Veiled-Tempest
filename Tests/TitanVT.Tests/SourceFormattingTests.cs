using TitanVT.Tests.Shared;
using Xunit;

namespace TitanVT.Tests;

public class SourceFormattingTests
{
    [Fact]
    public void SourceLinesFitEditorConfigWidth()
    {
        var config = File.ReadLines(Path.Combine(Repository.Root, ".editorconfig"));
        var settings = config.Select(line => line.Split('=', 2, StringSplitOptions.TrimEntries));
        int width = int.Parse(settings.Single(pair => pair[0] == "max_line_length")[1]);

        var violations = new List<string>();
        foreach (var folder in new[] { "src", "Tests", "Tools" })
        foreach (var path in SourceFiles(Path.Combine(Repository.Root, folder)))
        {
            int number = 0;
            foreach (var line in File.ReadLines(path))
            {
                number++;
                if (line.Length <= width) continue;
                var name = Path.GetRelativePath(Repository.Root, path);
                violations.Add($"{name}:{number} has {line.Length} characters");
            }
        }

        var summary = $"{violations.Count} lines exceed {width} characters:";
        Assert.True(violations.Count == 0, summary + "\n" + string.Join("\n", violations));
    }

    static IEnumerable<string> SourceFiles(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
            if (Path.GetExtension(file) is ".cs" or ".shader")
                yield return file;

        foreach (var child in Directory.EnumerateDirectories(folder))
        {
            if (Path.GetFileName(child) is "bin" or "obj" or "preview") continue;
            foreach (var file in SourceFiles(child))
                yield return file;
        }
    }
}
