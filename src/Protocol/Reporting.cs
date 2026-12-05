using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Diffra.Protocol;

/// <summary>Output formats supported by the deterministic report renderer.</summary>
public enum ReportFormat
{
    Html,
    Json,
    Markdown,

    /// <summary>The one-screen pull request comment, headed by the attention level; empty when quiet.</summary>
    Comment,

    /// <summary>The agent-facing Markdown: the attention level and ranked findings within a token budget.</summary>
    Agent,
}

/// <summary>Renders review reports from immutable Delta and optional Assessment documents.</summary>
public static class ReportRenderer
{
    public const string DeltaSchema = "https://diffra.dev/schemas/delta-v1.schema.json";
    public const string AssessmentSchema = "https://diffra.dev/schemas/assessment-v1.schema.json";
    public const string BaselineReferenceSchema = "https://diffra.dev/schemas/baseline-reference-v1.schema.json";

    // Design tokens. The --ds-* values are copied from rtkelly-labs/design-system, branch claude/prominence
    // (December 2026): the Sketch (light) and Midnight (dark) themes. Refresh them from there; do not tune them here.
    // The --report-* values are derived for this report and are not system tokens:
    //   warn-fill    Sketch's filled warning mark is #f2c94c with dark ink; Midnight's is intent.warning.
    //   warn-ground  sRGB mix of surface.base towards warn-fill: 30% on Sketch, 20% on Midnight.
    //   fail-ground  sRGB mix of surface.base towards intent.danger: 12% on Sketch, 20% on Midnight.
    //   *-ink        whichever of text.primary, surface.base and surface.raised contrasts most with the fill.
    // ReportingTests recomputes the mixes and checks every text and ground pairing used here is at least 4.5:1.
    private const string SketchTokens = "--ds-surface-base:#f5f3ec;--ds-surface-raised:#ffffff;--ds-surface-sunken:#efeadf;--ds-text-primary:#23262e;--ds-text-secondary:#33373f;--ds-text-muted:#5c5546;--ds-border-strong:#23262e;--ds-border-default:#8f8672;--ds-border-subtle:#c8c3b4;--ds-intent-success:#006b2e;--ds-intent-warning:#705a00;--ds-intent-danger:#bd0010;--ds-intent-info:#1450d7;--ds-delta-added:#006b2e;--ds-delta-removed:#bd0010;--ds-shadow:#23262e;--report-warn-fill:#f2c94c;--report-warn-ink:#23262e;--report-fail-ink:#ffffff;--report-warn-ground:#f4e6bc;--report-fail-ground:#eed6d2";
    private const string MidnightTokens = "--ds-surface-base:#12121f;--ds-surface-raised:#252531;--ds-surface-sunken:#0b0b15;--ds-text-primary:#e4e4e7;--ds-text-secondary:#b9b9bf;--ds-text-muted:#929299;--ds-border-strong:#7d7d84;--ds-border-default:#6f6f77;--ds-border-subtle:#3e3e49;--ds-intent-success:#68da78;--ds-intent-warning:#dcb548;--ds-intent-danger:#ff8585;--ds-intent-info:#38c8e0;--ds-delta-added:#68da78;--ds-delta-removed:#ff8585;--ds-shadow:#040408;--report-warn-fill:#dcb548;--report-warn-ink:#12121f;--report-fail-ink:#12121f;--report-warn-ground:#3a3327;--report-fail-ground:#412933";

