using System.Globalization;
using System.Text.Json;

namespace Diffra.Connect.Hosts;

/// <summary>Jenkins, with what its Git and Pipeline plugins set. Stages are read through Pipeline: Stage View.</summary>
public sealed class Jenkins() : CiHost("jenkins")
{
    public override string JobsNeed => "JENKINS_USER and JENKINS_TOKEN, and the Pipeline: Stage View plugin";

    public override bool Detects(Variables variables) => variables?["JENKINS_URL"] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var branch = variables.Any("CHANGE_BRANCH", "BRANCH_NAME") ?? variables["GIT_BRANCH"]?.Split('/', 2)[^1];
        return new CiContext(Name)
        {
            Commit = variables["GIT_COMMIT"],
            TargetBranch = variables["CHANGE_TARGET"],
            Branch = branch,
            DefaultBranch = variables.Is("BRANCH_IS_PRIMARY", "true") ? branch : null,
            PullRequest = variables.Whole("CHANGE_ID"),

            // A multibranch job's name ends with the branch, which would make every branch its own workflow.
            Workflow = variables["BRANCH_NAME"] is not null && variables["JOB_NAME"]?.LastIndexOf('/') is > 0 and var end ? variables["JOB_NAME"]![..end] : variables["JOB_NAME"],
            Job = variables.Any("STAGE_NAME", "JOB_BASE_NAME"),
            Run = variables["BUILD_NUMBER"],
            RunUrl = variables["BUILD_URL"],
            Fork = variables["CHANGE_FORK"] is not null,
        };
    }

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context.RunUrl is null)
        {
            return null;
        }

        var (user, token) = (variables["JENKINS_USER"], variables["JENKINS_TOKEN"]);
        var api = user is null || token is null ? throw new ApiException("jenkins needs a credential in JENKINS_USER and JENKINS_TOKEN.") : new Api(client, context.RunUrl, Api.Header("Authorization", Api.BasicValue(user, token)));
        var run = await api.Get("wfapi/describe").ConfigureAwait(false);
        string? before = null;
        var jobs = new List<CiJob>();
        foreach (var stage in run.GetProperty("stages").EnumerateArray())
        {
            // Stages run one after another; branches of a parallel stage are inside it and not in this list.
            var name = GitHubActions.Text(stage, "name") ?? "stage";
            var start = DateTimeOffset.FromUnixTimeMilliseconds(stage.GetProperty("startTimeMillis").GetInt64());
            var status = GitHubActions.Text(stage, "status");
            jobs.Add(new CiJob(name)
            {
                Id = name,
                Needs = before is null ? [] : [before],
                StartedAt = start,
                CompletedAt = status is "IN_PROGRESS" or "PAUSED_PENDING_INPUT" ? null : start.AddMilliseconds(stage.GetProperty("durationMillis").GetInt64()),
                Conclusion = status switch { "SUCCESS" => "success", "FAILED" or "UNSTABLE" => "failure", "ABORTED" => "cancelled", "NOT_EXECUTED" => "skipped", _ => null },
            });
            before = name;
        }

        return new CiRun(1, Name, jobs) { Run = context.Run, Url = context.RunUrl, CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(run.GetProperty("startTimeMillis").GetInt64()) };
    }
}

/// <summary>CircleCI.</summary>
public sealed class CircleCi() : CiHost("circleci")
{
    public override string JobsNeed => "CIRCLE_TOKEN";

