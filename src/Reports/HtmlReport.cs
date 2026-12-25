using System.Globalization;
using System.Net;
using System.Text;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Reports;

/// <summary>
/// The full report as one HTML page. It holds no script and loads nothing, so it can be opened from an artifact or
/// served from anywhere. Everything from the result is written as text.
/// </summary>
public static class HtmlReport
{
    private const int MaximumChanges = 500;

    // The colours are the Sketch and Midnight themes of rtkelly-labs/design-system. A coloured ground appears only
    // behind a warning or a failure, always beside the word.
    private const string Style = """
        :root{
          --surface-base:#f5f3ec;--surface-raised:#ffffff;--surface-sunken:#efeadf;--text-primary:#23262e;--text-secondary:#33373f;
          --text-muted:#5c5546;--border-strong:#23262e;--border-default:#8f8672;--border-subtle:#c8c3b4;--intent-success:#006b2e;
          --intent-warning:#705a00;--intent-danger:#bd0010;--intent-info:#1450d7;--delta-added:#006b2e;--delta-removed:#bd0010;
          --shadow:#23262e;--warn-fill:#f2c94c;--warn-ink:#23262e;--fail-ink:#ffffff;--warn-ground:#f4e6bc;--fail-ground:#eed6d2;
          --body:"IBM Plex Sans",system-ui,sans-serif;--mono:"IBM Plex Mono",ui-monospace,Menlo,Consolas,monospace;color-scheme:light dark}
        @media screen and (prefers-color-scheme:dark){:root{
          --surface-base:#12121f;--surface-raised:#252531;--surface-sunken:#0b0b15;--text-primary:#e4e4e7;--text-secondary:#b9b9bf;
          --text-muted:#929299;--border-strong:#7d7d84;--border-default:#6f6f77;--border-subtle:#3e3e49;--intent-success:#68da78;
          --intent-warning:#dcb548;--intent-danger:#ff8585;--intent-info:#38c8e0;--delta-added:#68da78;--delta-removed:#ff8585;
          --shadow:#040408;--warn-fill:#dcb548;--warn-ink:#12121f;--fail-ink:#12121f;--warn-ground:#3a3327;--fail-ground:#412933;}}
        *{box-sizing:border-box}
        body{font:.9rem/1.5 var(--body);margin:0 auto;max-width:72rem;padding:1.5rem;color:var(--text-primary);background:var(--surface-base)}
        h1{font-size:1.35rem;line-height:1.3;margin:0}h2{font:600 .75rem var(--mono);letter-spacing:.08em;text-transform:uppercase;color:var(--text-muted);margin:2rem 0 .5rem}
        p{margin:.3rem 0}code,.mono{font-family:var(--mono);font-size:.92em}a{color:var(--intent-info)}
        .verdict{border:1px solid var(--border-subtle);padding:.9rem 1rem;background:var(--surface-raised)}
        .act,.review{border:2px solid var(--border-strong);box-shadow:4px 4px 0 var(--shadow);margin:0 4px 4px 0}
        .act{background:var(--fail-ground)}.review{background:var(--warn-ground)}
        .stats{display:grid;grid-template-columns:repeat(auto-fit,minmax(8rem,1fr));border-block:1px solid var(--border-subtle);margin-top:1rem}
        .stats div{padding:.5rem .7rem}.stats span{display:block;font:500 .68rem var(--mono);letter-spacing:.05em;text-transform:uppercase;color:var(--text-muted)}
        .stats b{font-size:1.2rem;font-variant-numeric:tabular-nums}
        .scroll{overflow-x:auto}table{border-collapse:collapse;width:100%;font-variant-numeric:tabular-nums}
        th,td{border-bottom:1px solid var(--border-subtle);padding:.45rem .55rem;text-align:left;vertical-align:top;overflow-wrap:anywhere}
        thead th{color:var(--text-muted);font:500 .74rem var(--mono);border-bottom-color:var(--border-default)}
        .mark{display:inline-block;font:700 .7rem var(--mono);padding:.1rem .4rem;border:1px solid var(--border-default);white-space:nowrap}
        .mark.fail{background:var(--intent-danger);color:var(--fail-ink);border-color:var(--border-strong)}
        .mark.warn,.mark.needs-review{background:var(--warn-fill);color:var(--warn-ink);border-color:var(--border-strong)}
        small{display:block;color:var(--text-secondary);font-size:.8rem}
        details{border-bottom:1px solid var(--border-subtle);padding:.55rem 0}summary{cursor:pointer}summary .mono{font-weight:600}
        .better{color:var(--intent-success)}.worse{color:var(--intent-danger)}
        svg.line{width:7rem;height:1.6rem;overflow:visible}svg.line path{fill:none;stroke:var(--text-muted);stroke-width:1.5;vector-effect:non-scaling-stroke}
        :focus-visible{outline:2px solid var(--intent-info);outline-offset:2px}
        """;