    // One file, both themes: the reader's system setting chooses, data-theme overrides it, and the dark rules are
    // screen-only so the report prints in Sketch. Fonts are named, never embedded or fetched: the file stays offline.
    // Square corners and no blurred shadow. Only a warn or fail verdict gets the 2px frame and hard offset shadow, and
    // only .warn/.fail put a ground behind anything. Muted text falls below 4.5:1 on Midnight's tinted grounds, so it
    // becomes secondary text there. Printing keeps backgrounds, because the fail mark's ink is unreadable without its fill.
    private const string HtmlCss =
        ":root,[data-theme=\"sketch\"]{" + SketchTokens + "}"
        + "@media screen and (prefers-color-scheme:dark){:root:not([data-theme=\"sketch\"]){" + MidnightTokens + "}}"
        + "@media screen{[data-theme=\"midnight\"]{" + MidnightTokens + "}}"
        + ":root{--font-display:\"Space Grotesk\",system-ui,-apple-system,\"Segoe UI\",Roboto,sans-serif;--font-body:\"Inter\",system-ui,-apple-system,\"Segoe UI\",Roboto,sans-serif;--font-mono:\"IBM Plex Mono\",ui-monospace,SFMono-Regular,Consolas,monospace}"
        + "body{font:.875rem/1.5 var(--font-body);margin:0 auto;max-width:72rem;padding:1.5rem;color:var(--ds-text-primary);background:var(--ds-surface-base)}"
        + "main{display:flex;flex-direction:column;gap:1.25rem}"
        + "h1{margin:0;font:600 1.5rem/1.2 var(--font-display)}"
        + "h2{margin:0 0 .4rem;font:600 .72rem var(--font-mono);letter-spacing:.08em;text-transform:uppercase;color:var(--ds-text-muted)}"
        + ".sub{margin:.2rem 0 0;font:.75rem var(--font-mono);color:var(--ds-text-muted);overflow-wrap:anywhere}"
        + "code{font-family:var(--font-mono);overflow-wrap:anywhere}"
        + ".warn{background:var(--report-warn-ground)}.fail{background:var(--report-fail-ground)}.warn,.fail{--ds-text-muted:var(--ds-text-secondary)}"
        + ".mark{font:600 .72rem var(--font-mono);letter-spacing:.06em;padding:1px 8px;border:1px solid currentColor;white-space:nowrap}"
        + ".mark-pass{color:var(--ds-intent-success)}"
        + ".mark-warn,.mark-fail{font-weight:700;border:2px solid var(--ds-border-strong)}"
        + ".mark-warn{background:var(--report-warn-fill);color:var(--report-warn-ink)}"
        + ".mark-fail{background:var(--ds-intent-danger);color:var(--report-fail-ink)}"
        + ".verdict-banner{display:flex;flex-wrap:wrap;gap:.75rem;align-items:center;padding:.75rem .9rem;border:1px solid var(--ds-border-subtle)}"
        + ".verdict-warn,.verdict-fail{border:2px solid var(--ds-border-strong);box-shadow:4px 4px 0 var(--ds-shadow);margin:0 4px 4px 0}"
        + ".verdict-title{font:600 .95rem var(--font-body)}"
        + ".verdict-sub{flex-basis:100%;color:var(--ds-text-secondary);font-size:.85rem;overflow-wrap:anywhere}"
        + ".stat-grid{display:grid;grid-template-columns:repeat(4,1fr);border-top:1px solid var(--ds-border-subtle);border-bottom:1px solid var(--ds-border-subtle)}"
        + ".stat-card{padding:.5rem .65rem;display:flex;flex-direction:column;min-width:0}.stat-card+.stat-card{border-left:1px solid var(--ds-border-subtle)}"
        + ".stat-label{font:500 .65rem var(--font-mono);letter-spacing:.06em;text-transform:uppercase;color:var(--ds-text-muted)}"
        + ".stat-value{font:600 1.1rem var(--font-display);overflow-wrap:anywhere}"
        + ".finding{display:grid;grid-template-columns:auto 1fr;gap:.25rem .65rem;padding:.5rem .65rem;align-items:baseline}.finding+.finding{margin-top:.25rem}"
        + ".finding small{grid-column:2;font:.75rem var(--font-mono);color:var(--ds-text-secondary)}"
        + ".table-wrap{overflow-x:auto}"
        + "table{border-collapse:collapse;width:100%;font:.78rem var(--font-mono);font-variant-numeric:tabular-nums}"
        + "th,td{border-bottom:1px solid var(--ds-border-subtle);padding:.45rem .5rem;text-align:left;vertical-align:middle;font-weight:400}"
        + "thead th{color:var(--ds-text-muted);font-weight:500;font-size:.72rem;border-bottom-color:var(--ds-border-default)}"
        + "tbody th code{overflow-wrap:normal}"
        + ".r{text-align:right;white-space:nowrap}.unit{color:var(--ds-text-muted)}"
        + ".delta-added{color:var(--ds-delta-added)}.delta-removed{color:var(--ds-delta-removed)}"
        + ".track{position:relative;width:8rem;height:.6rem;background:var(--ds-surface-sunken);border:1px solid var(--ds-border-subtle)}"
        + ".track i{position:absolute;top:0;bottom:0;left:0;background:var(--ds-text-muted)}"
        + ".warn .track i{background:var(--report-warn-fill)}.fail .track i{background:var(--ds-intent-danger)}"
        + ".track u{position:absolute;top:-3px;bottom:-3px;width:0;border-left:1px solid var(--ds-text-primary)}"
        + ".more{font:.78rem var(--font-mono);color:var(--ds-text-muted);padding:.4rem .5rem;border-bottom:1px solid var(--ds-border-subtle)}.more summary{cursor:pointer}.more ul{margin:.3rem 0 0;padding-left:1.2rem}"
        + ".notice{margin:0;border-left:.3rem solid var(--ds-intent-info);padding:.5rem .75rem;overflow-wrap:anywhere}"
        + ".prov{display:flex;flex-wrap:wrap;gap:.4rem .9rem;font:.75rem var(--font-mono);color:var(--ds-text-secondary)}"
        + ".prov code{background:var(--ds-surface-sunken);border:1px solid var(--ds-border-subtle);padding:0 .4rem;color:var(--ds-text-primary)}"
        + "@media(max-width:40rem){.stat-grid{grid-template-columns:repeat(2,1fr)}}"
        + "@media print{body{-webkit-print-color-adjust:exact;print-color-adjust:exact}}";

    /// <summary>Renders a validated Delta and optional matching Assessment.</summary>
    public static string Render(
        ReadOnlyMemory<byte> deltaUtf8Json,
        ReadOnlyMemory<byte>? assessmentUtf8Json,
        ReportFormat format)
        => Render(deltaUtf8Json, assessmentUtf8Json, null, format);

    /// <summary>Renders a Delta, optional matching Assessment, and optional verified Baseline reference.</summary>
    public static string Render(
        ReadOnlyMemory<byte> deltaUtf8Json,
        ReadOnlyMemory<byte>? assessmentUtf8Json,
        ReadOnlyMemory<byte>? baselineReferenceUtf8Json,
        ReportFormat format)
        => Render(deltaUtf8Json, assessmentUtf8Json, baselineReferenceUtf8Json, format, OutputLimits.Default);

