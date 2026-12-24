using System.Text;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Protocol.Tests;

/// <summary>Focused checks for report determinism, safe HTML output, and input pairing.</summary>
public static class ReportingTests
{
    private const string DeltaJson = """
        {
          "schema":"https://diffra.dev/schemas/delta-v1.schema.json",
          "id":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "status":"changed",
          "typeResolution":"recognized",
          "baselineId":"sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
          "candidateEvidenceId":"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
          "comparator":{"id":"diffra.numeric","version":"1.0.0","configDigest":"sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd","inputTypeId":"org.example.metrics","inputTypeVersion":"1.0"},
          "changes":[{"path":"/metrics/<script>alert(1)</script>","kind":"modified","value":{"before":"1.25","after":"2.5","absolute":"1.25","relative":"1"},"unit":"unit|<unsafe>&"}],
          "provenance":{"baselineEvidenceId":"sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee","candidateEvidenceId":"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","environment":{"runtime":".NET 10.0"}},
          "message":"<img src=x onerror=alert(1)>&"
        }
        """;

    private const string AssessmentJson = """
        {
          "schema":"https://diffra.dev/schemas/assessment-v1.schema.json",
          "id":"sha256:ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
          "deltaId":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
          "deltaStatus":"changed",
          "policy":{"id":"org.example.policy","version":"2.1.0","rulesDigest":"sha256:1111111111111111111111111111111111111111111111111111111111111111"},
          "outcome":"warn",
          "findings":[{"id":"growth-limit","status":"warn","message":"Review <b>growth</b> & impact","changePaths":["/metrics/<script>alert(1)</script>"],"observed":"1.25","expected":"1"}],
          "provenance":{"evaluator":"diffra.policy","version":"1.0.0","inputDeltaId":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}
        }
        """;

    private const string BaselineReferenceJson = """
        {"schema":"https://diffra.dev/schemas/baseline-reference-v1.schema.json","id":"sha256:9999999999999999999999999999999999999999999999999999999999999999","role":"merge-base","status":"trusted","evidenceId":"sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee","subjectCommit":"fedcba9876543210","manifestDigest":"sha256:2222222222222222222222222222222222222222222222222222222222222222","resolver":{"id":"diffra.git-merge-base","version":"1.0.0","resolvedCommit":"fedcba9876543210"},"sourceStore":"local","trust":{"issuer":"trusted-ci","decisionId":"run-42"}}
        """;

    public static void RunAll()
    {
        HtmlIsDeterministicAndEscapesEvidenceText();
        MissingAssessmentHasNoVerdict();
        JsonAndMarkdownIncludeReportData();
        MarkdownUsesLineFeedRegardlessOfPlatform();
        MismatchedAssessmentIsRejected();
        InvalidDeltaIsRejected();
        MarkdownEscapesUntrustedText();
        AssessmentProvenanceAndOutcomeAreValidated();
        BaselineReferenceIsVerifiedAndRendered();
        PassIsQuiet();
        WarnAndFailMarkOnlyWhatNeedsAction();
        ReportLeadsWithActionAndEndsWithShortIdentifiers();
        ChangesWithoutNumbersFallBack();
        StylesheetIsSelfContainedAndFollowsTheDesignSystem();
        TextOnEveryGroundMeetsContrast();
        Console.WriteLine("PASS deterministic and escaped reports");
    }

    private static void HtmlIsDeterministicAndEscapesEvidenceText()
    {
        var delta = Bytes(ValidDeltaJson());
        var assessment = Bytes(ValidAssessmentJson());
        var first = ReportRenderer.Render(delta, assessment, ReportFormat.Html);
        var second = ReportRenderer.Render(delta, assessment, ReportFormat.Html);
        Equal(first, second, "Repeated HTML rendering changed bytes.");
        Contains(first, "<!doctype html>");
        Contains(first, "<style>");
        Contains(first, "Baseline evidence");
        Contains(first, "Candidate evidence");
        Contains(first, "Comparator diffra.numeric 1.0.0");
        Contains(first, "Policy org.example.policy 2.1.0");
        Contains(first, "warn");
        Contains(first, "&lt;script&gt;alert(1)&lt;/script&gt;");
        Contains(first, "&lt;img src=x onerror=alert(1)&gt;&amp;");
        Contains(first, "&lt;b&gt;growth&lt;/b&gt; &amp; impact");
        DoesNotContain(first, "<script>");
        DoesNotContain(first, "<img src=x");
        DoesNotContain(first, "<b>growth</b>");
        DoesNotContain(first, "<script src=");
    }

