using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Diffra.Protocol;

namespace Diffra.Connect.Sinks;

/// <summary>Messages to people. Each escapes what its service would read as formatting or as a mention.</summary>
internal static class Chat
{
    private const AttentionLevel Review = AttentionLevel.Review;

    public static IReadOnlyList<Sink> All { get; } =
    [
        new("slack", "Slack", "SLACK_WEBHOOK_URL", Review, Sink.Do(Slack)),
        new("teams", "Microsoft Teams, by a workflow", "TEAMS_WEBHOOK_URL", Review, Sink.Do(Teams)),
        new("discord", "Discord", "DISCORD_WEBHOOK_URL", Review, Sink.Do(Discord)),
        new("google-chat", "Google Chat", "GOOGLE_CHAT_WEBHOOK_URL", Review, Sink.Do(call => call.Hook("GOOGLE_CHAT_WEBHOOK_URL", new { text = Angles(call.Message.Text) }))),
        new("mattermost", "Mattermost", "MATTERMOST_WEBHOOK_URL", Review, Sink.Do(call => call.Hook("MATTERMOST_WEBHOOK_URL", new { text = Marks(call.Message.Text) }))),
        new("rocket-chat", "Rocket.Chat", "ROCKET_CHAT_WEBHOOK_URL", Review, Sink.Do(call => call.Hook("ROCKET_CHAT_WEBHOOK_URL", new { text = Marks(call.Message.Text) }))),
        new("zulip", "Zulip", "ZULIP_URL ZULIP_EMAIL ZULIP_API_KEY ZULIP_STREAM", Review, Sink.Do(Zulip)),
        new("telegram", "Telegram", "TELEGRAM_BOT_TOKEN TELEGRAM_CHAT_ID", Review, Sink.Do(call =>
            call.Api($"https://api.telegram.org/bot{call.Need("TELEGRAM_BOT_TOKEN")}/sendMessage").Post(string.Empty, new { chat_id = call.Need("TELEGRAM_CHAT_ID"), text = call.Message.Text, link_preview_options = new { is_disabled = true } }))),
        new("matrix", "Matrix", "MATRIX_URL MATRIX_TOKEN MATRIX_ROOM", Review, Sink.Do(Matrix)),
        new("webex", "Webex", "WEBEX_TOKEN WEBEX_ROOM", Review, Sink.Do(call =>
            call.Api("https://webexapis.com/v1", Api.Bearer(call.Need("WEBEX_TOKEN"))).Post("messages", new { roomId = call.Need("WEBEX_ROOM"), text = call.Message.Text }))),
        new("ntfy", "ntfy", "NTFY_TOPIC [NTFY_URL] [NTFY_TOKEN]", Review, Sink.Do(Ntfy)),
        new("email", "Email, by SMTP", "SMTP_HOST SMTP_FROM SMTP_TO [SMTP_PORT] [SMTP_USER] [SMTP_PASSWORD]", Review, Sink.Do(Email)),
    ];

    private static Task Slack(SinkCall call)
    {
        var message = call.Message;
        var body = $"*{Angles(message.Title)}*\n{Angles(message.Where)}\n{string.Join('\n', message.Lines.Select(line => "• " + Angles(line)))}";
        var blocks = new List<object> { new { type = "section", text = new { type = "mrkdwn", text = body.Length > 2900 ? body[..2900] + "…" : body, verbatim = true } } };
        if (message.Link is { } link)
        {
            blocks.Add(new { type = "actions", elements = new[] { new { type = "button", text = new { type = "plain_text", text = "Full report" }, url = link } } });
        }

        return call.Hook("SLACK_WEBHOOK_URL", new { text = Angles($"{message.Title} in {message.Where}"), blocks });
    }

    private static Task Teams(SinkCall call)
    {
        var message = call.Message;
        var body = new List<object>
        {
            new { type = "TextBlock", text = Marks(message.Title), weight = "Bolder", size = "Medium", wrap = true, color = message.Result.Attention switch { AttentionLevel.Act => "Attention", AttentionLevel.Review => "Warning", _ => "Good" } },
            new { type = "TextBlock", text = Marks(message.Where), isSubtle = true, wrap = true, spacing = "None" },
        };
        body.AddRange(message.Lines.Select(line => new { type = "TextBlock", text = Marks(line), wrap = true, spacing = "Small" }));
        return call.Hook("TEAMS_WEBHOOK_URL", new
        {
            type = "message",
            attachments = new[]
            {
                new
                {
                    contentType = "application/vnd.microsoft.card.adaptive",
                    content = new Dictionary<string, object>
                    {
                        ["$schema"] = "http://adaptivecards.io/schemas/adaptive-card.json",
                        ["type"] = "AdaptiveCard",
                        ["version"] = "1.4",
                        ["body"] = body,
                        ["actions"] = message.Link is { } link ? new object[] { new { type = "Action.OpenUrl", title = "Full report", url = link } } : [],
                    },
                },
            },
        });
    }

