using System.Globalization;
using Diffra.Engine;
using Diffra.Protocol;
using Diffra.Reports;

namespace Diffra.Connect.Sinks;

/// <summary>What a sink sends: the result, and the few lines of it a person reads in a message.</summary>
public sealed record SinkMessage(DiffraResult Result, CiContext Context)
{
    private const int MaximumLines = 5;

    public string? Link { get; init; }

    /// <summary>The folder <c>diffra compare</c> wrote, or null when only the result file was given.</summary>
    public string? Folder { get; init; }

    /// <summary>The run's jobs, for a sink that sends job times.</summary>
    public CiRun? Jobs { get; init; }

    public string Repository => Context.Repository ?? "repository";

    public string Workflow => Context.Workflow ?? "diffra";

    public string Where => Context.PullRequest is { } number ? string.Create(CultureInfo.InvariantCulture, $"{Repository} #{number}") : $"{Repository} {Context.Branch ?? string.Empty} {Result.Commit[..7]}".Replace("  ", " ", StringComparison.Ordinal);

    public string Title => Plain($"{Attention.Label(Result.Attention)}: {TextReport.Headline(Result)}", 200);

    /// <summary>The most serious findings, as plain text with no formatting.</summary>
    public IReadOnlyList<string> Lines
    {
        get
        {
            var groups = FindingGroup.Of(Result.Findings);
            var lines = groups.Take(MaximumLines).Select(group => Plain($"{group.First.Status}: {group.Name}: {group.Summary}", 300)).ToList();
            return groups.Count > MaximumLines ? [.. lines, $"{groups.Count - MaximumLines} more"] : lines;
        }
    }

    public string Text => string.Join('\n', new[] { $"{Title} in {Where}" }.Concat(Lines.Select(line => "- " + line)).Concat(Link is null ? [] : [Link]));

    /// <summary>The summary report, for a place that holds Markdown of any length.</summary>
    public string Markdown => SummaryReport.Write(Result, new ReportOptions { Link = Link });

    /// <summary>One value for the same trouble from commit to commit, so that an alert is not raised twice.</summary>
    public string Key => $"diffra/{Repository}/{Workflow}";

    // A name in a result can come from the change under review: one line, and nothing invisible.
    private static string Plain(string text, int maximum)
    {
        var plain = new string([.. text.Select(character => char.IsControl(character) || char.GetUnicodeCategory(character) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : character)]);
        return plain.Length <= maximum ? plain : plain[..maximum] + "…";
    }
}

/// <summary>One sending: the message, and what the sink needs to reach its service.</summary>
public sealed class SinkCall(SinkMessage message, Variables variables, HttpClient client, DateTimeOffset now)
{
    public SinkMessage Message { get; } = message;

    public Variables Variables { get; } = variables;

    public HttpClient Client { get; } = client;

    public DateTimeOffset Now { get; } = now;

    public string Need(string name) => Variables[name] ?? throw new ApiException($"{name} is not set.");

    public Api Api(string address, params KeyValuePair<string, string>[] headers) => new(Client, address, headers);

    /// <summary>Posts to an address that is itself the secret, as an incoming webhook is.</summary>
    public Task Hook(string name, object body) => Api(Need(name)).Post(string.Empty, body);
}

/// <summary>One service a result can be sent to.</summary>
/// <param name="Needs">The variables it reads. One in brackets may be left out.</param>
/// <param name="When">The least serious result it is sent, unless <c>--when</c> says otherwise.</param>
/// <param name="Send">Sends the message, and returns where it is now when the service says so.</param>
public sealed record Sink(string Name, string Service, string Needs, AttentionLevel When, Func<SinkCall, Task<string?>> Send)
{
    /// <summary>Not for a pull request: an alert, an issue or a point of a series is about what was merged.</summary>
    public bool DefaultBranchOnly { get; init; }

    /// <summary>Every sink (docs/sinks.md).</summary>
    public static IReadOnlyList<Sink> All { get; } = [.. Chat.All, .. Alerts.All, .. Trackers.All, .. Metrics.All, .. Events.All, .. Storage.All];

    public static Sink? Find(string name) => All.FirstOrDefault(sink => sink.Name == name);

    /// <summary>The label on everything Diffra makes in another service.</summary>
    internal static IReadOnlyList<string> Tags { get; } = ["diffra"];

    internal static Func<SinkCall, Task<string?>> Do(Func<SinkCall, Task> send) => async call =>
    {
        await send(call).ConfigureAwait(false);
        return null;
    };
}
