using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Engine;

/// <summary>One value on one commit.</summary>
public sealed record TrendPoint(string Commit, DateTimeOffset Time, string? Subject, string Value);

/// <summary>One value of one dataset over commits, oldest first.</summary>
public sealed record Trend(string Project, string Dataset, IReadOnlyDictionary<string, string> Dimensions, string Field, string? Key, string? Part, IReadOnlyList<TrendPoint> Points)
{
    public string? Unit { get; init; }

    public MeasureKind Kind { get; init; }

    public BetterDirection Better { get; init; }

    /// <summary>What the trend is of: the field and key, with the part.</summary>
    public string Name => string.Join(' ', new[] { Field == Definitions.CustomField ? null : Field, Key, Part }.Where(text => !string.IsNullOrEmpty(text)));
}

/// <summary>Which values to follow. Anything left out matches everything.</summary>
public sealed record TrendQuery(string? Project = null, string? Dataset = null, string? Field = null, string? Key = null, string? Part = null);

/// <summary>Reads how values moved over the recorded commits.</summary>
public static class Trends
{
    /// <summary>
    /// The number values that match, one trend for each. Without a key only the fields that have none are read, so
    /// that a dataset of 10,000 tests gives its totals and not 10,000 lines.
    /// </summary>
    public static IReadOnlyList<Trend> Read(IEnumerable<WindowCommit> commits, RootFileDocument root, TrendQuery query)
    {
        ArgumentNullException.ThrowIfNull(commits);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(query);
        var found = new SortedDictionary<string, (Trend Trend, List<TrendPoint> Points)>(StringComparer.Ordinal);
        // The window is newest first, so it is turned round before the sort, which leaves commits of one second as they are.
        foreach (var commit in commits.Where(commit => commit.Records.Count > 0).Reverse().OrderBy(commit => commit.Records[0].Time))
        {
            foreach (var values in RecordView.Of(commit.Records, root).Datasets.Where(values => Matches(query.Project, values.Project) && Matches(query.Dataset, values.Dataset)))
            {
                if (!root.Datasets.TryGetValue(values.Dataset, out var declared))
                {
                    continue;
                }

                var fields = Definitions.Fields(declared);
                foreach (var (name, keyed) in values.Fields.Where(field => Matches(query.Field, field.Key)))
                {
                    foreach (var (key, measure) in keyed.Where(pair => query.Key is null ? pair.Key.Length == 0 : pair.Key == query.Key))
                    {
                        foreach (var (part, text, field) in Numbers(measure, Definitions.Field(fields, name, key.Length > 0)).Where(number => Matches(query.Part, number.Part)))
                        {
                            var identity = string.Join('\u0001', values.Identity, name, key, part);
                            if (!found.TryGetValue(identity, out var entry))
                            {
                                var points = new List<TrendPoint>();
                                found[identity] = entry = (new Trend(values.Project, values.Dataset, values.Dimensions, name, key.Length == 0 ? null : key, part, points) { Unit = field.Unit, Kind = field.Kind, Better = field.Better }, points);
                            }

                            entry.Points.Add(new TrendPoint(commit.Commit, commit.Records[0].Time, commit.Records[0].Subject, text));
                        }
                    }
                }
            }
        }

        return [.. found.Values.Select(entry => entry.Trend)];
    }

    private static bool Matches(string? wanted, string? value) => wanted is null || wanted == value;

    private static IEnumerable<(string? Part, string Text, FieldDefinition Field)> Numbers(Measure measure, FieldDefinition field)
    {
        if (measure.Text is { } text)
        {
            if (ExactDecimal.TryParse(text, out _))
            {
                yield return (null, text, field);
            }

            yield break;
        }

        foreach (var (name, value) in measure.Parts ?? new Dictionary<string, string>())
        {
            if (ExactDecimal.TryParse(value, out _) && field.Parts?.FirstOrDefault(part => part.Name == name) is { } part)
            {
                yield return (name, value, part);
            }
        }
    }
}
