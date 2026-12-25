using Diffra.Protocol;

namespace Diffra.Engine;

/// <summary>
/// The rule set <c>recommended</c> of each standard type: what a team would most likely write first. A project can
/// use it by name and replace it later. docs/rules.md#recommended-rules states each one.
/// </summary>
public static class RecommendedRules
{
    private const long Second = 1_000_000_000;

    private static readonly Dictionary<string, RuleSet> Sets = new(StringComparer.Ordinal)
    {
        [DatasetCatalog.TestResults] = Set(
            ("results", new FieldRules
            {
                Versus =
                [
                    new VersusRule(Severity.Fail) { Transitions = [new("*", "error")] },
                    new VersusRule(Severity.NeedsReview) { Transitions = [new("success", "skipped")] },
                ],
                Added = Severity.Pass,
                Removed = Severity.NeedsReview,
                When = new Dictionary<string, IReadOnlyDictionary<string, FieldRules>>
                {
                    ["success"] = new Dictionary<string, FieldRules> { ["duration"] = Worse(Severity.Warn, 100, Second) },
                },
            }),
            ("duration", Worse(Severity.NeedsReview, 25, 10 * Second))),
        [DatasetCatalog.Findings] = Set(
            ("results", new FieldRules
            {
                Added = Severity.NeedsReview,
                Removed = Severity.Pass,
                Parts = new Dictionary<string, FieldRules>
                {
                    ["level"] = new() { Check = [new CheckRule(Severity.Fail) { Is = ["error"] }] },
                    ["occurrences"] = new() { Versus = [new VersusRule(Severity.NeedsReview) { Changes = [Up(0)] }] },
                },
            })),
        [DatasetCatalog.Coverage] = Set(("lineRate", Falls()), ("branchRate", Falls())),
        [DatasetCatalog.Table] = Set(("*", new FieldRules
        {
            Versus = [new VersusRule(Severity.NeedsReview) { Changes = [new ChangeRule(Movement.Worse, Percent(10), null)] }],
            Added = Severity.Pass,
            Removed = Severity.Warn,
        })),
        [DatasetCatalog.Size] = Set(
            ("total", Grows(Severity.NeedsReview, 5)),
            ("files", Grows(Severity.Warn, 10) with { Added = Severity.Pass, Removed = Severity.Pass })),
        [DatasetCatalog.Files] = Set(("files", new FieldRules { Added = Severity.Pass, Removed = Severity.Warn })),
        [DatasetCatalog.CiTiming] = Set(
            ("pathExecution", Worse(Severity.NeedsReview, 20, 30 * Second)),
            ("jobs", new FieldRules { Parts = new Dictionary<string, FieldRules> { ["execution"] = Worse(Severity.Warn, 30, 30 * Second) }, Added = Severity.Pass, Removed = Severity.Pass })),
        [DatasetCatalog.FlameGraph] = Set((Definitions.Frames, new FieldRules
        {
            Parts = new Dictionary<string, FieldRules>
            {
                ["self"] = new() { Series = new SeriesRule([new VersusRule(Severity.NeedsReview) { Changes = [new ChangeRule(Movement.Increase, new Bound(ExactDecimal.Parse("0.05"), false), null)] }]) },
            },
            Added = Severity.Pass,
            Removed = Severity.Pass,
        })),
        [DatasetCatalog.ArchGraph] = Set(
            ("cycleCount", Counts(Severity.Fail)),
            ("layerViolationCount", Counts(Severity.Fail)),
            ("featureCrossEdgeCount", Counts(Severity.NeedsReview)),
            ("unassignedNodeCount", Counts(Severity.Warn)),
            ("nodes", new FieldRules { Added = Severity.Pass, Removed = Severity.Pass }),
            ("edges", new FieldRules { Added = Severity.Pass, Removed = Severity.Pass })),
        [DatasetCatalog.Inventory] = Set(
            ("packages", new FieldRules
            {
                Added = Severity.NeedsReview,
                Removed = Severity.Pass,
                Parts = new Dictionary<string, FieldRules>
                {
                    ["version"] = new() { Versus = [new VersusRule(Severity.Warn) { Changed = true }] },
                    ["licence"] = new() { Versus = [new VersusRule(Severity.NeedsReview) { Changed = true }] },
                },
            }),
            ("licences", new FieldRules { Added = Severity.NeedsReview, Removed = Severity.Pass })),
        [DatasetCatalog.Contract] = Set(("elements", new FieldRules
        {
            Impact = new Dictionary<string, Severity> { ["breaking"] = Severity.Fail, ["review"] = Severity.NeedsReview, ["compatible"] = Severity.Pass },
        })),
    };

    /// <summary>The recommended rules for a standard type, or null for a custom one.</summary>
    public static RuleSet? For(string type) => DatasetCatalog.Find(type) is { } known ? Sets.GetValueOrDefault(known.Name) : null;

    private static RuleSet Set(params (string Field, FieldRules Rules)[] fields) =>
        new(RuleSet.Recommended, fields.ToDictionary(field => field.Field, field => field.Rules, StringComparer.Ordinal));

    private static Bound Percent(long amount) => new(ExactDecimal.From(amount), true);

    private static ChangeRule Up(long amount) => new(Movement.Increase, new Bound(ExactDecimal.From(amount), false), null);

    private static FieldRules Counts(Severity severity) => new() { Versus = [new VersusRule(severity) { Changes = [Up(0)] }] };

    private static FieldRules Grows(Severity severity, long percent) => new()
    {
        Versus = [new VersusRule(severity) { Changes = [new ChangeRule(Movement.Increase, Percent(percent), new Bound(ExactDecimal.From(10 * 1024), false))] }],
    };

    private static FieldRules Falls() => new()
    {
        Versus =
        [
            new VersusRule(Severity.NeedsReview) { Changes = [new ChangeRule(Movement.Decrease, new Bound(ExactDecimal.Parse("0.02"), false), null)] },
            new VersusRule(Severity.Warn) { Changes = [new ChangeRule(Movement.Decrease, new Bound(ExactDecimal.Parse("0.005"), false), null)] },
        ],
    };

    private static FieldRules Worse(Severity severity, long percent, long atLeast) => new()
    {
        Series = new SeriesRule([new VersusRule(severity) { Changes = [new ChangeRule(Movement.Worse, Percent(percent), new Bound(ExactDecimal.From(atLeast), false))] }]),
    };
}
