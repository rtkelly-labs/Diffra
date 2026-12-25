using System.Globalization;
using System.Text;
using System.Text.Json;
using Diffra.Protocol;
using Diffra.Reports;

namespace Diffra.Connect.Sinks;

/// <summary>Monitoring systems. Each gets the same points as <c>metrics.txt</c>, from the default branch only.</summary>
internal static class Metrics
{
    public static IReadOnlyList<Sink> All { get; } =
    [
        Series("pushgateway", "Prometheus Pushgateway", "PUSHGATEWAY_URL [PUSHGATEWAY_USER] [PUSHGATEWAY_PASSWORD]", Pushgateway),
        Series("otlp", "OpenTelemetry metrics", "OTEL_EXPORTER_OTLP_ENDPOINT [OTEL_EXPORTER_OTLP_HEADERS]", call => Otlp(call, "v1/metrics", ExchangeReports.Otlp(call.Message.Result))),
        Series("otlp-traces", "OpenTelemetry traces of the run's jobs", "OTEL_EXPORTER_OTLP_ENDPOINT [OTEL_EXPORTER_OTLP_HEADERS]", call => Otlp(call, "v1/traces", Spans(call.Message))) with { DefaultBranchOnly = false },
        Series("datadog", "Datadog", "DD_API_KEY [DD_SITE]", Datadog),
        Series("influxdb", "InfluxDB 2 and later", "INFLUX_HOST INFLUX_TOKEN INFLUX_ORG INFLUX_BUCKET", Influx),
        Series("new-relic", "New Relic", "NEW_RELIC_LICENSE_KEY [NEW_RELIC_METRIC_URL]", NewRelic),
        Series("grafana", "Grafana annotations", "GRAFANA_URL GRAFANA_TOKEN", Grafana) with { When = AttentionLevel.Review },
        Series("elasticsearch", "Elasticsearch and OpenSearch", "ELASTIC_URL ELASTIC_API_KEY [ELASTIC_INDEX]", Elastic),
        Series("splunk", "Splunk HTTP Event Collector", "SPLUNK_URL SPLUNK_TOKEN", Splunk),
        Series("loki", "Grafana Loki", "LOKI_URL [LOKI_USER] [LOKI_TOKEN]", Loki),
    ];

    private static Sink Series(string name, string service, string needs, Func<SinkCall, Task> send) => new(name, service, needs, AttentionLevel.Quiet, Sink.Do(send)) { DefaultBranchOnly = true };

    private static Task Pushgateway(SinkCall call)
    {
        var headers = call.Variables["PUSHGATEWAY_USER"] is { } user ? new[] { Api.Header("Authorization", Api.BasicValue(user, call.Need("PUSHGATEWAY_PASSWORD"))) } : [];

        // A slash in a value has to be given in base64, by the Pushgateway's own rule.
        static string Group(string name, string value) => $"{name}@base64/{Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
        return call.Api(call.Need("PUSHGATEWAY_URL"), headers).SendBytes(HttpMethod.Put, $"metrics/job/diffra/{Group("repository", call.Message.Repository)}/{Group("workflow", call.Message.Workflow)}", Text(ExchangeReports.OpenMetrics(call.Message.Result).Replace("# EOF\n", string.Empty, StringComparison.Ordinal), "text/plain"));
    }