    private static Task Discord(SinkCall call) => call.Hook("DISCORD_WEBHOOK_URL", new
    {
        allowed_mentions = new { parse = Array.Empty<string>() },
        embeds = new[]
        {
            new
            {
                title = Marks(call.Message.Title),
                url = call.Message.Link,
                description = Marks($"{call.Message.Where}\n{string.Join('\n', call.Message.Lines)}"),
                color = call.Message.Result.Attention switch { AttentionLevel.Act => 0xC0392B, AttentionLevel.Review => 0xB7791F, _ => 0x2F855A },
            },
        },
    });

    private static Task Zulip(SinkCall call) => call.Api(call.Need("ZULIP_URL"), Api.Header("Authorization", Api.BasicValue(call.Need("ZULIP_EMAIL"), call.Need("ZULIP_API_KEY")))).Send(HttpMethod.Post, "api/v1/messages", () => new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["type"] = "stream",
        ["to"] = call.Need("ZULIP_STREAM"),
        ["topic"] = call.Message.Repository,
        ["content"] = Marks(call.Message.Text),
    }));

    // The transaction id is the same for the same result, so that a second attempt is not a second message.
    private static Task Matrix(SinkCall call) => call.Api(call.Need("MATRIX_URL"), Api.Bearer(call.Need("MATRIX_TOKEN"))).Put(
        $"_matrix/client/v3/rooms/{Uri.EscapeDataString(call.Need("MATRIX_ROOM"))}/send/m.room.message/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(call.Message.Key + call.Message.Result.Commit + call.Message.Text)))[..32]}",
        new { msgtype = "m.notice", body = call.Message.Text });

    private static Task Ntfy(SinkCall call) => call.Api(call.Variables["NTFY_URL"] ?? "https://ntfy.sh", call.Variables["NTFY_TOKEN"] is { } token ? [Api.Bearer(token)] : []).Post(string.Empty, new
    {
        topic = call.Need("NTFY_TOPIC"),
        title = call.Message.Title,
        message = call.Message.Text,
        click = call.Message.Link,
        priority = call.Message.Result.Attention == AttentionLevel.Act ? 4 : 3,
    });

    private static async Task Email(SinkCall call)
    {
        var host = call.Need("SMTP_HOST");
        using var client = new SmtpClient(host, call.Variables.Whole("SMTP_PORT") ?? 587) { EnableSsl = host is not ("localhost" or "127.0.0.1"), Timeout = 30_000 };
        if (call.Variables["SMTP_USER"] is { } user)
        {
            client.Credentials = new NetworkCredential(user, call.Need("SMTP_PASSWORD"));
        }

        using var mail = new MailMessage { From = new MailAddress(call.Need("SMTP_FROM")), Subject = $"{call.Message.Title} in {call.Message.Where}", Body = call.Message.Text };
        foreach (var to in call.Need("SMTP_TO").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            mail.To.Add(to);
        }

        try
        {
            await client.SendMailAsync(mail).ConfigureAwait(false);
        }
        catch (SmtpException exception)
        {
            throw new ApiException($"{host}: {exception.StatusCode}: {exception.InnerException?.Message ?? exception.Message}");
        }
    }

    /// <summary>For Slack and Google Chat, where only angle brackets make links and mentions.</summary>
    internal static string Angles(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>For Markdown: characters that format get a backslash, and an invisible joiner stops a mention.</summary>
    internal static string Marks(string text)
    {
        var escaped = new StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            // The message's own link and list marks stay as they are.
            if (escaped.Length > 0)
            {
                escaped.Append('\n');
            }

            if (line.StartsWith("https://", StringComparison.Ordinal))
            {
                escaped.Append(line);
                continue;
            }

            var start = line.StartsWith("- ", StringComparison.Ordinal) ? 2 : 0;
            escaped.Append(line.AsSpan(0, start));
            foreach (var character in line.AsSpan(start))
            {
                escaped.Append("\\`*_[]<>~|".Contains(character, StringComparison.Ordinal) ? "\\" + character : character == '@' ? "@\u2060" : character.ToString());
            }
        }

        return escaped.ToString();
    }
}