    private static void MissingAssessmentHasNoVerdict()
    {
        var html = ReportRenderer.Render(Bytes(ValidDeltaJson()), null, ReportFormat.Html);
        Contains(html, "No policy verdict is available.");
        Contains(html, "No Assessment document was supplied.");
        var json = ReportRenderer.Render(Bytes(ValidDeltaJson()), null, ReportFormat.Json);
        using var document = JsonDocument.Parse(json);
        Equal(false, document.RootElement.GetProperty("hasPolicyVerdict").GetBoolean(), "JSON report verdict flag is wrong.");
        Equal(JsonValueKind.Null, document.RootElement.GetProperty("assessment").ValueKind, "JSON report should preserve the absent assessment as null.");
    }

    private static void JsonAndMarkdownIncludeReportData()
    {
        var delta = Bytes(ValidDeltaJson());
        var assessment = Bytes(ValidAssessmentJson());
        var jsonOne = ReportRenderer.Render(delta, assessment, ReportFormat.Json);
        var jsonTwo = ReportRenderer.Render(delta, assessment, ReportFormat.Json);
        Equal(jsonOne, jsonTwo, "Repeated JSON rendering changed bytes.");
        using var document = JsonDocument.Parse(jsonOne);
        Equal(true, document.RootElement.GetProperty("hasPolicyVerdict").GetBoolean(), "JSON report verdict flag is wrong.");
        Contains(jsonOne, "growth-limit");

        var markdown = ReportRenderer.Render(delta, assessment, ReportFormat.Markdown);
        Contains(markdown, "## Changes");
        Contains(markdown, "## Policy assessment");
        Contains(markdown, "version `2\\.1\\.0`");
        Contains(markdown, "unit\\|&lt;unsafe&gt;&amp;");
    }

    // Markdown reports are compared byte for byte across platforms, so lines are joined with
    // "\n" and never with Environment.NewLine (CRLF on Windows). The exact expected text pins it.
    private static void MarkdownUsesLineFeedRegardlessOfPlatform()
    {
        var deltaJson = ValidDeltaJson();
        using var parsed = JsonDocument.Parse(deltaJson);
        var deltaId = parsed.RootElement.GetProperty("id").GetString()!;
        string[] lines =
        [
            "# Diffra comparison report",
            "",
            $"- Delta ID: `{deltaId}`",
            "- Status: `changed`",
            "- Baseline reference ID: `sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb`",
            "- Baseline evidence ID: `sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee`",
            "- Candidate evidence ID: `sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc`",
            "- Comparator: `diffra\\.numeric` version `1\\.0\\.0`",
            "",
            "## Changes",
            "",
            "| Path | Kind | Value | Unit |",
            "| --- | --- | --- | --- |",
            "| `/metrics/&lt;script&gt;alert\\(1\\)&lt;/script&gt;` | `modified` | `\\{\"absolute\":\"1\\.25\",\"after\":\"2\\.5\",\"before\":\"1\\.25\",\"relative\":\"1\"\\}` | unit\\|&lt;unsafe&gt;&amp; |",
            "",
            "## Policy assessment",
            "",
            "No policy verdict is available. No Assessment document was supplied.",
        ];
        var expected = string.Join("\n", lines) + "\n";
        var markdown = ReportRenderer.Render(Bytes(deltaJson), null, ReportFormat.Markdown);
        Equal(expected, markdown, "Markdown report must be joined with LF only.");
    }

    private static void MismatchedAssessmentIsRejected()
    {
        var assessment = ValidAssessmentJson().Replace(
            DocumentIdentity.ComputeId("delta", Bytes(DeltaJson)),
            "sha256:9999999999999999999999999999999999999999999999999999999999999999",
            StringComparison.Ordinal);
        assessment = SetId(assessment, "assessment");
        Throws<JsonException>(() => ReportRenderer.Render(Bytes(ValidDeltaJson()), Bytes(assessment), ReportFormat.Html));
    }