    public override bool Detects(Variables variables) => variables?["CIRCLECI"] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return new CiContext(Name)
        {
            Commit = variables["CIRCLE_SHA1"],
            Branch = variables["CIRCLE_BRANCH"],

            // The variable holds the pull request's address.
            PullRequest = int.TryParse(variables["CIRCLE_PULL_REQUEST"]?.Split('/')[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null,
            Repository = variables["CIRCLE_PROJECT_USERNAME"] is { } owner && variables["CIRCLE_PROJECT_REPONAME"] is { } name ? $"{owner}/{name}" : null,
            Workflow = "config.yml",
            Job = variables["CIRCLE_JOB"] is { } job ? variables["CIRCLE_NODE_TOTAL"] is null or "1" ? job : $"{job} {variables["CIRCLE_NODE_INDEX"]}" : null,
            Run = variables["CIRCLE_WORKFLOW_ID"],
            RunUrl = variables["CIRCLE_BUILD_URL"],
            Fork = variables["CIRCLE_PR_REPONAME"] is not null,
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

        var api = new Api(client, "https://circleci.com/api/v2", Api.Header("Circle-Token", variables["CIRCLE_TOKEN"] ?? throw new ApiException("circleci needs a credential in CIRCLE_TOKEN.")));
        var jobs = (await api.Get($"workflow/{context.Run}/job").ConfigureAwait(false)).GetProperty("items").EnumerateArray().ToList();
        var names = jobs.Where(job => GitHubActions.Text(job, "id") is not null).ToDictionary(job => GitHubActions.Text(job, "id")!, job => GitHubActions.Text(job, "name") ?? "job", StringComparer.Ordinal);
        return new CiRun(1, Name,
        [
            .. jobs.Select(job => new CiJob(GitHubActions.Text(job, "name") ?? "job")
            {
                Id = GitHubActions.Text(job, "name"),
                Needs = GitHubActions.Member(job, "dependencies") is { ValueKind: JsonValueKind.Array } needs ? [.. needs.EnumerateArray().Select(need => names.GetValueOrDefault(need.GetString() ?? string.Empty)).OfType<string>()] : [],
                StartedAt = GitHubActions.Time(job, "started_at"),
                CompletedAt = GitHubActions.Time(job, "stopped_at"),
                Conclusion = GitHubActions.Text(job, "status") switch { "success" => "success", "failed" or "infrastructure_fail" or "timedout" or "terminated-unknown" => "failure", "canceled" => "cancelled", "not_run" or "unauthorized" => "skipped", _ => null },
            }),
        ]) { Run = context.Run, Url = context.RunUrl };
    }
}

/// <summary>Buildkite.</summary>
public sealed class Buildkite() : CiHost("buildkite")
{
    public override string JobsNeed => "BUILDKITE_API_TOKEN with read_builds";

    public override bool Detects(Variables variables) => variables?["BUILDKITE"] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return new CiContext(Name)
        {
            Commit = variables["BUILDKITE_COMMIT"],
            TargetBranch = variables["BUILDKITE_PULL_REQUEST_BASE_BRANCH"],
            Branch = variables["BUILDKITE_TAG"] is null ? variables["BUILDKITE_BRANCH"] : null,
            DefaultBranch = variables["BUILDKITE_PIPELINE_DEFAULT_BRANCH"],
            PullRequest = variables.Whole("BUILDKITE_PULL_REQUEST"),
            Workflow = variables["BUILDKITE_PIPELINE_SLUG"],
            Job = variables.Any("BUILDKITE_STEP_KEY", "BUILDKITE_LABEL") is { } step ? step + (variables["BUILDKITE_PARALLEL_JOB"] is { } index ? " " + index : string.Empty) : null,
            Attempt = (variables.Whole("BUILDKITE_RETRY_COUNT") ?? 0) + 1,
            Run = variables["BUILDKITE_BUILD_NUMBER"],
            RunUrl = variables["BUILDKITE_BUILD_URL"],
        };
    }

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context.Run is null || variables["BUILDKITE_ORGANIZATION_SLUG"] is not { } organization)
        {
            return null;
        }

        var api = new Api(client, "https://api.buildkite.com/v2", Api.Bearer(variables["BUILDKITE_API_TOKEN"] ?? throw new ApiException("buildkite needs a credential in BUILDKITE_API_TOKEN.")));
        var build = await api.Get($"organizations/{organization}/pipelines/{context.Workflow}/builds/{context.Run}").ConfigureAwait(false);
        return new CiRun(1, Name,
        [
            .. build.GetProperty("jobs").EnumerateArray().Where(job => GitHubActions.Text(job, "type") == "script").Select(job => new CiJob(GitHubActions.Text(job, "name") ?? GitHubActions.Text(job, "step_key") ?? "job")
            {
                Id = GitHubActions.Text(job, "step_key"),
                CreatedAt = GitHubActions.Time(job, "runnable_at") ?? GitHubActions.Time(job, "created_at"),
                StartedAt = GitHubActions.Time(job, "started_at"),
                CompletedAt = GitHubActions.Time(job, "finished_at"),
                Conclusion = GitHubActions.Text(job, "state") switch { "passed" => "success", "failed" or "broken" => "failure", "timed_out" => "timed_out", "canceled" => "cancelled", "skipped" => "skipped", _ => null },
            }),
        ]) { Run = context.Run, Url = context.RunUrl, CreatedAt = GitHubActions.Time(build, "created_at") };
    }
}

/// <summary>Drone.</summary>
public sealed class Drone() : CiHost("drone")
{
    public override string JobsNeed => "DRONE_TOKEN";

