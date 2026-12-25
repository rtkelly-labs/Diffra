using System.Globalization;
using System.Text;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Reports;

/// <summary>
/// The pull request comment: one screen, with the rest folded away, and nothing at all when the result is quiet
/// (docs/adr/0006-pr-output-and-attention-levels.md).
/// </summary>
public static class CommentReport
{
    /// <summary>The first line of every comment, which finds the one to replace.</summary>
    public const string Marker = "<!-- diffra -->";

    /// <summary>GitHub refuses a comment over 65,536 characters.</summary>
    private const int MaximumLength = 60_000;

    public static string Write(DiffraResult result, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        return result.Attention == AttentionLevel.Quiet ? string.Empty : Any(result, options);
    }

    /// <summary>The comment even when the result is quiet, to replace one that is already there.</summary>
    public static string Any(DiffraResult result, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        var groups = FindingGroup.Of(result.Findings);
        var columns = Math.Min(4, options.Limits.Columns);
        var text = new StringBuilder(Marker).Append('\n');
        text.Append("### ").Append(Attention.Label(result.Attention)).Append(": ").Append(TextReport.Headline(result)).Append("\n\n");
        text.Append(MarkdownText.Point(result)).Append('\n');

        // The heading, the point, the table's two lines, the overflow and the footer take ten lines with their gaps.
        var room = Math.Max(1, Math.Min(options.Limits.Findings, options.Limits.Lines - 10 - (options.Waiting.Count > 0 ? 2 : 0)));
        if (groups.Count > 0)
        {
            text.Append('\n');
            MarkdownText.Table(text, groups.Take(room), columns);
            if (groups.Count > room)
            {
                text.Append("\nand ").Append(TextReport.Count(groups.Skip(room).Sum(group => group.Findings.Count), "more finding")).Append(", listed below.\n");
            }
        }

        if (options.Waiting.Count > 0)
        {
            text.Append("\nStill running: ").AppendJoin(", ", options.Waiting.Take(5).Select(name => Markdown.Code(name, 60))).Append(".\n");
        }

        var details = new StringBuilder();
        if (groups.Count > room || groups.Any(group => group.Findings.Count > 1))
        {
            details.Append("**Every finding**\n\n");
            MarkdownText.Table(details, FindingGroup.Of(result.Findings).SelectMany(group => group.Findings).Select(finding => new FindingGroup([finding])), columns, 200);
            details.Append('\n');
        }

        details.Append("**Datasets**\n\n");
        MarkdownText.Datasets(details, result, 100);
        var footer = Footer(options);
        if (text.Length + details.Length + footer.Length > MaximumLength)
        {
            details.Length = Math.Max(0, details.ToString().LastIndexOf('\n', MaximumLength - text.Length - footer.Length));
            details.Append("\n\nThe rest is in the full report.\n");
        }

        text.Append("\n<details><summary>What was compared</summary>\n\n").Append(details).Append("\n</details>\n").Append(footer);
        return text.ToString();
    }

    /// <summary>
    /// The first line where HTML is shown as text and not read: a link definition that nothing uses, which every
    /// Markdown reader leaves out.
    /// </summary>
    public const string PlainMarker = "[//]: # (diffra)";

    /// <summary>The comment for a host that does not read HTML in Markdown. What was folded away becomes a section.</summary>
    public static string WithoutHtml(string comment)
    {
        ArgumentNullException.ThrowIfNull(comment);
        return comment.Replace(Marker, PlainMarker + "\n", StringComparison.Ordinal)
            .Replace("<details><summary>What was compared</summary>", "#### What was compared", StringComparison.Ordinal)
            .Replace("\n</details>\n", string.Empty, StringComparison.Ordinal);
    }

    private static string Footer(ReportOptions options)
    {
        var parts = new List<string>();
        if (options.Link is { } link)
        {
            parts.Add(Markdown.Link("Full report", link));
        }

        if (options.Download is { } download)
        {
            parts.Add($"For an agent: {Markdown.Code(download, 400)}, then `diffra show diffra-result --format agent`");
        }

        return parts.Count == 0 ? string.Empty : $"\n{string.Join(" · ", parts)}\n";
    }
}

/// <summary>The summary page: every finding, what was there before, and every dataset.</summary>
public static class SummaryReport
{
    /// <summary>GitHub drops a step's summary over 1 MiB.</summary>
    private const int MaximumLength = 900_000;