    private static void InvalidDeltaIsRejected()
    {
        Throws<JsonException>(() => ReportRenderer.Render(Bytes("{}"), null, ReportFormat.Html));
        var altered = ValidDeltaJson().Replace("changed", "unchanged", StringComparison.Ordinal);
        Throws<JsonException>(() => ReportRenderer.Render(Bytes(altered), null, ReportFormat.Html));

        var valid = ValidDeltaJson();
        using var parsed = JsonDocument.Parse(valid);
        var currentId = parsed.RootElement.GetProperty("id").GetString()!;
        var withUnknown = valid[..^1] + ",\"verdict\":\"pass\"}";
        withUnknown = ReplaceId(withUnknown, "delta", currentId);
        Throws<JsonException>(() => ReportRenderer.Render(Bytes(withUnknown), null, ReportFormat.Html));
    }

    private static void MarkdownEscapesUntrustedText()
    {
        var markdown = ReportRenderer.Render(Bytes(ValidDeltaJson()), Bytes(ValidAssessmentJson()), ReportFormat.Markdown);
        DoesNotContain(markdown, "<script>");
        DoesNotContain(markdown, "<b>");
        Contains(markdown, "&lt;script&gt;");
        Contains(markdown, "&lt;b&gt;growth&lt;/b&gt;");
        Contains(markdown, "&amp;");

        var hostilePolicy = ValidAssessmentJson()
            .Replace("\"id\":\"org.example.policy\"", "\"id\":\"x`<img src=x onerror=alert(1)>\"", StringComparison.Ordinal)
            .Replace("\"version\":\"2.1.0\"", "\"version\":\"`<b>v</b>\"", StringComparison.Ordinal);
        hostilePolicy = SetId(hostilePolicy, "assessment");
        var policyMarkdown = ReportRenderer.Render(Bytes(ValidDeltaJson()), Bytes(hostilePolicy), ReportFormat.Markdown);
        DoesNotContain(policyMarkdown, "<img");
        DoesNotContain(policyMarkdown, "<b>v</b>");
        Contains(policyMarkdown, "&#96;&lt;img src=x onerror=alert\\(1\\)&gt;");
    }

    private static void AssessmentProvenanceAndOutcomeAreValidated()
    {
        var wrongProvenance = ValidAssessmentJson().Replace(
            "\"inputDeltaId\":\"" + DocumentIdentity.ComputeId("delta", Bytes(DeltaJson)) + "\"",
            "\"inputDeltaId\":\"sha256:9999999999999999999999999999999999999999999999999999999999999999\"",
            StringComparison.Ordinal);
        wrongProvenance = SetId(wrongProvenance, "assessment");
        Throws<JsonException>(() => ReportRenderer.Render(Bytes(ValidDeltaJson()), Bytes(wrongProvenance), ReportFormat.Html));

        var nonComparable = ValidDeltaJson().Replace("\"status\":\"changed\"", "\"status\":\"unsupported\"", StringComparison.Ordinal);
        nonComparable = SetId(nonComparable, "delta");
        var passingAssessment = ValidAssessmentJson()
            .Replace(DocumentIdentity.ComputeId("delta", Bytes(DeltaJson)), DocumentIdentity.ComputeId("delta", Bytes(nonComparable)), StringComparison.Ordinal)
            .Replace("\"deltaStatus\":\"changed\"", "\"deltaStatus\":\"unsupported\"", StringComparison.Ordinal)
            .Replace("\"outcome\":\"warn\"", "\"outcome\":\"pass\"", StringComparison.Ordinal);
        passingAssessment = SetId(passingAssessment, "assessment");
        Throws<JsonException>(() => ReportRenderer.Render(Bytes(nonComparable), Bytes(passingAssessment), ReportFormat.Html));

        var numericChangePath = ValidAssessmentJson().Replace(
            "\"changePaths\":[\"/metrics/<script>alert(1)</script>\"]",
            "\"changePaths\":[1]",
            StringComparison.Ordinal);
        numericChangePath = SetId(numericChangePath, "assessment");
        foreach (var format in Enum.GetValues<ReportFormat>())
        {
            Throws<JsonException>(() => ReportRenderer.Render(Bytes(ValidDeltaJson()), Bytes(numericChangePath), format));
        }
    }