    /// <summary>Renders a report, applying <paramref name="limits"/> to the comment and agent formats.</summary>
    public static string Render(
        ReadOnlyMemory<byte> deltaUtf8Json,
        ReadOnlyMemory<byte>? assessmentUtf8Json,
        ReadOnlyMemory<byte>? baselineReferenceUtf8Json,
        ReportFormat format,
        OutputLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        DocumentIdentity.Verify("delta", deltaUtf8Json.Span);
        using var deltaDocument = CanonicalJson.Parse(deltaUtf8Json.Span);
        ValidateDelta(deltaDocument.RootElement);

        JsonDocument? assessmentDocument = null;
        JsonDocument? baselineDocument = null;
        try
        {
            if (baselineReferenceUtf8Json is { } baselineBytes)
            {
                DocumentIdentity.Verify("baseline-reference", baselineBytes.Span);
                baselineDocument = CanonicalJson.Parse(baselineBytes.Span);
                ValidateBaselineReference(baselineDocument.RootElement, deltaDocument.RootElement);
            }
            if (assessmentUtf8Json is { } assessmentBytes)
            {
                DocumentIdentity.Verify("assessment", assessmentBytes.Span);
                assessmentDocument = CanonicalJson.Parse(assessmentBytes.Span);
                ValidateAssessment(assessmentDocument.RootElement, deltaDocument.RootElement);
            }

            return format switch
            {
                ReportFormat.Html => RenderHtml(deltaDocument.RootElement, assessmentDocument?.RootElement, baselineDocument?.RootElement),
                ReportFormat.Json => RenderJson(deltaDocument.RootElement, assessmentDocument?.RootElement, baselineDocument?.RootElement),
                ReportFormat.Markdown => RenderMarkdown(deltaDocument.RootElement, assessmentDocument?.RootElement, baselineDocument?.RootElement),
                ReportFormat.Comment => AttentionRenderer.RenderComment(Attention.Read(deltaDocument.RootElement, assessmentDocument?.RootElement), limits),
                ReportFormat.Agent => AttentionRenderer.RenderAgent(Attention.Read(deltaDocument.RootElement, assessmentDocument?.RootElement), limits),
                _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported report format."),
            };
        }
        finally
        {
            assessmentDocument?.Dispose();
            baselineDocument?.Dispose();
        }
    }

    // The page leads with what needs action: the verdict in one sentence, the findings to review, the changes, and the
    // identifiers last. Ground colour marks a warning or failure and nothing else, always beside the word (WCAG 1.4.1).
    // The Delta records only what changed, not how many signals were compared, so there is no "N more signals
    // unchanged" line.
    private static string RenderHtml(JsonElement delta, JsonElement? assessment, JsonElement? baseline)
    {
        var builder = new StringBuilder(8192);
        builder.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>Diffra comparison report</title><style>")
            .Append(HtmlCss)
            .Append("</style></head><body><main>");

        var findings = assessment is { } assessed ? Ordered(assessed.GetProperty("findings"), "id").ToList() : [];
        var review = findings.Where(finding => Status(finding) != "pass").OrderBy(finding => ReviewRank(Status(finding))).ToList();
        AppendHeaderHtml(builder, delta, baseline);
        AppendVerdictBannerHtml(builder, delta, assessment, review);
        AppendStatGridHtml(builder, delta, assessment, baseline, review.Count);
        AppendFindingsHtml(builder, delta.GetProperty("changes"), review);
        AppendChangesHtml(builder, delta.GetProperty("changes"), assessment is not null, findings);
        AppendProvenanceHtml(builder, delta, assessment, baseline);
        return builder.Append("</main></body></html>").ToString();
    }

    private static void AppendHeaderHtml(StringBuilder builder, JsonElement delta, JsonElement? baseline)
    {
        var comparator = delta.GetProperty("comparator");
        builder.Append("<header><h1>Diffra comparison report</h1><p class=\"sub\">candidate ")
            .Append(Escape(Short(delta.GetProperty("candidateEvidenceId").GetString()!))).Append(" against ");
        if (baseline is { } reference)
        {
            builder.Append(Escape(reference.GetProperty("role").GetString()!)).Append(' ').Append(Escape(Short(reference.GetProperty("subjectCommit").GetString()!)));
        }
        else
        {
            builder.Append("baseline ").Append(Escape(Short(delta.GetProperty("provenance").GetProperty("baselineEvidenceId").GetString()!)));
        }

        builder.Append(" · ").Append(Escape($"{comparator.GetProperty("inputTypeId").GetString()} v{comparator.GetProperty("inputTypeVersion").GetString()}")).Append("</p></header>");
    }

