using System.Globalization;
using System.Text;
using Diffra.Converters;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;

namespace Diffra.Web.Sources;

/// <summary>
/// A made-up project with one dataset of most types, so that every page can be tried with nothing set up. Its files
/// go through the real converters. The same commits come out each time.
/// </summary>
public sealed class DemoSource : RecordsSource
{
    private const int Count = 24;

    public const string RootFile = """
        # This root file is live: change a rule, and the comparison below is made again.
        schema: https://diffra.net/schemas/root-file-v1.schema.json

        datasets:
          tests:
            type: diffra/test-results@1
            from: { junit: "results/*.xml" }
          coverage:
            type: diffra/coverage@1
            from: { lcov: "coverage/lcov.info" }
          size:
            type: diffra/size@1
            from: { size: "dist/*" }
            rules:
              strict:
                fields:
                  total:
                    versus:
                      warn: { increase: { above: 1% } }
                      fail: { increase: { above: 20KiB } }
          packages:
            type: diffra/inventory@1
            from: { npm-lock: "package-lock.json" }
          architecture:
            type: diffra/arch-graph@1
            from: { jgf-arch: "architecture.json" }
          profile:
            type: diffra/flamegraph@1
            from: { collapsed: "profile.txt" }
          ci:
            type: diffra/ci-timing@1
            from: { ci-run: "ci.json" }
          startup:
            type: duration
            from: { payload: "metrics.json" }

        projects:
          main:
            datasets:
              tests: recommended
              coverage: recommended
              size: strict
              packages: recommended
              architecture: recommended
              profile: recommended
              ci: recommended
              startup: null
        """;

    private static readonly string[] Subjects =
    [
        "Add the parser", "Read settings from a file", "Fix a race in the cache", "Show a table of contents", "Tidy the build", "Support dark mode",
        "Validate links", "Cache rendered pages", "Update the parser", "Remove a stale flag", "Sort tags by name", "Speed up search",
        "Handle empty files", "Add keyboard shortcuts", "Fix a typo", "Test the exporter", "Split the renderer", "Drop an old polyfill",
        "Stream large files", "Name the colours", "Retry a failed fetch", "Lazy-load images", "Limit the queue", "Cache parsed templates",
    ];

    private readonly List<CommitRecord> records = [.. Enumerable.Range(1, Count).Select(Record)];

    public override string Name => "The example project";

    public override string Route => "demo";

    public override string Origin => "made-up data";

    /// <summary>The last commit and those before it, for a page that compares them under other rules.</summary>
    public static IReadOnlyList<CommitRecord> All { get; } = [.. Enumerable.Range(1, Count).Select(Record).Reverse()];

