using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Diffra.Converters;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Engine;

/// <summary>One commit of the history window, with a record from each workflow that wrote one.</summary>
public sealed record WindowCommit(string Commit, IReadOnlyList<CommitRecord> Records);

/// <summary>Everything an evaluation needs. Nothing else is read.</summary>
/// <param name="Records">The commit's own records, one for each workflow.</param>
/// <param name="Window">The commits before it, newest first. The first is the one wanted as comparison point.</param>
/// <param name="Wanted">Why that commit is the one wanted.</param>
public sealed record EvaluationInput(RootFileDocument Root, RuleBook Rules, IReadOnlyList<CommitRecord> Records, IReadOnlyList<WindowCommit> Window, PointKind Wanted)
{
    /// <summary>The commit is on the target branch, where a lasting shift in a noisy value is raised.</summary>
    public bool OnTarget { get; init; }

    /// <summary>How many records in the window could not be read.</summary>
    public int Unreadable { get; init; }
}

/// <summary>
/// Compares a commit's records with those before it and judges the changes, by docs/adr/0003-comparison-history-and-noise.md
/// and docs/adr/0006-pr-output-and-attention-levels.md. The same input gives the same result.
/// </summary>
public sealed class Evaluation
{
    /// <summary>How many changes of one dataset a result lists.</summary>
    public const int MaximumChanges = 1000;

    /// <summary>How many consecutive commits a shift has to last before it is raised.</summary>
    public const int ShiftCommits = 3;

    private readonly EvaluationInput input;
    private readonly RecordView current;
    private readonly List<RecordView> window;
    private readonly int minimumPoints;
    private readonly List<Finding> findings = [];
    private readonly List<Finding> existing = [];

    private Evaluation(EvaluationInput input)
    {
        this.input = input;
        current = RecordView.Of(input.Records, input.Root);
        window = [.. input.Window.Select(commit => RecordView.Of(commit.Records, input.Root))];
        minimumPoints = input.Root.Settings.HistoryMinPoints ?? RootSettings.DefaultHistoryMinPoints;
    }

    /// <summary>Evaluates one commit.</summary>
    public static DiffraResult Run(EvaluationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Records.Count == 0)
        {
            throw new ArgumentException("There is no record to evaluate.", nameof(input));
        }

