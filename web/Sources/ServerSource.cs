using System.Text.Json;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Web.Sources;

/// <summary>A project in the list of a server.</summary>
public sealed record ServerProject(string Provider, string Name, bool Public, DateTimeOffset Updated);

/// <summary>Who the server says is signed in.</summary>
public sealed record ServerUser(string? Login, bool CanSignIn);

/// <summary>A project on the Diffra server that these pages come from (docs/server.md#reading).</summary>
public sealed class ServerSource(HttpClient client, string provider, string name) : ProjectSource
{
    private readonly Dictionary<string, Task<DiffraResult>> results = new(StringComparer.Ordinal);

    public override string Name => name;

    public override string Route => $"p/{provider}/{name}";

    public override string Origin => "this server";

    private string Api => $"api/v1/projects/{provider}/{string.Join('/', name.Split('/').Select(Uri.EscapeDataString))}/-/";

    public override string? CommitPage(string commit) => provider switch
    {
        "github" => $"https://github.com/{name}/commit/{commit}",
        "gitlab" => $"https://gitlab.com/{name}/-/commit/{commit}",
        _ => null,
    };

    /// <summary>The projects the reader may see, or null when these pages are not on a server.</summary>
    public static async Task<IReadOnlyList<ServerProject>?> Projects(HttpClient client) =>
        await Read(client, "api/v1/projects") is not { } root ? null
        : [.. root.GetProperty("projects").EnumerateArray().Select(project => new ServerProject(Text(project, "provider")!, Text(project, "name")!, project.GetProperty("public").GetBoolean(), project.GetProperty("updated").GetDateTimeOffset()))];

    public static async Task<ServerUser?> User(HttpClient client) =>
        await Read(client, "api/v1/me") is { } root ? new ServerUser(Text(root, "login"), root.GetProperty("canSignIn").GetBoolean()) : null;

    public override async Task<CommitList> Commits(string? cursor = null)
    {
        var root = await Need(Api + "commits" + (cursor is null ? string.Empty : "?cursor=" + Uri.EscapeDataString(cursor)));
        return new CommitList(
            [.. root.GetProperty("commits").EnumerateArray().Select(commit => new CommitRow(Text(commit, "commit")!, commit.GetProperty("time").GetDateTimeOffset(), Text(commit, "subject"))
            {
                Attention = Text(commit, "attention") switch { "act" => AttentionLevel.Act, "review" => AttentionLevel.Review, _ => AttentionLevel.Quiet },
                Findings = commit.GetProperty("findings").GetInt32(),
            })],
            Text(root, "next"));
    }

    public override Task<DiffraResult> Result(string commit)
    {
        if (!results.TryGetValue(commit, out var found) || found.IsFaulted || commit == "latest")
        {
            results[commit] = found = Get();
        }

        return found;

        async Task<DiffraResult> Get() => await Fetch(client, $"{Api}results/{commit}") is { } bytes ? ResultJson.Read(bytes) : throw Missing();
    }

    public override async Task<IReadOnlyList<CommitRecord>> Records(string commit)
    {
        var root = await Need($"{Api}records?commit={commit}");
        var found = await Task.WhenAll(root.GetProperty("records").EnumerateArray().Select(record => Text(record, "workflow")!).ToList()
            .Select(async workflow => await Fetch(client, $"{Api}records/{commit}/{Uri.EscapeDataString(workflow)}") is { } bytes ? CommitRecord.Parse(bytes) : null));
        return [.. found.OfType<CommitRecord>()];
    }

    public override async Task<IReadOnlyList<SeriesLine>> Series()
    {
        var datasets = (await Need(Api + "series")).GetProperty("series").EnumerateArray().Select(line => Text(line, "dataset")!).Distinct(StringComparer.Ordinal).ToList();
        if (datasets.Count == 0)
        {
            return [];
        }

        // The server keeps numbers and not what they are; the latest result says each dataset's type.
        var root = Shapes.RootOf(await Result("latest"));
        var answers = await Task.WhenAll(datasets.Select(dataset => Need($"{Api}series?limit=100&dataset={Uri.EscapeDataString(dataset)}")));
        return
        [
            .. answers.SelectMany(answer => answer.GetProperty("series").EnumerateArray()).Select(line => new SeriesLine(
                Text(line, "part") ?? string.Empty,
                Text(line, "dataset")!,
                Text(line, "dimensions") ?? string.Empty,
                Shapes.Field(root, Text(line, "dataset")!, Text(line, "field")!),
                [.. line.GetProperty("points").EnumerateArray().Select(point => new TrendPoint(Text(point, "commit")!, point.GetProperty("time").GetDateTimeOffset(), null, Text(point, "value")!))])),
        ];
    }

    private static SourceException Missing() => new("There is no such project or commit here, or you may not see it.");

    private async Task<JsonElement> Need(string address) => await Read(client, address) ?? throw Missing();

    // A static host answers an address it does not know with the start page, which is not JSON.
    private static async Task<JsonElement?> Read(HttpClient client, string address)
    {
        if (await Fetch(client, address) is not { } bytes)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(bytes);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string member) =>
        element.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