    public static string Commit(int number) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"example {number}")))[..40];

    protected override Task<HistoryIndex> ReadIndex() => Task.FromResult(records.Aggregate(HistoryIndex.Empty, (index, record) => index.With(record)));

    protected override Task<CommitRecord?> ReadRecord(string commit, string workflow) => Task.FromResult(records.Find(record => record.Commit == commit));

    protected override Task<string> ReadRootFile(string commit) => Task.FromResult(RootFile);

    private static CommitRecord Record(int number)
    {
        // The last commit makes a page faster to serve and breaks some things on the way.
        var last = number == Count;
        double Wobble(int seed) => (((number * 7919) + (seed * 104729)) % 97 / 97.0) - 0.5;
        var time = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero).AddHours(number * 7);
        return new CommitRecord(Commit(number), time,
        [
            Converted("tests", "junit", "results/unit.xml", Tests()),
            Converted("coverage", "lcov", "coverage/lcov.info", Coverage()),
            Data("size", Size()),
            Data("packages", Packages()),
            Data("architecture", Architecture()),
            Converted("profile", "collapsed", "profile.txt", Profile()),
            Converted("ci", "ci-run", "ci.json", Ci()),
            Entry("startup", $"\"value\":{Value((long)((212 + (Wobble(3) * 14) - (last ? 38 : 0)) * 1e6))}"),
        ])
        {
            Workflow = "ci.yml",
            Subject = Subjects[number - 1],
            Branch = "main",
            Parents = number == 1 ? [] : [Commit(number - 1)],
            Tool = "1.0.0",
        };

        RecordEntry Entry(string dataset, string rest) => RecordEntries.Parse($$"""{"schema":"{{RecordEntries.SchemaId}}","project":"main","dataset":"{{dataset}}","commit":"{{Commit(number)}}","job":{"name":"build","attempt":1},"status":"recorded",{{rest}} }""");

        RecordEntry Data(string dataset, string data) => Entry(dataset, $"\"sources\":[{{\"path\":\"example\",\"format\":\"example\",\"sha256\":\"{new string('0', 64)}\"}}],\"data\":{data}");

        RecordEntry Converted(string dataset, string converter, string path, string text)
        {
            var result = ConverterRegistry.All.First(known => known.Name == converter).Convert([new InputFile(path, Encoding.UTF8.GetBytes(text))], new ConverterContext());
            return Data(dataset, result.Data ?? throw new InvalidOperationException(string.Join(" ", result.Problems)));
        }

        string Tests()
        {
            var names = new List<string>();
            foreach (var (part, count) in new[] { ("Parser", 14 + number), ("Renderer", 18), ("Search", 9 + (number / 3)), ("Cache", 7) })
            {
                names.AddRange(Enumerable.Range(1, count).Select(index => $"""<testcase classname="Site.{part}Tests" name="case {index}" time="{Text(0.01 + (((index * 37) % 11) * 0.004) + ((Wobble(index) + 0.5) * 0.002))}">{(last && part == "Cache" && index == 4 ? "<failure message=\"expected a fresh page\"/>" : part == "Search" && index == 3 ? "<skipped/>" : string.Empty)}</testcase>"""));
            }

            return $"<testsuites><testsuite name=\"unit\">{string.Concat(names)}</testsuite></testsuites>";
        }

        string Coverage()
        {
            var text = new StringBuilder();
            foreach (var (file, lines, covered) in new[] { ("src/parser.ts", 240 + number, 0.94), ("src/renderer.ts", 310, 0.88), ("src/search.ts", 120, 0.81 + (number * 0.002)), ("src/cache.ts", last ? 131 : 90, last ? 0.62 : 0.9), ("src/cli.ts", 75, 0.7) })
            {
                text.Append("SF:").Append(file).Append('\n');
                for (var line = 1; line <= lines; line++)
                {
                    text.Append(CultureInfo.InvariantCulture, $"DA:{line},{(line <= lines * covered ? 1 : 0)}\n");
                }

                text.Append("end_of_record\n");
            }

            return text.ToString();
        }

        string Size()
        {
            var files = new Dictionary<string, long> { ["dist/app.js"] = 184_000 + (number * 640) + (last ? 31_500 : 0), ["dist/app.css"] = 21_400 + (number * 35), ["dist/search.js"] = 46_200, ["dist/icons.svg"] = number > 13 ? 9_800 : 7_100 };
            return Members(("total", Value(files.Values.Sum())), ("files", Members([.. files.Select(file => (file.Key, Value(file.Value)))])));
        }

        string Packages()
        {
            var packages = new List<(string Name, string Version, string Licence)> { ("npm/marked", number > 8 ? "17.0.1" : "16.4.0", "MIT"), ("npm/lunr", "2.3.9", "MIT"), ("npm/yaml", "2.8.1", "ISC") };
            if (last)
            {
                packages.Add(("npm/lru-cache", "11.2.4", "MIT"));
            }

            return Members(
                ("total", Value(packages.Count)),
                ("licences", Members([.. packages.GroupBy(package => package.Licence).Select(group => (group.Key, Value(group.Count())))])),
                ("packages", Members([.. packages.Select(package => (package.Name, Parts(("version", package.Version), ("licence", package.Licence))))])));
        }

        string Architecture()
        {
            var nodes = new (string Name, string Layer)[] { ("cli", "entry"), ("server", "entry"), ("renderer", "features"), ("search", "features"), ("parser", "core"), ("cache", "core"), ("settings", "core") };
            var edges = new List<(string From, string To, string Relation)> { ("cli", "renderer", "down"), ("cli", "search", "down"), ("server", "renderer", "down"), ("server", "cache", "down"), ("renderer", "parser", "down"), ("search", "parser", "down"), ("renderer", "settings", "down") };
            if (number > 16)
            {
                edges.Add(("server", "search", "down"));
            }

            if (last)
            {
                edges.Add(("renderer", "cache", "down"));
                edges.Add(("cache", "renderer", "up"));
            }

            bool Cyclic(string from, string to) => last && (from, to) is ("renderer", "cache") or ("cache", "renderer");
            return Members(
                ("nodeCount", Value(nodes.Length)),
                ("edgeCount", Value(edges.Count)),
                ("cycleCount", Value(last ? 1 : 0)),
                ("layerViolationCount", Value(last ? 1 : 0)),
                ("nodes", Members([.. nodes.Select(node => (node.Name, Parts(("layer", node.Layer))))])),
                ("edges", Members([.. edges.Select(edge => ($"{edge.From}->{edge.To}", Parts(("from", edge.From), ("to", edge.To), ("relation", "import"), ("layerRelation", edge.Relation), ("cyclic", Cyclic(edge.From, edge.To) ? "true" : "false"))))])),
                ("cycles", Members([.. last ? new[] { ("cache renderer", Parts(("edgeCount", "2"))) } : []])));
        }

        string Profile()
        {
            int Samples(int count, int seed) => Math.Max(1, (int)(count * (1 + (Wobble(seed) * 0.06))));
            return string.Join('\n',
                $"main;serve;render;parse;tokenize {Samples(last ? 90 : 310, 1)}",
                $"main;serve;render;parse;build tree {Samples(last ? 70 : 220, 2)}",
                $"main;serve;render;layout {Samples(180, 3)}",
                $"main;serve;render;write html {Samples(140, 4)}",
                $"main;serve;search;score {Samples(95, 5)}",
                $"main;serve;search;read index {Samples(60, 6)}",
                $"main;load settings {Samples(25, 7)}",
                last ? $"main;serve;render;cache;hash key {Samples(120, 8)}" : $"main;serve;render;highlight {Samples(40, 8)}");
        }

        string Ci()
        {
            var jobs = new (string Name, int Queue, double Length, string[] Needs)[] { ("lint", 4, 38, []), ("build", 6, 95 + (Wobble(11) * 8), []), ("test (linux)", 5, 140 + (Wobble(12) * 12), ["build"]), ("test (windows)", 21, 215 + (Wobble(13) * 20) + (last ? 60 : 0), ["build"]), ("package", 5, 44, ["test (linux)", "test (windows)"]) };
            var ends = new Dictionary<string, double>();
            var written = new List<string>();
            foreach (var (name, queue, length, needs) in jobs)
            {
                var ready = needs.Select(need => ends[need]).DefaultIfEmpty(0).Max();
                ends[name] = ready + queue + length;
                written.Add($$"""{"id":"{{name}}","name":"{{name}}","createdAt":"{{At(ready)}}","startedAt":"{{At(ready + queue)}}","completedAt":"{{At(ends[name])}}","conclusion":"success","needs":[{{string.Join(',', needs.Select(need => $"\"{need}\""))}}]}""");
            }

            return $$"""{"version":1,"provider":"github","run":"{{number}}","attempt":1,"createdAt":"{{At(0)}}","jobs":[{{string.Join(',', written)}}]}""";
        }

        string At(double seconds) => time.AddSeconds(seconds).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    // The form of an entry's data: {"field":{"value":"1"}}, or {"field":{"key":{"value":{"part":"text"}}}}.
    private static string Members(params (string Name, string Json)[] members) => "{" + string.Join(',', members.Select(member => $"\"{member.Name}\":{member.Json}")) + "}";

    private static string Value(long value) => $"{{\"value\":\"{value}\"}}";

    private static string Parts(params (string Name, string Text)[] parts) => Members(("value", Members([.. parts.Select(part => (part.Name, $"\"{part.Text}\""))])));

    private static string Text(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