    public override bool Detects(Variables variables) => variables?["DRONE"] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var number = variables.Whole("DRONE_PULL_REQUEST");
        return new CiContext(Name)
        {
            Commit = variables["DRONE_COMMIT_SHA"],
            TargetBranch = number is null ? null : variables["DRONE_TARGET_BRANCH"],
            Branch = number is null ? variables["DRONE_BRANCH"] : variables["DRONE_SOURCE_BRANCH"],
            DefaultBranch = variables["DRONE_REPO_BRANCH"],
            PullRequest = number,
            Repository = variables["DRONE_REPO"],
            Workflow = ".drone.yml",
            Job = variables["DRONE_STAGE_NAME"],
            Run = variables["DRONE_BUILD_NUMBER"],
            RunUrl = variables["DRONE_BUILD_LINK"],
        };
    }

    public override async Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(variables);
        if (context.Run is null || context.Repository is null || variables["DRONE_SYSTEM_HOST"] is not { } host)
        {
            return null;
        }

        var api = new Api(client, $"{variables["DRONE_SYSTEM_PROTO"] ?? "https"}://{host}/api", Api.Bearer(variables["DRONE_TOKEN"] ?? throw new ApiException("drone needs a credential in DRONE_TOKEN.")));
        var build = await api.Get($"repos/{context.Repository}/builds/{context.Run}").ConfigureAwait(false);
        return new CiRun(1, Name,
        [
            .. build.GetProperty("stages").EnumerateArray().Select(stage => new CiJob(GitHubActions.Text(stage, "name") ?? "stage")
            {
                Id = GitHubActions.Text(stage, "name"),
                Needs = GitHubActions.Member(stage, "depends_on") is { ValueKind: JsonValueKind.Array } needs ? [.. needs.EnumerateArray().Select(need => need.GetString()!)] : [],
                CreatedAt = Seconds(stage, "created"),
                StartedAt = Seconds(stage, "started"),
                CompletedAt = Seconds(stage, "stopped"),
                Conclusion = GitHubActions.Text(stage, "status") switch { "success" => "success", "failure" or "error" => "failure", "killed" => "cancelled", "skipped" => "skipped", _ => null },
            }),
        ]) { Run = context.Run, Url = context.RunUrl, CreatedAt = Seconds(build, "created") };
    }

    private static DateTimeOffset? Seconds(JsonElement element, string name) => GitHubActions.Member(element, name) is { ValueKind: JsonValueKind.Number } value && value.GetInt64() is > 0 and var seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
}

/// <summary>Woodpecker, which names some variables as GitLab does.</summary>
public sealed class Woodpecker() : CiHost("woodpecker")
{
    public override bool Detects(Variables variables) => variables is not null && (variables.Is("CI", "woodpecker") || variables.Is("CI_SYSTEM_NAME", "woodpecker"));

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        var number = variables.Whole("CI_COMMIT_PULL_REQUEST");
        return new CiContext(Name)
        {
            Commit = variables["CI_COMMIT_SHA"],
            TargetBranch = number is null ? null : variables["CI_COMMIT_TARGET_BRANCH"],
            Branch = number is null ? variables["CI_COMMIT_BRANCH"] : variables["CI_COMMIT_SOURCE_BRANCH"],
            DefaultBranch = variables["CI_REPO_DEFAULT_BRANCH"],
            PullRequest = number,
            Repository = variables["CI_REPO"],
            Workflow = variables["CI_WORKFLOW_NAME"],
            Job = variables["CI_WORKFLOW_NAME"],
            Run = variables["CI_PIPELINE_NUMBER"],
            RunUrl = variables["CI_PIPELINE_URL"],
        };
    }
}

/// <summary>
/// A CI host whose variables say enough and whose jobs are not read. Each member names the variable that holds it, so
/// that a host is one line of data.
/// </summary>
public sealed class VariableHost : CiHost
{
    private readonly string detect;
    private readonly string commit;

    private VariableHost(string name, string detect, string commit) : base(name) => (this.detect, this.commit) = (detect, commit);