    private static void BaselineReferenceIsVerifiedAndRendered()
    {
        var baseline = ReplaceId(BaselineReferenceJson, "baseline-reference", "sha256:9999999999999999999999999999999999999999999999999999999999999999");
        var deltaWithBaseline = ValidDeltaJson().Replace(
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            JsonDocument.Parse(baseline).RootElement.GetProperty("id").GetString(),
            StringComparison.Ordinal);
        deltaWithBaseline = SetId(deltaWithBaseline, "delta");
        var html = ReportRenderer.Render(Bytes(deltaWithBaseline), null, Bytes(baseline), ReportFormat.Html);
        Contains(html, "Baseline role");
        Contains(html, "merge-base");
        Contains(html, "Baseline commit <code title=\"fedcba9876543210\">fedcba98</code>");
        Throws<JsonException>(() => ReportRenderer.Render(Bytes(ValidDeltaJson()), null, Bytes(baseline), ReportFormat.Html));

        var otherEvidence = ReplaceId(
            BaselineReferenceJson.Replace(
                "\"evidenceId\":\"sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee\"",
                "\"evidenceId\":\"sha256:3333333333333333333333333333333333333333333333333333333333333333\"",
                StringComparison.Ordinal),
            "baseline-reference",
            "sha256:9999999999999999999999999999999999999999999999999999999999999999");
        var deltaForOtherEvidence = SetId(ValidDeltaJson().Replace(
            "sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            JsonDocument.Parse(otherEvidence).RootElement.GetProperty("id").GetString(),
            StringComparison.Ordinal), "delta");
        Throws<JsonException>(() => ReportRenderer.Render(Bytes(deltaForOtherEvidence), null, Bytes(otherEvidence), ReportFormat.Html));
    }

    // A sample report whose findings have the shape AssessmentEvaluator writes: one finding for each change, the
    // change's value as "observed", and the limit for the finding's own status as "expected". The policy warns above
    // a 5% increase and fails above 20%.
    public static (byte[] Delta, byte[] Assessment) Sample(string outcome)
    {
        var (after, absolute, relative) = outcome switch
        {
            "pass" => ("337.9", "4.1", "0.0123"),
            "warn" => ("360.5", "26.7", "0.08"),
            _ => ("412.3", "78.5", "0.2352"),
        };
        var bundle = $$$"""{"before":"333.8","after":"{{{after}}}","absolute":"{{{absolute}}}","relative":"{{{relative}}}","relativeStatus":"defined"}""";
        const string Complexity = """{"before":"40","after":"41","absolute":"1","relative":"0.025","relativeStatus":"defined"}""";
        const string Duration = """{"before":"31.4","after":"29.8","absolute":"-1.6","relative":"-0.051","relativeStatus":"defined"}""";
        var delta = SetId($$$"""
            {
              "schema":"https://diffra.dev/schemas/delta-v1.schema.json",
              "id":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
              "status":"changed",
              "typeResolution":"recognized",
              "baselineId":"sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
              "candidateEvidenceId":"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc",
              "comparator":{"id":"diffra.structured-numeric","version":"1.0.0","configDigest":"sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd","inputTypeId":"org.example.metrics","inputTypeVersion":"1.0"},
              "changes":[
                {"path":"/bundle/main.js","kind":"modified","value":{{{bundle}}},"unit":"kB"},
                {"path":"/complexity","kind":"modified","value":{{{Complexity}}},"unit":"cyclomatic-complexity"},
                {"path":"/tests/duration","kind":"modified","value":{{{Duration}}},"unit":"s"}],
              "provenance":{"baselineEvidenceId":"sha256:eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee","candidateEvidenceId":"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc","environment":{"runtime":"dotnet"}}
            }
            """, "delta");
        using var parsed = JsonDocument.Parse(delta);
        var deltaId = parsed.RootElement.GetProperty("id").GetString()!;
        var bundleFinding = outcome == "pass"
            ? $$$"""{"id":"numeric-policy:/bundle/main.js","status":"pass","message":"Numeric increase at '/bundle/main.js' is within policy limits.","changePaths":["/bundle/main.js"],"observed":{{{bundle}}},"expected":{"relative":"0.05"}}"""
            : $$$"""{"id":"numeric-policy:/bundle/main.js","status":"{{{outcome}}}","message":"Numeric increase at '/bundle/main.js' exceeds the {{{outcome}}} threshold.","changePaths":["/bundle/main.js"],"observed":{{{bundle}}},"expected":{"relative":"{{{(outcome == "warn" ? "0.05" : "0.2")}}}"}}""";
        var assessment = SetId($$$"""
            {
              "schema":"https://diffra.dev/schemas/assessment-v1.schema.json",
              "id":"sha256:ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff",
              "deltaId":"{{{deltaId}}}",
              "deltaStatus":"changed",
              "policy":{"id":"org.example.budget","version":"1.0.0","rulesDigest":"sha256:1111111111111111111111111111111111111111111111111111111111111111"},
              "outcome":"{{{outcome}}}",
              "findings":[
                {{{bundleFinding}}},
                {"id":"numeric-policy:/complexity","status":"pass","message":"Numeric increase at '/complexity' is within policy limits.","changePaths":["/complexity"],"observed":{{{Complexity}}},"expected":{"relative":"0.05"}},
                {"id":"numeric-policy:/tests/duration","status":"pass","message":"Numeric increase at '/tests/duration' is within policy limits.","changePaths":["/tests/duration"],"observed":{{{Duration}}},"expected":{"relative":"0.05"}}],
              "provenance":{"evaluator":"diffra.numeric-policy","version":"1.0.0","inputDeltaId":"{{{deltaId}}}"}
            }
            """, "assessment");
        return (Bytes(delta), Bytes(assessment));
    }

