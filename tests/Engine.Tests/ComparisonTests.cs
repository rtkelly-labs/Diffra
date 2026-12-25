using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Engine.Tests;

/// <summary>Finding the comparison point, matching keys and dimensions, and what a result says when it cannot compare.</summary>
public static class ComparisonTests
{
    private const string Size = "  size:\n    type: diffra/size@1\n    from: { files: 'x' }\n    rules:\n      r: { fields: { files: { versus: { fail: { increase: { above: 0B } } }, keys: { added: warn, removed: warn } } } }\n";

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Comparison")
            .Test("the nearest recorded commit is used, and the distance stated", Point)
            .Test("with no record in the window nothing is attributed", NoPoint)
            .Test("a dataset only an older commit recorded is compared with that one", OlderDataset)
            .Test("a key a budget dropped is neither added nor removed", Truncated)
            .Test("each dimension value is compared with itself", Dimensions)
            .Test("a dataset with no rules is shown, and one finding says it changed", NoRules)
            .Test("skipped, failed and missing datasets are told apart", States)
            .Test("a dataset missing because it was rejected is one finding, with the reason", RejectedOnce)
            .Test("a changed root file is said first", Inputs)
            .Test("flame graphs are compared by share of samples", Flames)
            .Test("package versions, licences and totals", Packages)
            .Test("a result is the same however the entries are ordered", Deterministic);
    }

    private static string Files(params string[] files) => World.Keyed("files", files);

    private static void Point()
    {
        var world = new World(Size, "size: r");
        var result = world.Run(World.Record(9, ("size", Files("a=2"))), null, null, World.Record(3, ("size", Files("a=1"))), World.Record(2, ("size", Files("a=9"))));
        Check.Equal("fail a: 1 B → 2 B (+100%)", World.Lines(result));
        Check.Equal(new ComparisonPoint(PointKind.Ancestor, World.Commit(3), 2), result.Point);
        Check.Equal(new WindowInfo(4, 2), result.Window);
        Check.Equal(PointKind.MergeBase, world.Run(World.Record(2, ("size", Files())), World.Record(1, ("size", Files()))).Point.Kind);
    }

    private static void NoPoint()
    {
        var result = new World(Size, "size: r").Run(World.Record(2, ("size", Files("a=1"))), null, null);
        Check.Equal(PointKind.None, result.Point.Kind);
        Check.Equal("inconclusive: None of the 2 commits before this one has a record, so no change can be attributed.", World.Lines(result));
        Check.Equal("new", result.Datasets[0].State);
        Check.Equal(AttentionLevel.Review, result.Attention);
    }

    private static void OlderDataset()
    {
        var world = new World(Size + "  n:\n    type: count\n    unit: x\n    from: { value: given }\n    rules: { r: { versus: { fail: { increase: { above: 0 } } } } }\n", "size: r, n: r");
        var result = world.Run(World.Record(4, ("size", Files("a=1")), ("n", "2")), World.Record(3, ("size", Files("a=1"))), null, World.Record(1, ("n", "1")));
        Check.Equal("fail: 1 → 2 (+100%)", World.Lines(result));
        Check.Contains("2 commits back", string.Join(' ', result.Datasets.Single(dataset => dataset.Name == "n").Notes));
        Check.Equal(0, result.Datasets.Single(dataset => dataset.Name == "size").Notes.Count);
    }

    private static void RejectedOnce()
    {
        var record = World.Record(2, ("size", Files("a=1"))) with
        {
            Findings =
            [
                new MergeFinding(MergeFindingKind.NotCollected, "main/n was not collected."),
                new MergeFinding(MergeFindingKind.NotCollected, "main/other was not collected."),
                new MergeFinding(MergeFindingKind.Rejected, "main/n was rejected in job 'j' attempt 1: No file matches 'x'."),
                new MergeFinding(MergeFindingKind.Rejected, "main/size was rejected in job 'k' attempt 1: broken."),
            ],
        };
        Check.Equal(
            "changed: main/size was rejected in job 'k' attempt 1: broken.\nwarn: main/n was rejected in job 'j' attempt 1: No file matches 'x'.\nwarn: main/other was not collected.",
            string.Join('\n', World.Lines(new World(Size, "size: r").Run(record, World.Record(1, ("size", Files("a=1"))))).Split('\n').Order(StringComparer.Ordinal)));
    }

    private static CommitRecord Cut(int number, string files) =>
        World.Of(number, World.Entry(number, "size", $"\"status\":\"recorded\",\"sources\":[{{\"path\":\"a\",\"format\":\"x\",\"sha256\":\"{new string('0', 64)}\"}}],\"data\":{files},\"truncated\":{{\"files\":3}}"));

    private static void Truncated()
    {
        var world = new World(Size, "size: r");
        Check.Equal(string.Empty, World.Lines(world.Run(Cut(2, Files("a=1")), World.Record(1, ("size", Files("a=1", "b=1"))))));
        Check.Equal(string.Empty, World.Lines(world.Run(World.Record(2, ("size", Files("a=1", "b=1"))), Cut(1, Files("a=1")))));
        Check.Equal("warn b: added: 1 B", World.Lines(world.Run(World.Record(2, ("size", Files("a=1", "b=1"))), World.Record(1, ("size", Files("a=1"))))));
    }

    private static void Dimensions()
    {
        var world = new World("  n:\n    type: count\n    unit: x\n    from: { value: given }\n    stratify: [os]\n    rules: { r: { versus: { fail: { increase: { above: 0 } } } } }\n", "n: r", "dimensions: { os: { values: [linux, windows] } }\n");
        RecordEntry Value(int commit, string os, int value) => World.Entry(commit, "n", $"\"status\":\"recorded\",\"value\":{{\"value\":\"{value}\"}}", os);
        var result = world.Run(World.Of(2, Value(2, "linux", 5), Value(2, "windows", 7)), World.Of(1, Value(1, "linux", 5), Value(1, "windows", 6)));
        Check.Equal("windows", result.Findings.Single().Dimensions["os"]);
        Check.Equal(2, result.Datasets.Count);
    }

    private static void NoRules()
    {
        var world = new World(Size.Replace("    rules:\n      r:", "    rules:\n      unused:", StringComparison.Ordinal), "size: null");
        var result = world.Run(World.Record(2, ("size", Files("a=2", "b=1"))), World.Record(1, ("size", Files("a=1"))));
        Check.Equal("changed: 2 changes, and the project applies no rules to it.", World.Lines(result));
        Check.Equal(string.Empty, World.Lines(world.Run(World.Record(2, ("size", Files("a=1"))), World.Record(1, ("size", Files("a=1"))))));
    }

    private static void States()
    {
        var world = new World(Size + "  n:\n    type: count\n    unit: x\n    from: { value: given }\n", "size: r, n: null");
        var skipped = world.Run(World.Of(2, World.Entry(2, "n", "\"status\":\"skipped\",\"reason\":\"Nightly only.\"")), World.Record(1, ("n", "1"), ("size", Files())));
        Check.Equal("gone skipped", string.Join(' ', skipped.Datasets.Select(dataset => dataset.State)));
        Check.Equal("Nightly only.", skipped.Datasets[1].Reason);
        var failed = World.Record(2, ("n", "1")) with { Findings = [new MergeFinding(MergeFindingKind.CollectionFailed, "size failed in job j."), new MergeFinding(MergeFindingKind.NotCollected, "Nothing recorded it.")] };
        Check.Equal("fail: size failed in job j.\nwarn: Nothing recorded it.", World.Lines(world.Run(failed, World.Record(1, ("n", "1")))));
    }

    private static void Inputs()
    {
        var world = new World(Size, "size: r");
        var result = world.Run(World.Record(2, ("size", Files("a=2"))) with { RootFile = "b" }, World.Record(1, ("size", Files("a=1"))) with { RootFile = "a" });
        Check.Equal("changed: The root file changed, so rules or datasets may differ from the ones compared with.\nfail a: 1 B → 2 B (+100%)", World.Lines(result));
        Check.Equal(AttentionLevel.Act, result.Attention);
    }

    private static void Flames()
    {
        var world = new World("  cpu:\n    type: diffra/flamegraph@1\n    from: { collapsed: 'x' }\n", "cpu: recommended", "settings: { history: { commits: 5, minPoints: 2 } }\n");
        string Stacks(int hot, int cold) => World.Keyed("stacks", $"main;hot={hot}", $"main;cold;hot={cold}")[..^1] + $",\"total\":{{\"value\":\"{hot + cold}\"}}}}";
        var before = World.Record(1, ("cpu", Stacks(50, 50)));
        Check.Equal(string.Empty, World.Lines(world.Run(World.Record(3, ("cpu", Stacks(500, 500))), before, before)));
        var view = RecordView.Of([before], world.Root).Datasets.Single();
        Check.Equal("1 1", $"{view.Find("frames", "hot")!.Parts["self"]} {view.Find("frames", "main")!.Parts["total"]}");
        Check.Equal("0", view.Find("frames", "cold")!.Parts["self"]);
        Check.True(!view.Fields.ContainsKey("stacks"), "stacks are not compared");
    }

    private static void Packages()
    {
        var world = new World("  deps:\n    type: diffra/inventory@1\n    from: { npm-lock: 'x' }\n", "deps: recommended");
        string Data(string packages, int total) => $"{packages[..^1]},\"total\":{{\"value\":\"{total}\"}}}}";
        var result = world.Run(
            World.Record(2, ("deps", Data(World.Keyed("packages", "npm/a={'version':'2.0.0','licence':'MIT'}", "npm/b={'version':'1','licence':'GPL-3.0'}", "npm/c={'version':'1'}"), 3))),
            World.Record(1, ("deps", Data(World.Keyed("packages", "npm/a={'version':'1.0.0','licence':'MIT'}", "npm/b={'version':'1','licence':'MIT'}"), 2))));
        Check.Equal("needs-review npm/b licence: MIT → GPL-3.0\nneeds-review npm/c: added\nwarn npm/a version: 1.0.0 → 2.0.0", World.Lines(result));
        var total = result.Datasets[0].Totals.Single();
        Check.Equal("total 2 → 3 (+50%) worse", $"{total.Field} {total.Summary} {total.Direction}");
    }

    private static void Deterministic()
    {
        var world = new World(Size, "size: r");
        string Run(params string[] files) => World.Lines(world.Run(World.Record(2, ("size", Files(files))), World.Record(1, ("size", Files("z=1", "a=1")))));
        Check.Equal(Run("a=2", "z=3", "m=1"), Run("m=1", "z=3", "a=2"));
        Check.Equal("fail z: 1 B → 3 B (+200%)\nfail a: 1 B → 2 B (+100%)\nwarn m: added: 1 B", Run("a=2", "z=3", "m=1"));
    }
}