    public static IReadOnlyList<VariableHost> All { get; } =
    [
        new("teamcity", "TEAMCITY_VERSION", "BUILD_VCS_NUMBER") { Job = "TEAMCITY_BUILDCONF_NAME", Workflow = "TEAMCITY_BUILDCONF_NAME", Run = "BUILD_NUMBER", Url = "BUILD_URL" },
        new("travis", "TRAVIS", "TRAVIS_COMMIT") { Branch = "TRAVIS_BRANCH", Request = "TRAVIS_PULL_REQUEST", Head = "TRAVIS_PULL_REQUEST_SHA", Target = "TRAVIS_BRANCH", Source = "TRAVIS_PULL_REQUEST_BRANCH", Repository = "TRAVIS_REPO_SLUG", Job = "TRAVIS_JOB_NAME", Run = "TRAVIS_BUILD_NUMBER", Url = "TRAVIS_BUILD_WEB_URL" },
        new("appveyor", "APPVEYOR", "APPVEYOR_REPO_COMMIT") { Branch = "APPVEYOR_REPO_BRANCH", Request = "APPVEYOR_PULL_REQUEST_NUMBER", Head = "APPVEYOR_PULL_REQUEST_HEAD_COMMIT", Target = "APPVEYOR_REPO_BRANCH", Source = "APPVEYOR_PULL_REQUEST_HEAD_REPO_BRANCH", Repository = "APPVEYOR_REPO_NAME", Job = "APPVEYOR_JOB_NAME", Run = "APPVEYOR_BUILD_NUMBER" },
        new("semaphore", "SEMAPHORE", "SEMAPHORE_GIT_SHA") { Branch = "SEMAPHORE_GIT_BRANCH", Request = "SEMAPHORE_GIT_PR_NUMBER", Head = "SEMAPHORE_GIT_PR_SHA", Target = "SEMAPHORE_GIT_BRANCH", Source = "SEMAPHORE_GIT_PR_BRANCH", Repository = "SEMAPHORE_GIT_REPO_SLUG", Job = "SEMAPHORE_JOB_NAME", Workflow = "SEMAPHORE_PROJECT_NAME", Run = "SEMAPHORE_WORKFLOW_NUMBER" },
        new("cirrus", "CIRRUS_CI", "CIRRUS_CHANGE_IN_REPO") { Branch = "CIRRUS_BRANCH", Default = "CIRRUS_DEFAULT_BRANCH", Request = "CIRRUS_PR", Target = "CIRRUS_BASE_BRANCH", Repository = "CIRRUS_REPO_FULL_NAME", Job = "CIRRUS_TASK_NAME", Run = "CIRRUS_BUILD_ID" },
        new("bitrise", "BITRISE_IO", "BITRISE_GIT_COMMIT") { Branch = "BITRISE_GIT_BRANCH", Request = "BITRISE_PULL_REQUEST", Target = "BITRISEIO_GIT_BRANCH_DEST", Job = "BITRISE_TRIGGERED_WORKFLOW_ID", Workflow = "BITRISE_TRIGGERED_WORKFLOW_ID", Run = "BITRISE_BUILD_NUMBER", Url = "BITRISE_BUILD_URL" },
        new("codefresh", "CF_BUILD_ID", "CF_REVISION") { Branch = "CF_BRANCH", Request = "CF_PULL_REQUEST_NUMBER", Target = "CF_PULL_REQUEST_TARGET", Job = "CF_STEP_NAME", Workflow = "CF_PIPELINE_NAME", Run = "CF_BUILD_ID", Url = "CF_BUILD_URL" },
        new("codebuild", "CODEBUILD_BUILD_ID", "CODEBUILD_RESOLVED_SOURCE_VERSION") { Branch = "CODEBUILD_WEBHOOK_HEAD_REF", Target = "CODEBUILD_WEBHOOK_BASE_REF", Job = "CODEBUILD_BATCH_BUILD_IDENTIFIER", Run = "CODEBUILD_BUILD_ID", Url = "CODEBUILD_PUBLIC_BUILD_URL" },
        new("gocd", "GO_SERVER_URL", "GO_REVISION") { Job = "GO_JOB_NAME", Workflow = "GO_PIPELINE_NAME", Run = "GO_PIPELINE_COUNTER", Attempt = "GO_STAGE_COUNTER" },
        new("harness", "HARNESS_BUILD_ID", "DRONE_COMMIT_SHA") { Job = "HARNESS_STAGE_ID", Workflow = "HARNESS_PIPELINE_ID", Run = "HARNESS_BUILD_ID" },
    ];

    private string? Head { get; init; }

    private string? Branch { get; init; }

    private string? Default { get; init; }

    private string? Request { get; init; }

    private string? Target { get; init; }

    private string? Source { get; init; }

    private string? Repository { get; init; }

    private string? Job { get; init; }

    private string? Workflow { get; init; }

    private string? Run { get; init; }

    private string? Url { get; init; }

    private string? Attempt { get; init; }

    public override bool Detects(Variables variables) => variables?[detect] is not null;

    public override CiContext Read(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        string? Value(string? name) => name is null ? null : variables[name];
        static string? Short(string? reference) => reference?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? reference["refs/heads/".Length..] : reference;
        var number = Request is null ? null : variables.Whole(Request);
        return new CiContext(Name)
        {
            Commit = variables[commit],
            Head = number is null ? null : Value(Head),
            Branch = Short(number is null ? Value(Branch) : Value(Source) ?? (Target == Branch ? null : Value(Branch))),
            DefaultBranch = Value(Default),
            PullRequest = number,

            // Some hosts keep the target in the same variable as a push's branch.
            TargetBranch = number is null && (Request is not null || Value(Target) is null) ? null : Short(Value(Target)),
            Repository = Value(Repository),
            Job = Value(Job) ?? Name,
            Workflow = Value(Workflow),
            Run = Value(Run),
            RunUrl = Value(Url),
            Attempt = Attempt is null ? 1 : variables.Whole(Attempt) ?? 1,
        };
    }
}
