using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Engine.Tests;

/// <summary>Reading rules, their thresholds, and what each kind of rule says.</summary>
public static class RuleTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Rules")
            .Test("amounts are read in the field's own unit", Amounts)
            .Test("a rule that does not fit its field is a problem", Problems)
            .Test("check raises a value on its own, once it is this commit's doing", Checks)
            .Test("increase and decrease, in amounts, percent and both", Thresholds)
            .Test("a rate is compared in points", Rates)
            .Test("transitions, with a star for any and for none", Transitions)
            .Test("enum members, digests, sets and text", Members)
            .Test("dates by age and by movement", Dates)
            .Test("impact comes from the contract element", Impacts)
            .Test("every standard type has recommended rules that read its own fields", Recommended);
    }

    private static World Scalar(string type, string rules, string extra = "") =>
        new($"  x:\n    type: {type}\n{extra}    from: {{ payload: a.json }}\n    rules:\n      r: {rules}\n", "x: r");

    private static void Amounts()
    {
        string Read(MeasureKind kind, string text) => RuleReader.Amount(text, new FieldDefinition("f", kind)) is { } bound ? $"{bound.Amount}{(bound.Percent ? "%" : string.Empty)}" : "none";
        Check.Equal("10240", Read(MeasureKind.Bytes, "10KiB"));
        Check.Equal("7", Read(MeasureKind.Bytes, "7B"));
        Check.Equal("5000000", Read(MeasureKind.Duration, "5ms"));
        Check.Equal("300000000000", Read(MeasureKind.Duration, "5m"));
        Check.Equal("1500000000", Read(MeasureKind.Duration, "1.5s"));
        Check.Equal("2.5%", Read(MeasureKind.Count, "2.5%"));
        Check.Equal("0.01", Read(MeasureKind.Ratio, "0.01"));
        Check.Equal("none", Read(MeasureKind.Ratio, "1%"));
        Check.Equal("none", Read(MeasureKind.Count, "10KiB"));
        Check.Equal("none", Read(MeasureKind.Bytes, "10"));
    }

    private static void Problems()
    {
        var world = new World(
            "  size:\n    type: diffra/size@1\n    from: { files: 'x' }\n    rules:\n      r: { fields: { total: { versus: { fail: { increase: { above: 5ms } } } }, nope: { check: { fail: { above: 1B } } }, files: { check: { terrible: {} }, keys: { added: bad }, what: 1 } } }\n"
            + "  ci:\n    type: diffra/ci-timing@1\n    from: { ci-run: 'x' }\n    rules:\n      r: { fields: { queue: { check: { fail: { above: 1s } } }, pathExecution: { series: { window: { commits: 20, maxAge: 30d }, fail: {} } } } }\n",
            "size: r, ci: r");
        var text = string.Join('\n', world.Rules.Problems);
        Check.Contains("'5ms' is not an amount for 'total'; write one such as 10KiB or 5%", text);
        Check.Contains("has no field 'nope'; it has total, files", text);
        Check.Contains("'terrible' is not a level", text);
        Check.Contains("'bad' is not a level", text);
        Check.Contains("'what' does not apply here", text);
        Check.Contains("'queue' is shown and never judged", text);
        Check.Contains("one run of a noisy value never fails", text);
        Check.Equal(7, world.Rules.Problems.Count);
    }

    private static void Checks()
    {
        var world = Scalar("count", "{ check: { fail: { above: 0 } } }", "    unit: warnings\n");
        Check.Equal("fail: 0 → 2 (+2)", World.Lines(world.Run(World.Record(2, ("x", "2")), World.Record(1, ("x", "0")))));
        Check.Equal("fail: 2 → 3 (+50%)", World.Lines(world.Run(World.Record(2, ("x", "3")), World.Record(1, ("x", "2")))));
        var stood = world.Run(World.Record(2, ("x", "2")), World.Record(1, ("x", "2")));
        Check.Equal(string.Empty, World.Lines(stood));
        Check.Equal("fail: 2", World.Lines(stood.Existing));
        Check.Equal(AttentionLevel.Quiet, stood.Attention);
        Check.Contains("fail: 2", World.Lines(world.Run(World.Record(2, ("x", "2")))));
    }

    private static void Thresholds()
    {
        string Run(string rule, string before, string after) => World.Lines(Scalar("bytes", rule).Run(World.Record(2, ("x", after)), World.Record(1, ("x", before))));
        const string both = "{ versus: { warn: { increase: { above: 5%, and: { above: 1KiB } } }, fail: { increase: { above: 50% } } } }";
        Check.Equal(string.Empty, Run(both, "1000", "1100"));
        Check.Equal("warn: 97.7 KiB → 107 KiB (+10%)", Run(both, "100000", "110000"));
        Check.Equal("fail: 1,000 B → 1.95 KiB (+100%)", Run(both, "1000", "2000"));
        Check.Equal(string.Empty, Run(both, "2000", "1000"));
        Check.Equal("fail: 0 B → 1 B (+1 B)", Run(both, "0", "1"));
        Check.Equal("needs-review: 10 B → 9 B (−10%)", Run("{ versus: { needs-review: { decrease: { above: 0B } } } }", "10", "9"));
        Check.Equal(string.Empty, Run("{ versus: { fail: { increase: { above: 10% } } } }", "1000", "1100"));
    }

    private static void Rates()
    {
        var world = Scalar("ratio", "{ versus: { warn: { decrease: { above: 0.01 } } } }");
        Check.Equal("warn: 81.5% → 80% (−1.5 points)", World.Lines(world.Run(World.Record(2, ("x", "0.8")), World.Record(1, ("x", "0.815")))));
        Check.Equal(string.Empty, World.Lines(world.Run(World.Record(2, ("x", "0.8")), World.Record(1, ("x", "0.81")))));
    }

    private static void Transitions()
    {
        var world = new World("  t:\n    type: diffra/test-results@1\n    from: { junit: 'x' }\n    rules:\n      r: { fields: { results: { versus: { fail: { transition: [{ from: '*', to: error }] }, warn: { transition: [{ from: success, to: skipped }] } }, keys: { added: pass, removed: needs-review } } } }\n", "t: r");
        string Test(string tag, string more = "") => $"{{'tag':'{tag}'{more}}}";
        var result = world.Run(
            World.Record(2, ("t", World.Keyed("results", "a=" + Test("error", ",'message':'boom'"), "b=" + Test("skipped"), "c=" + Test("error"), "new=" + Test("error"), "fine=" + Test("success")))),
            World.Record(1, ("t", World.Keyed("results", "a=" + Test("success"), "b=" + Test("success"), "c=" + Test("error"), "gone=" + Test("success")))));
        Check.Equal("fail a: success → error\nfail new: added as error\nneeds-review gone: removed\nwarn b: success → skipped", World.Lines(result));
        Check.Equal("boom", result.Findings[0].Detail);
        Check.Equal("2 1 2 1", $"{result.Datasets[0].Added} {result.Datasets[0].Removed} {result.Datasets[0].Changed} {result.Datasets[0].Unchanged}");
    }

    private static void Members()
    {
        string Run(World world, string before, string after) => World.Lines(world.Run(World.Record(2, ("x", after)), World.Record(1, ("x", before))));
        string Value(string text) => $"{{\"value\":{{\"value\":\"{text}\"}}}}";
        var mode = Scalar("enum", "{ versus: { fail: { changed: { except: [{ from: a, to: b }] } } }, check: { warn: { is: [c] } } }", "    values: [a, b, c]\n");
        Check.Equal(string.Empty, Run(mode, Value("a"), Value("b")));
        Check.Equal("fail: a → c", Run(mode, Value("a"), Value("c")));
        Check.Equal("needs-review: abc → abd", Run(Scalar("digest", "{ versus: { needs-review: { changed: true } } }"), Value("abc"), Value("abd")));
        var set = Scalar("text", "{ collection: { added: needs-review, removed: warn } }", "    collection: { kind: set }\n");
        Check.Equal("needs-review c: added\nwarn a: removed", Run(set, World.Keyed("value", "a=1", "b=1"), World.Keyed("value", "b=1", "c=1")));
        var ordered = Scalar("text", "{ collection: { changed: warn } }", "    collection: { kind: ordered }\n");
        Check.Equal("warn: a → b", Run(ordered, Value("a"), Value("b")));
    }

    private static void Dates()
    {
        var world = Scalar("datetime", "{ check: { fail: { age: { above: 30d } } }, versus: { warn: { decrease: { above: 1d } } } }");
        string Value(string text) => $"{{\"value\":{{\"value\":\"{text}\"}}}}";
        Check.Contains("fail: 2025-11-01", World.Lines(world.Run(World.Record(2, ("x", Value("2025-11-01"))))));
        Check.Equal("warn: 2025-12-30 → 2025-12-20", World.Lines(world.Run(World.Record(2, ("x", Value("2025-12-20"))), World.Record(1, ("x", Value("2025-12-30"))))));
    }

    private static void Impacts()
    {
        var world = new World("  api:\n    type: diffra/contract@1\n    from: { openapi: 'x' }\n", "api: recommended");
        string Element(string shape, string add = "compatible") => $"{{'shape':'{shape}','onAdd':'{add}','onChange':'breaking','onRemove':'breaking'}}";
        var result = world.Run(
            World.Record(2, ("api", World.Keyed("elements", "a=" + Element("int"), "optional=" + Element("x"), "required=" + Element("x", "breaking"), "same=" + Element("s")))),
            World.Record(1, ("api", World.Keyed("elements", "a=" + Element("string"), "gone=" + Element("x"), "same=" + Element("s")))));
        Check.Equal("fail a: string → int\nfail gone: removed: x\nfail required: added: x", World.Lines(result));
    }

    private static void Recommended()
    {
        foreach (var type in DatasetCatalog.All)
        {
            var rules = RecommendedRules.For(type.Name) ?? throw new InvalidOperationException($"{type.Name} has no recommended rules.");
            foreach (var (name, field) in rules.Fields.Where(field => field.Key is not ("*" or Definitions.Frames)))
            {
                Check.True(type.Field(name) is { Judged: true }, $"{type.Name} judges {name}");
                foreach (var part in field.Parts.Keys)
                {
                    Check.True(type.Field(name)!.Part(part) is { Judged: true }, $"{type.Name} {name} has the part {part}");
                }
            }
        }
    }
}