    private static string SampleHtml(string outcome)
    {
        var (delta, assessment) = Sample(outcome);
        return ReportRenderer.Render(delta, assessment, ReportFormat.Html);
    }

    // A pass has no strong surface and no ground anywhere: a thin rule, an outlined mark, and no findings section.
    private static void PassIsQuiet()
    {
        var html = SampleHtml("pass");
        Contains(html, "<div class=\"verdict-banner verdict-pass\"><span class=\"mark mark-pass\">PASS</span><b class=\"verdict-title\">Nothing to review.</b>");
        Contains(html, "3 changes recorded, none past a limit.");
        DoesNotContain(html, "findings-heading");
        DoesNotContain(html, "class=\"finding");
        DoesNotContain(html, "<tr class=");
        DoesNotContain(html, "stat-card warn");
        DoesNotContain(html, "stat-card fail");
        Equal(3, Count(html, "<span class=\"mark mark-pass\">PASS</span></td>"), "Every passing row carries the word PASS.");
        // What passed is one collapsed line; opening it lists each finding.
        Contains(html, "<details class=\"more\"><summary>3 findings passed</summary><ul><li>Numeric increase at &#39;/bundle/main.js&#39; is within policy limits. <code>numeric-policy:/bundle/main.js</code></li>");
        // The frame and the hard offset shadow belong to warn and fail verdicts only; the quiet verdict has a thin rule.
        Contains(html, ".verdict-banner{display:flex;flex-wrap:wrap;gap:.75rem;align-items:center;padding:.75rem .9rem;border:1px solid var(--ds-border-subtle)}");
        Contains(html, ".verdict-warn,.verdict-fail{border:2px solid var(--ds-border-strong);box-shadow:4px 4px 0 var(--ds-shadow);");
        Equal(1, Count(html, "box-shadow"), "Only the warn and fail verdict may cast a shadow.");
        // Numbers are columns, not JSON; the direction is a sign and an arrow.
        Contains(html, "<td class=\"r\">333.8 <span class=\"unit\">kB</span></td><td class=\"r\">337.9 <span class=\"unit\">kB</span></td><td class=\"r\">▲ +1.2%</td>");
        Contains(html, "<td class=\"r\">▼ −5.1%</td>");
        DoesNotContain(html, "relativeStatus");
        // 2.5% against a 5% limit: the tick sits at two thirds of the track and the bar reaches one third.
        Contains(html, "<div class=\"track\" role=\"img\" aria-label=\"+2.5% against a limit of 5%\" title=\"+2.5% against a limit of 5%\"><i style=\"width:33.33%\"></i><u style=\"left:66.67%\"></u></div>");
        Contains(html, "<i style=\"width:0%\"></i>");
    }

