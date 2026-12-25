namespace Diffra.Protocol;

#pragma warning disable CA1720 // These are the root file's own type names, not CLR types.
/// <summary>What kind of value a field holds, which decides how it is compared and shown.</summary>
public enum MeasureKind
{
    Count,
    Integer,
    Decimal,
    Bytes,
    Duration,
    Ratio,
    Text,
    Digest,
    Datetime,
    Enum,

    /// <summary>One of several tagged shapes, such as a test's outcome.</summary>
    Variant,

    /// <summary>Several named parts, such as a package's version and licence.</summary>
    Record,
}
#pragma warning restore CA1720

/// <summary>Which direction of change is an improvement.</summary>
public enum BetterDirection
{
    None,
    Lower,
    Higher,
}

/// <summary>One field of a dataset type.</summary>
/// <param name="Noisy">Judged against the history window, because it differs from run to run.</param>
/// <param name="Judged">False for a field that is shown and never judged, such as CI queue time.</param>
/// <param name="Parts">For a <see cref="MeasureKind.Record"/>, the parts that are compared.</param>
public sealed record FieldDefinition(
    string Name,
    MeasureKind Kind,
    bool Keyed = false,
    string? Unit = null,
    BetterDirection Better = BetterDirection.None,
    bool Noisy = false,
    bool Judged = true,
    IReadOnlyList<FieldDefinition>? Parts = null)
{
    /// <summary>Whether the value is a number.</summary>
    public bool Numeric => Kind is MeasureKind.Count or MeasureKind.Integer or MeasureKind.Decimal or MeasureKind.Bytes or MeasureKind.Duration or MeasureKind.Ratio;

    /// <summary>The part of a record with this name, or null.</summary>
    public FieldDefinition? Part(string name) => Parts?.FirstOrDefault(part => part.Name == name);
}

/// <summary>A table column: its name in the root file, where it is read from, and what it holds.</summary>
public sealed record ColumnDefinition(string Name, string? Source, MeasureKind Kind, string? Unit, BetterDirection Better)
{
    /// <summary>Durations differ from run to run; every other column is taken as deterministic.</summary>
    public FieldDefinition Field => new(Name, Kind, Keyed: true, Unit, Better, Noisy: Kind == MeasureKind.Duration);
}

/// <summary>A standard dataset type: what it is called, what it holds and which converters fill it.</summary>
public sealed record DatasetTypeDefinition(string Name, string Title, string Summary, IReadOnlyList<FieldDefinition> Fields)
{
    public FieldDefinition? Field(string name) => Fields.FirstOrDefault(field => field.Name == name);
}

/// <summary>
/// The standard dataset types (docs/datasets.md#converters-at-a-glance). The definitions live in the
/// protocol library; the converters that read files into them do not.
/// </summary>
public static class DatasetCatalog
{
    public const string TestResults = "diffra/test-results@1";
    public const string Findings = "diffra/findings@1";
    public const string Coverage = "diffra/coverage@1";
    public const string Table = "diffra/table@1";
    public const string Size = "diffra/size@1";
    public const string Files = "diffra/files@1";
    public const string CiTiming = "diffra/ci-timing@1";
    public const string FlameGraph = "diffra/flamegraph@1";
    public const string ArchGraph = "diffra/arch-graph@1";
    public const string Inventory = "diffra/inventory@1";
    public const string Contract = "diffra/contract@1";

    /// <summary>The name table datasets had before <c>diffra/table@1</c>. Read as a table.</summary>
    public const string Benchmark = "diffra/benchmark@1";

    private const BetterDirection Lower = BetterDirection.Lower;
    private const BetterDirection Higher = BetterDirection.Higher;