    // A pass is quiet: a thin rule and an outlined mark. Only warn and fail get the frame, the shadow and a ground.
    private static void AppendVerdictBannerHtml(StringBuilder builder, JsonElement delta, JsonElement? assessment, List<JsonElement> review)
    {
        if (assessment is { } a)
        {
            var outcome = a.GetProperty("outcome").GetString()!;
            var changes = delta.GetProperty("changes").GetArrayLength();
            var (title, sub) = review.Count > 0
                ? ($"{review.Count} finding{(review.Count == 1 ? "" : "s")} to review.",
                    string.Join("; ", review.Take(3).Select(Say)) + (review.Count > 3 ? $"; and {review.Count - 3} more." : "."))
                : outcome == "pass"
                    ? ("Nothing to review.", changes == 0 ? "No changes were recorded." : $"{changes} change{(changes == 1 ? "" : "s")} recorded, none past a limit.")
                    : ($"The assessment outcome is {outcome}.", "No finding explains it.");
            builder.Append("<div class=\"verdict-banner verdict-").Append(outcome).Append(outcome is "warn" or "fail" ? " " + outcome : "").Append("\">");
            AppendMarkHtml(builder, outcome);
            builder.Append("<b class=\"verdict-title\">").Append(title).Append("</b><span class=\"verdict-sub\">").Append(Escape(sub)).Append("</span></div>");
        }
        else
        {
            builder.Append("<div class=\"verdict-banner\" role=\"status\"><span class=\"mark\">NO VERDICT</span><b class=\"verdict-title\">No policy verdict is available.</b><span class=\"verdict-sub\">No Assessment document was supplied. The report describes measured changes without a policy assessment.</span></div>");
        }

        if (delta.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
        {
            builder.Append("<p class=\"notice\">").Append(Escape(message.GetString()!)).Append("</p>");
        }
    }

    private static void AppendStatGridHtml(StringBuilder builder, JsonElement delta, JsonElement? assessment, JsonElement? baseline, int reviewCount)
    {
        var status = delta.GetProperty("status").GetString()!;
        var changesCount = delta.GetProperty("changes").GetArrayLength();
        var outcome = assessment?.GetProperty("outcome").GetString();
        var baselineRole = baseline?.GetProperty("role").GetString() ?? "none";

        builder.Append("<div class=\"stat-grid\">");
        builder.Append("<div class=\"stat-card\"><span class=\"stat-label\">Status</span><span class=\"stat-value\">").Append(Escape(status)).Append("</span></div>");
        builder.Append("<div class=\"stat-card\"><span class=\"stat-label\">Changes</span><span class=\"stat-value\">").Append(changesCount).Append("</span></div>");
        builder.Append("<div class=\"stat-card").Append(outcome is "warn" or "fail" ? " " + outcome : "").Append("\"><span class=\"stat-label\">Findings to review</span><span class=\"stat-value\">").Append(reviewCount).Append("</span></div>");
        builder.Append("<div class=\"stat-card\"><span class=\"stat-label\">Baseline</span><span class=\"stat-value\">").Append(Escape(baselineRole)).Append("</span></div>");
        builder.Append("</div>");
    }

    // Only findings that need review are listed here. Those that passed are one collapsed line under the changes.
    private static void AppendFindingsHtml(StringBuilder builder, JsonElement changes, List<JsonElement> review)
    {
        if (review.Count == 0)
        {
            return;
        }

        builder.Append("<section aria-labelledby=\"findings-heading\"><h2 id=\"findings-heading\">Findings</h2>");
        foreach (var finding in review)
        {
            var status = Status(finding);
            builder.Append("<div class=\"finding").Append(status is "warn" or "fail" ? " " + status : "").Append("\">");
            AppendMarkHtml(builder, status);
            builder.Append("<span>").Append(Escape(finding.GetProperty("message").GetString()!)).Append("</span><small>");
            var paths = finding.GetProperty("changePaths").EnumerateArray().Select(value => value.GetString()!).Order(StringComparer.Ordinal).ToList();
            foreach (var path in paths)
            {
                builder.Append("<code>").Append(Escape(path)).Append("</code> · ");
            }

            if (finding.TryGetProperty("observed", out var observed) && Text(observed, "before") is { } before && Text(observed, "after") is { } after)
            {
                builder.Append(Escape($"{before} to {after}"));
                var change = paths.Count == 1 ? changes.EnumerateArray().FirstOrDefault(item => item.GetProperty("path").GetString() == paths[0]) : default;
                if (Text(change, "unit") is { } unit)
                {
                    builder.Append(' ').Append(Escape(unit));
                }

                builder.Append(" · ");
            }

            builder.Append("<code>").Append(Escape(finding.GetProperty("id").GetString()!)).Append("</code></small></div>");
        }

        builder.Append("</section>");
    }

    // Before and after are right-aligned columns in tabular figures. The sign and arrow give the direction in
    // ordinary ink; only the row's ground and its mark carry the policy's judgement. A value without before or after
    // strings falls back to its canonical JSON.
    private static void AppendChangesHtml(StringBuilder builder, JsonElement changes, bool assessed, List<JsonElement> findings)
    {
        var byPath = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var finding in findings)
        {
            foreach (var path in finding.GetProperty("changePaths").EnumerateArray())
            {
                if (!byPath.TryGetValue(path.GetString()!, out var held) || ReviewRank(Status(finding)) < ReviewRank(Status(held)))
                {
                    byPath[path.GetString()!] = finding;
                }
            }
        }

        builder.Append("<section aria-labelledby=\"changes-heading\"><h2 id=\"changes-heading\">Changes</h2><div class=\"table-wrap\"><table><thead><tr><th scope=\"col\">Signal</th><th scope=\"col\">Kind</th><th scope=\"col\" class=\"r\">Before</th><th scope=\"col\" class=\"r\">After</th><th scope=\"col\" class=\"r\">Change</th>")
            .Append(assessed ? "<th scope=\"col\">Against limit</th><th scope=\"col\">Outcome</th>" : "").Append("</tr></thead><tbody>");
        foreach (var change in Ordered(changes, "path"))
        {
            var path = change.GetProperty("path").GetString()!;
            var kind = change.GetProperty("kind").GetString()!;
            var value = change.GetProperty("value");
            var unit = Text(change, "unit");
            var status = byPath.TryGetValue(path, out var finding) ? Status(finding) : null;
            builder.Append(status is "warn" or "fail" ? "<tr class=\"" + status + "\">" : "<tr>")
                .Append("<th scope=\"row\"><code>").Append(Escape(path)).Append("</code></th><td>")
                .Append(kind switch { "added" => "<span class=\"delta-added\">+</span> ", "removed" => "<span class=\"delta-removed\">−</span> ", _ => "" })
                .Append(Escape(kind)).Append("</td>");
            if (Text(value, "before") is null && Text(value, "after") is null)
            {
                builder.Append("<td colspan=\"3\"><code>").Append(Escape(CanonicalValue(value))).Append("</code>");
                if (unit is not null)
                {
                    builder.Append(" <span class=\"unit\">").Append(Escape(unit)).Append("</span>");
                }

                builder.Append("</td>");
            }
            else
            {
                AppendValueCellHtml(builder, Text(value, "before"), unit);
                AppendValueCellHtml(builder, Text(value, "after"), unit);
                builder.Append("<td class=\"r\">");
                if (Number(value, "absolute") is { } absolute)
                {
                    builder.Append(absolute > 0 ? "▲ " : absolute < 0 ? "▼ " : "")
                        .Append(Number(value, "relative") is { } relative ? Signed(relative, true) : Signed(absolute, false));
                }
                else
                {
                    builder.Append("<span aria-label=\"not comparable\">—</span>");
                }

                builder.Append("</td>");
            }

            if (assessed)
            {
                builder.Append("<td>");
                if (status is not null && Limit(finding) is { } limit)
                {
                    AppendLimitBarHtml(builder, status, limit);
                }

                builder.Append("</td><td>");
                if (status is not null)
                {
                    AppendMarkHtml(builder, status);
                }

                builder.Append("</td>");
            }

            builder.Append("</tr>");
        }

        if (changes.GetArrayLength() == 0)
        {
            builder.Append("<tr><td colspan=\"").Append(assessed ? 7 : 5).Append("\">No changes were recorded.</td></tr>");
        }

        builder.Append("</tbody></table></div>");

        // Findings that passed collapse into one line, as unchanged things should; opening it lists them.
        var passed = findings.Where(finding => Status(finding) == "pass").ToList();
        if (passed.Count > 0)
        {
            builder.Append("<details class=\"more\"><summary>").Append(passed.Count).Append(passed.Count == 1 ? " finding passed" : " findings passed").Append("</summary><ul>");
            foreach (var finding in passed)
            {
                builder.Append("<li>").Append(Escape(finding.GetProperty("message").GetString()!)).Append(" <code>")
                    .Append(Escape(finding.GetProperty("id").GetString()!)).Append("</code></li>");
            }

            builder.Append("</ul></details>");
        }

        builder.Append("</section>");
    }

