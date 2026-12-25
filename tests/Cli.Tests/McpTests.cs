using System.Text.Json;
using Diffra.Testing;

namespace Diffra.Cli.Tests;

/// <summary><c>diffra mcp</c>, spoken to as an agent does: one JSON document a line, on standard input and output.</summary>
public static class McpTests
{
    private const string Root = """
        schema: https://diffra.net/schemas/root-file-v1.schema.json
        datasets:
          size: { type: count, from: { value: true }, rules: { strict: { versus: { fail: { increase: { above: 1 } } } } } }
          lines: { type: diffra/table@1, from: { lines: "src/**" } }
        projects: { main: { datasets: { size: strict, lines: null } } }
        """;

    private static readonly string[] Pages = ["integrations/claude-code/skills/diffra/SKILL.md", "integrations/cursor/diffra.mdc", ".pre-commit-hooks.yaml", "docs/agents.md", "docs/editors.md"];

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("mcp")
            .Test("an agent can record, compare, and read what was found", Works)
            .Test("bad requests get an error and do not end the session", Refuses)
            .Test("nothing outside the folder can be read or written", Outside)
            .Test("schema prints the root file's schema", Schema)
            .Test("the integrations and their pages name real tools and commands", Integrations);
    }

    private static void Works()
    {
        using var repository = Prepared();
        var answers = Ask(repository,
            """{"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
            Call("record", """{"dataset":"lines"}"""),
            Call("compare", """{"base":"HEAD~1"}"""),
            Call("show", """{"result":"diffra-result"}"""),
            Call("findings", """{"result":"diffra-result","status":"fail","limit":5}"""),
            Call("changes", """{"result":"diffra-result","dataset":"size"}"""),
            Call("history", "{}"),
            Call("check_root_file", "{}"),
            Call("convert", """{"converter":"lines","from":"src/*.cs"}"""),
            """{"jsonrpc":"2.0","id":2,"method":"resources/read","params":{"uri":"diffra://root-file"}}""",
            """{"jsonrpc":"2.0","id":"last","method":"prompts/get","params":{"name":"review-change"}}""");
        Check.Equal(12, answers.Count, "a notification has no answer");
        Check.Equal("2025-06-18", answers[0].GetProperty("result").GetProperty("protocolVersion").GetString());
        foreach (var tool in answers[1].GetProperty("result").GetProperty("tools").EnumerateArray())
        {
            Check.Equal("object", tool.GetProperty("inputSchema").GetProperty("type").GetString());
        }

        foreach (var answer in answers.Skip(2).Take(8))
        {
            Check.True(!answer.GetProperty("result").GetProperty("isError").GetBoolean(), answer.GetRawText());
        }

        Check.Contains("attention: act", Said(answers[4]));
        using var findings = JsonDocument.Parse(Said(answers[5]));
        Check.Equal(1, findings.RootElement.GetProperty("total").GetInt32());
        Check.Equal("size", findings.RootElement.GetProperty("items")[0].GetProperty("dataset").GetString());
        Check.Contains("\"after\": \"9\"", Said(answers[6]));
        Check.Contains("projects:", answers[10].GetRawText());
        Check.Equal("last", answers[11].GetProperty("id").GetString());
    }

    private static void Refuses()
    {
        using var repository = Prepared();
        var answers = Ask(repository,
            "not json",
            "[]",
            """{"jsonrpc":"2.0","id":1,"method":"nothing"}""",
            Call("nothing", "{}"),
            Call("show", "{}"),
            Call("show", """{"result":"missing"}"""),
            Call("findings", """{"result":"missing"}"""),
            Call("history", """{"extra":1}"""),
            """{"jsonrpc":"2.0","id":9,"method":"ping"}""");
        Check.Equal("-32700 -32600 -32601 -32602 -32602 result -32602 -32602 result", string.Join(' ', answers.Select(answer => answer.TryGetProperty("error", out var error) ? error.GetProperty("code").GetRawText() : "result")));
        Check.True(answers[5].GetProperty("result").GetProperty("isError").GetBoolean(), "a command that fails says so in its result");
    }

    private static void Outside()
    {
        using var repository = Prepared();
        using var other = new TemporaryFolder("diffra-outside");
        other.Write("result.json", "{}");
        Directory.CreateSymbolicLink(Path.Combine(repository.Root, "link"), other.Root);
        var answers = Ask(repository,
            Call("show", $$"""{"result":{{JsonSerializer.Serialize(other.Root)}}}"""),
            Call("show", """{"result":"../"}"""),
            Call("show", """{"result":"link/result.json"}"""),
            Call("compare", """{"out":"link/new"}"""),
            Call("convert", """{"converter":"lines","from":"src/../../*"}"""));
        foreach (var answer in answers)
        {
            Check.Contains("outside the folder", answer.GetProperty("error").GetProperty("message").GetString()!);
        }
    }

    private static void Schema()
    {
        using var repository = new Repository();
        var ran = repository.Run("schema");
        Check.Equal(File.ReadAllText(Path.Combine(TemporaryFolder.Repository(), "schemas/root-file-v1.schema.json")), ran.Output);
        Check.Equal(0, repository.Run("schema", "-o", "diffra.schema.json").Code);
        Check.True(File.Exists(Path.Combine(repository.Root, "diffra.schema.json")), "the file is written");
    }

    private static void Integrations()
    {
        using var repository = new Repository();
        var top = TemporaryFolder.Repository();
        foreach (var file in Directory.GetFiles(Path.Combine(top, "integrations"), "*.json", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file));
        }

        var usage = repository.Run("--help").Error;
        var pages = string.Join('\n', Pages.Select(path => File.ReadAllText(Path.Combine(top, path))));
        foreach (var command in System.Text.RegularExpressions.Regex.Matches(pages, "`diffra ([a-z]+)").Select(match => match.Groups[1].Value).Distinct())
        {
            Check.Contains($"  {command}", usage);
        }

        var tools = Ask(repository, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")[0].GetProperty("result").GetProperty("tools").EnumerateArray().Select(tool => tool.GetProperty("name").GetString()!);
        foreach (var tool in tools)
        {
            Check.Contains($"`{tool}`", pages);
        }
    }

    // Two commits, the first with its record stored, and the second recorded but not yet compared.
    private static Repository Prepared()
    {
        var repository = new Repository();
        repository.Write("diffra.yml", Root);
        repository.Write("src/a.cs", "class A;");
        repository.Commit("one");
        repository.Record(["size", "--value", "1"]);
        var ran = repository.Run("compare", "--store", "--branch", "main", "-o", Path.Combine(".git", "first"));
        Check.Equal(0, ran.Code, ran.Error);
        repository.Commit("two");
        repository.Record(["size", "--value", "9"]);
        repository.Environment.Remove("DIFFRA_JOB");
        return repository;
    }

    private static string Call(string tool, string arguments) => $$"""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"arguments":{{arguments}},"name":"{{tool}}"} }""";

    private static List<JsonElement> Ask(Repository repository, params string[] requests)
    {
        var ran = repository.Feed(string.Join('\n', requests) + "\n", "mcp");
        Check.Equal(0, ran.Code, ran.Error);
        return [.. ran.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonDocument.Parse(line).RootElement)];
    }

    private static string Said(JsonElement answer) => answer.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
}
