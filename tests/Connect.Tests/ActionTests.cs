using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.RootFile;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>What <c>action.yml</c> must keep to, since a repository runs it with its own credential.</summary>
public static partial class ActionTests
{
    private static readonly string[] Recording = [".github/workflows/ci.yml", ".github/workflows/deep-report.yml"];
    private static readonly string[] Naming = ["datasets", "timing"];

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("action")
            .Test("every action it uses is pinned to a commit", Pinned)
            .Test("no expression is written into a script", Scripts)
            .Test("every input is used and documented", Inputs)
            .Test("every dataset of this repository is recorded by the workflow it belongs to", Recorded)
            .Test("a build uses the SDK that global.json names", Sdk);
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

    private static void Recorded()
    {
        using var root = YamlJson.Convert(File.ReadAllBytes(Path.Combine(TemporaryFolder.Repository(), "diffra.yml")));
        var declared = root.RootElement[0].GetProperty("datasets").EnumerateObject()
            .Select(dataset => (dataset.Value.TryGetProperty("workflow", out var workflow) ? workflow.GetString()! : ".github/workflows/ci.yml") + " " + dataset.Name);
        var recorded = Recording.SelectMany(file => Uses(file)
            .SelectMany(step => Naming.SelectMany(input => step.TryGetProperty(input, out var names) ? names.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries) : []))
            .Select(name => file + " " + name));
        Check.Equal(string.Join('\n', declared.Order(StringComparer.Ordinal)), string.Join('\n', recorded.Order(StringComparer.Ordinal)));
    }

    // The inputs of every step of a workflow that runs this repository's own action.
    private static IEnumerable<JsonElement> Uses(string workflow) =>
        YamlJson.Convert(File.ReadAllBytes(Path.Combine(TemporaryFolder.Repository(), workflow))).RootElement[0].GetProperty("jobs").EnumerateObject()
            .Where(job => job.Value.TryGetProperty("steps", out _))
            .SelectMany(job => job.Value.GetProperty("steps").EnumerateArray())
            .Where(step => step.TryGetProperty("uses", out var uses) && uses.GetString() == "./")
            .Select(step => step.GetProperty("with"));

    // global.json allows no other version, and a runner's image may have a newer one alone.
    private static void Sdk()
    {
        var text = Read("action.yml");
        Check.Contains("\"disable\"", Read("global.json"));
        Check.Contains("dotnet-version: ${{ steps.find.outputs.sdk }}", text);
        Check.Contains("\"$SOURCE/global.json\"", text);
        Check.True(text.IndexOf("cd \"$SOURCE\"\n", StringComparison.Ordinal) is var folder and > 0 && folder < text.IndexOf("dotnet publish", StringComparison.Ordinal), "the build runs in Diffra's own folder");
        var version = JsonDocument.Parse(Read("global.json")).RootElement.GetProperty("sdk").GetProperty("version").GetString();
        Check.Contains($"dotnet/sdk:{version} AS build", Read("integrations/docker/Dockerfile"));
    }

    private static JsonElement Root() => YamlJson.Convert(File.ReadAllBytes(Path.Combine(TemporaryFolder.Repository(), "action.yml"))).RootElement[0];

    private static JsonElement.ArrayEnumerator Steps() => Root().GetProperty("runs").GetProperty("steps").EnumerateArray();

    private static string Read(string path) => File.ReadAllText(Path.Combine(TemporaryFolder.Repository(), path));

    [GeneratedRegex("^[\\w.-]+/[\\w./-]+@[0-9a-f]{40}$")]
    private static partial Regex Pin();
}