    public static IReadOnlyList<DatasetTypeDefinition> All { get; } =
    [
        new(TestResults, "Test results", "The outcome and duration of every test.",
        [
            new("results", MeasureKind.Variant, Keyed: true, Parts: [new("duration", MeasureKind.Duration, Better: Lower, Noisy: true)]),
            new("total", MeasureKind.Count, Unit: "tests", Better: Higher),
            new("succeeded", MeasureKind.Count, Unit: "tests", Better: Higher),
            new("failed", MeasureKind.Count, Unit: "tests", Better: Lower),
            new("skipped", MeasureKind.Count, Unit: "tests", Better: Lower),
            new("duration", MeasureKind.Duration, Better: Lower, Noisy: true),
        ]),
        new(Findings, "Findings", "What linters, analysers and scanners reported.",
        [
            new("results", MeasureKind.Record, Keyed: true, Better: Lower, Parts:
            [
                new("level", MeasureKind.Enum),
                new("occurrences", MeasureKind.Count, Unit: "findings", Better: Lower),
            ]),
            new("byRule", MeasureKind.Count, Keyed: true, Unit: "findings", Better: Lower),
            new("total", MeasureKind.Count, Unit: "findings", Better: Lower),
        ]),
        new(Coverage, "Coverage", "Lines and branches the tests ran, in total and per file.",
        [
            new("lineRate", MeasureKind.Ratio, Better: Higher),
            new("branchRate", MeasureKind.Ratio, Better: Higher),
            new("coveredLines", MeasureKind.Count, Unit: "lines"),
            new("totalLines", MeasureKind.Count, Unit: "lines"),
            new("coveredBranches", MeasureKind.Count, Unit: "branches"),
            new("totalBranches", MeasureKind.Count, Unit: "branches"),
            new("fileLineRate", MeasureKind.Ratio, Keyed: true, Better: Higher),
            new("fileBranchRate", MeasureKind.Ratio, Keyed: true, Better: Higher),
        ]),
        new(Table, "Table", "Named columns for each case: benchmarks, metrics, line counts.", []),
        new(Size, "Size", "The length of each file and their total.",
        [
            new("total", MeasureKind.Bytes, Better: Lower),
            new("files", MeasureKind.Bytes, Keyed: true, Better: Lower),
        ]),
        new(Files, "Files", "Files recorded by hash, size and media type.",
        [
            new("files", MeasureKind.Record, Keyed: true, Parts:
            [
                new("sha256", MeasureKind.Digest),
                new("bytes", MeasureKind.Bytes),
                new("mediaType", MeasureKind.Text),
            ]),
        ]),
        new(CiTiming, "CI timing", "Queue and execution time per job, and the longest path through the job graph.",
        [
            new("pathExecution", MeasureKind.Duration, Better: Lower, Noisy: true),
            new("wait", MeasureKind.Duration, Better: Lower, Noisy: true, Judged: false),
            new("queue", MeasureKind.Duration, Better: Lower, Noisy: true, Judged: false),
            new("path", MeasureKind.Text, Judged: false),
            new("attempt", MeasureKind.Count, Unit: "attempts", Judged: false),
            new("earlierAttempts", MeasureKind.Count, Unit: "attempts", Judged: false),
            new("complete", MeasureKind.Text, Judged: false),
            new("jobs", MeasureKind.Record, Keyed: true, Parts:
            [
                new("execution", MeasureKind.Duration, Better: Lower, Noisy: true),
                new("queue", MeasureKind.Duration, Better: Lower, Noisy: true, Judged: false),
                new("conclusion", MeasureKind.Enum),
            ]),
        ]),
        new(FlameGraph, "Flame graph", "Sample counts per stack, compared by share of all samples.",
        [
            new("stacks", MeasureKind.Count, Keyed: true, Unit: "samples", Noisy: true),
            new("total", MeasureKind.Count, Unit: "samples", Judged: false),
        ]),
        new(ArchGraph, "Architecture graph", "Modules, the dependencies between them, and cycles.",
        [
            new("nodeCount", MeasureKind.Count, Unit: "modules"),
            new("edgeCount", MeasureKind.Count, Unit: "dependencies", Better: Lower),
            new("cycleCount", MeasureKind.Count, Unit: "cycles", Better: Lower),
            new("layerViolationCount", MeasureKind.Count, Unit: "violations", Better: Lower),
            new("featureCrossEdgeCount", MeasureKind.Count, Unit: "dependencies", Better: Lower),
            new("unassignedNodeCount", MeasureKind.Count, Unit: "modules", Better: Lower),
            new("nodes", MeasureKind.Record, Keyed: true, Parts: [new("layer", MeasureKind.Text)]),
            new("edges", MeasureKind.Record, Keyed: true, Parts: [new("relation", MeasureKind.Text), new("layerRelation", MeasureKind.Text), new("cyclic", MeasureKind.Text)]),
            new("cycles", MeasureKind.Record, Keyed: true, Parts: [new("edgeCount", MeasureKind.Text)]),
        ]),
        new(Inventory, "Inventory", "Packages with their versions and licences, from an SBOM or a lock file.",
        [
            new("packages", MeasureKind.Record, Keyed: true, Parts:
            [
                new("version", MeasureKind.Text),
                new("licence", MeasureKind.Text),
                new("scope", MeasureKind.Text),
            ]),
            new("licences", MeasureKind.Count, Keyed: true, Unit: "packages"),
            new("total", MeasureKind.Count, Unit: "packages", Better: Lower),
        ]),
        new(Contract, "Contract", "The elements of an API, schema or plan, and what changing each one means.",
        [
            new("elements", MeasureKind.Record, Keyed: true, Parts: [new("shape", MeasureKind.Text)]),
            new("byKind", MeasureKind.Count, Keyed: true, Unit: "elements"),
            new("total", MeasureKind.Count, Unit: "elements"),
        ]),
    ];

    /// <summary>The definition of a standard type, or null for a custom one.</summary>
    public static DatasetTypeDefinition? Find(string name) =>
        All.FirstOrDefault(type => type.Name == (name == Benchmark ? Table : name));
}