        return new Evaluation(input).Result();
    }

    private DiffraResult Result()
    {
        var newest = input.Records.MaxBy(record => record.Time)!;
        var point = Point();
        Inputs(point);
        var merged = input.Records.SelectMany(record => record.Findings).ToList();

        // A dataset that is missing because its entry was rejected is one problem, told with its reason.
        var reasons = merged.Where(finding => finding.Kind == MergeFindingKind.Rejected).Select(finding => finding.Message.Split(" was rejected in job ")[0] + " was not collected.").ToHashSet(StringComparer.Ordinal);
        var missing = merged.Where(finding => finding.Kind == MergeFindingKind.NotCollected).Select(finding => finding.Message).ToHashSet(StringComparer.Ordinal);
        foreach (var finding in merged.Where(finding => finding.Kind != MergeFindingKind.NotCollected || !reasons.Contains(finding.Message)))
        {
            var kind = finding.Kind switch
            {
                MergeFindingKind.NotCollected => FindingKind.NotCollected,
                MergeFindingKind.CollectionFailed => FindingKind.CollectionFailed,
                MergeFindingKind.Rejected when missing.Contains(finding.Message.Split(" was rejected in job ")[0] + " was not collected.") => FindingKind.NotCollected,
                _ => FindingKind.Merge,
            };
            var status = kind == FindingKind.NotCollected ? Enforcement.Status(MergeFindingKind.NotCollected) : Enforcement.Status(finding.Kind);
            findings.Add(new Finding(Id(kind.ToString(), finding.Message), status ?? "changed", kind, finding.Message));
        }

        if (point.Kind == PointKind.None)
        {
            findings.Add(new Finding(Id("point"), "inconclusive", FindingKind.NotCompared, point.Reason!));
        }

        var datasets = current.Datasets.Select(Dataset).Concat(Gone(point)).ToList();
        return new DiffraResult(newest.Commit, point, new WindowInfo(input.Window.Count, input.Window.Count(commit => commit.Records.Count > 0), input.Unreadable))
        {
            Subject = newest.Subject,
            Branch = newest.Branch,
            Time = newest.Time,
            Tool = newest.Tool,
            Run = newest.Run,
            Workflows = [.. input.Records.Select(record => record.Workflow).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            Findings = Rank(findings),
            Existing = Rank(existing),
            Datasets = [.. datasets.OrderBy(dataset => dataset.Project, StringComparer.Ordinal).ThenBy(dataset => Order(dataset.Name)).ThenBy(dataset => string.Join(',', dataset.Dimensions.Values), StringComparer.Ordinal)],
        };
    }

    // Datasets appear in the order the root file declares them.
    private int Order(string name)
    {
        var index = input.Root.Datasets.Keys.ToList().IndexOf(name);
        return index < 0 ? int.MaxValue : index;
    }

    private ComparisonPoint Point()
    {
        if (input.Window.Count == 0)
        {
            return new ComparisonPoint(PointKind.None, Reason: "There is no earlier commit to compare with.");
        }

        var distance = input.Window.TakeWhile(commit => commit.Records.Count == 0).Count();
        return distance == input.Window.Count
            ? new ComparisonPoint(PointKind.None, Reason: $"None of the {Count(input.Window.Count, "commit")} before this one has a record, so no change can be attributed.")
            : new ComparisonPoint(distance == 0 ? input.Wanted : PointKind.Ancestor, input.Window[distance].Commit, distance);
    }

    /// <summary>A change to what decides the result is said before the result itself (ADR 0005, decision 3).</summary>
    private void Inputs(ComparisonPoint point)
    {
        if (point.Commit is null || input.Wanted == PointKind.Parent)
        {
            return;
        }

        var before = input.Window[point.Distance].Records;
        foreach (var (what, read) in new (string, Func<CommitRecord, string?>)[] { ("The root file", record => record.RootFile), ("The version of Diffra", record => record.Tool) })
        {
            var old = before.Select(read).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var now = input.Records.Select(read).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            if (old.Count > 0 && now.Count > 0 && !now.TrueForAll(old.Contains))
            {
                var detail = what == "The root file" ? "so rules or datasets may differ from the ones compared with" : $"from {old[0]} to {now[0]}";
                findings.Add(new Finding(Id("inputs", what), "changed", FindingKind.Inputs, $"{what} changed, {detail}."));
            }
        }
    }

    // A dataset recorded before and absent now. When it is required, the merge has said so.
    private IEnumerable<DatasetResult> Gone(ComparisonPoint point)
    {
        if (point.Commit is null)
        {
            return [];
        }

        // Only a workflow that has reported is asked what it left out.
        var reported = input.Records.Select(record => record.Workflow).ToHashSet(StringComparer.Ordinal);
        var before = RecordView.Of([.. input.Window[point.Distance].Records.Where(record => reported.Contains(record.Workflow))], input.Root);
        return before.Datasets
            .Where(values => current.Find(values.Identity) is null && input.Root.Projects.GetValueOrDefault(values.Project)?.Datasets.ContainsKey(values.Dataset) == true)
            .Select(values => new DatasetResult(values.Project, values.Dataset, input.Root.Datasets[values.Dataset].TypeName, "gone") { Dimensions = values.Dimensions, Reason = "It was recorded before and not for this commit." });
    }

    private DatasetResult Dataset(DatasetValues values)
    {
        input.Root.Datasets.TryGetValue(values.Dataset, out var declared);
        var type = declared?.TypeName ?? "unknown";
        if (values.Status != EntryStatus.Recorded || declared is null)
        {
            var state = values.Status switch { EntryStatus.Skipped => "skipped", EntryStatus.Recorded => "new", _ => "failed" };
            return new DatasetResult(values.Project, values.Dataset, type, state) { Dimensions = values.Dimensions, Reason = declared is null ? "The root file does not declare it." : values.Reason, Notes = values.Notes };
        }

        // Another workflow may have recorded this dataset at an older commit only.
        var found = window.FindIndex(view => view.Find(values.Identity) is { Status: EntryStatus.Recorded });
        var before = found < 0 ? null : window[found].Find(values.Identity);
        var pass = new DatasetPass(this, values, before, declared, input.Rules.Find(input.Root, values.Project, values.Dataset));
        return pass.Run(found, window.FindIndex(view => view.Records.Count > 0));
    }

    private static string Count(int count, string what) => $"{count.ToString(CultureInfo.InvariantCulture)} {what}{(count == 1 ? string.Empty : "s")}";

    private static string Id(params string?[] parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\u001f', parts))))[..12];

    private static int Weight(string status) => status switch { "fail" => 5, "inconclusive" => 4, "needs-review" => 3, "warn" => 2, _ => 1 };

    private static List<Finding> Rank(List<Finding> list) =>
    [
        .. list

            // Two rules may raise one value, such as a new test that fails; the more serious says it.
            .GroupBy(finding => finding.Field is null ? finding.Id : Id(finding.Project, finding.Dataset, string.Join(',', finding.Dimensions.Select(pair => $"{pair.Key}={pair.Value}")), finding.Field, finding.Key, finding.Part))
            .Select(same => same.MaxBy(finding => Weight(finding.Status))!)
            .OrderByDescending(finding => finding.Kind == FindingKind.Inputs)
            .ThenByDescending(finding => Weight(finding.Status))
            .ThenByDescending(finding => Math.Abs(finding.Relative ?? 0))
            .ThenBy(finding => finding.Dataset, StringComparer.Ordinal)
            .ThenBy(finding => finding.Subject, StringComparer.Ordinal)
            .ThenBy(finding => finding.Id, StringComparer.Ordinal),
    ];

    /// <summary>One field, key and part: where a value sits in a dataset.</summary>
    private readonly record struct Place(FieldDefinition Field, string FieldName, string Key, string? Part);

    /// <summary>The comparison of one dataset.</summary>
    private sealed class DatasetPass(Evaluation owner, DatasetValues now, DatasetValues? before, RootDataset dataset, RuleSet? rules)
    {
        private readonly IReadOnlyList<FieldDefinition> definitions = Definitions.Fields(dataset);
        private readonly List<Change> changes = [];
        private readonly List<Total> totals = [];
        private readonly HashSet<string> waiting = new(StringComparer.Ordinal);
        private int added;
        private int removed;
        private int changed;
        private int unchanged;
        private int unjudged;

        public DatasetResult Run(int found, int expected)
        {
            foreach (var name in now.Fields.Keys.Union(before?.Fields.Keys ?? Enumerable.Empty<string>()).OrderBy(Position).ThenBy(name => name, StringComparer.Ordinal))
            {
                Field(name);
            }

            var notes = new List<string>(now.Notes);
            if (found > expected && found >= 0)
            {
                notes.Add($"Compared with {owner.input.Window[found].Commit[..7]}, {Count(found, "commit")} back, the nearest that recorded it.");
            }

            if (waiting.Count > 0)
            {
                notes.Add($"{Count(waiting.Count, "noisy value")} shown and not judged: judging one takes {owner.minimumPoints} records of it.");
            }

            if (rules is null && unjudged > 0)
            {
                owner.findings.Add(Describe(Id("unjudged", now.Identity), "changed", FindingKind.Unjudged, $"{Count(unjudged, "change")}, and the project applies no rules to it."));
            }

            var truncated = new SortedDictionary<string, int>(now.Truncated, StringComparer.Ordinal);
            foreach (var (field, count) in before?.Truncated ?? [])
            {
                truncated[field] = Math.Max(count, truncated.GetValueOrDefault(field));
            }

            return new DatasetResult(now.Project, now.Dataset, dataset.TypeName, before is null ? "new" : "compared")
            {
                Dimensions = now.Dimensions,
                Rules = rules?.Name,
                Added = added,
                Removed = removed,
                Changed = changed,
                Unchanged = unchanged,
                Waiting = waiting.Count,
                Totals = totals,
                Changes = [.. changes.OrderByDescending(change => Math.Abs(change.Relative ?? 0)).ThenBy(change => change.Field, StringComparer.Ordinal).ThenBy(change => change.Key, StringComparer.Ordinal).Take(MaximumChanges)],
                Truncated = truncated,
                Notes = notes,
            };
        }

        private int Position(string name)
        {
            for (var index = 0; index < definitions.Count; index++)
            {
                if (definitions[index].Name == name)
                {
                    return index;
                }
            }

            return int.MaxValue;
        }

        private void Field(string name)
        {
            var mine = now.Fields.GetValueOrDefault(name) ?? [];
            var theirs = before?.Fields.GetValueOrDefault(name) ?? [];
            var scalar = mine.ContainsKey(string.Empty) || theirs.ContainsKey(string.Empty);
            var field = Definitions.Field(definitions, name, !scalar);
            var applied = field.Judged ? rules?.For(name) : null;
            foreach (var key in mine.Keys.Union(theirs.Keys).Order(StringComparer.Ordinal))
            {
                var place = new Place(field, name, key, null);
                var after = Reduced(mine.GetValueOrDefault(key), field);
                var old = Reduced(theirs.GetValueOrDefault(key), field);
                if (scalar && field.Numeric)
                {
                    Totals(place, old, after);
                }

                if (after is null)
                {
                    // A key a budget dropped is not known to be gone.
                    if (!now.Truncated.ContainsKey(name))
                    {
                        Gone(place, old!, applied);
                    }
                }
                else if (old is null)
                {
                    New(place, after, applied, isNew: before is not null && !before.Truncated.ContainsKey(name));
                }
                else
                {
                    Both(place, old, after, applied);
                }
            }
        }

        private Measure? Reduced(Measure? value, FieldDefinition field)
        {
            // A distribution is compared by the figure that sums it up, which its converter left as a list.
            if (value?.Text is not { } text || !field.Numeric || value.Number is not null || dataset.CollectionKind != "distribution")
            {
                return value;
            }

            var samples = text.Split(" → ").Select(part => ExactDecimal.TryParse(part, out var number) ? number : ExactDecimal.Zero).Order().ToList();
            return samples.Count == 0 ? value : Measure.Of(Median(samples).ToString());
        }

        private void Totals(Place place, Measure? old, Measure? after)
        {
            var (from, to) = (old?.Number, after?.Number);
            var moved = from is { } a && to is { } b ? b.CompareTo(a) : 0;
            totals.Add(new Total(place.FieldName, old?.Text, after?.Text, Summary(old, after, place.Field), moved != 0)
            {
                Relative = from is { } start && to is { } end ? Show.Relative(start, end) : null,
                Direction = moved == 0 || place.Field.Better == BetterDirection.None ? "none" : moved > 0 == (place.Field.Better == BetterDirection.Higher) ? "better" : "worse",
            });
        }

        private void Gone(Place place, Measure old, FieldRules? applied)
        {
            removed++;
            unjudged++;
            changes.Add(new Change("removed", place.FieldName, place.Key, null, old.ToString(), null, "removed"));
            var severity = applied?.Removed;
            if (applied?.Impact is { } impacts && old.Parts.GetValueOrDefault("onRemove") is { } impact)
            {
                Impact(place, impacts, impact, $"removed: {old.Parts.GetValueOrDefault("shape")}", old, null);
            }
            else if (severity is { } raised)
            {
                Raise(place, raised, FindingKind.Removed, "removed", "a key removed", old, null);
            }
        }

        private void New(Place place, Measure after, FieldRules? applied, bool isNew)
        {
            if (isNew)
            {
                added++;
                unjudged++;
                changes.Add(new Change("added", place.FieldName, place.Key, null, null, after.ToString(), $"added: {Show.Value(after, place.Field)}"));
            }

            if (applied is null)
            {
                return;
            }

            var worst = Check(place, null, after, applied, isNew || before is null);
            if (isNew)
            {
                foreach (var rule in applied.Versus.Where(rule => rule.Transitions.Any(transition => transition.From == "*" && transition.Matches(null, after.Tag ?? after.Text))))
                {
                    worst = Worse(worst, rule.Severity);
                    Raise(place, rule.Severity, FindingKind.Change, $"added as {after}", "a new value of this kind", null, after);
                }

                if (applied.Impact is { } impacts && after.Parts.GetValueOrDefault("onAdd") is { } impact)
                {
                    Impact(place, impacts, impact, $"added: {after.Parts.GetValueOrDefault("shape")}", null, after);
                }
                else if (applied.Added is { } severity && severity > worst)
                {
                    Raise(place, severity, FindingKind.Added, $"added{(place.Field.Numeric ? ": " + Show.Value(after, place.Field) : string.Empty)}", "a key added", null, after);
                }
            }

            foreach (var (part, value) in after.Parts)
            {
                if (Rules(applied, null, after, part) is { } nested)
                {
                    var at = place with { Field = Part(place.Field, part), Part = part };
                    Check(at, null, Measure.Of(value), nested, isNew || before is null, after);
                }
            }
        }

        private void Both(Place place, Measure old, Measure after, FieldRules? applied)
        {
            if (after.Parts.Count == 0 && old.Parts.Count == 0)
            {
                Single(place, old, after, applied, after);
                return;
            }

            // A variant is its tag first; its parts are compared only while the tag stays the same.
            var touched = false;
            if (after.Tag != old.Tag)
            {
                touched = true;
                changes.Add(new Change("changed", place.FieldName, place.Key, null, old.Tag, after.Tag, $"{old.Tag ?? "none"} → {after.Tag ?? "none"}"));
                unjudged++;
                Transitions(place, old, after, applied);
            }
            else
            {
                Check(place, old, after, applied, false);
                foreach (var part in Compared(place.Field, old, after))
                {
                    var at = place with { Field = Part(place.Field, part), Part = part };
                    touched |= Single(at, old.Part(part), after.Part(part), Rules(applied, old, after, part), after);
                }

                if (applied?.Impact is { } impacts && old.Parts.GetValueOrDefault("shape") != after.Parts.GetValueOrDefault("shape"))
                {
                    Impact(place, impacts, old.Parts.GetValueOrDefault("onChange") ?? "review", $"{old.Parts.GetValueOrDefault("shape")} → {after.Parts.GetValueOrDefault("shape")}", old, after);
                }
            }

            if (touched)
            {
                changed++;
            }
            else
            {
                unchanged++;
            }
        }

        private static IEnumerable<string> Compared(FieldDefinition field, Measure old, Measure after) =>
            field.Parts is { } parts && field.Kind == MeasureKind.Record
                ? parts.Select(part => part.Name).Where(name => old.Parts.ContainsKey(name) || after.Parts.ContainsKey(name))
                : old.Parts.Keys.Union(after.Parts.Keys).Where(name => name != "tag").Order(StringComparer.Ordinal);

        private static FieldDefinition Part(FieldDefinition field, string name) =>
            field.Part(name) ?? new FieldDefinition(name, MeasureKind.Text, Judged: field.Kind != MeasureKind.Variant);

        private static FieldRules? Rules(FieldRules? applied, Measure? old, Measure after, string part) =>
            applied is null ? null
            : after.Tag is { } tag && (old is null || old.Tag == tag) && applied.When.TryGetValue(tag, out var parts) && parts.TryGetValue(part, out var nested) ? nested
            : applied.Parts.GetValueOrDefault(part);

        /// <summary>Compares one number or text. Returns whether it changed.</summary>
        private bool Single(Place place, Measure? old, Measure? after, FieldRules? applied, Measure whole)
        {
            var same = old is null ? after is null : old.Equals(after);
            var standsAlone = place.Part is null;
            var noisyPart = place is { Part: not null, Field.Noisy: true };
            if (standsAlone && same)
            {
                unchanged++;
            }

            if (!same)
            {
                changed += standsAlone ? 1 : 0;
                unjudged += place.Field is { Judged: true, Noisy: false } ? 1 : 0;

                // Every test's duration differs on every run, so a noisy part is listed only when it is judged.
                if (!noisyPart || place.Field.Kind == MeasureKind.Ratio || place.FieldName == "jobs")
                {
                    changes.Add(new Change("changed", place.FieldName, place.Key, place.Part, old?.Text, after?.Text, Summary(old, after, place.Field)) { Relative = Relative(old, after) });
                }
            }

            if (after is null || applied is null || !place.Field.Judged)
            {
                return !same && !noisyPart;
            }

            var raised = Check(place, old, after, applied, old is null, whole);
            if (!same)
            {
                raised = Worse(raised, Versus(place, old, after, applied, whole));
            }

            if (applied.Series is { } series)
            {
                Series(place, after, series.Levels, series, whole);
            }

            return !same && !noisyPart;
        }

        private void Transitions(Place place, Measure old, Measure after, FieldRules? applied)
        {
            var hit = applied?.Versus.Where(rule => rule.Changed || rule.Transitions.Any(transition => transition.Matches(old.Tag, after.Tag))).MaxBy(rule => rule.Severity);
            var check = applied?.Check.Where(rule => rule.Is?.Contains(after.Tag) == true).MaxBy(rule => rule.Severity);
            var severity = Worse(hit?.Severity ?? Severity.Pass, check?.Severity ?? Severity.Pass);
            Raise(place, severity, FindingKind.Change, $"{old.Tag ?? "none"} → {after.Tag ?? "none"}", $"{old.Tag} to {after.Tag}", old, after);
        }

        private Severity Versus(Place place, Measure? old, Measure after, FieldRules applied, Measure whole)
        {
            if (applied.Versus.Count == 0)
            {
                return Severity.Pass;
            }

            var field = place.Field;
            var direction = field.Better;
            VersusRule? hit = null;
            string? text = null;
            foreach (var rule in applied.Versus.OrderByDescending(rule => rule.Severity))
            {
                var change = old is null ? null : rule.Changes.FirstOrDefault(change => Numbers(old, after, field) is var (from, to) && change.Matches(from, to, direction));
                var transition = rule.Transitions.FirstOrDefault(transition => transition.Matches(old?.Text, after.Text));
                var anything = rule.Changed && !rule.Except.Any(except => except.Matches(old?.Text, after.Text));
                if (change is not null || transition is not null || anything)
                {
                    (hit, text) = (rule, change?.Text(field) ?? (transition is null ? "any change" : $"{transition.From} to {transition.To}"));
                    break;
                }
            }

            if (hit is null)
            {
                return Severity.Pass;
            }

            // A noisy value has to leave the range of its history as well, whatever it is compared with.
            if (field.Noisy)
            {
                Series(place, after, applied.Versus, null, whole, old);
                return Severity.Pass;
            }

            Raise(place, hit.Severity, FindingKind.Change, Summary(old, after, field), text, old, after, whole);
            return hit.Severity;
        }

        private static (ExactDecimal From, ExactDecimal To)? Numbers(Measure? old, Measure? after, FieldDefinition field)
        {
            if (field.Kind == MeasureKind.Datetime)
            {
                return Time(old) is { } start && Time(after) is { } end ? (start, end) : null;
            }

            return old?.Number is { } from && after?.Number is { } to ? (from, to) : null;
        }

        private static ExactDecimal? Time(Measure? value) =>
            DateTimeOffset.TryParse(value?.Text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                ? ExactDecimal.From(time.UtcTicks) * ExactDecimal.From(100)
                : null;

        /// <summary>
        /// Applies the rules on a value alone. A value that broke the same rule before and is no worse now is
        /// not this commit's doing, so it is kept apart.
        /// </summary>
        private Severity Check(Place place, Measure? old, Measure after, FieldRules? applied, bool isNew, Measure? whole = null)
        {
            var hit = applied?.Check.Where(rule => Breaks(rule, after, place.Field)).MaxBy(rule => rule.Severity);
            if (hit is null)
            {
                return Severity.Pass;
            }

            var text = hit.Above is { } above ? $"above {Show.Number(above, place.Field)}"
                : hit.Below is { } below ? $"below {Show.Number(below, place.Field)}"
                : hit.AgeAbove is { } age ? $"older than {Show.Number(age, new FieldDefinition("age", MeasureKind.Duration))}"
                : $"is {string.Join(" or ", hit.Is ?? [])}";
            // With nothing to compare with, nothing shows whose doing it is. A rule the project wrote still counts.
            var stood = before is null
                ? rules?.Name == RuleSet.Recommended
                : !isNew && old is not null && Breaks(hit, old, place.Field) && !IsWorse(hit, old, after);
            var summary = place.Field.Numeric && old?.Number is not null && !stood ? Summary(old, after, place.Field) : Show.Value(after, place.Field);
            Raise(place, place.Field.Noisy && hit.Severity == Severity.Fail ? Severity.NeedsReview : hit.Severity, FindingKind.Check, summary, text, old, after, whole, stood);
            return stood ? Severity.Pass : hit.Severity;
        }

        private bool Breaks(CheckRule rule, Measure value, FieldDefinition field)
        {
            if (rule.AgeAbove is { } age)
            {
                var recorded = owner.input.Records.Max(record => record.Time);
                return Time(value) is { } time && (ExactDecimal.From(recorded.UtcTicks) * ExactDecimal.From(100)) - time > age;
            }

            return (rule.Above is { } above && value.Number > above)
                || (rule.Below is { } below && value.Number < below)
                || (rule.Is is { } members && members.Contains((field.Kind == MeasureKind.Variant ? value.Tag : value.Text) ?? string.Empty));
        }

        private static bool IsWorse(CheckRule rule, Measure old, Measure after) =>
            (rule.Above is not null && after.Number > old.Number) || (rule.Below is not null && after.Number < old.Number);

        /// <summary>Judges a value against its own history (ADR 0003, decision 5).</summary>
        private void Series(Place place, Measure after, IReadOnlyList<VersusRule> levels, SeriesRule? series, Measure whole, Measure? old = null)
        {
            if (after.Number is not { } value)
            {
                return;
            }

            var field = place.Field;
            var points = Points(place, series);
            var needed = series?.MinPoints ?? owner.minimumPoints;
            if (points.Count < needed)
            {
                waiting.Add($"{place.FieldName}\u001f{place.Key}\u001f{place.Part}");
                return;
            }

            var history = points.AsEnumerable().Reverse().Select(point => new HistoryPoint(point.Commit, point.Value.ToString())).Append(new HistoryPoint(owner.input.Records[0].Commit, value.ToString())).ToList();
            var numbers = points.ConvertAll(point => point.Value);
            var reference = old?.Number ?? Middle(numbers, series?.Mean == true);
            if (owner.input.OnTarget && field.Noisy && Shift(place, value, points, levels, series, needed) is { } shift)
            {
                owner.findings.Add(shift with { History = history });
                return;
            }

            // A deterministic value has no noise to allow for, so its threshold alone decides.
            if (field.Noisy && value <= numbers.Max() && value >= numbers.Min())
            {
                return;
            }

            foreach (var rule in levels.OrderByDescending(rule => rule.Severity))
            {
                if (rule.Changes.FirstOrDefault(change => change.Matches(reference, value, field.Better)) is not { } change)
                {
                    continue;
                }

                var severity = rule.Severity == Severity.Fail ? Severity.NeedsReview : rule.Severity;
                var spread = numbers.Max() - numbers.Min();
                var suggestion = series?.Suggest is { } factor ? $" A threshold of {Show.Number(ExactDecimal.Parse((spread.ToDouble() * factor).ToString("F9", CultureInfo.InvariantCulture)), field)} would be {factor.ToString(CultureInfo.InvariantCulture)} times that range." : string.Empty;
                var finding = Raised(place, severity, FindingKind.Series, Summary(Measure.Of(reference.ToString()), after, field), $"{change.Text(field)}, against its history", Measure.Of(reference.ToString()), after, whole);
                owner.findings.Add(finding with
                {
                    History = history,
                    Detail = $"Outside the range of the last {Count(numbers.Count, "record")}: {Show.Number(numbers.Min(), field)} to {Show.Number(numbers.Max(), field)}.{suggestion}",
                });
                return;
            }
        }

        /// <summary>
        /// A shift that has held for <see cref="ShiftCommits"/> recorded commits in a row, all on one side of
        /// everything recorded before them. That is no longer noise, so it needs action.
        /// </summary>
        private Finding? Shift(Place place, ExactDecimal value, List<(string Commit, ExactDecimal Value)> points, IReadOnlyList<VersusRule> levels, SeriesRule? series, int needed)
        {
            var recent = points.Take(ShiftCommits - 1).Select(point => point.Value).Prepend(value).ToList();
            var earlier = points.Skip(ShiftCommits - 1).ToList();
            if (earlier.Count < Math.Max(2, needed - ShiftCommits))
            {
                return null;
            }

            // Recent commits that already moved are not part of the history they moved from.
            var old = earlier.ConvertAll(point => point.Value);
            var level = Middle([.. old.Skip(old.Count / 3)], series?.Mean == true);
            var steady = old.Skip(old.Count / 3).ToList();
            var above = recent.TrueForAll(number => number > steady.Max());
            var below = recent.TrueForAll(number => number < steady.Min());
            var change = levels.SelectMany(rule => rule.Changes).FirstOrDefault(change => recent.TrueForAll(number => change.Matches(level, number, place.Field.Better)));
            if ((!above && !below) || change is null)
            {
                return null;
            }

            var held = recent.Count + old.TakeWhile(number => above ? number > steady.Max() : number < steady.Min()).Count();
            var since = held <= 1 ? owner.input.Records[0].Commit : points[held - 2].Commit;
            var before = Measure.Of(level.ToString());
            return Raised(place, Severity.Fail, FindingKind.Shift, Summary(before, Measure.Of(value.ToString()), place.Field), $"{change.Text(place.Field)}, for {ShiftCommits} commits in a row", before, Measure.Of(value.ToString()))
                with { Detail = $"It has held for {Count(held, "recorded commit")}{(series?.ChangePoint == false ? string.Empty : $", since {since[..7]}")}." };
        }

        private List<(string Commit, ExactDecimal Value)> Points(Place place, SeriesRule? series)
        {
            var points = new List<(string, ExactDecimal)>();
            var newest = owner.input.Records.Max(record => record.Time);
            for (var index = 0; index < owner.window.Count && index < (series?.Commits ?? int.MaxValue); index++)
            {
                var view = owner.window[index];
                if (series?.MaxAge is { } age && view.Records.Count > 0 && ExactDecimal.From((newest - view.Records.Max(record => record.Time)).Ticks) * ExactDecimal.From(100) > age)
                {
                    break;
                }

                var value = Reduced(view.Find(now.Identity)?.Find(place.FieldName, place.Key), place.Field);
                if ((place.Part is null ? value : value?.Part(place.Part))?.Number is { } number)
                {
                    points.Add((owner.input.Window[index].Commit, number));
                }
            }

            return points;
        }

        private static ExactDecimal Middle(List<ExactDecimal> numbers, bool mean) => mean
            ? numbers.Aggregate(ExactDecimal.Zero, (sum, number) => sum + number).DivideBy(ExactDecimal.From(numbers.Count), 9)
            : Median([.. numbers.Order()]);

        private static ExactDecimal Median(List<ExactDecimal> sorted) => sorted.Count % 2 == 1
            ? sorted[sorted.Count / 2]
            : (sorted[(sorted.Count / 2) - 1] + sorted[sorted.Count / 2]).DivideBy(ExactDecimal.From(2), 9);

        private void Impact(Place place, IReadOnlyDictionary<string, Severity> impacts, string impact, string summary, Measure? old, Measure? after) =>
            Raise(place, impacts.GetValueOrDefault(impact), FindingKind.Impact, summary, impact, old, after);

        private void Raise(Place place, Severity severity, FindingKind kind, string summary, string? rule, Measure? old, Measure? after, Measure? whole = null, bool stood = false)
        {
            if (severity != Severity.Pass)
            {
                (stood ? owner.existing : owner.findings).Add(Raised(place, severity, kind, summary, rule, old, after, whole));
            }
        }

        private Finding Raised(Place place, Severity severity, FindingKind kind, string summary, string? rule, Measure? old, Measure? after, Measure? whole = null)
        {
            var parts = (whole ?? after ?? old)?.Parts;
            return Describe(Id(now.Identity, place.FieldName, place.Key, place.Part, kind.ToString()), RuleReader.Word(severity), kind, summary) with
            {
                Field = place.FieldName,
                Key = place.Key.Length == 0 ? null : place.Key,
                Part = place.Part,
                Before = old?.ToString(),
                After = after?.ToString(),
                Relative = Relative(old, after),
                Rule = rule,
                Detail = parts?.GetValueOrDefault("message") ?? parts?.GetValueOrDefault("reason"),
            };
        }

        private Finding Describe(string id, string status, FindingKind kind, string summary) => new(id, status, kind, summary)
        {
            Project = now.Project,
            Dataset = now.Dataset,
            Type = dataset.TypeName,
            Dimensions = now.Dimensions,
        };

        private static double? Relative(Measure? old, Measure? after) =>
            old?.Number is { } from && after?.Number is { } to ? Show.Relative(from, to) : null;

        private static string Summary(Measure? old, Measure? after, FieldDefinition field)
        {
            if (old is null)
            {
                return Show.Value(after, field);
            }

            var text = $"{Show.Value(old, field)} → {Show.Value(after, field)}";
            return field.Numeric && old.Number is { } from && after?.Number is { } to && from.CompareTo(to) != 0 ? $"{text} ({Show.Change(from, to, field)})" : text;
        }

        private static Severity Worse(Severity first, Severity second) => first > second ? first : second;
    }
}