    // Warn and fail put a ground behind the verdict, the findings count, the finding and its row, and nowhere else.
    // The word is always written beside the colour.
    private static void WarnAndFailMarkOnlyWhatNeedsAction()
    {
        foreach (var (outcome, word, clause, change) in new[]
        {
            ("warn", "WARN", "/bundle/main.js up 8%, over the warn limit of 5%.", "▲ +8%"),
            ("fail", "FAIL", "/bundle/main.js up 23.5%, over the fail limit of 20%.", "▲ +23.5%"),
        })
        {
            var html = SampleHtml(outcome);
            var mark = $"<span class=\"mark mark-{outcome}\">{word}</span>";
            Contains(html, $"<div class=\"verdict-banner verdict-{outcome} {outcome}\">{mark}<b class=\"verdict-title\">1 finding to review.</b><span class=\"verdict-sub\">{clause}</span></div>");
            Contains(html, $"<div class=\"stat-card {outcome}\"><span class=\"stat-label\">Findings to review</span><span class=\"stat-value\">1</span></div>");
            Contains(html, $"<div class=\"finding {outcome}\">{mark}<span>Numeric increase at &#39;/bundle/main.js&#39; exceeds the {outcome} threshold.</span>");
            Contains(html, $"<tr class=\"{outcome}\"><th scope=\"row\"><code>/bundle/main.js</code></th>");
            Contains(html, $"<td class=\"r\">{change}</td>");
            Contains(html, $"against a {outcome} limit of ");
            Contains(html, mark + "</td>");
            Equal(4, Count(html, $" {outcome}\">") + Count(html, $"<tr class=\"{outcome}\">"), "A ground appears on the verdict, the stat, the finding and the row only.");
            Equal(1, Count(html, "<tr class="), "Rows that passed have no ground.");
            Equal(2, Count(html, "<span class=\"mark mark-pass\">PASS</span></td>"), "Rows that passed carry an outlined PASS mark.");
            DoesNotContain(html, "class=\"finding\">");
            Contains(html, "<summary>2 findings passed</summary>");
        }
    }

    private static void ReportLeadsWithActionAndEndsWithShortIdentifiers()
    {
        var (delta, assessment) = Sample("warn");
        var html = ReportRenderer.Render(delta, assessment, ReportFormat.Html);
        string[] sections = ["verdict-banner verdict-warn", "class=\"stat-grid\"", "id=\"findings-heading\"", "id=\"changes-heading\"", "id=\"provenance-heading\""];
        var order = sections
            .Select(marker => html.IndexOf(marker, html.IndexOf("</style>", StringComparison.Ordinal), StringComparison.Ordinal)).ToArray();
        if (order.Any(index => index < 0) || !order.SequenceEqual(order.Order()))
        {
            throw new InvalidOperationException("The report must run verdict, stats, findings, changes, provenance.");
        }

        using var parsed = JsonDocument.Parse(delta);
        var deltaId = parsed.RootElement.GetProperty("id").GetString()!;
        Contains(html, $"Delta <code title=\"{deltaId}\">{deltaId[7..15]}</code>");
        Contains(html, "Candidate evidence <code title=\"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\">cccccccc</code>");
        Contains(html, "candidate cccccccc against baseline eeeeeeee · org.example.metrics v1.0");
        DoesNotContain(html, ">sha256:");
        DoesNotContain(html, "cccccccccccccccc<");
        // The machine-readable report still carries the full identifiers.
        Contains(ReportRenderer.Render(delta, assessment, ReportFormat.Json), "\"candidateEvidenceId\":\"sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\"");
    }

