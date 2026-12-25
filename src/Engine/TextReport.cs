using System.Globalization;
using System.Text;
using Diffra.Protocol;

namespace Diffra.Engine;

/// <summary>Writes a result as plain text, for a terminal or a job's log.</summary>
public static class TextReport
{
    /// <summary>The result with every finding, one a line.</summary>
    public static string Write(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = new StringBuilder();
        text.Append(Attention.Label(result.Attention)).Append(": ").Append(Headline(result)).Append('\n');
        text.Append(Point(result)).Append('\n');
        foreach (var finding in result.Findings)
        {
            text.Append("  ").Append(finding.Status.PadRight(13)).Append(Name(finding)).Append(": ").Append(finding.Summary);
            if (finding.Rule is { } rule && finding.Kind != FindingKind.Impact)
            {
                text.Append("  [").Append(rule).Append(']');
            }

            text.Append('\n');
        }

        if (result.Existing.Count > 0)
        {
            text.Append("  Already there: ").Append(Count(result.Existing.Count, "finding")).Append(".\n");
        }

        foreach (var dataset in result.Datasets)
        {
            text.Append("  ").Append(Dataset(dataset)).Append(": ").Append(State(dataset)).Append('\n');
        }

        return text.ToString().TrimEnd('\n');
    }

    /// <summary>One line on how much was found: <c>2 findings in 7 datasets</c>.</summary>
    public static string Headline(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return result.Findings.Count == 0
            ? $"nothing to look at in {Count(result.Datasets.Count, "dataset")}"
            : $"{Count(result.Findings.Count, "finding")} in {Count(result.Datasets.Count, "dataset")}";
    }

    /// <summary>One line on what the commit was compared with.</summary>
    public static string Point(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var commit = result.Point.Commit?[..7];
        var history = $"History: {result.Window.Recorded.ToString(CultureInfo.InvariantCulture)} of {Count(result.Window.Commits, "commit")}{(result.Window.Unreadable > 0 ? $", {result.Window.Unreadable} unreadable" : string.Empty)}.";
        return result.Point.Kind switch
        {
            PointKind.Target => $"Compared with {commit}, the target's tip. {history}",
            PointKind.MergeBase => $"Compared with {commit}, where it left the target. {history}",
            PointKind.Parent => $"Compared with {commit}, the commit before. {history}",
            PointKind.Ancestor => $"Compared with {commit}, {Count(result.Point.Distance, "commit")} further back than wanted: the ones between have no record. {history}",
            PointKind.Given => $"Compared with {commit}. {history}",
            _ => $"Not compared. {history}",
        };
    }

    /// <summary>A finding's dataset, dimensions and subject.</summary>
    public static string Name(Finding finding)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var name = finding.Dataset.Length == 0 ? "diffra" : finding.Dataset + Dimensions(finding.Dimensions);
        return finding.Subject.Length == 0 ? name : $"{name} {finding.Subject}";
    }

    public static string Dataset(DatasetResult dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        return dataset.Name + Dimensions(dataset.Dimensions);
    }

    /// <summary>What happened to a dataset, in a few words.</summary>
    public static string State(DatasetResult dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        if (dataset.State != "compared")
        {
            return dataset.State switch
            {
                "new" => "nothing earlier to compare with",
                "gone" => "recorded before, not for this commit",
                _ => dataset.Reason is { } reason ? $"{dataset.State}: {reason}" : dataset.State,
            };
        }

        var totals = dataset.Totals.Where(total => total.Changed).Take(3).Select(total => $"{total.Field} {total.Summary}").ToList();
        var counts = new[] { (dataset.Changed, "changed"), (dataset.Added, "added"), (dataset.Removed, "removed") }.Where(part => part.Item1 > 0).Select(part => $"{part.Item1} {part.Item2}").ToList();
        return counts.Count == 0 ? "no change" : string.Join(", ", counts) + (totals.Count == 0 ? string.Empty : $" ({string.Join("; ", totals)})");
    }

    /// <summary>A count with its noun: <c>1 commit</c>, <c>2 commits</c>.</summary>
    public static string Count(int count, string what) => $"{count.ToString("N0", CultureInfo.InvariantCulture)} {what}{(count == 1 ? string.Empty : "s")}";

    private static string Dimensions(IReadOnlyDictionary<string, string> dimensions) =>
        dimensions.Count == 0 ? string.Empty : $" [{string.Join(", ", dimensions.Select(pair => $"{pair.Key}={pair.Value}"))}]";
}
