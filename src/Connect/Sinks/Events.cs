using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Diffra.Connect.Hosts;
using Diffra.Engine;
using Diffra.Protocol;
using Diffra.Reports;

namespace Diffra.Connect.Sinks;

/// <summary>Programs that take the result itself, and not a message about it.</summary>
internal static class Events
{
    public static IReadOnlyList<Sink> All { get; } =
    [
        new("webhook", "Any HTTPS address, with the result", "DIFFRA_WEBHOOK_URL [DIFFRA_WEBHOOK_SECRET]", AttentionLevel.Quiet, Sink.Do(Webhook)),
        new("cloudevents", "Any CloudEvents receiver", "CLOUDEVENTS_URL [CLOUDEVENTS_TOKEN]", AttentionLevel.Quiet, Sink.Do(CloudEvents)),
        new("eventbridge", "Amazon EventBridge", "AWS_REGION AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY [AWS_SESSION_TOKEN] [EVENTBRIDGE_BUS]", AttentionLevel.Quiet, Sink.Do(EventBridge)),
        new("sns", "Amazon SNS", "AWS_REGION AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY SNS_TOPIC_ARN [AWS_SESSION_TOKEN]", AttentionLevel.Review, Sink.Do(Sns)),
        new("pubsub", "Google Cloud Pub/Sub", "GOOGLE_ACCESS_TOKEN PUBSUB_TOPIC", AttentionLevel.Quiet, Sink.Do(PubSub)),
        new("repository-dispatch", "Another workflow on GitHub", "DISPATCH_TOKEN DISPATCH_REPOSITORY", AttentionLevel.Review, Sink.Do(Dispatch)),
        new("code-scanning", "GitHub code scanning", "GITHUB_TOKEN", AttentionLevel.Quiet, Sink.Do(CodeScanning)),
        new("gist-badge", "A shields.io badge in a gist", "GIST_TOKEN GIST_ID", AttentionLevel.Quiet, Sink.Do(Gist)) { DefaultBranchOnly = true },
    ];

