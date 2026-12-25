using System.Text.Json;
using Diffra.Engine;
using Diffra.Testing;

namespace Diffra.Cli.Tests;

/// <summary>The commands a repository runs, from <c>init</c> to <c>trend</c>, each as its own process.</summary>
public static class CommandTests
{
    private const string RootFile = """
        schema: https://diffra.net/schemas/root-file-v1.schema.json
        datasets:
          warnings:
            type: count
            unit: warnings
            from: { value: true }
            rules: { strict: { check: { fail: { above: 5 } }, versus: { needs-review: { increase: { above: 1 } } } } }
          lines:
            type: diffra/table@1
            from: { lines: "src/**" }
          nightly:
            type: count
            workflow: nightly.yml
            from: { value: true }
        projects:
          main:
            datasets: { warnings: strict, lines: null, nightly: null }
        """;

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("commands")
            .Test("init writes a root file that check accepts", Init)
            .Test("check says what is wrong", Checks)
            .Test("convert and converters need no root file", Converts)
            .Test("compare judges a change against the stored history", Compares)
            .Test("compare joins the records of two workflows", Workflows)
            .Test("history and trend read what was stored", Reads)
            .Test("show writes a stored result in any format", Shows)
            .Test("wrong arguments exit 2 with the usage", Refuses)
            .Test("present serve runs the program that has the web server", Serves);
    }

    private static void Init()
    {
        using var repository = new Repository();
        repository.Write("src/a.csproj", "<Project/>");
        repository.Write("src/a.cs", "class A;");
        repository.Write(".github/workflows/ci.yml", "on: push\njobs: {}\n");
        repository.Commit("one");
        var ran = repository.Run("init");
        Check.Equal(0, ran.Code, ran.Error);
        Check.Contains("tests needs: dotnet test --logger trx", ran.Output);
        ran = repository.Run("check");
        Check.Equal(0, ran.Code, ran.Output + ran.Error);
        Check.Contains("is valid: 5 datasets.", ran.Output);
        Check.Equal(2, repository.Run("init").Code, "a root file is not replaced by accident");
        Check.Equal(0, repository.Run("init", "--force", "--project", "core").Code);
    }

    private static void Checks()
    {
        using var repository = new Repository();
        repository.Write("diffra.yml", RootFile.Replace("above: 5", "above: 5KiB", StringComparison.Ordinal));
        var ran = repository.Run("check");
        Check.Equal(2, ran.Code);
        Check.Contains("5KiB", ran.Error);
        repository.Write("diffra.yml", RootFile.Replace(", nightly: null", string.Empty, StringComparison.Ordinal));
        ran = repository.Run("check");
        Check.Equal(2, ran.Code);
        Check.Contains("No project selects dataset 'nightly'", ran.Output);
        ran = repository.Run("check", "--json");
        Check.Equal(1, JsonDocument.Parse(ran.Output).RootElement.GetProperty("problems").GetArrayLength());
    }

    private static void Converts()
    {
        using var repository = new Repository();
        repository.Write("out/junit.xml", """<testsuite name="s"><testcase classname="c" name="t" time="1"/></testsuite>""");
        var ran = repository.Run("convert", "junit", "out/*.xml");
        Check.Equal(0, ran.Code, ran.Error);
        var result = JsonDocument.Parse(ran.Output).RootElement;
        Check.Equal("diffra/test-results@1", result.GetProperty("type").GetString());
        Check.Equal(1, result.GetProperty("data").GetProperty("results").EnumerateObject().Count());
        Check.Equal(1, repository.Run("convert", "junit", "none/*.xml").Code);
        Check.Contains("choose one with --type", repository.Run("convert", "files", "out/*").Error);
        Check.Contains("SARIF 2.1.0", repository.Run("converters", "--type", "diffra/findings@1").Output);
        Check.Equal(2, repository.Run("converters", "--type", "nothing").Code);
    }

    private static void Compares()
    {
        using var repository = Start(out _);
        var ran = repository.Run("compare", "--workflow", "ci.yml", "--store");
        Check.Equal(0, ran.Code, ran.Error);
        Check.Contains("Not compared.", ran.Output);
        repository.Commit("no record");
        repository.Write("src/b.cs", "class B;\n");
        repository.Commit("worse");
        repository.Record(["warnings", "--value", "4"], ["lines"]);
        ran = repository.Run("compare", "--workflow", "ci.yml", "--store", "--fail-on", "fail");
        Check.Equal(0, ran.Code, ran.Error);
        Check.Contains("1 commit further back than wanted", ran.Output);
        Check.Contains("needs-review warnings: 2 → 4 (+100%)", ran.Output);
        Check.Absent("nightly", ran.Output);

        repository.Commit("over");
        repository.Record(["warnings", "--value", "6"], ["lines"]);
        ran = repository.Run("compare", "--workflow", "ci.yml", "--fail-on", "fail", "--json");
        Check.Equal(3, ran.Code, ran.Output);
        var result = ResultJson.Read(File.ReadAllBytes(Path.Combine(repository.Root, ".git", "diffra", "run", "result", "result.json")));
        Check.Equal(PointKind.Parent, result.Point.Kind);
        Check.Equal("fail", result.Findings[0].Status);
        Check.Equal(ran.Output.Trim(), ResultJson.Write(result).Trim(), "--json prints the file");
        Check.Contains("2 of 2 commits", repository.Run("history", "list").Output);
    }

    private static void Workflows()
    {
        using var repository = Start(out _);
        repository.Run("compare", "--workflow", "ci.yml", "--store", "-o", "ci");
        repository.Record(["nightly", "--value", "1"]);
        var ran = repository.Run("compare", "--workflow", "nightly.yml", "--store", "-o", "nightly");
        Check.Equal(0, ran.Code, ran.Error);
        var result = ResultJson.Read(File.ReadAllBytes(Path.Combine(repository.Root, "nightly", "result.json")));
        Check.Equal("ci.yml nightly.yml", string.Join(' ', result.Workflows.Order(StringComparer.Ordinal)));
        Check.Equal(3, result.Datasets.Count);
        Check.Contains("ci.yml,nightly.yml", repository.Run("history", "list").Output);
    }

    private static void Reads()
    {
        using var repository = Start(out var first);
        repository.Run("compare", "--store");
        for (var value = 3; value < 6; value++)
        {
            repository.Commit("change " + value);
            repository.Record(["warnings", "--value", $"{value}"], ["lines"]);
            repository.Run("compare", "--store");
        }

        Check.Contains("warnings  ▁▃▆█  2 → 5  (4 commits)", repository.Run("trend", "warnings").Output);
        Check.Equal(5, repository.Run("trend", "warnings", "--format", "csv").Output.Trim().Split('\n').Length);
        Check.Equal(2, JsonDocument.Parse(repository.Run("trend", "warnings", "--from", "HEAD~2", "--format", "json").Output).RootElement[0].GetProperty("points").GetArrayLength());
        Check.Contains($"\"commit\":\"{first}\"", repository.Run("history", "show", first[..8]).Output);
        Check.Contains("Copied 4 records", repository.Run("history", "export", "copy").Output);
        repository.Write("records.ndjson", string.Join('\n', Directory.GetFiles(Path.Combine(repository.Root, "copy"), "*.json", SearchOption.AllDirectories).Where(path => Path.GetFileName(path) != "index.json").Select(path => File.ReadAllText(path).ReplaceLineEndings(" "))) + "\n");
        Check.Contains("Added 4 records", repository.Run("history", "add", "records.ndjson", "--history-dir", "lines").Output);
        Check.Contains("Deleted the records of 3 commits", repository.Run("history", "prune", "--keep", "1", "--history-dir", "copy").Output);
        Check.Contains("4 of 4 commits", repository.Run("history", "list").Output);
        Check.Contains("from 4 records", repository.Run("history", "rebuild").Output);
    }

    private static void Shows()
    {
        using var repository = Start(out _);
        repository.Run("compare", "--store");
        repository.Commit("over");
        repository.Record(["warnings", "--value", "9"], ["lines"]);
        repository.Run("compare", "-o", "result", "--download", "gh run download 1");
        Check.Equal("agent.md badge.svg codequality.json comment.md diffra.sarif junit.xml metrics.txt record.json report.html result.json result.txt shields.json summary.md", string.Join(' ', Directory.GetFiles(Path.Combine(repository.Root, "result")).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        Check.Contains("`gh run download 1`", File.ReadAllText(Path.Combine(repository.Root, "result", "comment.md")));
        Check.Contains("attention: act", repository.Run("show", "result", "--format", "agent").Output);
        Check.Contains("### Needs action", repository.Run("show", "result/result.json", "--format", "comment", "--link", "https://example.com/r").Output);
        Check.Contains("comment.md", repository.Run("show", "--formats").Output);
        Check.Equal(2, repository.Run("show", "result", "--format", "pdf").Code);
        Check.Equal(1, repository.Run("show", "none.json").Code);
    }

    private static void Serves()
    {
        using var repository = new Repository();
        repository.Environment["DIFFRA_SERVE"] = Path.Combine(repository.Root, "nothing");
        var ran = repository.Run("present", "serve", "bundle");
        Check.Equal(1, ran.Code);
        Check.Contains("Install it with: dotnet tool install --global Diffra.Serve", ran.Error);
        repository.Environment["DIFFRA_SERVE"] = Repository.Program.Replace("Cli", "Serve", StringComparison.Ordinal);
        ran = repository.Run("present", "serve", "bundle");
        Check.Equal(2, ran.Code, "the server's own exit code");
        Check.Contains("Bundle directory not found", ran.Error);
    }

    private static void Refuses()
    {
        using var repository = Start(out _);
        foreach (var arguments in new[] { "compare --nope", "compare --commit", "compare --commit nothing", "history", "history show", "trend unknown", "trend --commits 0", "convert junit", "compare --fail-on sometimes", "history list --history-branch a..b", "compare --base HEAD --target main" })
        {
            var ran = repository.Run(arguments.Split(' '));
            Check.Equal(2, ran.Code, arguments + ran.Error);
            Check.Contains("Usage: ", ran.Error);
        }

        Check.Equal(0, repository.Run("compare", "--help").Code);
    }

    private static Repository Start(out string commit)
    {
        var repository = new Repository();
        repository.Write("diffra.yml", RootFile);
        repository.Write("src/a.cs", "class A;\n");
        commit = repository.Commit("one");
        repository.Record(["warnings", "--value", "2"], ["lines"]);
        return repository;
    }
}
