using System.Globalization;
using Diffra.Protocol;

namespace Diffra.Connect.Sinks;

/// <summary>Services that wake somebody. They get only what needs action, and only from the default branch.</summary>
internal static class Alerts
{
    public static IReadOnlyList<Sink> All { get; } =
    [
        new("pagerduty", "PagerDuty", "PAGERDUTY_ROUTING_KEY", AttentionLevel.Act, Sink.Do(PagerDuty)) { DefaultBranchOnly = true },
        new("opsgenie", "Opsgenie", "OPSGENIE_API_KEY [OPSGENIE_URL]", AttentionLevel.Act, Sink.Do(Opsgenie)) { DefaultBranchOnly = true },
        new("incident-io", "incident.io", "INCIDENT_IO_SOURCE INCIDENT_IO_TOKEN", AttentionLevel.Act, Sink.Do(IncidentIo)) { DefaultBranchOnly = true },
        new("alertmanager", "Prometheus Alertmanager", "ALERTMANAGER_URL [ALERTMANAGER_TOKEN]", AttentionLevel.Act, Sink.Do(Alertmanager)) { DefaultBranchOnly = true },
    ];

    private static Task PagerDuty(SinkCall call) => call.Api("https://events.pagerduty.com").Post("v2/enqueue", new
    {
        routing_key = call.Need("PAGERDUTY_ROUTING_KEY"),
        event_action = "trigger",
        dedup_key = call.Message.Key,
        payload = new
        {
            summary = $"{call.Message.Title} in {call.Message.Where}",
            source = call.Message.Repository,
            severity = "warning",
            component = call.Message.Workflow,
            timestamp = call.Message.Result.Time,
            custom_details = new { findings = call.Message.Lines, commit = call.Message.Result.Commit },
        },
        links = call.Message.Link is { } link ? new[] { new { href = link, text = "Full report" } } : null,
    });

    private static Task Opsgenie(SinkCall call) => call.Api(call.Variables["OPSGENIE_URL"] ?? "https://api.opsgenie.com", Api.Header("Authorization", "GenieKey " + call.Need("OPSGENIE_API_KEY"))).Post("v2/alerts", new
    {
        message = Short($"{call.Message.Title} in {call.Message.Repository}", 130),
        alias = call.Message.Key,
        description = call.Message.Text,
        tags = Sink.Tags,
        priority = "P3",
        details = new { commit = call.Message.Result.Commit },
    });

    private static Task IncidentIo(SinkCall call) => call.Api("https://api.incident.io", Api.Bearer(call.Need("INCIDENT_IO_TOKEN"))).Post($"v2/alert_events/http/{Uri.EscapeDataString(call.Need("INCIDENT_IO_SOURCE"))}", new
    {
        title = $"{call.Message.Title} in {call.Message.Repository}",
        description = call.Message.Text,
        deduplication_key = call.Message.Key,
        status = "firing",
        source_url = call.Message.Link,
        metadata = new { commit = call.Message.Result.Commit },
    });

    private static Task Alertmanager(SinkCall call) => call.Api(call.Need("ALERTMANAGER_URL"), call.Variables["ALERTMANAGER_TOKEN"] is { } token ? [Api.Bearer(token)] : []).Post("api/v2/alerts", new[]
    {
        new
        {
            labels = new { alertname = "DiffraNeedsAction", repository = call.Message.Repository, workflow = call.Message.Workflow, severity = "warning" },
            annotations = new { summary = call.Message.Title, description = call.Message.Text },
            startsAt = call.Now.ToString("O", CultureInfo.InvariantCulture),
            generatorURL = call.Message.Link,
        },
    });

    private static string Short(string text, int maximum) => text.Length <= maximum ? text : text[..(maximum - 1)] + "…";
}