    private static Task Webhook(SinkCall call)
    {
        var body = Encoding.UTF8.GetBytes(ResultJson.Write(call.Message.Result));
        var headers = new List<KeyValuePair<string, string>>();
        if (call.Variables["DIFFRA_WEBHOOK_SECRET"] is { } secret)
        {
            // The Standard Webhooks form: an id, a time that limits replay, and a signature over both and the body.
            var (id, time) = ("msg_" + Convert.ToHexStringLower(SHA256.HashData(body))[..32], call.Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            var key = secret.StartsWith("whsec_", StringComparison.Ordinal) ? Convert.FromBase64String(secret[6..]) : Encoding.UTF8.GetBytes(secret);
            var signature = Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{id}.{time}.").Concat(body).ToArray()));
            headers.AddRange([Api.Header("webhook-id", id), Api.Header("webhook-timestamp", time), Api.Header("webhook-signature", "v1," + signature)]);
        }

        // The address may itself be a secret, so an error never shows its path.
        return Hidden(call.Api(call.Need("DIFFRA_WEBHOOK_URL"), [.. headers]).SendBytes(HttpMethod.Post, string.Empty, Bytes(body, "application/json")), "the webhook");
    }

    private static Task CloudEvents(SinkCall call) => Hidden(
        call.Api(call.Need("CLOUDEVENTS_URL"), call.Variables["CLOUDEVENTS_TOKEN"] is { } token ? [Api.Bearer(token)] : []).SendBytes(HttpMethod.Post, string.Empty, Bytes(Encoding.UTF8.GetBytes(ExchangeReports.CloudEvent(call.Message.Result)), "application/cloudevents+json")),
        "the receiver");

    private static async Task Hidden(Task<byte[]> sending, string what)
    {
        try
        {
            await sending.ConfigureAwait(false);
        }
        catch (ApiException exception) when (exception.Status is { } status)
        {
            throw new ApiException($"{what} answered {(int)status}.", status);
        }
    }

    private static async Task EventBridge(SinkCall call)
    {
        var entry = new Dictionary<string, object?>
        {
            ["Source"] = "diffra",
            ["DetailType"] = DiffraCloudEvent.ResultEventType,
            ["EventBusName"] = call.Variables["EVENTBRIDGE_BUS"],

            // An event may be 256 KiB, so it says what was found and where the rest is.
            ["Detail"] = System.Text.Json.JsonSerializer.Serialize(Brief(call), Api.Json),
        };
        var answer = await Aws.Send(call, "events", $"https://events.{call.Need("AWS_REGION")}.amazonaws.com/", System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["Entries"] = new[] { entry } }, Api.Json), "application/x-amz-json-1.1", ("x-amz-target", "AWSEvents.PutEvents")).ConfigureAwait(false);
        if (GitHubActions.Member(answer, "FailedEntryCount") is { ValueKind: System.Text.Json.JsonValueKind.Number } failed && failed.GetInt32() > 0)
        {
            throw new ApiException("EventBridge did not take the event: " + GitHubActions.Text(answer.GetProperty("Entries")[0], "ErrorMessage"));
        }
    }

    private static Task Sns(SinkCall call)
    {
        var form = new Dictionary<string, string> { ["Action"] = "Publish", ["Version"] = "2010-03-31", ["TopicArn"] = call.Need("SNS_TOPIC_ARN"), ["Subject"] = Ascii(call.Message.Title), ["Message"] = call.Message.Text };
        var body = Encoding.UTF8.GetBytes(string.Join('&', form.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}")));
        return Aws.Send(call, "sns", $"https://sns.{call.Need("AWS_REGION")}.amazonaws.com/", body, "application/x-www-form-urlencoded");
    }

    private static Task PubSub(SinkCall call) => call.Api("https://pubsub.googleapis.com/v1", Api.Bearer(call.Need("GOOGLE_ACCESS_TOKEN"))).Post($"{call.Need("PUBSUB_TOPIC")}:publish", new
    {
        messages = new[] { new { data = Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Brief(call), Api.Json)), attributes = new { type = DiffraCloudEvent.ResultEventType, attention = Attention.Label(call.Message.Result.Attention) } } },
    });

    private static Task Dispatch(SinkCall call) => call.Api("https://api.github.com", Api.Bearer(call.Need("DISPATCH_TOKEN"))).Post($"repos/{call.Need("DISPATCH_REPOSITORY")}/dispatches", new { event_type = "diffra", client_payload = Brief(call) });

    private static async Task CodeScanning(SinkCall call)
    {
        using var packed = new MemoryStream();
        await using (var gzip = new GZipStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            await gzip.WriteAsync(Encoding.UTF8.GetBytes(ExchangeReports.Sarif(call.Message.Result))).ConfigureAwait(false);
        }

        var reference = call.Message.Context.PullRequest is { } number ? string.Create(CultureInfo.InvariantCulture, $"refs/pull/{number}/merge") : "refs/heads/" + (call.Message.Context.Branch ?? throw new ApiException("The branch is not known."));
        await GitHubApi.For(call.Variables, call.Client).Post($"repos/{call.Message.Repository}/code-scanning/sarifs", new { commit_sha = call.Message.Result.Commit, @ref = reference, sarif = Convert.ToBase64String(packed.ToArray()), tool_name = "Diffra" }).ConfigureAwait(false);
    }

    private static Task Gist(SinkCall call) => call.Api("https://api.github.com", Api.Bearer(call.Need("GIST_TOKEN"))).Patch("gists/" + call.Need("GIST_ID"), new
    {
        files = new Dictionary<string, object> { [call.Message.Repository.Replace('/', '-') + ".json"] = new { content = ExchangeReports.Shields(call.Message.Result) } },
    });

    private static object Brief(SinkCall call) => new
    {
        repository = call.Message.Repository,
        workflow = call.Message.Workflow,
        commit = call.Message.Result.Commit,
        branch = call.Message.Context.Branch,
        pullRequest = call.Message.Context.PullRequest,
        attention = Attention.Label(call.Message.Result.Attention),
        findings = call.Message.Result.Findings.Count,
        lines = call.Message.Lines,
        link = call.Message.Link,
    };

    // SNS takes a subject of at most 100 characters of ASCII.
    private static string Ascii(string text)
    {
        var plain = new string([.. text.Select(character => character is >= ' ' and <= '~' ? character : '?')]);
        return plain.Length <= 100 ? plain : plain[..100];
    }

    internal static Func<HttpContent> Bytes(byte[] body, string type) => () =>
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(type);
        return content;
    };
}