    public static string Write(DiffraResult result, ReportOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);
        var page = new StringBuilder();
        var title = $"{Attention.Label(result.Attention)}: {TextReport.Headline(result)}";
        page.Append("<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none';style-src 'unsafe-inline'\">")
            .Append("<title>").Append(Text($"{result.Commit[..7]} · {title}")).Append("</title><style>").Append(Style).Append("</style></head><body><main>\n");

        page.Append("<header class=\"verdict ").Append(Attention.Token(result.Attention)).Append("\"><h1>").Append(Text(title)).Append("</h1>");
        if (result.Subject is { } subject)
        {
            page.Append("<p>").Append(Text(subject)).Append("</p>");
        }

        page.Append("<p>").Append(Text(TextReport.Point(result))).Append("</p>");
        if (options.Waiting.Count > 0)
        {
            page.Append("<p>Still running: ").Append(Text(string.Join(", ", options.Waiting))).Append(".</p>");
        }

        page.Append("</header>\n<section class=\"stats\" aria-label=\"Counts\">");
        Stat(page, "Fail", result.Findings.Count(finding => finding.Status == "fail"));
        Stat(page, "Review", result.Findings.Count(finding => finding.Status is "needs-review" or "inconclusive" or "changed"));
        Stat(page, "Warn", result.Findings.Count(finding => finding.Status == "warn"));
        Stat(page, "Already there", result.Existing.Count);
        Stat(page, "Datasets", result.Datasets.Count);
        Stat(page, "Compared", result.Compared);
        page.Append("</section>\n");

        Findings(page, "Findings", FindingGroup.Of(result.Findings));
        page.Append("<section><h2>What changed</h2>");
        foreach (var dataset in result.Datasets)
        {
            Dataset(page, dataset);
        }

