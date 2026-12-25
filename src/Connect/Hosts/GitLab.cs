using System.Globalization;
using System.Text.Json;
using Diffra.Reports;
using Diffra.RootFile;

namespace Diffra.Connect.Hosts;

/// <summary>GitLab CI/CD, hosted or self-managed.</summary>
public sealed class GitLabCi() : CiHost("gitlab")
{
    public override string JobsNeed => "GITLAB_TOKEN with read_api";

    public override bool Detects(Variables variables) => variables?["GITLAB_CI"] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return new CiContext(Name)
        {
            Commit = variables["CI_COMMIT_SHA"],

            // Set only when the pipeline tests the merged result.
            Head = variables["CI_MERGE_REQUEST_SOURCE_BRANCH_SHA"],
            TargetBranch = variables["CI_MERGE_REQUEST_TARGET_BRANCH_NAME"],
            Branch = variables.Any("CI_MERGE_REQUEST_SOURCE_BRANCH_NAME", "CI_COMMIT_BRANCH"),
            DefaultBranch = variables["CI_DEFAULT_BRANCH"],
            PullRequest = variables.Whole("CI_MERGE_REQUEST_IID"),
            Repository = variables["CI_PROJECT_PATH"],
            Workflow = Path.GetFileName(variables["CI_CONFIG_PATH"] ?? ".gitlab-ci.yml"),
            Job = variables["CI_JOB_NAME"],
            Run = variables["CI_PIPELINE_ID"],
            RunUrl = variables["CI_PIPELINE_URL"],
            Fork = variables["CI_MERGE_REQUEST_SOURCE_PROJECT_ID"] is { } source && source != variables["CI_MERGE_REQUEST_PROJECT_ID"],
        };
    }

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context.Repository is null || context.Run is null)
        {
            return null;
        }

        var api = GitLabMergeRequests.For(variables, client, variables["GITLAB_TOKEN"] ?? throw new ApiException("gitlab needs a credential in GITLAB_TOKEN to read the pipeline's jobs."));
        var jobs = (await api.Pages($"projects/{Uri.EscapeDataString(context.Repository)}/pipelines/{context.Run}/jobs").ConfigureAwait(false)).OrderBy(job => job.GetProperty("id").GetInt64()).ToList();

        // A job without needs waits for every job of the stage before. Jobs are made in the order of their stages.
        var stages = jobs.Select(job => GitHubActions.Text(job, "stage") ?? string.Empty).Distinct().ToList();
        var stated = Needs(variables.File(Path.Combine(variables["CI_PROJECT_DIR"] ?? string.Empty, variables["CI_CONFIG_PATH"] ?? ".gitlab-ci.yml")));
        return new CiRun(1, Name,
        [
            .. jobs.Select(job =>
            {
                var name = GitHubActions.Text(job, "name") ?? "job";
                var stage = stages.IndexOf(GitHubActions.Text(job, "stage") ?? string.Empty);
                var before = jobs.Where(other => stage > 0 && GitHubActions.Text(other, "stage") == stages[stage - 1]).Select(other => GitHubActions.Text(other, "name")!).Distinct();
                return new CiJob(name)
                {
                    Id = name,
                    Needs = stated.GetValueOrDefault(name) ?? [.. before],
                    CreatedAt = GitHubActions.Time(job, "created_at"),
                    StartedAt = GitHubActions.Time(job, "started_at"),
                    CompletedAt = GitHubActions.Time(job, "finished_at"),
                    Conclusion = GitHubActions.Text(job, "status") switch { "success" => "success", "failed" => "failure", "canceled" => "cancelled", "skipped" or "manual" => "skipped", _ => null },
                };
            }),
        ]) { Run = context.Run, Url = context.RunUrl, Attempt = context.Attempt, CreatedAt = variables["CI_PIPELINE_CREATED_AT"] is { } created && DateTimeOffset.TryParse(created, CultureInfo.InvariantCulture, out var time) ? time : null };
    }

    // The needs the file itself states. What an include or a template adds is not read, so the stage order is used for it.
    private static Dictionary<string, IReadOnlyList<string>> Needs(string? text)
    {
        var found = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (text is null)
        {
            return found;
        }

        try
        {
            using var document = YamlJson.Convert(System.Text.Encoding.UTF8.GetBytes(text));
            foreach (var job in document.RootElement.EnumerateArray().Where(root => root.ValueKind == JsonValueKind.Object).SelectMany(root => root.EnumerateObject()))
            {
                if (GitHubActions.Member(job.Value, "needs") is { ValueKind: JsonValueKind.Array } needs)
                {
                    found[job.Name] = [.. needs.EnumerateArray().Select(need => need.ValueKind == JsonValueKind.String ? need.GetString() : GitHubActions.Text(need, "job")).OfType<string>()];
                }
            }
        }
        catch (InvalidDataException)
        {
            // A file with GitLab's own tags may not be readable; the stages still give an order.
        }

        return found;
    }
}

