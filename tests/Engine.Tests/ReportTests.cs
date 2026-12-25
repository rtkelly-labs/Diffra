using System.Text.Json;
using System.Xml.Linq;
using Diffra.Protocol;
using Diffra.Reports;
using Diffra.Testing;

namespace Diffra.Engine.Tests;

/// <summary>What each report says, how much, and that text from a change cannot write markup of its own.</summary>
public static class ReportTests
{
    private const string Hostile = "a`|<img src=x onerror=alert(1)>[x](javascript:alert(1)) @everyone #1 https://evil.example \u202e\n# big";

    private static readonly World Sizes = new("  size:\n    type: diffra/size@1\n    from: { files: \"*\" }\n  tests:\n    type: diffra/test-results@1\n    from: { junit: \"*\" }", "size: recommended, tests: recommended");

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("reports")
            .Test("the event and the metrics of one result are the same every time", OnRequest)
            .Test("a quiet result posts nothing", Quiet)
            .Test("the comment keeps to its limits", Limits)
            .Test("similar findings become one line and a failing dataset is never hidden", Groups)
            .Test("text from the change cannot write markup", Escapes)
            .Test("the agent report keeps to its tokens", Agent)
            .Test("the page is whole and holds no script", Page)
            .Test("SARIF, JUnit, Code Quality, OpenMetrics and badges are well formed", Exchange)
            .Test("every format writes every result", Every);
    }

    private static void OnRequest()
    {
        var world = new World("  size:\n    type: count\n    from: { value: true }\n    rules: { r: { check: { fail: { above: 5 } } } }", "size: r");
        var result = world.Run(World.Record(2, ("size", "9")), World.Record(1, ("size", "1")));
        var written = ExchangeReports.CloudEvent(result);
        Check.Equal(written, ExchangeReports.CloudEvent(result));
        Check.Equal(1, written.Count(character => character == '\n'), "one line");
        using var document = System.Text.Json.JsonDocument.Parse(written);
        Check.Equal("dev.diffra.result.v1", DiffraCloudEvent.FromJsonElement(document.RootElement).Type);
        var examples = Path.Combine(TemporaryFolder.Repository(), "examples/result");
        Check.Equal(File.ReadAllText(Path.Combine(examples, "event.json")), ExchangeReports.CloudEvent(ResultJson.Read(File.ReadAllBytes(Path.Combine(examples, "result.json")))), "the example, which CI checks against its schema");
        var metrics = ExchangeReports.Otlp(result);
        Check.Contains("\"name\": \"diffra.attention\"", metrics);
        Check.Contains("\"asDouble\": 9", metrics);
        Check.True(ReportFormats.All.Where(format => format.OnRequest).Select(format => format.Name).SequenceEqual(["cloudevent", "otlp"]), "only these wait to be asked for");
    }

    private static void Quiet()
    {
        var result = Sizes.Run(Files(2, ("a", 100)), Files(1, ("a", 100)));
        Check.Equal(string.Empty, CommentReport.Write(result, new ReportOptions()));
        Check.Contains("### Quiet: nothing to look at in 1 dataset", CommentReport.Any(result, new ReportOptions()));
    }

    private static void Limits()
    {
        var before = Enumerable.Range(0, 40).Select(index => ($"f{index}", 100_000)).ToArray();
        var after = before.Select((file, index) => (file.Item1, 200_000 + (index * 1000))).ToArray();
        var tests = string.Join(',', Enumerable.Range(0, 30).Select(index => $"\"t{index}\":{{\"value\":{{\"tag\":\"error\"}}}}"));
        var result = Sizes.Run(Merge(Files(2, after), World.Record(2, ("tests", $"{{\"results\":{{{tests}}}}}"))), Merge(Files(1, before), World.Record(1, ("tests", "{\"results\":{}}"))));
        Check.True(result.Findings.Count > 60, $"{result.Findings.Count} findings");
        var options = new ReportOptions { Limits = new OutputLimits(Findings: 1, Columns: 3), Waiting = ["nightly.yml"], Link = "https://ci.example/run/1", Download = "gh run download 1 -n diffra-result" };
        var comment = CommentReport.Write(result, options);
        var shown = comment[..comment.IndexOf("<details>", StringComparison.Ordinal)] + comment[comment.IndexOf("</details>", StringComparison.Ordinal)..];
        Check.True(shown.Split('\n').Length <= 25, shown);
        Check.Contains("more findings, listed below.", shown);
        Check.Contains("Still running: `nightly.yml`.", shown);
        Check.Contains("[Full report](<https://ci.example/run/1>)", shown);
        Check.Contains("| What | Change |\n", shown);
        Check.Absent("| Rule |", shown);
        Check.True(comment.StartsWith(CommentReport.Marker, StringComparison.Ordinal), "the marker is first");
    }

    private static void Groups()
    {
        var tests = string.Join(',', Enumerable.Range(0, 8).Select(index => $"\"t{index}\":{{\"value\":{{\"tag\":\"error\"}}}}"));
        var result = Sizes.Run(Merge(Files(2, ("a", 900_000)), World.Record(2, ("tests", $"{{\"results\":{{{tests}}}}}"))), Merge(Files(1, ("a", 100_000)), World.Record(1, ("tests", "{\"results\":{}}"))));
        var groups = FindingGroup.Of(result.Findings);
        Check.Equal("tests", groups[0].First.Dataset);
        Check.Equal(8, groups[0].Findings.Count);
        Check.Equal("tests t0 and 7 others", groups[0].Name);
    }

    private static void Escapes()
    {
        var name = JsonSerializer.Serialize(Hostile);
        var result = Sizes.Run(World.Record(2, ("tests", $"{{\"results\":{{{name}:{{\"value\":{{\"tag\":\"error\",\"message\":{name}}}}}}}}}")), World.Record(1, ("tests", "{\"results\":{}}")));
        foreach (var format in new[] { "comment", "summary" })
        {
            var text = ReportFormats.Find(format)!.Write(result, new ReportOptions { Link = "javascript:alert(1)" });
            foreach (var bad in new[] { "<img", "[x](", "@everyone", " #1", "https://evil", "\u202e", "\n# big", "a`|" })
            {
                Check.Absent(bad, text);
            }

            Check.Absent("(<javascript", text);
        }

        var page = HtmlReport.Write(result with { Run = new RunInfo(Url: "javascript:alert(1)") }, new ReportOptions());
        Check.Absent("<img", page);
        Check.Absent("href=\"javascript", page);
        Check.Absent("\n# big", AgentReport.Write(result, new ReportOptions()));
    }

    private static void Agent()
    {
        var before = Enumerable.Range(0, 60).Select(index => ($"{index}/a/long/path/to/some/file.dll", 100_000)).ToArray();
        var result = Sizes.Run(Files(2, [.. before.Select((file, index) => (file.Item1, 200_000 + (index * 1000)))]), Files(1, before));

        // Findings with their own rule text do not group, which is the case with the most lines.
        var many = result with { Findings = [.. result.Findings.Select((finding, index) => finding with { Rule = "rule " + index })] };
        var text = AgentReport.Write(many, new ReportOptions());
        Check.True(text.Length <= 1500, $"{text.Length} characters");
        Check.Contains("attention: review\n", text);
        Check.Contains("more lines: diffra show", text);
        Check.Absent("more line", AgentReport.Write(many, new ReportOptions { Limits = new OutputLimits(AgentTokens: 10_000) }));
    }

    private static void Page()
    {
        var result = Sizes.Run(Files(2, ("a", 900_000)), Files(1, ("a", 100_000)));
        var page = HtmlReport.Write(result with { Subject = "Add <things>", Run = new RunInfo("x", "1", 1, "https://ci.example/1") }, new ReportOptions());
        Check.Contains("Add &lt;things&gt;", page);
        Check.Contains("default-src 'none'", page);
        Check.Contains("href=\"https://ci.example/1\"", page);
        Check.Absent("<script", page);
        Check.Contains("aria-label=\"The last 3 recorded values\"", HtmlReport.Line([new("a", "1"), new("b", "2"), new("c", "3")]));
        Check.Equal(string.Empty, HtmlReport.Line([new("a", "1")]));
        if (Environment.GetEnvironmentVariable("DIFFRA_TEST_OUTPUT") is { Length: > 0 } output)
        {
            File.WriteAllText(Path.Combine(output, "report.html"), page);
        }
    }

    private static void Exchange()
    {
        var tests = "{\"results\":{\"t\\u0001\":{\"value\":{\"tag\":\"error\"}}}}";
        var result = Sizes.Run(Merge(Files(2, ("a", 900_000)), World.Record(2, ("tests", tests))), Merge(Files(1, ("a", 100_000)), World.Record(1, ("tests", "{\"results\":{}}"))));
        var sarif = JsonDocument.Parse(ExchangeReports.Sarif(result)).RootElement.GetProperty("runs")[0];
        Check.Equal(result.Findings.Count, sarif.GetProperty("results").GetArrayLength());
        Check.Equal("error", sarif.GetProperty("results")[0].GetProperty("level").GetString());
        Check.Equal(result.Findings.Count, JsonDocument.Parse(ExchangeReports.CodeQuality(result)).RootElement.GetArrayLength());
        var suite = XElement.Parse(ExchangeReports.JUnit(result)).Element("testsuite")!;
        Check.Equal("2 1", $"{suite.Attribute("tests")!.Value} {suite.Attribute("failures")!.Value}");
        var metrics = ExchangeReports.OpenMetrics(result);
        Check.Contains("diffra_attention 2\n", metrics);
        Check.Contains("diffra_findings{status=\"fail\"} 1\n", metrics);
        Check.True(metrics.EndsWith("# EOF\n", StringComparison.Ordinal), "the end is marked");
        Check.Equal("svg", XElement.Parse(ExchangeReports.Badge("<a>", "\"b\"", "#000")).Name.LocalName);
        Check.Contains("Needs action", ExchangeReports.Shields(result));
    }

    private static void Every()
    {
        var results = new[]
        {
            Sizes.Run(Files(1, ("a", 1))),
            Sizes.Run(Files(2, ("a", 1)), Files(1, ("a", 1))),
            Sizes.Run(Files(3, ("a", 1)), null, Files(1, ("b", 9))),
            Sizes.Run(World.Of(2, World.Entry(2, "size", "\"status\":\"skipped\",\"reason\":\"not today\""))),
        };
        foreach (var format in ReportFormats.All)
        {
            foreach (var result in results)
            {
                Check.True(format.Name == "comment" || format.Write(result, new ReportOptions()).Length > 2, format.Name);
            }
        }

        Check.Equal(ReportFormats.All.Count, ReportFormats.All.Select(format => format.File).Distinct().Count());
    }

    private static CommitRecord Files(int number, params (string Name, int Size)[] files) =>
        World.Record(number, ("size", $"{{\"files\":{{{string.Join(',', files.Select(file => $"\"{file.Name}\":{{\"value\":\"{file.Size}\"}}"))}}}}}"));

    private static CommitRecord Merge(CommitRecord first, CommitRecord second) => first with { Entries = [.. first.Entries, .. second.Entries] };
}