    private static void AppendValueCellHtml(StringBuilder builder, string? value, string? unit)
    {
        builder.Append("<td class=\"r\">");
        if (value is null)
        {
            builder.Append("<span aria-label=\"none\">—</span>");
        }
        else
        {
            builder.Append(Escape(value));
            if (unit is not null)
            {
                builder.Append(" <span class=\"unit\">").Append(Escape(unit)).Append("</span>");
            }
        }

        builder.Append("</td>");
    }

    // The bar shows how far the change went against its limit: the tick is the limit, at two thirds of the track.
    // A zero limit puts the tick at the start, and any increase fills the track. The geometry uses double so that
    // extreme decimal values cannot overflow.
    private static void AppendLimitBarHtml(StringBuilder builder, string status, (decimal Observed, decimal Value, bool Relative) limit)
    {
        var observed = (double)limit.Observed;
        var value = (double)limit.Value;
        var scale = value > 0 ? value * 1.5 : observed > 0 ? observed : 1;
        var label = Escape($"{Signed(limit.Observed, limit.Relative)} against a {(status is "warn" or "fail" ? status + " " : "")}limit of {Magnitude(limit.Value, limit.Relative)}");
        builder.Append("<div class=\"track\" role=\"img\" aria-label=\"").Append(label).Append("\" title=\"").Append(label).Append("\"><i style=\"width:")
            .Append(Math.Clamp(observed / scale * 100, 0, 100).ToString("0.##", CultureInfo.InvariantCulture)).Append("%\"></i><u style=\"left:")
            .Append(Math.Clamp(value / scale * 100, 0, 100).ToString("0.##", CultureInfo.InvariantCulture)).Append("%\"></u></div>");
    }

    // The word is always written, so colour is never the only cue. Only warn and fail marks are filled.
    private static void AppendMarkHtml(StringBuilder builder, string status) =>
        builder.Append("<span class=\"mark mark-").Append(status).Append("\">").Append(status.ToUpperInvariant()).Append("</span>");

    // Identifiers come last and are shortened to eight characters. The full value is in the title attribute and in
    // the JSON report.
    private static void AppendProvenanceHtml(StringBuilder builder, JsonElement delta, JsonElement? assessment, JsonElement? baseline)
    {
        var comparator = delta.GetProperty("comparator");
        builder.Append("<section aria-labelledby=\"provenance-heading\"><h2 id=\"provenance-heading\">Provenance</h2><div class=\"prov\">");
        ProvenanceHtml(builder, "Delta", delta.GetProperty("id").GetString()!, true);
        ProvenanceHtml(builder, "Baseline reference", delta.GetProperty("baselineId").GetString()!, true);
        if (baseline is { } reference)
        {
            ProvenanceHtml(builder, "Baseline role", reference.GetProperty("role").GetString()!, false);
            ProvenanceHtml(builder, "Baseline commit", reference.GetProperty("subjectCommit").GetString()!, true);
        }

        ProvenanceHtml(builder, "Baseline evidence", delta.GetProperty("provenance").GetProperty("baselineEvidenceId").GetString()!, true);
        ProvenanceHtml(builder, "Candidate evidence", delta.GetProperty("candidateEvidenceId").GetString()!, true);
        ProvenanceHtml(builder, "Comparator", $"{comparator.GetProperty("id").GetString()} {comparator.GetProperty("version").GetString()}", false);
        ProvenanceHtml(builder, "Evidence type", $"{comparator.GetProperty("inputTypeId").GetString()} v{comparator.GetProperty("inputTypeVersion").GetString()}", false);
        if (assessment is { } assessed)
        {
            var policy = assessed.GetProperty("policy");
            ProvenanceHtml(builder, "Assessment", assessed.GetProperty("id").GetString()!, true);
            ProvenanceHtml(builder, "Policy", $"{policy.GetProperty("id").GetString()} {policy.GetProperty("version").GetString()}", false);
        }

        builder.Append("</div></section>");
    }

    private static void ProvenanceHtml(StringBuilder builder, string label, string value, bool identifier)
    {
        builder.Append("<span>").Append(label).Append(' ');
        if (identifier)
        {
            builder.Append("<code title=\"").Append(Escape(value)).Append("\">").Append(Escape(Short(value))).Append("</code>");
        }
        else
        {
            builder.Append(Escape(value));
        }

        builder.Append("</span>");
    }

    private static string Short(string value)
    {
        var start = value.StartsWith("sha256:", StringComparison.Ordinal) ? 7 : 0;
        var length = Math.Min(8, value.Length - start);
        return value.Substring(start, length > 0 && char.IsHighSurrogate(value[start + length - 1]) ? length - 1 : length);
    }

