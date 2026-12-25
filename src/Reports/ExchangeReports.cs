using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Reports;

/// <summary>Formats other tools read. A finding is about a dataset and not a line of code, so each points at the root file.</summary>
public static class ExchangeReports
{
    private const string Site = "https://github.com/rtkelly-labs/Diffra";
    private const string RootFile = "diffra.yml";
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonWriterOptions Indented = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>SARIF 2.1.0. A finding keeps its fingerprint from commit to commit, so a host can follow it.</summary>
    public static string Sarif(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteString("$schema", "https://json.schemastore.org/sarif-2.1.0.json");
            writer.WriteString("version", "2.1.0");
            writer.WriteStartArray("runs");
            writer.WriteStartObject();
            writer.WriteStartObject("tool");
            writer.WriteStartObject("driver");
            writer.WriteString("name", "Diffra");
            writer.WriteString("informationUri", Site);
            if (result.Tool is { } version)
            {
                writer.WriteString("version", version);
            }

            writer.WriteStartArray("rules");
            foreach (var kind in result.Findings.Select(finding => finding.Kind).Distinct().Order())
            {
                writer.WriteStartObject();
                writer.WriteString("id", Id(kind));
                writer.WriteStartObject("shortDescription");
                writer.WriteString("text", Describe(kind));
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteStartArray("results");
            foreach (var finding in result.Findings)
            {
                writer.WriteStartObject();
                writer.WriteString("ruleId", Id(finding.Kind));
                writer.WriteString("level", finding.Status switch { "fail" => "error", "needs-review" or "warn" => "warning", _ => "note" });
                writer.WriteStartObject("message");
                writer.WriteString("text", Message(finding));
                writer.WriteEndObject();
                writer.WriteStartArray("locations");
                writer.WriteStartObject();
                writer.WriteStartObject("physicalLocation");
                writer.WriteStartObject("artifactLocation");
                writer.WriteString("uri", RootFile);
                writer.WriteEndObject();
                writer.WriteStartObject("region");
                writer.WriteNumber("startLine", 1);
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndArray();
                writer.WriteStartObject("partialFingerprints");
                writer.WriteString("diffra/v1", finding.Id);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    /// <summary>GitLab's Code Quality report, a subset of Code Climate's.</summary>
    public static string CodeQuality(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Json(writer =>
        {
            writer.WriteStartArray();
            foreach (var finding in result.Findings)
            {
                writer.WriteStartObject();
                writer.WriteString("description", Message(finding));
                writer.WriteString("check_name", Id(finding.Kind));
                writer.WriteString("fingerprint", finding.Id);
                writer.WriteString("severity", finding.Status switch { "fail" => "major", "needs-review" or "warn" => "minor", _ => "info" });
                writer.WriteStartObject("location");
                writer.WriteString("path", RootFile);
                writer.WriteStartObject("lines");
                writer.WriteNumber("begin", 1);
                writer.WriteEndObject();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        });
    }

    /// <summary>
    /// JUnit XML with a test for each dataset, which fails when one of its findings does. Anything less serious is
    /// written as the test's output, because JUnit has no word between pass and fail.
    /// </summary>
    public static string JUnit(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings { Indent = true, OmitXmlDeclaration = true, CheckCharacters = true }))
        {
            var general = result.Findings.Where(finding => finding.Dataset.Length == 0).ToList();
            var tests = result.Datasets.Select(dataset => (Name: TextReport.Dataset(dataset), dataset.Project, State: TextReport.State(dataset), Skipped: dataset.State is "skipped" or "new" or "gone", Findings: result.Findings.Where(finding => finding.Project == dataset.Project && finding.Dataset == dataset.Name && finding.Dimensions.SequenceEqual(dataset.Dimensions)).ToList())).ToList();
            if (general.Count > 0)
            {
                tests.Insert(0, ("collection", "diffra", string.Empty, false, general));
            }

            writer.WriteStartElement("testsuites");
            writer.WriteStartElement("testsuite");
            writer.WriteAttributeString("name", "diffra");
            writer.WriteAttributeString("tests", Number(tests.Count));
            writer.WriteAttributeString("failures", Number(tests.Count(test => test.Findings.Exists(finding => finding.Status == "fail"))));
            writer.WriteAttributeString("skipped", Number(tests.Count(test => test.Skipped && test.Findings.Count == 0)));
            foreach (var test in tests)
            {
                writer.WriteStartElement("testcase");
                writer.WriteAttributeString("classname", Xml(test.Project));
                writer.WriteAttributeString("name", Xml(test.Name));
                var failed = test.Findings.Where(finding => finding.Status == "fail").ToList();
                if (failed.Count > 0)
                {
                    writer.WriteStartElement("failure");
                    writer.WriteAttributeString("message", Xml(Message(failed[0])));
                    writer.WriteString(Xml(string.Join('\n', failed.Select(Message))));
                    writer.WriteEndElement();
                }
                else if (test.Skipped && test.Findings.Count == 0)
                {
                    writer.WriteStartElement("skipped");
                    writer.WriteAttributeString("message", Xml(test.State));
                    writer.WriteEndElement();
                }

                var rest = test.Findings.Where(finding => finding.Status != "fail").Select(finding => $"{finding.Status}: {Message(finding)}").Prepend(test.State).Where(line => line.Length > 0);
                writer.WriteElementString("system-out", Xml(string.Join('\n', rest)));
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        return text.Append('\n').ToString();
    }

    /// <summary>OpenMetrics text: the attention level, the findings by status, and each dataset's totals.</summary>
    public static string OpenMetrics(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = new StringBuilder();
        foreach (var group in MetricPoint.Of(result).GroupBy(point => point.Name))
        {
            text.Append("# TYPE ").Append(group.Key).Append(" gauge\n# HELP ").Append(group.Key).Append(' ').Append(group.Key switch
            {
                "diffra_attention" => "0 quiet, 1 worth reviewing, 2 needs action.",
                "diffra_findings" => "Findings this commit caused, by status.",
                _ => "A dataset's totals, in its field's own unit.",
            }).Append('\n');
            foreach (var point in group)
            {
                text.Append(point.Name);
                if (point.Labels.Count > 0)
                {
                    text.Append('{').AppendJoin(',', point.Labels.Select(label => Label(label.Key, label.Value))).Append('}');
                }

                text.Append(' ').Append(point.Value).Append('\n');
            }
        }

        return text.Append("# EOF\n").ToString();
    }

    /// <summary>
    /// A CloudEvents 1.0 envelope around the result. The same result always has the same id, so a receiver can drop
    /// one it has seen (docs/adr/0008-optional-events-and-telemetry.md#decision).
    /// </summary>
    public static string CloudEvent(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var data = ResultJson.Write(result);
        return new DiffraCloudEvent(
            "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(data))),
            Uri.TryCreate(result.Run?.Url, UriKind.Absolute, out var run) ? run.AbsoluteUri : "urn:diffra:local",
            DiffraCloudEvent.ResultEventType,
            result.Time,
            ResultJson.SchemaId,
            JsonNode.Parse(data)!.AsObject(),
            Subject: result.Commit,
            DiffraGitHash: result.Commit,
            DiffraGitBranch: result.Branch).ToJsonObject().ToJsonString(Compact) + "\n";
    }

    /// <summary>The metrics as an OTLP request in JSON, which an OpenTelemetry collector takes at <c>/v1/metrics</c>.</summary>
    public static string Otlp(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var time = ((result.Time - DateTimeOffset.UnixEpoch).Ticks * 100).ToString(CultureInfo.InvariantCulture);
        return Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteStartArray("resourceMetrics");
            writer.WriteStartObject();
            writer.WriteStartObject("resource");
            Attributes(writer, [new("service.name", "diffra"), new("vcs.ref.head.revision", result.Commit), .. result.Branch is { } branch ? [new KeyValuePair<string, string>("vcs.ref.head.name", branch)] : Array.Empty<KeyValuePair<string, string>>()]);
            writer.WriteEndObject();
            writer.WriteStartArray("scopeMetrics");
            writer.WriteStartObject();
            writer.WriteStartObject("scope");
            writer.WriteString("name", "diffra");
            writer.WriteEndObject();
            writer.WriteStartArray("metrics");
            foreach (var group in MetricPoint.Of(result).GroupBy(point => point.Name))
            {
                writer.WriteStartObject();
                writer.WriteString("name", group.Key.Replace('_', '.'));
                writer.WriteStartObject("gauge");
                writer.WriteStartArray("dataPoints");
                foreach (var point in group)
                {
                    writer.WriteStartObject();
                    Attributes(writer, point.Labels);
                    writer.WriteString("timeUnixNano", time);
                    writer.WriteNumber("asDouble", point.Number);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
            writer.WriteEndArray();
            writer.WriteEndObject();
        });
    }

    private static void Attributes(Utf8JsonWriter writer, IEnumerable<KeyValuePair<string, string>> pairs)
    {
        writer.WriteStartArray("attributes");
        foreach (var (key, value) in pairs)
        {
            writer.WriteStartObject();
            writer.WriteString("key", key);
            writer.WriteStartObject("value");
            writer.WriteString("stringValue", value);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>A flat badge. Its text widths are estimates for an 11 px sans-serif font.</summary>
    public static string Badge(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Badge("diffra", Attention.Label(result.Attention), Colour(result.Attention));
    }

    /// <summary>A badge with any label and value, for a trend or a dataset.</summary>
    public static string Badge(string label, string value, string colour)
    {
        static int Width(string text) => 12 + (int)Math.Ceiling(text.Sum(character => "il.,:|!' ".Contains(character, StringComparison.Ordinal) ? 3.6 : char.IsUpper(character) || character is 'm' or 'w' or '%' ? 8.4 : 6.4));
        var (left, right) = (Width(label), Width(value));
        var (first, second) = (WebUtility.HtmlEncode(label), WebUtility.HtmlEncode(value));
        return string.Create(CultureInfo.InvariantCulture, $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="{left + right}" height="20" role="img" aria-label="{first}: {second}"><title>{first}: {second}</title><path fill="#33373f" d="M0 0h{left}v20H0z"/><path fill="{colour}" d="M{left} 0h{right}v20H{left}z"/><g fill="#fff" text-anchor="middle" font-family="Verdana,Geneva,DejaVu Sans,sans-serif" font-size="11"><text x="{left / 2.0}" y="14">{first}</text><text x="{left + right / 2.0}" y="14">{second}</text></g></svg>

            """);
    }

    /// <summary>The JSON that shields.io's endpoint badge reads.</summary>
    public static string Shields(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", 1);
            writer.WriteString("label", "diffra");
            writer.WriteString("message", Attention.Label(result.Attention));
            writer.WriteString("color", Colour(result.Attention));
            writer.WriteEndObject();
        });
    }

    // White text on each of these has a contrast of at least 4.5 to 1.
    private static string Colour(AttentionLevel level) => level switch { AttentionLevel.Act => "#bd0010", AttentionLevel.Review => "#705a00", _ => "#006b2e" };

    private static string Message(Finding finding) => $"{TextReport.Name(finding)}: {finding.Summary}{(finding.Rule is { } rule ? $" ({rule})" : string.Empty)}";

    private static string Id(FindingKind kind) => "diffra/" + JsonNamingPolicy.KebabCaseLower.ConvertName(kind.ToString());

    private static string Describe(FindingKind kind) => kind switch
    {
        FindingKind.Check => "A value breaks a rule",
        FindingKind.Change => "A change breaks a rule",
        FindingKind.Added => "Something was added",
        FindingKind.Removed => "Something was removed",
        FindingKind.Impact => "A contract changed",
        FindingKind.Series => "A noisy value left the range of its history",
        FindingKind.Shift => "A noisy value has stayed away from its earlier history",
        FindingKind.Unjudged => "A dataset with no rules changed",
        FindingKind.NotCompared => "There was nothing to compare with",
        FindingKind.NotCollected => "A required dataset was not collected",
        FindingKind.CollectionFailed => "A collector failed",
        FindingKind.Merge => "Recorded entries disagree or were rejected",
        _ => "The root file or the version of Diffra changed",
    };

    private static string Label(string name, string value) => $"{name}=\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal)}\"";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    // XML 1.0 has no way to write most control characters.
    private static string Xml(string text) => string.Concat(text.Select((character, index) => XmlConvert.IsXmlChar(character) || (index + 1 < text.Length && char.IsSurrogatePair(character, text[index + 1])) || (index > 0 && char.IsSurrogatePair(text[index - 1], character)) ? character : '\ufffd'));

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Indented))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }
}
