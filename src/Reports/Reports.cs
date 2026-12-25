using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Reports;

/// <summary>What a report may say beyond the result: its limits, and where the rest is.</summary>
public sealed record ReportOptions
{
    public OutputLimits Limits { get; init; } = OutputLimits.Default;

    /// <summary>The page with the full report.</summary>
    public string? Link { get; init; }

    /// <summary>The command that downloads the result with the CI host's own program.</summary>
    public string? Download { get; init; }

    /// <summary>Workflows that have not finished, so what they measure is not in the result yet.</summary>
    public IReadOnlyList<string> Waiting { get; init; } = [];
}

/// <summary>One way to write a result.</summary>
/// <param name="Name">What <c>diffra show --format</c> calls it.</param>
/// <param name="File">The file name used in a result folder.</param>
public sealed record ReportFormat(string Name, string File, string MediaType, string Description, Func<DiffraResult, ReportOptions, string> Write)
{
    /// <summary>Written only when asked for (docs/adr/0008-optional-events-and-telemetry.md#decision).</summary>
    public bool OnRequest { get; init; }
}

/// <summary>Every format a result can be written in (docs/outputs.md).</summary>
public static class ReportFormats
{
    public static IReadOnlyList<ReportFormat> All { get; } =
    [
        new("text", "result.txt", "text/plain", "Plain text for a terminal or a log", (result, _) => TextReport.Write(result) + "\n"),
        new("json", "result.json", "application/json", "The result itself", (result, _) => ResultJson.Write(result)),
        new("comment", "comment.md", "text/markdown", "One screen of Markdown for a pull request, empty when quiet", CommentReport.Write),
        new("summary", "summary.md", "text/markdown", "Everything, as Markdown for a job's summary page", SummaryReport.Write),
        new("agent", "agent.md", "text/markdown", "About 500 tokens for a coding agent", AgentReport.Write),
        new("html", "report.html", "text/html", "Everything, as one page that needs no other file", HtmlReport.Write),
        new("sarif", "diffra.sarif", "application/sarif+json", "SARIF 2.1.0, for code scanning", (result, _) => ExchangeReports.Sarif(result)),
        new("junit", "junit.xml", "application/xml", "JUnit XML, one test for each dataset", (result, _) => ExchangeReports.JUnit(result)),
        new("codequality", "codequality.json", "application/json", "GitLab Code Quality", (result, _) => ExchangeReports.CodeQuality(result)),
        new("openmetrics", "metrics.txt", "application/openmetrics-text", "OpenMetrics, for Prometheus and GitLab metrics reports", (result, _) => ExchangeReports.OpenMetrics(result)),
        new("badge", "badge.svg", "image/svg+xml", "A badge with the attention level", (result, _) => ExchangeReports.Badge(result)),
        new("shields", "shields.json", "application/json", "A shields.io endpoint", (result, _) => ExchangeReports.Shields(result)),
        new("cloudevent", "event.json", "application/cloudevents+json", "A CloudEvents envelope around the result, on one line", (result, _) => ExchangeReports.CloudEvent(result)) { OnRequest = true },
        new("otlp", "otlp.json", "application/json", "The totals as OpenTelemetry metrics", (result, _) => ExchangeReports.Otlp(result)) { OnRequest = true },
    ];

    public static ReportFormat? Find(string name) => All.FirstOrDefault(format => format.Name == name);
}

/// <summary>Findings that say the same thing about different keys of one field.</summary>
public sealed record FindingGroup(IReadOnlyList<Finding> Findings)
{
    public Finding First => Findings[0];

    /// <summary>What happened: the finding's own summary, or how many keys and which come first.</summary>
    public string Summary
    {
        get
        {
            if (Findings.Count == 1)
            {
                return First.Summary;
            }

            var summaries = Findings.Select(finding => finding.Summary).Distinct(StringComparer.Ordinal).Take(2).ToList();
            var what = summaries.Count == 1 ? summaries[0] : First.Kind switch
            {
                FindingKind.Added => "added",
                FindingKind.Removed => "removed",
                _ => "changed; the largest is " + First.Summary,
            };
            return $"{Findings.Count} {what}";
        }
    }

    /// <summary>The dataset, with the subject, or with the first subjects of several.</summary>
    public string Name => Findings.Count == 1
        ? TextReport.Name(First)
        : $"{TextReport.Name(First)} and {TextReport.Count(Findings.Count - 1, "other")}";

    /// <summary>
    /// The findings grouped, the most serious first. The first group of every dataset that needs action comes
    /// before the rest, so that one noisy dataset cannot hide another (docs/adr/0006-pr-output-and-attention-levels.md, decision 6).
    /// </summary>
    public static IReadOnlyList<FindingGroup> Of(IReadOnlyList<Finding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        var groups = findings
            .GroupBy(finding => (finding.Status, finding.Kind, finding.Project, finding.Dataset, string.Join(',', finding.Dimensions.Select(pair => pair.Key + "=" + pair.Value)), Field: finding.Key is null ? finding.Id : finding.Field, finding.Part, finding.Rule))
            .Select(group => new FindingGroup([.. group])).ToList();
        var leading = groups.Where(group => group.First.Status == "fail").DistinctBy(group => (group.First.Project, group.First.Dataset)).ToHashSet();
        return [.. groups.Where(leading.Contains), .. groups.Where(group => !leading.Contains(group))];
    }
}