    private static string Status(JsonElement finding) => finding.GetProperty("status").GetString()!;

    // The order findings are read in, matching the precedence the evaluator gives an outcome.
    private static int ReviewRank(string status) => status switch { "fail" => 0, "inconclusive" => 1, "needs-review" => 2, "warn" => 3, _ => 4 };

    // One clause for the verdict: which way the signal moved and, for a warning or failure, the limit it passed.
    private static string Say(JsonElement finding)
    {
        var paths = finding.GetProperty("changePaths");
        var observed = finding.TryGetProperty("observed", out var value) ? value : default;
        if (paths.GetArrayLength() == 1 && Number(observed, "absolute") is { } absolute && absolute != 0)
        {
            var direction = $"{paths[0].GetString()} {(absolute > 0 ? "up" : "down")} ";
            if (Status(finding) is "warn" or "fail" && Limit(finding) is { } limit)
            {
                return $"{direction}{Magnitude(limit.Observed, limit.Relative)}, over the {Status(finding)} limit of {Magnitude(limit.Value, limit.Relative)}";
            }

            return direction + (Number(observed, "relative") is { } relative ? Magnitude(relative, true) : Magnitude(absolute, false));
        }

        return finding.GetProperty("message").GetString()!.TrimEnd('.');
    }

    // The limit a finding was judged against. A finding's "expected" holds only the limit for its own status, not
    // the policy's warn and fail limits together, so a change is drawn against that one limit. When it holds both an
    // absolute and a relative limit, the one that was passed is used, and the relative one when both or neither were.
    private static (decimal Observed, decimal Value, bool Relative)? Limit(JsonElement finding)
    {
        if (!finding.TryGetProperty("observed", out var observed) || !finding.TryGetProperty("expected", out var expected))
        {
            return null;
        }

        (decimal Observed, decimal Value, bool Relative)? relative = Number(observed, "relative") is { } r && Number(expected, "relative") is { } relativeLimit ? (r, relativeLimit, true) : null;
        (decimal Observed, decimal Value, bool Relative)? absolute = Number(observed, "absolute") is { } a && Number(expected, "absolute") is { } absoluteLimit ? (a, absoluteLimit, false) : null;
        return relative is { } rel && (rel.Observed > rel.Value || absolute is not { } abs || abs.Observed <= abs.Value) ? relative : absolute ?? relative;
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static decimal? Number(JsonElement element, string property) =>
        decimal.TryParse(Text(element, property), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;

    // A relative value is a fraction and is written as a percentage, through double so that it cannot overflow.
    private static string Magnitude(decimal value, bool relative) => relative
        ? ((double)Math.Abs(value) * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%"
        : Math.Abs(value).ToString(CultureInfo.InvariantCulture);

    private static string Signed(decimal value, bool relative) => (value > 0 ? "+" : value < 0 ? "−" : "") + Magnitude(value, relative);

    private static string RenderJson(JsonElement delta, JsonElement? assessment, JsonElement? baseline)
    {
        var deltaCanonical = CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(delta.GetRawText()));
        var assessmentCanonical = assessment is { } value
            ? CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(value.GetRawText()))
            : null;
        var assessmentJson = assessmentCanonical is null ? "null" : Encoding.UTF8.GetString(assessmentCanonical);
        var baselineCanonical = baseline is { } baselineValue ? CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(baselineValue.GetRawText())) : null;
        var baselineJson = baselineCanonical is null ? "null" : Encoding.UTF8.GetString(baselineCanonical);
        var output = $"{{\"assessment\":{assessmentJson},\"baselineReference\":{baselineJson},\"delta\":{Encoding.UTF8.GetString(deltaCanonical)},\"hasPolicyVerdict\":{(assessment is null ? "false" : "true")},\"schema\":\"https://diffra.dev/schemas/report-v1.json\"}}";
        return Encoding.UTF8.GetString(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(output)));
    }

    private static string RenderMarkdown(JsonElement delta, JsonElement? assessment, JsonElement? baseline)
    {
        var comparator = delta.GetProperty("comparator");
        var provenance = delta.GetProperty("provenance");
        var builder = new StringBuilder();
        builder.Append("# Diffra comparison report\n\n")
            .Append("- Delta ID: `").Append(MarkdownCell(delta.GetProperty("id").GetString()!)).Append("`\n")
            .Append("- Status: `").Append(MarkdownCell(delta.GetProperty("status").GetString()!)).Append("`\n")
            .Append("- Baseline reference ID: `").Append(MarkdownCell(delta.GetProperty("baselineId").GetString()!)).Append("`\n")
            .Append("- Baseline evidence ID: `").Append(MarkdownCell(provenance.GetProperty("baselineEvidenceId").GetString()!)).Append("`\n")
            .Append("- Candidate evidence ID: `").Append(MarkdownCell(delta.GetProperty("candidateEvidenceId").GetString()!)).Append("`\n")
            .Append("- Comparator: `").Append(MarkdownCell(comparator.GetProperty("id").GetString()!)).Append("` version `").Append(MarkdownCell(comparator.GetProperty("version").GetString()!)).Append("`\n");

        if (baseline is { } baselineValue)
        {
            builder.Append("- Baseline role: `").Append(MarkdownCell(baselineValue.GetProperty("role").GetString()!)).Append("`\n")
                .Append("- Baseline resolved commit: `").Append(MarkdownCell(baselineValue.GetProperty("subjectCommit").GetString()!)).Append("`\n");
        }

        builder.Append("\n## Changes\n\n")
            .Append("| Path | Kind | Value | Unit |\n| --- | --- | --- | --- |\n");

        foreach (var change in Ordered(delta.GetProperty("changes"), "path"))
        {
            builder.Append("| `").Append(MarkdownCell(change.GetProperty("path").GetString()!)).Append("` | `")
                .Append(MarkdownCell(change.GetProperty("kind").GetString()!)).Append("` | `")
                .Append(MarkdownCell(CanonicalValue(change.GetProperty("value")))).Append("` | ")
                .Append(change.TryGetProperty("unit", out var unit) && unit.ValueKind == JsonValueKind.String ? MarkdownCell(unit.GetString()!) : "").Append(" |\n");
        }

        if (assessment is not { } assessmentValue)
        {
            builder.Append("\n## Policy assessment\n\n")
                .Append("No policy verdict is available. No Assessment document was supplied.\n");
        }
        else
        {
            var policy = assessmentValue.GetProperty("policy");
            builder.Append("\n## Policy assessment\n\n")
                .Append("- Policy: `").Append(MarkdownCell(policy.GetProperty("id").GetString()!)).Append("` version `").Append(MarkdownCell(policy.GetProperty("version").GetString()!)).Append("`\n")
                .Append("- Outcome: `").Append(assessmentValue.GetProperty("outcome").GetString()).Append("`\n")
                .Append("\n### Findings\n\n");
            foreach (var finding in Ordered(assessmentValue.GetProperty("findings"), "id"))
            {
                builder.Append("- **").Append(MarkdownCell(finding.GetProperty("status").GetString()!)).Append("** ")
                    .Append(MarkdownCell(finding.GetProperty("message").GetString()!)).Append(" (`")
                    .Append(MarkdownCell(finding.GetProperty("id").GetString()!)).Append("`)\n");
            }

            if (assessmentValue.GetProperty("findings").GetArrayLength() == 0)
            {
                builder.Append("- No findings were recorded.\n");
            }
        }

        return builder.ToString();
    }

    private static void ValidateDelta(JsonElement delta)
    {
        RequireSchema(delta, DeltaSchema, "Delta");
        RequireOnlyProperties(delta, "schema", "id", "status", "typeResolution", "baselineId", "candidateEvidenceId", "comparator", "changes", "provenance", "message");
        RequireString(delta, "id");
        RequireString(delta, "baselineId");
        RequireString(delta, "candidateEvidenceId");
        if (RequireString(delta, "typeResolution") is not ("recognized" or "opaque")) throw new JsonException("Delta typeResolution is invalid.");
        var status = RequireString(delta, "status");
        if (status is not ("unchanged" or "changed" or "unavailable" or "invalid" or "incompatible" or "inconclusive" or "unsupported"))
        {
            throw new JsonException($"Delta status '{status}' is not supported.");
        }

        var comparator = RequiredObject(delta, "comparator");
        RequireOnlyProperties(comparator, "id", "version", "configDigest", "inputTypeId", "inputTypeVersion");
        RequireString(comparator, "id");
        RequireString(comparator, "version");
        RequireString(comparator, "configDigest");
        RequireString(comparator, "inputTypeId");
        RequireString(comparator, "inputTypeVersion");
        var provenance = RequiredObject(delta, "provenance");
        RequireOnlyProperties(provenance, "baselineEvidenceId", "candidateEvidenceId", "environment");
        RequireString(provenance, "baselineEvidenceId");
        if (!string.Equals(RequireString(provenance, "candidateEvidenceId"), RequireString(delta, "candidateEvidenceId"), StringComparison.Ordinal))
        {
            throw new JsonException("Delta provenance candidateEvidenceId does not match the candidate.");
        }
        if (provenance.GetProperty("environment").ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Delta provenance environment must be an object.");
        }

        if (delta.GetProperty("changes").ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Delta changes must be an array.");
        }
        foreach (var change in delta.GetProperty("changes").EnumerateArray())
        {
            RequireOnlyProperties(change, "path", "kind", "value", "unit", "metadata");
            RequireString(change, "path");
            if (RequireString(change, "kind") is not ("added" or "removed" or "modified" or "missing" or "incompatible" or "unavailable"))
                throw new JsonException("Delta change kind is invalid.");
            if (!change.TryGetProperty("value", out _)) throw new JsonException("Delta change value is missing.");
            if (change.TryGetProperty("unit", out var unit) && unit.ValueKind != JsonValueKind.String)
                throw new JsonException("Delta change unit must be a string.");
            if (change.TryGetProperty("metadata", out var metadata) && metadata.ValueKind != JsonValueKind.Object)
                throw new JsonException("Delta change metadata must be an object.");
        }

        if (status == "changed" && delta.GetProperty("changes").GetArrayLength() == 0)
        {
            throw new JsonException("A changed Delta must contain at least one change.");
        }

        if (status == "unchanged" && delta.GetProperty("changes").GetArrayLength() != 0)
        {
            throw new JsonException("An unchanged Delta cannot contain changes.");
        }
    }

    private static void ValidateAssessment(JsonElement assessment, JsonElement delta)
    {
        RequireSchema(assessment, AssessmentSchema, "Assessment");
        RequireOnlyProperties(assessment, "schema", "id", "deltaId", "deltaStatus", "policy", "outcome", "findings", "provenance");
        RequireString(assessment, "id");
        if (!string.Equals(RequireString(assessment, "deltaId"), RequireString(delta, "id"), StringComparison.Ordinal))
        {
            throw new JsonException("Assessment deltaId does not match the supplied Delta ID.");
        }

        if (!string.Equals(RequireString(assessment, "deltaStatus"), RequireString(delta, "status"), StringComparison.Ordinal))
        {
            throw new JsonException("Assessment deltaStatus does not match the supplied Delta status.");
        }

        var outcome = RequireString(assessment, "outcome");
        if (outcome is not ("pass" or "warn" or "fail" or "needs-review" or "inconclusive"))
        {
            throw new JsonException($"Assessment outcome '{outcome}' is not supported.");
        }

        var provenance = RequiredObject(assessment, "provenance");
        RequireOnlyProperties(provenance, "evaluator", "version", "inputDeltaId");
        RequireString(provenance, "evaluator");
        RequireString(provenance, "version");
        if (!string.Equals(RequireString(provenance, "inputDeltaId"), RequireString(delta, "id"), StringComparison.Ordinal))
        {
            throw new JsonException("Assessment provenance inputDeltaId does not match the supplied Delta ID.");
        }

        var nonComparable = RequireString(delta, "status") is "unavailable" or "invalid" or "incompatible" or "inconclusive" or "unsupported";
        if (nonComparable && (outcome is "pass" or "warn"))
        {
            throw new JsonException("A non-comparable Delta cannot receive a passing or warning Assessment.");
        }

        var policy = RequiredObject(assessment, "policy");
        RequireOnlyProperties(policy, "id", "version", "rulesDigest");
        RequireString(policy, "id");
        RequireString(policy, "version");
        RequireString(policy, "rulesDigest");
        var findings = assessment.GetProperty("findings");
        if (findings.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Assessment findings must be an array.");
        }

        foreach (var finding in findings.EnumerateArray())
        {
            RequireOnlyProperties(finding, "id", "status", "message", "changePaths", "observed", "expected");
            RequireString(finding, "id");
            if (RequireString(finding, "status") is not ("pass" or "warn" or "fail" or "needs-review" or "inconclusive"))
                throw new JsonException("Assessment finding status is invalid.");
            RequireString(finding, "message");
            if (!finding.TryGetProperty("changePaths", out var changePaths) || changePaths.ValueKind != JsonValueKind.Array)
            {
                throw new JsonException("Finding changePaths must be an array.");
            }

            foreach (var changePath in changePaths.EnumerateArray())
            {
                if (changePath.ValueKind != JsonValueKind.String)
                {
                    throw new JsonException("Finding changePaths entries must be strings.");
                }
            }
        }
    }

    private static void ValidateBaselineReference(JsonElement baseline, JsonElement delta)
    {
        RequireSchema(baseline, BaselineReferenceSchema, "Baseline reference");
        RequireOnlyProperties(baseline, "schema", "id", "role", "status", "evidenceId", "subjectCommit", "manifestDigest", "resolver", "sourceStore", "trust");
        if (!string.Equals(RequireString(baseline, "id"), RequireString(delta, "baselineId"), StringComparison.Ordinal))
            throw new JsonException("Baseline reference ID does not match the Delta baselineId.");
        var role = RequireString(baseline, "role");
        if (role is not ("merge-base" or "approved-main" or "previous-release")) throw new JsonException("Baseline reference role is unsupported.");
        if (RequireString(baseline, "status") != "trusted") throw new JsonException("Report baseline reference must have trusted status.");
        if (!string.Equals(RequireString(baseline, "evidenceId"), RequireString(RequiredObject(delta, "provenance"), "baselineEvidenceId"), StringComparison.Ordinal))
            throw new JsonException("Baseline reference evidenceId does not match the Delta baseline evidence.");
        RequireString(baseline, "manifestDigest");
        RequireString(baseline, "sourceStore");
        var commit = RequireString(baseline, "subjectCommit");
        var resolver = RequiredObject(baseline, "resolver");
        RequireOnlyProperties(resolver, "id", "version", "resolvedCommit", "sourceRef");
        RequireString(resolver, "id");
        RequireString(resolver, "version");
        if (!string.Equals(commit, RequireString(resolver, "resolvedCommit"), StringComparison.Ordinal))
            throw new JsonException("Baseline subjectCommit does not match resolver resolvedCommit.");
        var trust = RequiredObject(baseline, "trust");
        RequireOnlyProperties(trust, "issuer", "decisionId", "decisionDigest");
        RequireString(trust, "issuer");
        RequireString(trust, "decisionId");
    }

    private static void RequireSchema(JsonElement document, string expectedSchema, string name)
    {
        if (document.ValueKind != JsonValueKind.Object || !string.Equals(RequireString(document, "schema"), expectedSchema, StringComparison.Ordinal))
        {
            throw new JsonException($"{name} schema is missing or unsupported.");
        }
    }

    private static JsonElement RequiredObject(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException($"Required object '{property}' is missing or invalid.");
        }

        return value;
    }

    private static string RequireString(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new JsonException($"Required string '{property}' is missing or invalid.");
        }

        return value.GetString()!;
    }

    private static void RequireOnlyProperties(JsonElement element, params string[] allowed)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new JsonException("Expected a protocol object.");
        var names = new HashSet<string>(allowed, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Contains(property.Name)) throw new JsonException($"Unknown protocol property '{property.Name}'.");
        }
    }

    private static IEnumerable<JsonElement> Ordered(JsonElement array, string property) =>
        array.EnumerateArray().OrderBy(item => item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : string.Empty, StringComparer.Ordinal);

    private static string CanonicalValue(JsonElement value) =>
        Encoding.UTF8.GetString(CanonicalJson.Canonicalize(Encoding.UTF8.GetBytes(value.GetRawText())));

    private static string Escape(string value) => WebUtility.HtmlEncode(value);

    private static string MarkdownCell(string value)
    {
        var builder = new StringBuilder(value.Length + 16);
        foreach (var c in value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal))
        {
            builder.Append(c switch
            {
                '&' => "&amp;", '<' => "&lt;", '>' => "&gt;", '`' => "&#96;", '|' => "\\|",
                '\\' or '*' or '_' or '{' or '}' or '[' or ']' or '(' or ')' or '#' or '+' or '-' or '.' or '!' => "\\" + c,
                _ => c.ToString(),
            });
        }
        return builder.ToString();
    }
}
