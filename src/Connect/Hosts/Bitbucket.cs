using System.Text.Json;
using Diffra.Reports;

namespace Diffra.Connect.Hosts;

/// <summary>Bitbucket Pipelines.</summary>
public sealed class BitbucketPipelines() : CiHost("bitbucket")
{
    public override string JobsNeed => "BITBUCKET_TOKEN with pipeline read";

    public override bool Detects(Variables variables) => variables?["BITBUCKET_BUILD_NUMBER"] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var (repository, number) = (variables["BITBUCKET_REPO_FULL_NAME"], variables["BITBUCKET_BUILD_NUMBER"]);
        return new CiContext(Name)
        {
            Commit = variables["BITBUCKET_COMMIT"],
            TargetBranch = variables["BITBUCKET_PR_DESTINATION_BRANCH"],
            Branch = variables["BITBUCKET_BRANCH"],
            PullRequest = variables.Whole("BITBUCKET_PR_ID"),
            Repository = repository,
            Workflow = "bitbucket-pipelines.yml",
            Job = variables["BITBUCKET_STEP_UUID"]?.Trim('{', '}'),
            Attempt = variables.Whole("BITBUCKET_STEP_RUN_NUMBER") ?? 1,
            Run = number,
            RunUrl = repository is null || number is null ? null : $"https://bitbucket.org/{repository}/pipelines/results/{number}",
        };
    }

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context.Repository is null || variables["BITBUCKET_PIPELINE_UUID"] is not { } uuid)
        {
            return null;
        }

        var api = BitbucketPullRequests.For(client, variables["BITBUCKET_TOKEN"] ?? throw new ApiException("bitbucket needs a credential in BITBUCKET_TOKEN to read the pipeline's steps."));
        var steps = await BitbucketPullRequests.Values(api, $"repositories/{context.Repository}/pipelines/{Uri.EscapeDataString(uuid)}/steps/").ConfigureAwait(false);
        return new CiRun(1, Name,
        [
            .. steps.Select(step => new CiJob(GitHubActions.Text(step, "name") ?? "step")
            {
                StartedAt = GitHubActions.Time(step, "started_on"),
                CompletedAt = GitHubActions.Time(step, "completed_on"),
                Conclusion = GitHubActions.Text(GitHubActions.Member(GitHubActions.Member(step, "state"), "result"), "name") switch { "SUCCESSFUL" => "success", "FAILED" or "ERROR" => "failure", "STOPPED" => "cancelled", "NOT_RUN" => "skipped", _ => null },
            }),
        ]) { Run = context.Run, Url = context.RunUrl, Attempt = context.Attempt };
    }
}

/// <summary>Bitbucket Cloud's pull request comments and build statuses.</summary>
public sealed class BitbucketPullRequests() : CodeHost("bitbucket")
{
    public override IReadOnlyList<string> Tokens { get; } = ["BITBUCKET_TOKEN"];

    internal static Api For(HttpClient client, string token) => new(client, "https://api.bitbucket.org/2.0", Api.Bearer(token));

    public override string? GitAuthorization(Variables variables) => BasicFor(variables, "x-token-auth");

    public override async Task<string?> Comment(CiContext context, Variables variables, HttpClient client, string body, bool create)
    {
        ArgumentNullException.ThrowIfNull(context);
        var api = For(client, Token(variables));
        var comments = $"repositories/{Need(context.Repository, "which repository this is")}/pullrequests/{Number(context)}/comments";
        var content = new { content = new { raw = CommentReport.WithoutHtml(body) } };
        foreach (var earlier in (await Values(api, comments).ConfigureAwait(false)).Where(comment =>
            GitHubActions.Text(GitHubActions.Member(comment, "content"), "raw")?.StartsWith(CommentReport.PlainMarker, StringComparison.Ordinal) == true
            && !GitHubActions.Member(comment, "deleted").ValueEquals(true)).Reverse())
        {
            try
            {
                return Address(await api.Put($"{comments}/{earlier.GetProperty("id")}", content).ConfigureAwait(false));
            }
            catch (ApiException exception) when (exception.Refused)
            {
                // Somebody else's comment that starts the same way. Bitbucket does not say whose token this is.
            }
        }

        return create ? Address(await api.Post(comments, content).ConfigureAwait(false)) : null;
    }

    public override async Task Check(CiContext context, Variables variables, HttpClient client, CheckState state, string title, string? link)
    {
        ArgumentNullException.ThrowIfNull(context);
        var repository = Need(context.Repository, "which repository this is");
        await For(client, Token(variables)).Post($"repositories/{repository}/commit/{Need(context.Head ?? context.Commit, "which commit this is")}/statuses/build", new
        {
            key = "diffra",
            state = state == CheckState.Failure ? "FAILED" : "SUCCESSFUL",
            name = "Diffra",
            description = title.Length > 255 ? title[..255] : title,
            url = link ?? "https://bitbucket.org/" + repository,
        }).ConfigureAwait(false);
    }

    internal static async Task<IReadOnlyList<JsonElement>> Values(Api api, string path)
    {
        var found = new List<JsonElement>();
        for (var page = 1; page <= 10; page++)
        {
            var answer = await api.Get($"{path}?pagelen=100&page={page}").ConfigureAwait(false);
            found.AddRange(answer.GetProperty("values").EnumerateArray());
            if (GitHubActions.Text(answer, "next") is null)
            {
                break;
            }
        }

        return found;
    }

    private static string? Address(JsonElement comment) => GitHubActions.Text(GitHubActions.Member(GitHubActions.Member(comment, "links"), "html"), "href");
}
