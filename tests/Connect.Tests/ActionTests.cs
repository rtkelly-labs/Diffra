using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.RootFile;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>What <c>action.yml</c> must keep to, since a repository runs it with its own credential.</summary>
public static partial class ActionTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("action")
            .Test("every action it uses is pinned to a commit", Pinned)
            .Test("no expression is written into a script", Scripts)
            .Test("every input is used and documented", Inputs);
    }

    private static void Pinned()
    {
        foreach (var step in Steps().Where(step => step.TryGetProperty("uses", out _)))
        {
            Check.True(Pin().IsMatch(step.GetProperty("uses").GetString()!), step.GetProperty("uses").GetString()!);
        }
    }

    private static void Scripts()
    {
        foreach (var step in Steps().Where(step => step.TryGetProperty("run", out _)))
        {
            Check.Absent("${{", step.GetProperty("run").GetString()!);
            Check.Equal("bash", step.GetProperty("shell").GetString());
        }
    }

    private static void Inputs()
    {
        var text = Read("action.yml");
        var page = Read("docs/github-action.md");
        foreach (var input in Root().GetProperty("inputs").EnumerateObject())
        {
            Check.Contains("inputs." + input.Name, text);
            Check.Contains($"| `{input.Name}` |", page);
        }

        foreach (var output in Root().GetProperty("outputs").EnumerateObject())
        {
            Check.Contains($"`{output.Name}`", page);
        }
    }

    private static JsonElement Root() => YamlJson.Convert(File.ReadAllBytes(Path.Combine(TemporaryFolder.Repository(), "action.yml"))).RootElement[0];

    private static JsonElement.ArrayEnumerator Steps() => Root().GetProperty("runs").GetProperty("steps").EnumerateArray();

    private static string Read(string path) => File.ReadAllText(Path.Combine(TemporaryFolder.Repository(), path));

    [GeneratedRegex("^[\\w.-]+/[\\w./-]+@[0-9a-f]{40}$")]
    private static partial Regex Pin();
}
