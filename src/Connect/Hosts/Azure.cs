using System.Text.Json;
using Diffra.Reports;

namespace Diffra.Connect.Hosts;

/// <summary>Azure Pipelines.</summary>
public sealed class AzurePipelines() : CiHost("azure-devops")
{
    internal const string Version = "api-version=7.1";

    public override string JobsNeed => "SYSTEM_ACCESSTOKEN mapped into the step";

    public override bool Detects(Variables variables) => variables?["TF_BUILD"] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var (collection, project, build) = (variables["SYSTEM_COLLECTIONURI"], variables["SYSTEM_TEAMPROJECT"], variables["BUILD_BUILDID"]);
        return new CiContext(Name)
        {
            Commit = variables["BUILD_SOURCEVERSION"],
            Head = variables["SYSTEM_PULLREQUEST_SOURCECOMMITID"],
            TargetBranch = Branch(variables["SYSTEM_PULLREQUEST_TARGETBRANCH"]),
            Branch = Branch(variables.Any("SYSTEM_PULLREQUEST_SOURCEBRANCH", "BUILD_SOURCEBRANCH")),

            // For a repository on GitHub the number is GitHub's; the id is Azure's own.
            PullRequest = variables.Whole("SYSTEM_PULLREQUEST_PULLREQUESTNUMBER") ?? variables.Whole("SYSTEM_PULLREQUEST_PULLREQUESTID"),
            Repository = variables["BUILD_REPOSITORY_NAME"],
            Workflow = variables["BUILD_DEFINITIONNAME"],
            Job = variables.Any("SYSTEM_JOBNAME", "AGENT_JOBNAME"),
            Attempt = variables.Whole("SYSTEM_JOBATTEMPT") ?? 1,
            Run = build,
            RunUrl = collection is null || project is null || build is null ? null : $"{collection.TrimEnd('/')}/{Uri.EscapeDataString(project)}/_build/results?buildId={build}",
            Fork = variables.Is("SYSTEM_PULLREQUEST_ISFORK", "true"),
        };
    }

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context.Run is null)
        {
            return null;
        }

        var timeline = await For(variables, client).Get($"_apis/build/builds/{context.Run}/timeline?{Version}").ConfigureAwait(false);
        var records = timeline.GetProperty("records").EnumerateArray().ToList();
        return new CiRun(1, Name,
        [
            .. records.Where(record => GitHubActions.Text(record, "type") == "Job").OrderBy(record => GitHubActions.Time(record, "startTime") ?? DateTimeOffset.MaxValue).Select(record => new CiJob(GitHubActions.Text(record, "name") ?? "job")
            {
                StartedAt = GitHubActions.Time(record, "startTime"),
                CompletedAt = GitHubActions.Time(record, "finishTime"),
                Conclusion = GitHubActions.Text(record, "result") switch { "succeeded" or "succeededWithIssues" => "success", "failed" or "abandoned" => "failure", "canceled" => "cancelled", "skipped" => "skipped", _ => null },
            }),
        ]) { Run = context.Run, Url = context.RunUrl, Attempt = context.Attempt };
    }

    internal static Api For(Variables variables, HttpClient client) => new(
        client,
        $"{(variables["SYSTEM_COLLECTIONURI"] ?? throw new ApiException("SYSTEM_COLLECTIONURI is not set.")).TrimEnd('/')}/{Uri.EscapeDataString(variables["SYSTEM_TEAMPROJECT"] ?? throw new ApiException("SYSTEM_TEAMPROJECT is not set."))}",
        Api.Bearer(variables["SYSTEM_ACCESSTOKEN"] ?? throw new ApiException("azure-devops needs a credential in SYSTEM_ACCESSTOKEN. Map it into the step with env: SYSTEM_ACCESSTOKEN: $(System.AccessToken).")));

    private static string? Branch(string? reference) =>
        reference is null || reference.StartsWith("refs/tags/", StringComparison.Ordinal) || reference.StartsWith("refs/pull/", StringComparison.Ordinal) ? null
        : reference.StartsWith("refs/heads/", StringComparison.Ordinal) ? reference["refs/heads/".Length..] : reference;
}

/// <summary>Azure Repos: a thread on the pull request, and its status.</summary>
public sealed class AzureRepos() : CodeHost("azure-devops")
{
    private const string Mark = "Diffra";

    public override IReadOnlyList<string> Tokens { get; } = ["SYSTEM_ACCESSTOKEN"];

    public override string? GitAuthorization(Variables variables) => variables?["SYSTEM_ACCESSTOKEN"] is { } token ? "Bearer " + token : null;

    public override async Task<string?> Comment(CiContext context, Variables variables, HttpClient client, string body, bool create)
    {
        ArgumentNullException.ThrowIfNull(context);
        var api = AzurePipelines.For(variables, client);
        var threads = $"_apis/git/repositories/{Repository(variables)}/pullRequests/{Number(context)}/threads";
        var all = (await api.Get($"{threads}?{AzurePipelines.Version}").ConfigureAwait(false)).GetProperty("value").EnumerateArray();

        // A thread's properties cannot be written from the page, so they tell Diffra's own thread from a copy.
        var earlier = all.LastOrDefault(thread => GitHubActions.Member(GitHubActions.Member(thread, "properties"), Mark).ValueKind == JsonValueKind.Object && !GitHubActions.Member(thread, "isDeleted").ValueEquals(true));
        if (earlier.ValueKind == JsonValueKind.Object)
        {
            await api.Patch($"{threads}/{earlier.GetProperty("id")}/comments/{earlier.GetProperty("comments")[0].GetProperty("id")}?{AzurePipelines.Version}", new { content = body }).ConfigureAwait(false);
            return Address(context, variables);
        }

        if (!create)
        {
            return null;
        }

        await api.Post($"{threads}?{AzurePipelines.Version}", new
        {
            comments = new[] { new { parentCommentId = 0, content = body, commentType = 1 } },

            // An open thread can block a merge, and this one asks for nothing.
            status = 4,
            properties = new Dictionary<string, string> { [Mark] = "1" },
        }).ConfigureAwait(false);
        return Address(context, variables);
    }

    public override async Task Check(CiContext context, Variables variables, HttpClient client, CheckState state, string title, string? link)
    {
        ArgumentNullException.ThrowIfNull(context);
        var on = context.PullRequest is { } number ? $"pullRequests/{number}" : $"commits/{Need(context.Commit, "which commit this is")}";
        await AzurePipelines.For(variables, client).Post($"_apis/git/repositories/{Repository(variables)}/{on}/statuses?{AzurePipelines.Version}", new
        {
            state = state == CheckState.Failure ? "failed" : "succeeded",
            description = title,
            targetUrl = link,
            context = new { name = "diffra", genre = "diffra" },
        }).ConfigureAwait(false);
    }

    private static string Repository(Variables variables) => variables["BUILD_REPOSITORY_ID"] ?? throw new ApiException("BUILD_REPOSITORY_ID is not set.");

    private static string? Address(CiContext context, Variables variables) => variables["BUILD_REPOSITORY_URI"] is { } uri ? $"{uri}/pullrequest/{context.PullRequest}" : null;
}

internal static class JsonExtensions
{
    public static bool ValueEquals(this JsonElement element, bool value) => element.ValueKind == (value ? JsonValueKind.True : JsonValueKind.False);
}
