using Diffra.Protocol;
using Diffra.RootFile;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>What every converter shares: exact numbers, budgets, the registry and the payload converter.</summary>
public static class PlatformTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Platform")
            .Test("numbers are exact and canonical", NumbersAreExact)
            .Test("division rounds half to even", DivisionRoundsHalfToEven)
            .Test("a budget keeps the first by priority and counts the rest", BudgetsKeepWhatMatters)
            .Test("text is cut, never split", TextIsCut)
            .Test("keys lose control characters", KeysAreClean)
            .Test("data is in ordinal order whatever order it was added in", DataIsOrdered)
            .Test("converter names are unique within a type and in the schema", NamesAreInTheSchema)
            .Test("payload reads one value, a map, a list and a record", PayloadReadsEveryShape)
            .Test("payload says what is missing or repeated", PayloadRejects)
            .Test("the root file gives columns, options and a workflow", RootFileGivesDatasetSettings);
    }

    private static void NumbersAreExact()
    {
        foreach (var (given, expected) in new[] { ("1.50", "1.5"), ("-0", "0"), ("1e3", "1000"), ("12.5E-3", "0.0125"), ("0.10", "0.1"), ("123456789012345678901234567890.1", "123456789012345678901234567890.1") })
        {
            Check.Equal(expected, ExactDecimal.Parse(given).ToString(), given);
        }

        foreach (var bad in new[] { "", "1,5", "NaN", "0x1", "1e99999", " 1", "--1", ".", "Infinity" })
        {
            Check.True(!ExactDecimal.TryParse(bad, out _), $"'{bad}' is not a number");
        }

        // 0.1 + 0.2 is where binary floating point gives 0.30000000000000004.
        Check.Equal("0.3", (ExactDecimal.Parse("0.1") + ExactDecimal.Parse("0.2")).ToString());
        Check.Equal("0.02", (ExactDecimal.Parse("0.1") * ExactDecimal.Parse("0.2")).ToString());
        Check.True(ExactDecimal.Parse("1.10") == ExactDecimal.Parse("1.1"), "equal values are equal");
        Check.True(ExactDecimal.Parse("9") < ExactDecimal.Parse("10"), "compared as numbers");
        Check.True(ExactDecimal.Parse("-2") < ExactDecimal.Parse("-1.5"), "negatives are ordered");
    }

    private static void DivisionRoundsHalfToEven()
    {
        Check.Equal("0.333333", ExactDecimal.From(1).DivideBy(ExactDecimal.From(3), 6).ToString());
        Check.Equal("0.2", ExactDecimal.Parse("0.25").Round(1).ToString());
        Check.Equal("0.4", ExactDecimal.Parse("0.35").Round(1).ToString());
        Check.Equal("-0.2", ExactDecimal.Parse("-0.25").Round(1).ToString());
        Check.Throws<DivideByZeroException>(() => ExactDecimal.From(1).DivideBy(ExactDecimal.Zero, 2));
    }

    private static void BudgetsKeepWhatMatters()
    {
        var output = new DatasetBuilder(2, null);
        output.Keyed("cases", "a", ExactDecimal.From(1), priority: 1);
        output.Keyed("cases", "b", ExactDecimal.From(2), priority: 5);
        output.Keyed("cases", "c", ExactDecimal.From(3), priority: 1);
        output.Scalar("total", 3);
        var (data, truncated) = output.Build();
        Check.Equal("""{"cases":{"a":{"value":"1"},"b":{"value":"2"}},"total":{"value":"3"}}""", data);
        Check.Equal(1, truncated["cases"]);
    }

    private static void TextIsCut()
    {
        Check.Equal("abc", DatasetBuilder.Cut("abc", 3));
        Check.Equal("ab…", DatasetBuilder.Cut("abcd", 3));
        Check.Equal("a…", DatasetBuilder.Cut("a😀b", 2));
        Check.Equal("a\uFFFD", DatasetBuilder.Cut("a\uD800", 5), "a lone surrogate is replaced");
    }

    private static void KeysAreClean()
    {
        var output = new DatasetBuilder(null, null);
        output.Keyed("f", "a\nb", ExactDecimal.From(1));
        output.Keyed("f", " ", ExactDecimal.From(1));
        Check.Equal("""{"f":{"<empty>":{"value":"1"},"a b":{"value":"1"}}}""", output.Build().Data);
    }

    private static void DataIsOrdered()
    {
        string Build(params string[] keys)
        {
            var output = new DatasetBuilder(null, null);
            foreach (var key in keys)
            {
                output.Keyed("z", key, ExactDecimal.From(1));
                output.Keyed("Z", key, ExactDecimal.From(1));
            }

            return output.Build().Data;
        }

        Check.Equal(Build("a", "B", "é"), Build("é", "a", "B"));
        Check.True(Build("a", "B").StartsWith("""{"Z":{"B":""", StringComparison.Ordinal), "ordinal order");
    }

    private static void NamesAreInTheSchema()
    {
        var schema = File.ReadAllText(Path.Combine(TemporaryFolder.Repository(), "schemas", "root-file-v1.schema.json"));
        foreach (var group in ConverterRegistry.All.GroupBy(converter => (converter.DatasetType, converter.Name)))
        {
            Check.Equal(1, group.Count(), $"{group.Key}");
            Check.Contains($"\"{group.Key.Name}\"", schema);
            Check.Contains($"\"{group.Key.DatasetType}\"", schema);
            Check.True(DatasetCatalog.Find(group.Key.DatasetType) is not null, $"{group.Key.DatasetType} is a standard type");
        }
    }

    private static Reading Payload(string dataset, params string[] texts) => new(ConverterRegistry.Payload.Convert(
        [.. texts.Select((text, index) => new InputFile($"{index}.json", System.Text.Encoding.UTF8.GetBytes(text)))],
        new ConverterContext { Dataset = dataset }));

    private static void PayloadReadsEveryShape()
    {
        const string text = """
            { "size": 12.50, "mode": "fast", "suites": { "unit": 3, "e2e": 40 }, "flags": ["b", "a"],
              "outcome": { "tag": "success", "duration": 12 }, "packages": { "left-pad": { "version": "1.0.0" } } }
            """;
        Check.Equal("12.5", Payload("size", text)["value"]);
        Check.Equal("fast", Payload("mode", text)["value"]);
        Check.Equal("40", Payload("suites", text)["value/e2e"]);
        Check.Equal("a,b", string.Join(',', Payload("flags", text).Keys("value")));
        Check.Equal("12", Payload("outcome", text)["value#duration"]);
        Check.Equal("1.0.0", Payload("packages", text)["value/left-pad#version"]);
    }

    private static void PayloadRejects()
    {
        Check.Equal("No payload file holds 'x' at its top level.", Payload("x", "{}").Problem);
        Check.Equal("More than one payload file holds 'x'.", Payload("x", """{"x":1}""", """{"x":2}""").Problem);
        Check.Contains("'0.json' is not valid JSON", Payload("x", "{").Problem);
        Check.Contains("not text, a number", Payload("x", """{"x":[[1]]}""").Problem);
    }

    private static void RootFileGivesDatasetSettings()
    {
        var loaded = RootFileLoader.Load("""
            schema: https://diffra.net/schemas/root-file-v1.schema.json
            settings: { history: { commits: 30, minPoints: 5, branch: my-history } }
            datasets:
              bench:
                type: diffra/table@1
                from: { csv: "out/*.csv" }
                workflow: .github/workflows/ci.yml
                options: { key: name }
                columns:
                  mean: { source: Mean, type: duration, better: lower }
            projects:
              main: { datasets: { bench: null } }
            """);
        Check.True(loaded.Succeeded, string.Join(' ', loaded.Problems));
        var bench = loaded.Document!.Datasets["bench"];
        Check.Equal(".github/workflows/ci.yml", bench.Workflow);
        Check.Equal("name", bench.Options["key"]);
        Check.Equal(new RootColumn("mean", "Mean", MeasureKind.Duration, null, BetterDirection.Lower), bench.Columns!.Single());
        Check.Equal(5, loaded.Document.Settings.HistoryMinPoints);
        Check.Equal("my-history", loaded.Document.Settings.HistoryBranch);
    }
}