    public static string Write(DiffraResult result, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        var text = new StringBuilder("## ").Append(Attention.Label(result.Attention)).Append(": ").Append(TextReport.Headline(result)).Append("\n\n");
        text.Append(MarkdownText.Point(result)).Append('\n');
        if (result.Findings.Count > 0)
        {
            text.Append("\n### Findings\n\n");
            MarkdownText.Table(text, FindingGroup.Of(result.Findings).SelectMany(group => group.Findings).Select(finding => new FindingGroup([finding])), 4, 500);
        }

        text.Append("\n### Datasets\n\n");
        MarkdownText.Datasets(text, result, 500);
        foreach (var dataset in result.Datasets.Where(dataset => dataset.Changes.Count > 0))
        {
            text.Append("\n<details><summary>").Append(Markdown.Text(TextReport.Dataset(dataset))).Append(": ").Append(Markdown.Text(TextReport.State(dataset))).Append("</summary>\n\n| Value | Change |\n| --- | --- |\n");
            foreach (var change in dataset.Changes.Take(200))
            {
                text.Append("| ").Append(Markdown.Text(string.Join(' ', new[] { change.Field == Definitions.CustomField ? null : change.Field, change.Key, change.Part }.Where(part => !string.IsNullOrEmpty(part))))).Append(" | ").Append(Markdown.Text(change.Summary)).Append(" |\n");
            }

            var more = dataset.Added + dataset.Removed + dataset.Changed - Math.Min(200, dataset.Changes.Count);
            text.Append(more > 0 ? $"\nand {TextReport.Count(more, "more change")}.\n" : string.Empty).Append("\n</details>\n");
            if (text.Length > MaximumLength)
            {
                return text.Append("\nThe rest is in the full report.\n").ToString();
            }
        }

        if (result.Existing.Count > 0)
        {
            text.Append("\n<details><summary>Already there: ").Append(TextReport.Count(result.Existing.Count, "finding")).Append(" this commit did not cause</summary>\n\n");
            MarkdownText.Table(text, FindingGroup.Of(result.Existing), 4, 200);
            text.Append("\n</details>\n");
        }

        return options.Download is { } download ? text.Append("\nDownload: ").Append(Markdown.Code(download, 400)).Append('\n').ToString() : text.ToString();
    }
}

/// <summary>What a coding agent needs first, within a budget of tokens.</summary>
public static class AgentReport
{
    // A token is about four characters of English; names and numbers take more, so three is assumed.
    private const int CharactersPerToken = 3;

    public static string Write(DiffraResult result, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        var budget = options.Limits.AgentTokens * CharactersPerToken;
        var groups = FindingGroup.Of(result.Findings);
        var text = new StringBuilder("attention: ").Append(Attention.Token(result.Attention)).Append('\n');
        text.Append("commit: ").Append(result.Commit[..12]).Append(result.Point.Commit is { } before ? $" against {before[..12]}" : " with nothing to compare with").Append('\n');
        text.Append("findings: ").Append(result.Findings.Count).Append(result.Existing.Count > 0 ? $" (and {result.Existing.Count} already there)" : string.Empty).Append('\n');
        const int tail = 90;
        for (var index = 0; index < groups.Count; index++)
        {
            var group = groups[index];
            var line = $"- {group.First.Status} {Markdown.Line(group.Name, 120)}: {Markdown.Line(group.Summary, 160)}{(group.First.Rule is { } rule ? $" [{Markdown.Line(rule, 60)}]" : string.Empty)}{(group.First.Detail is { } detail ? $" ({Markdown.Line(detail, 120)})" : string.Empty)}\n";
            if (text.Length + line.Length + tail > budget)
            {
                return text.Append(CultureInfo.InvariantCulture, $"{TextReport.Count(groups.Count - index, "more line")}: diffra show <result> --format text\n").ToString();
            }

            text.Append(line);
        }

        return text.ToString();
    }
}

internal static class MarkdownText
{
    private static readonly string[] Headings = ["", "What", "Change", "Rule"];

    public static string Point(DiffraResult result) => Markdown.Text(TextReport.Point(result), 400);

    /// <summary>A table with a row for each group. Fewer columns drop the last ones.</summary>
    public static void Table(StringBuilder text, IEnumerable<FindingGroup> groups, int columns, int maximum = int.MaxValue)
    {
        text.Append("| ").AppendJoin(" | ", Headings.Take(columns)).Append(" |\n|").Append(string.Concat(Enumerable.Repeat(" --- |", columns))).Append('\n');
        var rows = 0;
        foreach (var group in groups)
        {
            if (rows++ == maximum)
            {
                text.Append("\nMore are in the full report.\n");
                return;
            }

            string[] cells = [Word(group.First.Status), Markdown.Text(group.Name, 120), Markdown.Text(group.Summary, 160), Markdown.Text(group.First.Rule, 80)];
            text.Append("| ").AppendJoin(" | ", cells.Take(columns)).Append(" |\n");
        }
    }

    public static void Datasets(StringBuilder text, DiffraResult result, int maximum)
    {
        text.Append("| Dataset | Result |\n| --- | --- |\n");
        foreach (var dataset in result.Datasets.Take(maximum))
        {
            var notes = dataset.Notes.Count == 0 ? string.Empty : " " + string.Join(' ', dataset.Notes.Take(2));
            text.Append("| ").Append(Markdown.Text(TextReport.Dataset(dataset), 120)).Append(" | ").Append(Markdown.Text(TextReport.State(dataset) + "." + notes, 300)).Append(" |\n");
        }

        if (result.Datasets.Count > maximum)
        {
            text.Append("\nand ").Append(TextReport.Count(result.Datasets.Count - maximum, "more dataset")).Append(".\n");
        }
    }

    /// <summary>A status as a person reads it. The words carry the meaning, so no colour or picture is needed.</summary>
    public static string Word(string status) => status switch
    {
        "fail" => "**Fail**",
        "needs-review" => "Review",
        "warn" => "Warn",
        "inconclusive" => "Unknown",
        _ => "Changed",
    };
}
