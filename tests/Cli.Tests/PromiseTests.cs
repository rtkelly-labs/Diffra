using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.RootFile;
using Diffra.Testing;

namespace Diffra.Cli.Tests;

/// <summary>What 1.0 promised, kept in <c>tests/compatibility/1.0</c>: the names people use, and files it wrote.</summary>
public static partial class PromiseTests
{
    private static string Kept => Path.Combine(TemporaryFolder.Repository(), "tests", "compatibility", "1.0");

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Promise")
            .Test("every command, option and name of 1.0 is still there", Names)
            .Test("what 1.0 wrote is still read", Files);
    }

    private static void Names()
    {
        using var repository = new Repository();
        var now = Surface(repository);

        // DIFFRA_SURFACE names a file to write the list to, for a release that adds to it.
        if (Environment.GetEnvironmentVariable("DIFFRA_SURFACE") is { Length: > 0 } path)
        {
            File.WriteAllText(path, string.Join('\n', now) + "\n");
        }

        Check.Equal(string.Empty, string.Join('\n', File.ReadAllLines(Path.Combine(Kept, "surface.txt")).Except(now, StringComparer.Ordinal)), "names that 1.0 had and this version does not");
    }

    private static void Files()
    {
        using var repository = new Repository();
        repository.Write("diffra.yml", File.ReadAllText(Path.Combine(Kept, "diffra.yml")));
        var commit = JsonDocument.Parse(File.ReadLines(Directory.GetFiles(Path.Combine(Kept, "entries"))[0]).First()).RootElement.GetProperty("commit").GetString()!;
        Check.Contains("4 datasets", Good(repository.Run("check")));
        Check.Contains("fail         tests app.adds: success → error", Good(repository.Run("show", Path.Combine(Kept, "result.json"), "--format", "text")));
        Good(repository.Run("merge", "--commit", commit, "--entries", Path.Combine(Kept, "entries"), "-o", "merged.jsonl"));
        Check.Equal(5, File.ReadAllLines(Path.Combine(repository.Root, "merged.jsonl")).Length);

        var history = Path.Combine(Kept, "history");
        Check.Contains(commit[..7], Good(repository.Run("history", "list", "--history-dir", history)));
        Check.Contains("12500", Good(repository.Run("history", "show", commit, "--history-dir", history)));
    }

    private static string Good(Ran ran)
    {
        Check.True(ran.Code == 0, $"exit {ran.Code}: {ran.Error}");
        return ran.Output;
    }

    private static SortedSet<string> Surface(Repository repository)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var line in repository.Run("--help").Error.Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal)))
        {
            Command("diffra", line, names);
        }

        foreach (var line in Connect("--help").Split('\n').Where(line => line.StartsWith("  ", StringComparison.Ordinal) && !line.StartsWith("   ", StringComparison.Ordinal)))
        {
            Command("diffra-connect", line, names);
        }

        using var converters = JsonDocument.Parse(Good(repository.Run("converters", "--json")));
        Strings(converters.RootElement, names);
        First("format", Good(repository.Run("show", "--formats")), names);
        First("sink", Connect("sinks"), names);
        foreach (var words in Connect("hosts").Split('\n').Where(line => line.Length > 0).Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)))
        {
            names.Add($"{words[0]} host {words[1]}");
        }

        using var tools = JsonDocument.Parse(repository.Feed("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""" + "\n", "mcp").Output);
        foreach (var tool in tools.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray())
        {
            names.Add("mcp tool " + tool.GetProperty("name").GetString());
        }

        using var action = YamlJson.Convert(File.ReadAllBytes(Path.Combine(TemporaryFolder.Repository(), "action.yml")));
        foreach (var part in new[] { "inputs", "outputs" })
        {
            foreach (var name in action.RootElement[0].GetProperty(part).EnumerateObject())
            {
                names.Add($"action {part[..^1]} {name.Name}");
            }
        }

        return names;
    }

    private static void Command(string program, string line, SortedSet<string> names)
    {
        var words = line.Trim().Split(' ');
        names.Add($"{program} {words[0]}");
        foreach (Match option in Option().Matches(line))
        {
            names.Add($"{program} {words[0]} {option.Value}");
        }
    }

    // The first word of every line that is not a continuation.
    private static void First(string kind, string text, SortedSet<string> names)
    {
        foreach (var line in text.Split('\n').Where(line => line.Length > 0 && line[0] != ' '))
        {
            names.Add($"{kind} {line.Split(' ')[0]}");
        }
    }

    private static void Strings(JsonElement converters, SortedSet<string> names)
    {
        foreach (var converter in converters.EnumerateArray())
        {
            names.Add($"converter {converter.GetProperty("type").GetString()} {converter.GetProperty("name").GetString()}");
        }
    }

    private static string Connect(string argument)
    {
        var program = Repository.Program.Replace("Cli", "Connect", StringComparison.Ordinal);
        using var process = Process.Start(new ProcessStartInfo("dotnet", [program, argument]) { RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Check.Equal(0, process.ExitCode, argument);
        return output.ReplaceLineEndings("\n");
    }

    [GeneratedRegex("(?<![\\w-])-{1,2}[a-z][a-z-]*")]
    private static partial Regex Option();
}
