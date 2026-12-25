using System.Text.Json;
using Diffra.Reports;

namespace Diffra.Connect.Hosts;

/// <summary>Gitea and Forgejo Actions, which set GitHub's variables as well as their own.</summary>
public sealed class GiteaActions() : GitHubActions("gitea")
{
    public override string JobsNeed => "GITHUB_TOKEN, on a server that lists a run's jobs";

    public override bool Detects(Variables variables) => variables?.Any("GITEA_ACTIONS", "FORGEJO_ACTIONS") is not null;

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context is not { Repository: { } repository, Run: { } id })
        {
            return null;
        }

        var answer = await GiteaPullRequests.For(variables, client).Get($"repos/{repository}/actions/runs/{id}/jobs?limit=100").ConfigureAwait(false);
        return new CiRun(1, Name,
        [
            .. answer.GetProperty("jobs").EnumerateArray().Select(job => new CiJob(Text(job, "name") ?? "job")
            {
                CreatedAt = Time(job, "created_at"), StartedAt = Time(job, "started_at"), CompletedAt = Time(job, "completed_at"), Conclusion = Text(job, "conclusion"),
            }),
        ]) { Run = id, Url = context.RunUrl, Attempt = context.Attempt };
    }
}

/// <summary>Comments and commit statuses on Gitea, Forgejo and Codeberg.</summary>
public sealed class GiteaPullRequests() : CodeHost("gitea")
{
    public override IReadOnlyList<string> Tokens { get; } = ["GITEA_TOKEN", "FORGEJO_TOKEN", "GITHUB_TOKEN"];

    internal static Api For(Variables variables, HttpClient client) => new(
        client,
        variables["GITHUB_API_URL"] ?? (variables.Any("GITEA_SERVER_URL", "CI_FORGE_URL") is { } server ? server.TrimEnd('/') + "/api/v1" : "https://codeberg.org/api/v1"),
        Api.Header("Authorization", "token " + (variables.Any("GITEA_TOKEN", "FORGEJO_TOKEN", "GITHUB_TOKEN") ?? throw new ApiException("gitea needs a credential in GITEA_TOKEN, FORGEJO_TOKEN or GITHUB_TOKEN."))));

    public override string? GitAuthorization(Variables variables) => BasicFor(variables, "diffra");

    public override async Task<string?> Comment(CiContext context, Variables variables, HttpClient client, string body, bool create)
    {
        ArgumentNullException.ThrowIfNull(context);
        var api = For(variables, client);
        var repository = Need(context.Repository, "which repository this is");
        var comments = await api.Get($"repos/{repository}/issues/{Number(context)}/comments").ConfigureAwait(false);
        foreach (var earlier in comments.EnumerateArray().Where(comment => GitHubActions.Text(comment, "body")?.StartsWith(CommentReport.Marker, StringComparison.Ordinal) == true).Reverse())
        {
            try
            {
                return GitHubActions.Text(await api.Patch($"repos/{repository}/issues/comments/{earlier.GetProperty("id")}", new { body }).ConfigureAwait(false), "html_url");
            }
            catch (ApiException exception) when (exception.Refused)
            {
                // Somebody else's comment that starts the same way.
            }
        }

        return create ? GitHubActions.Text(await api.Post($"repos/{repository}/issues/{Number(context)}/comments", new { body }).ConfigureAwait(false), "html_url") : null;
    }

    public override async Task Check(CiContext context, Variables variables, HttpClient client, CheckState state, string title, string? link)
    {
        ArgumentNullException.ThrowIfNull(context);
        await For(variables, client).Post($"repos/{Need(context.Repository, "which repository this is")}/statuses/{Need(context.Head ?? context.Commit, "which commit this is")}", new
        {
            context = "diffra",
            description = title,
            state = state == CheckState.Failure ? "failure" : "success",
            target_url = link,
        }).ConfigureAwait(false);
    }
}