    private static void ChangesWithoutNumbersFallBack()
    {
        var delta = SetId(DeltaJson.Replace(
            "\"changes\":[",
            "\"changes\":[{\"path\":\"/added\",\"kind\":\"added\",\"value\":{\"after\":\"25\",\"relative\":null},\"unit\":\"count\"},{\"path\":\"/gone\",\"kind\":\"removed\",\"value\":{\"before\":\"7\",\"relative\":null}},{\"path\":\"/opaque\",\"kind\":\"modified\",\"value\":{\"note\":\"<i>x</i>\"}},{\"path\":\"/zero\",\"kind\":\"modified\",\"value\":{\"before\":\"0\",\"after\":\"5\",\"absolute\":\"5\",\"relative\":null,\"relativeStatus\":\"undefined-zero-baseline\"}},",
            StringComparison.Ordinal), "delta");
        var html = ReportRenderer.Render(Bytes(delta), null, ReportFormat.Html);
        Contains(html, "<td><span class=\"delta-added\">+</span> added</td><td class=\"r\"><span aria-label=\"none\">—</span></td><td class=\"r\">25 <span class=\"unit\">count</span></td><td class=\"r\"><span aria-label=\"not comparable\">—</span></td>");
        Contains(html, "<td><span class=\"delta-removed\">−</span> removed</td><td class=\"r\">7</td><td class=\"r\"><span aria-label=\"none\">—</span></td>");
        Contains(html, "<td colspan=\"3\"><code>{&quot;note&quot;:&quot;&lt;i&gt;x&lt;/i&gt;&quot;}</code></td>");
        Contains(html, "<td class=\"r\">0</td><td class=\"r\">5</td><td class=\"r\">▲ +5</td>");
        // Without an Assessment there is nothing to judge against, so the limit and outcome columns are absent.
        DoesNotContain(html, "Against limit");
        DoesNotContain(html, "class=\"track\"");
        Contains(html, "<span class=\"mark\">NO VERDICT</span>");
    }

    private static void StylesheetIsSelfContainedAndFollowsTheDesignSystem()
    {
        var html = SampleHtml("fail");
        foreach (var external in new[] { "http", "url(", "@import", "@font-face", "<link", "<script", "<img", "src=" })
        {
            DoesNotContain(html, external);
        }

        DoesNotContain(html, "border-radius");
        DoesNotContain(html, "blur");
        DoesNotContain(html, "rgba(");
        Contains(html, "--font-display:\"Space Grotesk\",system-ui");
        Contains(html, "--font-body:\"Inter\",system-ui");
        Contains(html, "--font-mono:\"IBM Plex Mono\",ui-monospace");
        Contains(html, "font-variant-numeric:tabular-nums");
        // Both themes in one file. The dark rules are screen-only, so print falls back to the light theme.
        Contains(html, ":root,[data-theme=\"sketch\"]{--ds-surface-base:#f5f3ec;");
        Contains(html, "@media screen and (prefers-color-scheme:dark){:root:not([data-theme=\"sketch\"]){--ds-surface-base:#12121f;");
        Contains(html, "@media screen{[data-theme=\"midnight\"]{--ds-surface-base:#12121f;");
        Contains(html, "@media print{body{-webkit-print-color-adjust:exact;print-color-adjust:exact}}");
        Equal(2, Count(html, "@media screen"), "Every dark rule must be limited to screens.");
    }

