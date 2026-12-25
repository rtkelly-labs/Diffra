using System.Globalization;
using System.Text.Json;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Engine.Tests;

/// <summary>A root file and the records of a made-up repository's commits, numbered from 1.</summary>
public sealed class World
{
    private const string Schema = "https://diffra.net/schemas/record-entry-v1.schema.json";

    /// <param name="datasets">The root file's datasets, as YAML indented by two spaces.</param>
    /// <param name="project">What the project <c>main</c> selects, such as <c>size: recommended</c>.</param>
    /// <param name="rest">Any other top-level members.</param>
    public World(string datasets, string project, string rest = "")
    {
        Text = $"schema: https://diffra.net/schemas/root-file-v1.schema.json\ndatasets:\n{datasets.TrimEnd()}\nprojects:\n  main:\n    datasets: {{ {project} }}\n{rest}";
        var loaded = RootFileLoader.Load(Text);
        Root = loaded.Document ?? throw new InvalidOperationException(string.Join("; ", loaded.Problems));
        Rules = RuleReader.Read(Root, Text);
    }

    public string Text { get; }

    public RootFileDocument Root { get; }

    public RuleBook Rules { get; }

    public static string Commit(int number) => number.ToString("x40", CultureInfo.InvariantCulture);

    /// <summary>A commit's record. Each value is a number, or JSON for <c>data</c>.</summary>
    public static CommitRecord Record(int number, params (string Dataset, string Value)[] values) =>
        Of(number, [.. values.Select(value => Entry(number, value.Dataset, value.Value.StartsWith('{')
            ? $"\"status\":\"recorded\",\"sources\":[{{\"path\":\"a\",\"format\":\"x\",\"sha256\":\"{new string('0', 64)}\"}}],\"data\":{value.Value}"
            : $"\"status\":\"recorded\",\"value\":{{\"value\":\"{value.Value}\"}}"))]);

    public static CommitRecord Of(int number, params RecordEntry[] entries) =>
        new(Commit(number), new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(number), entries);

    public static RecordEntry Entry(int number, string dataset, string rest, string? os = null) => RecordEntries.Parse(
        $$"""{"schema":"{{Schema}}","project":"main","dataset":"{{dataset}}","commit":"{{Commit(number)}}","job":{"name":"j","attempt":1}{{(os is null ? string.Empty : $",\"dimensions\":{{\"os\":\"{os}\"}}")}},{{rest}} }""");

    /// <summary>Evaluates the first record against the rest, newest first. A null is a commit with no record.</summary>
    public DiffraResult Run(CommitRecord record, params CommitRecord?[] window) => Run(false, record, window);

    public DiffraResult Run(bool onTarget, CommitRecord record, params CommitRecord?[] window) => Evaluation.Run(new EvaluationInput(
        Root,
        Rules,
        [record],
        [.. window.Select((entry, index) => new WindowCommit(entry?.Commit ?? Commit(900 + index), entry is null ? [] : [entry]))],
        onTarget ? PointKind.Parent : PointKind.MergeBase) { OnTarget = onTarget });

    /// <summary>The findings as <c>status subject: summary</c>, one a line.</summary>
    public static string Lines(DiffraResult result) => Lines(result.Findings);

    public static string Lines(IEnumerable<Finding> findings) => string.Join('\n', findings.Select(finding => $"{finding.Status} {finding.Subject}: {finding.Summary}".Replace(" :", ":", StringComparison.Ordinal)));

    /// <summary>A keyed field's data, from values such as <c>a.dll=100</c>.</summary>
    public static string Keyed(string field, params string[] values) =>
        $"{{\"{field}\":{{{string.Join(',', values.Select(value => value.Split('=')).Select(pair => $"{JsonSerializer.Serialize(pair[0])}:{{\"value\":{(pair[1].StartsWith('{') ? pair[1].Replace('\'', '"') : $"\"{pair[1]}\"")}}}"))}}}}}";
}