        page.Append("</section>\n");
        Findings(page, "Already there", FindingGroup.Of(result.Existing));
        Provenance(page, result);
        return page.Append("</main></body></html>\n").ToString();
    }

    private static void Findings(StringBuilder page, string heading, IReadOnlyList<FindingGroup> groups)
    {
        if (groups.Count == 0)
        {
            return;
        }

        page.Append("<section><h2>").Append(heading).Append("</h2><div class=\"scroll\"><table><thead><tr><th>Status</th><th>What</th><th>Change</th><th>History</th><th>Rule</th></tr></thead><tbody>");
        foreach (var finding in groups.SelectMany(group => group.Findings).Take(MaximumChanges))
        {
            page.Append("<tr><td><span class=\"mark ").Append(Text(finding.Status)).Append("\">").Append(Text(Word(finding.Status))).Append("</span></td><td>").Append(Text(TextReport.Name(finding)));
            if (finding.Detail is { } detail)
            {
                page.Append("<small>").Append(Text(detail)).Append("</small>");
            }

            page.Append("</td><td>").Append(Text(finding.Summary)).Append("</td><td>").Append(Line(finding.History)).Append("</td><td>").Append(Text(finding.Rule ?? string.Empty)).Append("</td></tr>");
        }

        page.Append("</tbody></table></div></section>\n");
    }

    private static void Dataset(StringBuilder page, DatasetResult dataset)
    {
        var state = TextReport.State(dataset);
        page.Append("<details><summary><span class=\"mono\">").Append(Text(TextReport.Dataset(dataset))).Append("</span> ").Append(Text(state)).Append("</summary>");
        page.Append("<p><small>").Append(Text($"{dataset.Type} · project {dataset.Project} · {(dataset.Rules is { } rules ? "rules " + rules : "no rules")}")).Append("</small></p>");
        foreach (var note in dataset.Notes)
        {
            page.Append("<p>").Append(Text(note)).Append("</p>");
        }

        foreach (var (field, count) in dataset.Truncated)
        {
            page.Append("<p>").Append(Text($"{field}: {TextReport.Count(count, "more key")} left out by the limit on keys.")).Append("</p>");
        }

        if (dataset.Totals.Count > 0)
        {
            page.Append("<div class=\"scroll\"><table><thead><tr><th>Total</th><th>Change</th></tr></thead><tbody>");
            foreach (var total in dataset.Totals)
            {
                page.Append("<tr><td>").Append(Text(total.Field)).Append("</td><td").Append(total.Direction is "better" or "worse" ? $" class=\"{total.Direction}\"" : string.Empty).Append('>').Append(Text(total.Summary)).Append(total.Direction is "better" or "worse" ? $" ({total.Direction})" : string.Empty).Append("</td></tr>");
            }

            page.Append("</tbody></table></div>");
        }

        if (dataset.Changes.Count > 0)
        {
            page.Append("<div class=\"scroll\"><table><thead><tr><th>Value</th><th>Change</th></tr></thead><tbody>");
            foreach (var change in dataset.Changes.Take(MaximumChanges))
            {
                var name = string.Join(' ', new[] { change.Field == Definitions.CustomField ? null : change.Field, change.Key, change.Part }.Where(part => !string.IsNullOrEmpty(part)));
                page.Append("<tr><td>").Append(Text(name)).Append("</td><td>").Append(Text(change.Summary)).Append("</td></tr>");
            }

            page.Append("</tbody></table></div>");
            var more = dataset.Added + dataset.Removed + dataset.Changed - Math.Min(MaximumChanges, dataset.Changes.Count);
            if (more > 0)
            {
                page.Append("<p>").Append(Text(TextReport.Count(more, "more change"))).Append(".</p>");
            }
        }

        page.Append("</details>");
    }

    private static void Provenance(StringBuilder page, DiffraResult result)
    {
        page.Append("<footer><h2>Provenance</h2><p class=\"mono\">").Append(Text(result.Commit)).Append("</p><p>");
        var parts = new List<string> { $"Recorded {result.Time.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC", $"by {string.Join(", ", result.Workflows)}" };
        if (result.Tool is { } tool)
        {
            parts.Add("with Diffra " + tool);
        }

        page.Append(Text(string.Join(' ', parts)));
        if (result.Run?.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http")
        {
            page.Append(" · <a rel=\"noreferrer\" href=\"").Append(Text(url)).Append("\">CI run</a>");
        }

        page.Append("</p></footer>");
    }

    /// <summary>A small line of the recorded values. It is a picture of numbers that the table also gives, so it has a label.</summary>
    public static string Line(IReadOnlyList<HistoryPoint> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var values = history.Select(point => double.TryParse(point.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN).Where(double.IsFinite).ToList();
        if (values.Count < 2)
        {
            return string.Empty;
        }

        var (low, high) = (values.Min(), values.Max());
        var points = values.Select((value, index) => string.Create(CultureInfo.InvariantCulture, $"{index * 100.0 / (values.Count - 1):0.##} {(high > low ? 22 - ((value - low) / (high - low) * 20) : 12):0.##}"));
        return $"<svg class=\"line\" viewBox=\"0 0 100 24\" preserveAspectRatio=\"none\" role=\"img\" aria-label=\"The last {values.Count} recorded values\"><path d=\"M{string.Join('L', points)}\"/></svg>";
    }

    private static void Stat(StringBuilder page, string label, int value) =>
        page.Append("<div><span>").Append(label).Append("</span><b>").Append(value.ToString("N0", CultureInfo.InvariantCulture)).Append("</b></div>");

    private static string Word(string status) => MarkdownText.Word(status).Trim('*');

    private static string Text(string text) => WebUtility.HtmlEncode(Markdown.Line(text, 2000));
}
