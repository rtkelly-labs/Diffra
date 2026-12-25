using System.Text.Json;
using Diffra.Reports;
using Diffra.RootFile;

namespace Diffra.Connect.Hosts;

/// <summary>GitHub Actions, and the hosts that copy its variables.</summary>
public class GitHubActions(string name = "github") : CiHost(name)
{
    public override string JobsNeed => "GITHUB_TOKEN with actions: read";

    public override bool Detects(Variables variables) => variables?["GITHUB_ACTIONS"] is not null && variables["GITEA_ACTIONS"] is null && variables["FORGEJO_ACTIONS"] is null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var payload = variables.Json("GITHUB_EVENT_PATH");
        var request = Member(payload, "pull_request");
        var (server, repository, run) = (variables["GITHUB_SERVER_URL"], variables["GITHUB_REPOSITORY"], variables["GITHUB_RUN_ID"]);
        var attempt = variables.Whole("GITHUB_RUN_ATTEMPT") ?? 1;
        return new CiContext(Name)
        {
            Commit = variables["GITHUB_SHA"],
            Head = Text(Member(request, "head"), "sha"),
            TargetBranch = variables["GITHUB_BASE_REF"],
            Branch = variables["GITHUB_HEAD_REF"] ?? (variables["GITHUB_REF_TYPE"] == "tag" ? null : variables["GITHUB_REF_NAME"]),
            DefaultBranch = Text(Member(payload, "repository"), "default_branch"),
            PullRequest = Member(request, "number") is { ValueKind: JsonValueKind.Number } number ? number.GetInt32() : null,
            Repository = repository,
            Workflow = File(variables["GITHUB_WORKFLOW_REF"]),
            Job = variables["GITHUB_JOB"],
            Attempt = attempt,
            Run = run,
            RunUrl = server is null || repository is null || run is null ? null : $"{server}/{repository}/actions/runs/{run}{(attempt > 1 ? $"/attempts/{attempt}" : string.Empty)}",
            Fork = request.ValueKind == JsonValueKind.Object && Text(Member(Member(request, "head"), "repo"), "full_name") != repository,
        };
    }

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context is not { Repository: { } repository, Run: { } id })
        {
            return null;
        }

        var api = GitHubApi.For(variables, client);
        var run = await api.Get($"repos/{repository}/actions/runs/{id}").ConfigureAwait(false);
        var jobs = await api.Pages($"repos/{repository}/actions/runs/{id}/attempts/{context.Attempt}/jobs", "jobs").ConfigureAwait(false);
        var needs = WorkflowGraph.Read(Text(run, "path") is { } path ? variables.File(Path.Combine(variables["GITHUB_WORKSPACE"] ?? string.Empty, path.Split('@')[0])) : null);
        return new CiRun(1, Name, [.. jobs.Select(job => Job(job, needs))]) { Run = id, Url = context.RunUrl, Attempt = context.Attempt, CreatedAt = Time(run, "run_started_at") ?? Time(run, "created_at") };
    }

    private static CiJob Job(JsonElement job, WorkflowGraph graph)
    {
        var name = Text(job, "name") ?? "job";
        var found = graph.Find(name);

        // GitHub gives a job that was skipped the same moment for each of its times.
        return new CiJob(name) { Id = found?.Id, Needs = found?.Needs, CreatedAt = Time(job, "created_at"), StartedAt = Time(job, "started_at"), CompletedAt = Time(job, "completed_at"), Conclusion = Text(job, "conclusion") };
    }

    // owner/name/.github/workflows/ci.yml@refs/heads/main
    private static string? File(string? reference) => reference?.Split('@')[0].Split('/')[^1];

    internal static JsonElement Member(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    internal static string? Text(JsonElement element, string name) => Member(element, name) is { ValueKind: JsonValueKind.String } value && value.GetString() is { Length: > 0 } text ? text : null;

    internal static DateTimeOffset? Time(JsonElement element, string name) => Member(element, name) is { ValueKind: JsonValueKind.String } value && value.TryGetDateTimeOffset(out var time) ? time : null;
}

/// <summary>
/// The jobs of a workflow file with what each waits for. The API gives a run's jobs by the name shown, so this also
/// finds which job of the file a shown name belongs to.
/// </summary>
public sealed class WorkflowGraph
{
    private readonly List<(string Id, string? Name, IReadOnlyList<string> Needs)> jobs = [];