    private static async Task Otlp(SinkCall call, string path, string body)
    {
        var headers = (call.Variables["OTEL_EXPORTER_OTLP_HEADERS"] ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2)).Where(pair => pair.Length == 2).Select(pair => Api.Header(pair[0].Trim(), Uri.UnescapeDataString(pair[1].Trim())));
        await call.Api(call.Need("OTEL_EXPORTER_OTLP_ENDPOINT"), [.. headers]).Send(HttpMethod.Post, path, Text(body, "application/json")).ConfigureAwait(false);
    }

    /// <summary>The run as a trace: one span for the run, and one under it for each finished job.</summary>
    internal static string Spans(SinkMessage message)
    {
        var run = message.Jobs ?? throw new ApiException("The run's jobs are not known: give --run-file, or run where they can be read.");
        var jobs = run.Jobs.Where(job => job.StartedAt is not null && job.CompletedAt >= job.StartedAt).ToList();
        if (jobs.Count == 0)
        {
            throw new ApiException("No job of the run has finished.");
        }

        static string Id(string text, int bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..(bytes * 2)];
        static string Nano(DateTimeOffset time) => ((time - DateTimeOffset.UnixEpoch).Ticks * 100).ToString(CultureInfo.InvariantCulture);
        static object Attribute(string key, string value) => new { key, value = new { stringValue = value } };
        var name = $"{message.Repository}/{run.Provider}/{run.Run}/{run.Attempt}";
        var (trace, root) = (Id(name, 16), Id(name + "/run", 8));
        object Span(string id, string? parent, string title, DateTimeOffset start, DateTimeOffset end, bool failed, params object[] attributes) => new
        {
            traceId = trace, spanId = id, parentSpanId = parent, name = title, kind = 1, startTimeUnixNano = Nano(start), endTimeUnixNano = Nano(end), attributes, status = new { code = failed ? 2 : 1 },
        };
        var spans = new List<object>
        {
            Span(root, null, message.Workflow, run.CreatedAt is { } created && created < jobs.Min(job => job.StartedAt) ? created : jobs.Min(job => job.StartedAt)!.Value, jobs.Max(job => job.CompletedAt)!.Value, jobs.Any(job => job.Conclusion == "failure"), Attribute("cicd.pipeline.name", message.Workflow), Attribute("cicd.pipeline.run.id", run.Run ?? string.Empty)),
        };
        spans.AddRange(jobs.Select(job => Span(Id($"{name}/{job.Name}", 8), root, job.Name, job.StartedAt!.Value, job.CompletedAt!.Value, job.Conclusion == "failure", Attribute("cicd.pipeline.task.name", job.Name), Attribute("cicd.pipeline.task.run.result", job.Conclusion ?? "unknown"))));
        return JsonSerializer.Serialize(new { resourceSpans = new[] { new { resource = new { attributes = new[] { Attribute("service.name", message.Repository), Attribute("vcs.ref.head.revision", message.Result.Commit) } }, scopeSpans = new[] { new { scope = new { name = "diffra" }, spans } } } } }, Api.Json);
    }

    private static Task Datadog(SinkCall call) => call.Api($"https://api.{call.Variables["DD_SITE"] ?? "datadoghq.com"}", Api.Header("DD-API-KEY", call.Need("DD_API_KEY"))).Post("api/v2/series", new
    {
        // Datadog drops a point more than an hour old, so the time is now and not the commit's.
        series = MetricPoint.Of(call.Message.Result).Select(point => new { metric = point.Name.Replace("diffra_", "diffra.", StringComparison.Ordinal), type = 3, points = new[] { new { timestamp = call.Now.ToUnixTimeSeconds(), value = point.Number } }, tags = Labels(call, point).Select(label => $"{label.Key}:{label.Value}") }),
    });

    private static Task Influx(SinkCall call)
    {
        static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(" ", "\\ ", StringComparison.Ordinal).Replace(",", "\\,", StringComparison.Ordinal).Replace("=", "\\=", StringComparison.Ordinal);
        var lines = MetricPoint.Of(call.Message.Result).Select(point => $"{point.Name},{string.Join(',', Labels(call, point).Select(label => $"{Escape(label.Key)}={Escape(label.Value)}"))} value={point.Value} {call.Message.Result.Time.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}");
        return call.Api(call.Need("INFLUX_HOST"), Api.Header("Authorization", "Token " + call.Need("INFLUX_TOKEN"))).SendBytes(HttpMethod.Post, $"api/v2/write?org={Uri.EscapeDataString(call.Need("INFLUX_ORG"))}&bucket={Uri.EscapeDataString(call.Need("INFLUX_BUCKET"))}&precision=s", Text(string.Join('\n', lines), "text/plain"));
    }

    private static Task NewRelic(SinkCall call) => call.Api(call.Variables["NEW_RELIC_METRIC_URL"] ?? "https://metric-api.newrelic.com", Api.Header("Api-Key", call.Need("NEW_RELIC_LICENSE_KEY"))).Post("metric/v1", new[]
    {
        new { metrics = MetricPoint.Of(call.Message.Result).Select(point => new { name = point.Name.Replace("diffra_", "diffra.", StringComparison.Ordinal), type = "gauge", value = point.Number, timestamp = call.Now.ToUnixTimeMilliseconds(), attributes = Labels(call, point).ToDictionary(label => label.Key, label => label.Value) }) },
    });

    private static Task Grafana(SinkCall call) => call.Api(call.Need("GRAFANA_URL"), Api.Bearer(call.Need("GRAFANA_TOKEN"))).Post("api/annotations", new
    {
        time = call.Message.Result.Time.ToUnixTimeMilliseconds(),
        tags = new[] { "diffra", call.Message.Repository, call.Message.Workflow },

        // Grafana shows an annotation as HTML.
        text = System.Net.WebUtility.HtmlEncode(call.Message.Text),
    });

    private static Task Elastic(SinkCall call) => call.Api(call.Need("ELASTIC_URL"), Api.Header("Authorization", "ApiKey " + call.Need("ELASTIC_API_KEY"))).Put(
        $"{Uri.EscapeDataString(call.Variables["ELASTIC_INDEX"] ?? "diffra")}/_doc/{Uri.EscapeDataString($"{call.Message.Key}/{call.Message.Result.Commit}")}",
        Document(call));

    private static Task Splunk(SinkCall call) => call.Api(call.Need("SPLUNK_URL"), Api.Header("Authorization", "Splunk " + call.Need("SPLUNK_TOKEN"))).Post("services/collector/event", new { time = call.Message.Result.Time.ToUnixTimeSeconds(), source = "diffra", sourcetype = "_json", @event = Document(call) });

    private static Task Loki(SinkCall call)
    {
        var headers = call.Variables["LOKI_TOKEN"] is not { } token ? [] : new[] { call.Variables["LOKI_USER"] is { } user ? Api.Header("Authorization", Api.BasicValue(user, token)) : Api.Bearer(token) };
        return call.Api(call.Need("LOKI_URL"), headers).Post("loki/api/v1/push", new
        {
            streams = new[] { new { stream = new { job = "diffra", repository = call.Message.Repository, workflow = call.Message.Workflow }, values = new[] { new[] { (call.Now.ToUnixTimeMilliseconds() * 1_000_000).ToString(CultureInfo.InvariantCulture), JsonSerializer.Serialize(Document(call), Api.Json) } } } },
        });
    }

    // A flat document: a log store charges by the byte, and the whole result is in the artifact.
    private static Dictionary<string, object?> Document(SinkCall call) => new()
    {
        ["@timestamp"] = call.Message.Result.Time,
        ["repository"] = call.Message.Repository,
        ["workflow"] = call.Message.Workflow,
        ["branch"] = call.Message.Result.Branch,
        ["commit"] = call.Message.Result.Commit,
        ["attention"] = Attention.Label(call.Message.Result.Attention),
        ["findings"] = call.Message.Result.Findings.Take(100).Select(finding => new { finding.Id, finding.Status, finding.Dataset, finding.Subject, finding.Summary }),
        ["metrics"] = MetricPoint.Of(call.Message.Result).Select(point => new { point.Name, labels = point.Labels.ToDictionary(label => label.Key, label => label.Value), value = point.Number }),
    };

    private static IEnumerable<KeyValuePair<string, string>> Labels(SinkCall call, MetricPoint point) => [new("repository", call.Message.Repository), new("workflow", call.Message.Workflow), .. point.Labels];

    private static Func<HttpContent> Text(string text, string type) => () => new StringContent(text, new UTF8Encoding(false), type);
}
