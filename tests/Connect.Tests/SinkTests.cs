using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Diffra.Connect.Sinks;
using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>Every sink: what it asks of its service, and when it asks nothing.</summary>
public static class SinkTests
{
    // Each row: the sink, the variables beyond the common ones, the requests expected, and what the last body holds.
    private static readonly (string Sink, string Variables, string Requests, string Body)[] Rows =
    [
        ("slack", "SLACK_WEBHOOK_URL=https://hooks.example.com/secret", "POST /secret", "\"type\":\"mrkdwn\""),
        ("teams", "TEAMS_WEBHOOK_URL=https://hooks.example.com/secret?sig=a%2Fb", "POST /secret?sig=a%2Fb", "\"type\":\"AdaptiveCard\""),
        ("discord", "DISCORD_WEBHOOK_URL=https://hooks.example.com/secret", "POST /secret", "\"allowed_mentions\":{\"parse\":[]}"),
        ("google-chat", "GOOGLE_CHAT_WEBHOOK_URL=https://hooks.example.com/secret?key=k&token=t", "POST /secret?key=k&token=t", "Needs action: 1 finding"),
        ("mattermost", "MATTERMOST_WEBHOOK_URL=https://hooks.example.com/secret", "POST /secret", "Needs action"),
        ("rocket-chat", "ROCKET_CHAT_WEBHOOK_URL=https://hooks.example.com/secret", "POST /secret", "Needs action"),
        ("zulip", "ZULIP_URL=https://z.example.com ZULIP_EMAIL=e ZULIP_API_KEY=secret ZULIP_STREAM=dev", "POST /api/v1/messages", "topic=o%2Fr"),
        ("telegram", "TELEGRAM_BOT_TOKEN=1:secret TELEGRAM_CHAT_ID=5", "POST /bot1:secret/sendMessage", "\"chat_id\":\"5\""),
        ("matrix", "MATRIX_URL=https://m.example.com MATRIX_TOKEN=secret MATRIX_ROOM=!a:b", "PUT /_matrix/client/v3/rooms/%21a%3Ab/send/m.room.message/*", "\"msgtype\":\"m.notice\""),
        ("webex", "WEBEX_TOKEN=secret WEBEX_ROOM=r", "POST /v1/messages", "\"roomId\":\"r\""),
        ("ntfy", "NTFY_TOPIC=t", "POST /", "\"topic\":\"t\""),
        ("pagerduty", "PAGERDUTY_ROUTING_KEY=secret", "POST /v2/enqueue", "\"dedup_key\":\"diffra/o/r/ci.yml\""),
        ("opsgenie", "OPSGENIE_API_KEY=secret", "POST /v2/alerts", "\"alias\":\"diffra/o/r/ci.yml\""),
        ("incident-io", "INCIDENT_IO_SOURCE=s INCIDENT_IO_TOKEN=secret", "POST /v2/alert_events/http/s", "\"status\":\"firing\""),
        ("alertmanager", "ALERTMANAGER_URL=https://a.example.com", "POST /api/v2/alerts", "\"alertname\":\"DiffraNeedsAction\""),
        ("github-issues", "", "GET /repos/o/r/issues?state=open&labels=diffra&per_page=100&page=1|POST /repos/o/r/issues", "\"title\":\"Diffra: o/r ci.yml needs action\""),
        ("gitlab-issues", "GITLAB_TOKEN=secret", "GET /api/v4/projects/o%2Fr/issues?state=opened&labels=diffra&per_page=100&page=1|POST /api/v4/projects/o%2Fr/issues", "\"labels\":\"diffra\""),
        ("jira", "JIRA_URL=https://j.example.com JIRA_EMAIL=e JIRA_TOKEN=secret JIRA_PROJECT=P", "POST /rest/api/3/search/jql|POST /rest/api/2/issue", "\"project\":{\"key\":\"P\"}"),
        ("linear", "LINEAR_API_KEY=secret LINEAR_TEAM_ID=t", "POST /graphql|POST /graphql", "issueCreate"),
        ("asana", "ASANA_TOKEN=secret ASANA_PROJECT=9", "GET /api/1.0/tasks?project=9&completed_since=now&limit=100&opt_fields=name,permalink_url|POST /api/1.0/tasks?opt_fields=permalink_url", "\"projects\":[\"9\"]"),
        ("youtrack", "YOUTRACK_URL=https://y.example.com YOUTRACK_TOKEN=secret YOUTRACK_PROJECT=P", "GET /api/admin/projects/P?fields=id,shortName|GET *|POST /api/issues?fields=idReadable", "\"project\":{\"id\":\"0-1\"}"),
        ("pushgateway", "PUSHGATEWAY_URL=https://p.example.com", "PUT /metrics/job/diffra/repository@base64/by9y/workflow@base64/Y2kueW1s", "diffra_findings{status=\"fail\"} 1"),
        ("otlp", "OTEL_EXPORTER_OTLP_ENDPOINT=https://c.example.com OTEL_EXPORTER_OTLP_HEADERS=x-key=se%20cret", "POST /v1/metrics", "\"diffra.attention\""),
        ("datadog", "DD_API_KEY=secret DD_SITE=datadoghq.eu", "POST /api/v2/series", "\"metric\":\"diffra.attention\""),
        ("influxdb", "INFLUX_HOST=https://i.example.com INFLUX_TOKEN=secret INFLUX_ORG=o INFLUX_BUCKET=b", "POST /api/v2/write?org=o&bucket=b&precision=s", "diffra_attention,repository=o/r,workflow=ci.yml value=2 "),
        ("new-relic", "NEW_RELIC_LICENSE_KEY=secret", "POST /metric/v1", "\"type\":\"gauge\""),
        ("grafana", "GRAFANA_URL=https://g.example.com GRAFANA_TOKEN=secret", "POST /api/annotations", "\"tags\":[\"diffra\",\"o/r\",\"ci.yml\"]"),
        ("elasticsearch", "ELASTIC_URL=https://e.example.com ELASTIC_API_KEY=secret", "PUT /diffra/_doc/diffra%2Fo%2Fr%2Fci.yml%2F*", "\"@timestamp\""),
        ("splunk", "SPLUNK_URL=https://s.example.com SPLUNK_TOKEN=secret", "POST /services/collector/event", "\"event\":{"),
        ("loki", "LOKI_URL=https://l.example.com LOKI_USER=1 LOKI_TOKEN=secret", "POST /loki/api/v1/push", "\"job\":\"diffra\""),
        ("webhook", "DIFFRA_WEBHOOK_URL=https://w.example.com/secret", "POST /secret", "result-v1.schema.json"),
        ("cloudevents", "CLOUDEVENTS_URL=https://w.example.com/", "POST /", "\"type\":\"dev.diffra.result.v1\""),
        ("eventbridge", "", "POST /", "\"DetailType\":\"dev.diffra.result.v1\""),
        ("sns", "SNS_TOPIC_ARN=arn:aws:sns:eu-west-1:1:t", "POST /", "TopicArn=arn%3Aaws"),
        ("pubsub", "GOOGLE_ACCESS_TOKEN=secret PUBSUB_TOPIC=projects/p/topics/t", "POST /v1/projects/p/topics/t:publish", "\"messages\""),
        ("repository-dispatch", "DISPATCH_TOKEN=secret DISPATCH_REPOSITORY=o/other", "POST /repos/o/other/dispatches", "\"event_type\":\"diffra\""),
        ("code-scanning", "", "POST /repos/o/r/code-scanning/sarifs", "\"ref\":\"refs/heads/main\""),
        ("gist-badge", "GIST_TOKEN=secret GIST_ID=g", "PATCH /gists/g", "\"o-r.json\""),
        ("s3", "S3_BUCKET=b", "PUT /o/r/COMMIT/ci.yml/result.json", "result-v1.schema.json"),
        ("gcs", "GCS_BUCKET=b GOOGLE_ACCESS_TOKEN=secret", "POST /upload/storage/v1/b/b/o?uploadType=media&name=o%2Fr%2FCOMMIT%2Fci.yml%2Fresult.json", "result-v1.schema.json"),
        ("azure-blob", "AZURE_BLOB_CONTAINER_URL=https://a.example.com/c AZURE_ACCESS_TOKEN=secret", "PUT /c/o/r/COMMIT/ci.yml/result.json", "result-v1.schema.json"),
        ("diffra-server", "DIFFRA_SERVER_URL=https://d.example.com ACTIONS_ID_TOKEN_REQUEST_URL=https://t.example.com/token?v=2 ACTIONS_ID_TOKEN_REQUEST_TOKEN=secret", "GET /token?v=2&audience=https%3A%2F%2Fd.example.com|POST /api/v1/ingest/results", "result-v1.schema.json"),
    ];

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("sinks")
            .Test("each asks its service for the right thing and shows no secret", Each)
            .Test("each is on the page with its variables", Documented)
            .Test("none is sent twice, too soon or for a pull request by mistake", When)
            .Test("one that fails does not fail the job or stop the next", Fails)
            .Test("trouble with an open issue becomes a comment on it", OpenIssues)
            .Test("text from a change cannot format or mention", Escapes)
            .Test("the webhook's signature can be checked", Signature)
            .Test("requests to Amazon are signed as its documentation shows", AwsSignature)
            .Test("the code scanning upload can be unpacked", Sarif)
            .Test("a Diffra server gets the record, then the result, with the run's own token", Server)
            .Test("a run becomes a trace", Traces)
            .Test("email", Email);
    }

    private static void Each()
    {
        Check.Equal(string.Join(' ', Sink.All.Select(sink => sink.Name).Order()), string.Join(' ', Rows.Select(row => row.Sink).Append("email").Append("otlp-traces").Order()), "every sink has a row or its own test");
        foreach (var (sink, variables, requests, body) in Rows)
        {
            using var bench = OnMain(variables);
            var ran = bench.Run("send", "result", "--to", sink, "--strict");
            Check.Equal(0, ran.Code, $"{sink}: {ran.Error}");
            Check.Contains($"{sink}: sent", ran.Output);
            var asked = bench.Service.Requests.Select(request => request.ToString().Replace(new string('0', 39) + "2", "COMMIT", StringComparison.Ordinal)).ToList();
            var expected = requests.Split('|');
            Check.Equal(expected.Length, asked.Count, $"{sink}: {string.Join(' ', asked)}");
            foreach (var (want, got) in expected.Zip(asked))
            {
                Check.True(want.EndsWith('*') ? got.StartsWith(want[..^1], StringComparison.Ordinal) : want == got, $"{sink}: {got}");
            }

            Check.Contains(body, bench.Service.Requests[^1].Body);
            Check.Absent("secret", ran.Output + ran.Error);
            if (!variables.Contains("/secret", StringComparison.Ordinal) && !variables.Contains("1:secret", StringComparison.Ordinal) && sink != "pagerduty")
            {
                Check.Absent("secret", bench.Service.Requests[^1].Body);
            }
        }
    }

    private static void Documented()
    {
        var page = File.ReadAllText(Path.Combine(TemporaryFolder.Repository(), "docs/sinks.md"));
        foreach (var sink in Sink.All)
        {
            Check.Contains($"| `{sink.Name}` |", page);
            foreach (var name in sink.Needs.Split(' '))
            {
                Check.Contains($"`{name.Trim('[', ']')}`", page);
            }
        }
    }

    private static void When()
    {
        using var bench = OnMain("SLACK_WEBHOOK_URL=https://hooks.example.com/x PAGERDUTY_ROUTING_KEY=k");
        bench.Result("warn");
        Check.Contains("slack: sent", bench.Run("send", "result", "--to", "slack").Output);
        Check.Contains("pagerduty: not sent, because the result is worth reviewing.", bench.Run("send", "result", "--to", "pagerduty").Output);
        bench.Result(null);
        Check.Contains("slack: not sent, because the result is quiet.", bench.Run("send", "result", "--to", "slack").Output);
        Check.Contains("slack: sent", bench.Run("send", "result", "--to", "slack", "--when", "always").Output);

        bench.Result();
        bench.Variables["DIFFRA_PULL_REQUEST"] = "5";
        Check.Contains("pagerduty: not sent, because this is not a commit on the default branch.", bench.Run("send", "result", "--to", "pagerduty").Output);
        Check.Contains("pagerduty: sent", bench.Run("send", "result", "--to", "pagerduty", "--any-branch").Output);
        Check.Equal(2, bench.Run("send", "result", "--to", "nowhere").Code);
        Check.Equal(2, bench.Run("send", "result").Code);
    }

    private static void Fails()
    {
        using var bench = OnMain("DISCORD_WEBHOOK_URL=https://hooks.example.com/good TEAMS_WEBHOOK_URL=https://other.example.com/secret");
        bench.Service.On("POST /secret", (400, """{"message":"bad"}"""));
        var ran = bench.Run("send", "result", "--to", "slack", "--to", "teams", "--to", "discord");
        Check.Equal(0, ran.Code);
        Check.Contains("slack: not sent. SLACK_WEBHOOK_URL is not set.", ran.Error);
        Check.Contains("teams: not sent. POST other.example.com: 400", ran.Error);
        Check.Absent("secret", ran.Error);
        Check.Contains("discord: sent", ran.Output);
        Check.Equal(1, bench.Run("send", "result", "--to", "teams", "--strict").Code);
    }

    private static void OpenIssues()
    {
        const string title = "Diffra: o/r ci.yml needs action";
        foreach (var (sink, variables, request, answer, comment) in new[]
        {
            ("github-issues", "", "GET /repos/o/r/issues", $$"""[{"number":3,"title":"{{title}}"}]""", "POST /repos/o/r/issues/3/comments"),
            ("gitlab-issues", "GITLAB_TOKEN=t", "GET /api/v4/projects/o%2Fr/issues", $$"""[{"iid":3,"title":"{{title}}"}]""", "POST /api/v4/projects/o%2Fr/issues/3/notes"),
            ("jira", "JIRA_URL=https://j.example.com JIRA_EMAIL=e JIRA_TOKEN=t JIRA_PROJECT=P", "POST /rest/api/3/search/jql", $$$"""{"issues":[{"key":"P-3","fields":{"summary":"{{{title}}}"}}]}""", "POST /rest/api/2/issue/P-3/comment"),
            ("asana", "ASANA_TOKEN=t ASANA_PROJECT=9", "GET /api/1.0/tasks", $$"""{"data":[{"gid":"3","name":"{{title}}"}]}""", "POST /api/1.0/tasks/3/stories"),
            ("youtrack", "YOUTRACK_URL=https://y.example.com YOUTRACK_TOKEN=t YOUTRACK_PROJECT=P", "GET /api/issues", $$"""[{"idReadable":"P-3","summary":"{{title}}"}]""", "POST /api/issues/P-3/comments"),
            ("linear", "LINEAR_API_KEY=t LINEAR_TEAM_ID=t", "POST /graphql", """{"data":{"issues":{"nodes":[{"id":"3","url":"https://linear.app/3"}]}}}""", "POST /graphql"),
        })
        {
            using var bench = OnMain(variables, (request, answer));
            var ran = bench.Run("send", "result", "--to", sink, "--strict");
            Check.Equal(0, ran.Code, ran.Error);
            Check.Equal(comment, bench.Service.Requests[^1].ToString());
        }
    }

    private static void Escapes()
    {
        Check.Equal("&lt;!channel&gt; a&amp;b", Chat.Angles("<!channel> a&b"));
        Check.Equal("- \\[x\\](http) \\*\\* @\u2060here\nhttps://example.com/a_b", Chat.Marks("- [x](http) ** @here\nhttps://example.com/a_b"));
        using var bench = OnMain("INFLUX_HOST=https://i.example.com INFLUX_TOKEN=t INFLUX_ORG=o INFLUX_BUCKET=b DIFFRA_WORKFLOW=x");
        bench.Variables["GITHUB_WORKFLOW_REF"] = "o/r/.github/workflows/a b,c=d.yml@refs/heads/main";
        bench.Run("send", "result", "--to", "influxdb");
        Check.Contains("workflow=a\\ b\\,c\\=d.yml", bench.Service.Requests[^1].Body);
    }

    private static void Signature()
    {
        using var bench = OnMain("DIFFRA_WEBHOOK_URL=https://w.example.com/x DIFFRA_WEBHOOK_SECRET=key");
        bench.Run("send", "result", "--to", "webhook");
        var asked = bench.Service.Requests[^1];
        var signed = $"{asked.Headers["webhook-id"]}.{asked.Headers["webhook-timestamp"]}.{asked.Body}";
        Check.Equal("v1," + Convert.ToBase64String(HMACSHA256.HashData("key"u8, Encoding.UTF8.GetBytes(signed))), asked.Headers["webhook-signature"]);
    }

    // The "GET Object" example of "Signature Calculations for the Authorization Header" in the S3 API reference.
    private static void AwsSignature()
    {
        var headers = Aws.Sign("GET", new Uri("https://examplebucket.s3.amazonaws.com/test.txt"), [("range", "bytes=0-9"), ("x-amz-content-sha256", Convert.ToHexStringLower(SHA256.HashData([])))], [], "AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", "us-east-1", "s3", new DateTimeOffset(2013, 5, 24, 0, 0, 0, TimeSpan.Zero));
        Check.Equal("AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request, SignedHeaders=host;range;x-amz-content-sha256;x-amz-date, Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", headers[^1].Value);
    }

    private static void Sarif()
    {
        using var bench = OnMain(string.Empty);
        bench.Run("send", "result", "--to", "code-scanning");
        using var gzip = new GZipStream(new MemoryStream(Convert.FromBase64String(bench.Service.Requests[^1].Json.GetProperty("sarif").GetString()!)), CompressionMode.Decompress);
        Check.Equal("2.1.0", JsonDocument.Parse(gzip).RootElement.GetProperty("version").GetString());
    }

    private static void Server()
    {
        using var bench = OnMain("DIFFRA_SERVER_URL=https://d.example.com/ DIFFRA_ID_TOKEN=given");
        bench.Write("result/record.json", "{}");
        var ran = bench.Run("send", "result", "--to", "diffra-server", "--strict");
        Check.Contains("diffra-server: sent: https://d.example.com/p/github/o/r/", ran.Output);
        Check.Equal("POST /api/v1/ingest/records POST /api/v1/ingest/results", string.Join(' ', bench.Service.Requests));
        Check.True(bench.Service.Requests.All(request => request.Headers["Authorization"] == "Bearer given"), "each has the token");

        bench.Variables["DIFFRA_ID_TOKEN"] = string.Empty;
        Check.Contains("diffra-server: not sent. This job has no identity token.", bench.Run("send", "result", "--to", "diffra-server").Error);
    }

    private static void Traces()
    {
        using var bench = OnMain("OTEL_EXPORTER_OTLP_ENDPOINT=https://c.example.com");
        bench.Write("run.json", """{"version":1,"provider":"github","run":"7","attempt":1,"jobs":[{"name":"a","startedAt":"2026-01-01T00:00:00Z","completedAt":"2026-01-01T00:01:00Z","conclusion":"failure"},{"name":"now","startedAt":"2026-01-01T00:01:00Z"}]}""");
        var ran = bench.Run("send", "result", "--to", "otlp-traces", "--run-file", "run.json", "--strict");
        Check.Equal(0, ran.Code, ran.Error);
        var spans = bench.Service.Requests[^1].Json.GetProperty("resourceSpans")[0].GetProperty("scopeSpans")[0].GetProperty("spans").EnumerateArray().ToList();
        Check.Equal(2, spans.Count, "the run and its one finished job");
        Check.Equal(spans[0].GetProperty("spanId").GetString(), spans[1].GetProperty("parentSpanId").GetString());
        Check.Equal(32, spans[1].GetProperty("traceId").GetString()!.Length);
        Check.Equal("1767225660000000000", spans[1].GetProperty("endTimeUnixNano").GetString());
        Check.Equal(2, spans[1].GetProperty("status").GetProperty("code").GetInt32());
    }

    private static void Email()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            await using var writer = new StreamWriter(stream) { NewLine = "\r\n", AutoFlush = true };
            await writer.WriteLineAsync("220 test");
            var text = new StringBuilder();
            var data = false;
            while (await reader.ReadLineAsync() is { } line)
            {
                text.Append(line).Append('\n');
                if (data && line != ".")
                {
                    continue;
                }

                var end = data;
                data = line == "DATA";
                await writer.WriteLineAsync(data ? "354 go" : line == "QUIT" ? "221 bye" : "250 ok");
                if (end || line == "QUIT")
                {
                    break;
                }
            }

            return text.ToString();
        });
        using var bench = OnMain($"SMTP_HOST=127.0.0.1 SMTP_PORT={((IPEndPoint)listener.LocalEndpoint).Port} SMTP_FROM=ci@example.com SMTP_TO=a@example.com,b@example.com");
        var ran = bench.Run("send", "result", "--to", "email", "--strict");
        Check.Equal(0, ran.Code, ran.Error);
        var mail = received.GetAwaiter().GetResult();
        Check.Contains("RCPT TO:<b@example.com>", mail);
        Check.Contains("Subject: Needs action: 1 finding in 1 dataset in o/r main 0000000", mail);
    }

    /// <summary>A push to main, with a result that needs action and a service that says yes to everything.</summary>
    private static Bench OnMain(string variables, params (string Request, string Answer)[] first)
    {
        var bench = GitHubTests.PullRequest();
        bench.Write("event.json", """{"repository":{"default_branch":"main"}}""");
        foreach (var (name, value) in new[] { ("GITHUB_REF_NAME", "main"), ("GITHUB_HEAD_REF", ""), ("GITHUB_BASE_REF", ""), ("AWS_REGION", "eu-west-1"), ("AWS_ACCESS_KEY_ID", "id"), ("AWS_SECRET_ACCESS_KEY", "secret") }
            .Concat(variables.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(pair => pair.Split('=', 2)).Select(pair => (pair[0], pair[1]))))
        {
            bench.Variables[name] = value;
        }

        bench.Result();
        foreach (var (request, answer) in first)
        {
            bench.Service.On(request, answer);
        }

        bench.Service.Otherwise = asked => asked.Address.AbsolutePath switch
        {
            "/token" => """{"value":"secret"}""",
            "/rest/api/3/search/jql" => """{"issues":[]}""",
            "/graphql" when asked.Body.Contains("issueCreate", StringComparison.Ordinal) => """{"data":{"issueCreate":{"issue":{"url":"https://linear.app/1"}}}}""",
            "/graphql" => """{"data":{"issues":{"nodes":[]},"commentCreate":{"success":true}}}""",
            "/api/1.0/tasks" => asked.Method == "GET" ? """{"data":[]}""" : """{"data":{"permalink_url":"https://app.asana.com/1"}}""",
            "/api/admin/projects/P" => """{"id":"0-1","shortName":"P"}""",
            "/api/issues" when asked.Method == "POST" => """{"idReadable":"P-1"}""",
            _ => asked.Method == "GET" ? "[]" : "{}",
        };
        return bench;
    }
}