/// <summary>GitLab's merge request notes and commit statuses.</summary>
public sealed class GitLabMergeRequests() : CodeHost("gitlab")
{
    public override IReadOnlyList<string> Tokens { get; } = ["GITLAB_TOKEN"];

    internal static Api For(Variables variables, HttpClient client, string token) => new(client, variables["CI_API_V4_URL"] ?? "https://gitlab.com/api/v4", Api.Header("PRIVATE-TOKEN", token));

    public override string? GitAuthorization(Variables variables) => BasicFor(variables, "oauth2");

    public override async Task<string?> Comment(CiContext context, Variables variables, HttpClient client, string body, bool create)
    {
        ArgumentNullException.ThrowIfNull(context);
        var api = For(variables, client, Token(variables));
        var notes = $"projects/{Uri.EscapeDataString(Need(context.Repository, "which project this is"))}/merge_requests/{Number(context)}/notes";
        var me = GitHubActions.Member(await api.Get("user").ConfigureAwait(false), "id");
        var earlier = (await api.Pages(notes + "?order_by=created_at&sort=asc").ConfigureAwait(false)).LastOrDefault(note =>
            GitHubActions.Text(note, "body")?.StartsWith(CommentReport.Marker, StringComparison.Ordinal) == true
            && GitHubActions.Member(GitHubActions.Member(note, "author"), "id").ToString() == me.ToString());
        if (earlier.ValueKind == JsonValueKind.Object)
        {
            await api.Put($"{notes}/{earlier.GetProperty("id")}", new { body }).ConfigureAwait(false);
            return Address(variables, context, earlier);
        }

        return create ? Address(variables, context, await api.Post(notes, new { body }).ConfigureAwait(false)) : null;
    }

    public override async Task Check(CiContext context, Variables variables, HttpClient client, CheckState state, string title, string? link)
    {
        ArgumentNullException.ThrowIfNull(context);
        await For(variables, client, Token(variables)).Post($"projects/{Uri.EscapeDataString(Need(context.Repository, "which project this is"))}/statuses/{Need(context.Head ?? context.Commit, "which commit this is")}", new
        {
            state = state == CheckState.Failure ? "failed" : "success",
            name = "diffra",
            description = title.Length > 255 ? title[..255] : title,
            target_url = link,
            pipeline_id = context.Host == "gitlab" && long.TryParse(context.Run, NumberStyles.None, CultureInfo.InvariantCulture, out var pipeline) ? pipeline : (long?)null,
        }).ConfigureAwait(false);
    }

    private static string Address(Variables variables, CiContext context, JsonElement note) => $"{variables["CI_SERVER_URL"] ?? "https://gitlab.com"}/{context.Repository}/-/merge_requests/{context.PullRequest}#note_{GitHubActions.Member(note, "id")}";
}