    /// <summary>Reads a workflow. One that is missing or cannot be read gives an empty graph.</summary>
    public static WorkflowGraph Read(string? text)
    {
        var graph = new WorkflowGraph();
        if (text is null)
        {
            return graph;
        }

        try
        {
            using var document = YamlJson.Convert(System.Text.Encoding.UTF8.GetBytes(text));
            if (document.RootElement.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty("jobs", out var jobs) && jobs.ValueKind == JsonValueKind.Object)
            {
                foreach (var job in jobs.EnumerateObject())
                {
                    var needs = GitHubActions.Member(job.Value, "needs");
                    graph.jobs.Add((job.Name, GitHubActions.Text(job.Value, "name"), needs.ValueKind switch
                    {
                        JsonValueKind.String => [needs.GetString()!],
                        JsonValueKind.Array => [.. needs.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
                        _ => [],
                    }));
                }
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or FormatException)
        {
            graph.jobs.Clear();
        }

        return graph;
    }

    /// <summary>
    /// The job behind a shown name: <c>test</c>, <c>test (linux, 10)</c> for a matrix, <c>deep / fuzz</c> for a called
    /// workflow, or a <c>name</c> with expressions in it.
    /// </summary>
    public (string Id, IReadOnlyList<string> Needs)? Find(string shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        var first = shown.Split(" / ")[0];
        foreach (var form in new[] { first, first.Split(" (")[0] })
        {
            foreach (var (id, name, needs) in jobs)
            {
                if ((name ?? id) == form)
                {
                    return (id, needs);
                }
            }
        }

        var matching = jobs.Where(job => job.Name?.IndexOf("${{", StringComparison.Ordinal) is > 0 and var start && first.StartsWith(job.Name[..start], StringComparison.Ordinal)).ToList();
        return matching.Count == 1 ? (matching[0].Id, matching[0].Needs) : null;
    }
}

internal static class GitHubApi
{
    public static Api For(Variables variables, HttpClient client, string? token = null) => new(
        client,
        variables["GITHUB_API_URL"] ?? "https://api.github.com",
        Api.Bearer(token ?? variables.Any("GITHUB_TOKEN", "GH_TOKEN") ?? throw new ApiException("github needs a credential in GITHUB_TOKEN or GH_TOKEN.")),
        Api.Header("Accept", "application/vnd.github+json"),
        Api.Header("X-GitHub-Api-Version", "2022-11-28"));
}

/// <summary>GitHub's pull request comments and checks.</summary>
public sealed class GitHubPullRequests() : CodeHost("github")
{
    public override IReadOnlyList<string> Tokens { get; } = ["GITHUB_TOKEN", "GH_TOKEN"];

    public override (string User, string Password)? GitCredential(Variables variables) => variables?.Any([.. Tokens]) is { } token ? ("x-access-token", token) : null;

    public override async Task<string?> Comment(CiContext context, Variables variables, HttpClient client, string body, bool create)
    {
        ArgumentNullException.ThrowIfNull(context);
        var api = GitHubApi.For(variables, client, Token(variables));
        var repository = Need(context.Repository, "which repository this is");
        var comments = await api.Pages($"repos/{repository}/issues/{Number(context)}/comments").ConfigureAwait(false);

        // Anyone may write the marker into a comment of their own, which the credential could then not change.
        var earlier = comments.LastOrDefault(comment =>
            GitHubActions.Text(comment, "body")?.StartsWith(CommentReport.Marker, StringComparison.Ordinal) == true
            && GitHubActions.Text(GitHubActions.Member(comment, "user"), "type") == "Bot");
        if (earlier.ValueKind == JsonValueKind.Object)
        {
            var id = earlier.GetProperty("id").GetInt64();
            return GitHubActions.Text(await api.Patch($"repos/{repository}/issues/comments/{id}", new { body }).ConfigureAwait(false), "html_url");
        }

        return create ? GitHubActions.Text(await api.Post($"repos/{repository}/issues/{Number(context)}/comments", new { body }).ConfigureAwait(false), "html_url") : null;
    }

    public override async Task Check(CiContext context, Variables variables, HttpClient client, CheckState state, string title, string? link)
    {
        ArgumentNullException.ThrowIfNull(context);
        var api = GitHubApi.For(variables, client, Token(variables));
        await api.Post($"repos/{Need(context.Repository, "which repository this is")}/check-runs", new
        {
            name = "diffra",
            head_sha = Need(context.Head ?? context.Commit, "which commit this is"),
            status = "completed",
            conclusion = state switch { CheckState.Success => "success", CheckState.Neutral => "neutral", _ => "failure" },
            details_url = link,
            output = new { title, summary = title },
        }).ConfigureAwait(false);
    }
}