    // WCAG 1.4.3: every text colour is at least 4.5:1 on each ground it is drawn on, in both themes. The tinted grounds
    // are recomputed from the tokens to show the literals in the stylesheet are the stated mixes.
    private static void TextOnEveryGroundMeetsContrast()
    {
        var css = SampleHtml("fail");
        css = css[..css.IndexOf("</style>", StringComparison.Ordinal)];
        var darkStart = css.IndexOf("prefers-color-scheme:dark", StringComparison.Ordinal);
        foreach (var (theme, block, warnShare, failShare) in new[] { ("sketch", css[..darkStart], 0.3, 0.12), ("midnight", css[darkStart..], 0.2, 0.2) })
        {
            string Token(string name)
            {
                var start = block.IndexOf("--" + name + ":#", StringComparison.Ordinal);
                return start < 0 ? throw new InvalidOperationException($"Token --{name} is missing from {theme}.") : block.Substring(start + name.Length + 3, 7);
            }

            var page = Token("ds-surface-base");
            var warnGround = Token("report-warn-ground");
            var failGround = Token("report-fail-ground");
            Equal(Mix(page, Token("report-warn-fill"), warnShare), warnGround, $"{theme} warn ground is not the stated mix.");
            Equal(Mix(page, Token("ds-intent-danger"), failShare), failGround, $"{theme} fail ground is not the stated mix.");

            var pairs = new List<(string Text, string Ground)>
            {
                ("report-warn-ink", Token("report-warn-fill")),
                ("report-fail-ink", Token("ds-intent-danger")),
                ("ds-text-primary", Token("ds-surface-sunken")),
            };
            // On the page: all ink, the outlined PASS mark and the added and removed glyphs.
            string[] onPage = ["ds-text-primary", "ds-text-secondary", "ds-text-muted", "ds-intent-success", "ds-delta-added", "ds-delta-removed"];
            pairs.AddRange(onPage.Select(text => (text, page)));
            // On a tinted ground muted text is replaced by secondary text, so only primary and secondary are drawn there.
            foreach (var ground in (string[])[warnGround, failGround])
            {
                pairs.Add(("ds-text-primary", ground));
                pairs.Add(("ds-text-secondary", ground));
            }

            foreach (var (text, ground) in pairs)
            {
                var ratio = Contrast(Token(text), ground);
                if (ratio < 4.5)
                {
                    throw new InvalidOperationException($"{theme}: --{text} on {ground} is {ratio:0.00}:1, below 4.5:1.");
                }
            }
        }

        Contains(css, ".warn,.fail{--ds-text-muted:var(--ds-text-secondary)}");
    }

    private static int[] Rgb(string hex) => [Convert.ToInt32(hex[1..3], 16), Convert.ToInt32(hex[3..5], 16), Convert.ToInt32(hex[5..7], 16)];

    private static string Mix(string from, string to, double share) =>
        "#" + string.Concat(Rgb(from).Zip(Rgb(to), (a, b) => ((int)Math.Round(a + ((b - a) * share), MidpointRounding.AwayFromZero)).ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));

    private static double Luminance(string hex)
    {
        var linear = Rgb(hex).Select(channel => channel / 255.0).Select(value => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4)).ToArray();
        return (0.2126 * linear[0]) + (0.7152 * linear[1]) + (0.0722 * linear[2]);
    }

    private static double Contrast(string first, string second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static int Count(string value, string part)
    {
        var count = 0;
        for (var index = value.IndexOf(part, StringComparison.Ordinal); index >= 0; index = value.IndexOf(part, index + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static string ValidDeltaJson() => ReplaceId(
        DeltaJson,
        "delta",
        "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");

    private static string ValidAssessmentJson()
    {
        var deltaId = DocumentIdentity.ComputeId("delta", Bytes(DeltaJson));
        var withDeltaId = AssessmentJson.Replace(
            "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            deltaId,
            StringComparison.Ordinal);
        return ReplaceId(
            withDeltaId,
            "assessment",
            "sha256:ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff");
    }

    private static string ReplaceId(string json, string kind, string placeholder)
    {
        var id = DocumentIdentity.ComputeId(kind, Bytes(json));
        return json.Replace(placeholder, id, StringComparison.Ordinal);
    }

    private static string SetId(string json, string kind)
    {
        using var document = JsonDocument.Parse(json);
        var currentId = document.RootElement.GetProperty("id").GetString()!;
        var newId = DocumentIdentity.ComputeId(kind, Bytes(json));
        return json.Replace("\"id\":\"" + currentId + "\"", "\"id\":\"" + newId + "\"", StringComparison.Ordinal);
    }

    private static byte[] Bytes(string value) => Encoding.UTF8.GetBytes(value);

    private static void Contains(string value, string expected)
    {
        if (!value.Contains(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected report to contain: {expected}");
        }
    }

    private static void DoesNotContain(string value, string unexpected)
    {
        if (value.Contains(unexpected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Report unexpectedly contains: {unexpected}");
        }
    }

    private static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{message} Expected <{expected}> but got <{actual}>.");
        }
    }

    private static void Throws<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected exception {typeof(TException).Name}.");
    }
}
