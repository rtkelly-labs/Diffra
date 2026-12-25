using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.Converters;
using Diffra.Reports;
using Diffra.RootFile;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>Every CI host and code host other than GitHub, against answers shaped as their documentation gives them.</summary>
public static partial class HostTests
{
    private static readonly string Commit = new('a', 40);
    private static readonly string Head = new('b', 40);

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("hosts")
            .Test("every CI host is recognised by its own variables", Recognised)
            .Test("every CI host is on the page", Documented)
            .Test("GitLab: merge request, jobs, note and status", GitLab)
            .Test("Azure DevOps: pull request, timeline, thread and status", Azure)
            .Test("Bitbucket: pull request, steps, comment and status", Bitbucket)
            .Test("Gitea: jobs, comment and status", Gitea)
            .Test("Jenkins stages", Jenkins)
            .Test("CircleCI jobs", CircleCi)
            .Test("Buildkite jobs", Buildkite)
            .Test("Drone stages", Drone)
            .Test("a CI host without a code host finds it from the remote", Remotes)
            .Test("a comment without HTML keeps its text", WithoutHtml)
            .Test("the example configurations are readable and name real commands", Examples);
    }

    // Each row: the host, its variables, and commit, branch, target, pull request, workflow, job, run.
    private static readonly (string Host, string Variables, string Expected)[] Rows =
    [
        ("github", "GITHUB_ACTIONS=true GITHUB_SHA=C GITHUB_REF_NAME=main GITHUB_REF_TYPE=branch GITHUB_JOB=j GITHUB_RUN_ID=7", "C main - - - j 7"),
        ("gitea", "GITEA_ACTIONS=true GITHUB_ACTIONS=true GITHUB_SHA=C GITHUB_REF_NAME=main GITHUB_REF_TYPE=branch GITHUB_JOB=j GITHUB_RUN_ID=7", "C main - - - j 7"),
        ("gitlab", "GITLAB_CI=true CI_COMMIT_SHA=C CI_COMMIT_BRANCH=main CI_JOB_NAME=j CI_PIPELINE_ID=7", "C main - - .gitlab-ci.yml j 7"),
        ("woodpecker", "CI=woodpecker CI_COMMIT_SHA=C CI_COMMIT_PULL_REQUEST=5 CI_COMMIT_SOURCE_BRANCH=f CI_COMMIT_TARGET_BRANCH=main CI_WORKFLOW_NAME=w CI_PIPELINE_NUMBER=7", "C f main 5 w w 7"),
        ("azure-devops", "TF_BUILD=True BUILD_SOURCEVERSION=C BUILD_SOURCEBRANCH=refs/heads/main BUILD_DEFINITIONNAME=w SYSTEM_JOBNAME=j BUILD_BUILDID=7", "C main - - w j 7"),
        ("bitbucket", "BITBUCKET_BUILD_NUMBER=7 BITBUCKET_COMMIT=C BITBUCKET_BRANCH=f BITBUCKET_PR_ID=5 BITBUCKET_PR_DESTINATION_BRANCH=main BITBUCKET_STEP_UUID={j}", "C f main 5 bitbucket-pipelines.yml j 7"),
        ("jenkins", "JENKINS_URL=u GIT_COMMIT=C CHANGE_BRANCH=f BRANCH_NAME=PR-5 CHANGE_ID=5 CHANGE_TARGET=main JOB_NAME=o/r/PR-5 STAGE_NAME=j BUILD_NUMBER=7", "C f main 5 o/r j 7"),
        ("circleci", "CIRCLECI=true CIRCLE_SHA1=C CIRCLE_BRANCH=f CIRCLE_PULL_REQUEST=https://github.com/o/r/pull/5 CIRCLE_JOB=j CIRCLE_NODE_TOTAL=2 CIRCLE_NODE_INDEX=1 CIRCLE_WORKFLOW_ID=7", "C f - 5 config.yml j_1 7"),
        ("buildkite", "BUILDKITE=true BUILDKITE_COMMIT=C BUILDKITE_BRANCH=main BUILDKITE_PULL_REQUEST=false BUILDKITE_PIPELINE_SLUG=w BUILDKITE_STEP_KEY=j BUILDKITE_BUILD_NUMBER=7", "C main - - w j 7"),
        ("drone", "DRONE=true DRONE_COMMIT_SHA=C DRONE_PULL_REQUEST=5 DRONE_SOURCE_BRANCH=f DRONE_TARGET_BRANCH=main DRONE_STAGE_NAME=j DRONE_BUILD_NUMBER=7", "C f main 5 .drone.yml j 7"),
        ("teamcity", "TEAMCITY_VERSION=1 BUILD_VCS_NUMBER=C TEAMCITY_BUILDCONF_NAME=w BUILD_NUMBER=7", "C - - - w w 7"),
        ("travis", "TRAVIS=true TRAVIS_COMMIT=C TRAVIS_BRANCH=main TRAVIS_PULL_REQUEST=5 TRAVIS_PULL_REQUEST_BRANCH=f TRAVIS_JOB_NAME=j TRAVIS_BUILD_NUMBER=7", "C f main 5 - j 7"),
        ("appveyor", "APPVEYOR=True APPVEYOR_REPO_COMMIT=C APPVEYOR_REPO_BRANCH=main APPVEYOR_JOB_NAME=j APPVEYOR_BUILD_NUMBER=7", "C main - - - j 7"),
        ("semaphore", "SEMAPHORE=true SEMAPHORE_GIT_SHA=C SEMAPHORE_GIT_BRANCH=main SEMAPHORE_GIT_PR_NUMBER=5 SEMAPHORE_GIT_PR_BRANCH=f SEMAPHORE_JOB_NAME=j SEMAPHORE_PROJECT_NAME=w SEMAPHORE_WORKFLOW_NUMBER=7", "C f main 5 w j 7"),
        ("cirrus", "CIRRUS_CI=true CIRRUS_CHANGE_IN_REPO=C CIRRUS_BRANCH=main CIRRUS_TASK_NAME=j CIRRUS_BUILD_ID=7", "C main - - - j 7"),
        ("bitrise", "BITRISE_IO=true BITRISE_GIT_COMMIT=C BITRISE_GIT_BRANCH=f BITRISE_PULL_REQUEST=5 BITRISEIO_GIT_BRANCH_DEST=main BITRISE_TRIGGERED_WORKFLOW_ID=w BITRISE_BUILD_NUMBER=7", "C f main 5 w w 7"),
        ("codefresh", "CF_BUILD_ID=7 CF_REVISION=C CF_BRANCH=main CF_STEP_NAME=j CF_PIPELINE_NAME=w", "C main - - w j 7"),
        ("codebuild", "CODEBUILD_BUILD_ID=7 CODEBUILD_RESOLVED_SOURCE_VERSION=C CODEBUILD_WEBHOOK_HEAD_REF=refs/heads/f CODEBUILD_WEBHOOK_BASE_REF=refs/heads/main", "C f main - - codebuild 7"),
        ("gocd", "GO_SERVER_URL=u GO_REVISION=C GO_JOB_NAME=j GO_PIPELINE_NAME=w GO_PIPELINE_COUNTER=7", "C - - - w j 7"),
        ("harness", "HARNESS_BUILD_ID=7 DRONE_COMMIT_SHA=C HARNESS_STAGE_ID=j HARNESS_PIPELINE_ID=w", "C - - - w j 7"),
    ];

    private static void Recognised()
    {
        foreach (var (name, set, expected) in Rows)
        {
            var variables = new Variables(Pairs(set));
            var host = HostList.FindCi(null, variables);
            Check.Equal(name, host?.Name);
            var read = host!.Read(variables);
            string?[] parts = [read.Commit, read.Branch, read.TargetBranch, read.PullRequest?.ToString(System.Globalization.CultureInfo.InvariantCulture), read.Workflow, read.Job?.Replace(' ', '_'), read.Run];
            Check.Equal(expected, string.Join(' ', parts.Select(part => part ?? "-")), name);
        }

        Check.Equal(string.Join(' ', HostList.Ci.Select(host => host.Name).Order()), string.Join(' ', Rows.Select(row => row.Host).Order()), "every host has a row here");
        Check.Equal(null, HostList.FindCi(null, new Variables(new Dictionary<string, string>())));
    }

    private static void Documented()
    {
        var page = File.ReadAllText(Path.Combine(TemporaryFolder.Repository(), "docs/ci-hosts.md"));
        foreach (var name in HostList.Ci.Select(host => host.Name).Concat(HostList.Code.Select(host => host.Name)))
        {
            Check.Contains($"`{name}`", page);
        }
    }

    private static void GitLab()
    {
        using var bench = On($"GITLAB_CI=true CI_API_V4_URL=https://gitlab.example.com/api/v4 CI_SERVER_URL=https://gitlab.example.com CI_PROJECT_PATH=g/s/r CI_COMMIT_SHA={Commit} CI_MERGE_REQUEST_IID=5 CI_MERGE_REQUEST_SOURCE_BRANCH_SHA={Head} CI_PIPELINE_ID=7 GITLAB_TOKEN=secret");
        bench.Variables["CI_PROJECT_DIR"] = bench.Root;
        bench.Write(".gitlab-ci.yml", "late: { stage: test, needs: [a] }\n");
        const string project = "/api/v4/projects/g%2Fs%2Fr";
        bench.Service
            .On($"GET {project}/pipelines/7/jobs", """
                [{"id":1,"name":"a","stage":"build","status":"success","created_at":"2026-01-01T00:00:00Z","started_at":"2026-01-01T00:00:00Z","finished_at":"2026-01-01T00:01:00Z"},
                 {"id":2,"name":"b","stage":"build","status":"success","created_at":"2026-01-01T00:00:00Z","started_at":"2026-01-01T00:00:00Z","finished_at":"2026-01-01T00:00:10Z"},
                 {"id":3,"name":"c","stage":"test","status":"failed","created_at":"2026-01-01T00:00:00Z","started_at":"2026-01-01T00:01:00Z","finished_at":"2026-01-01T00:01:30Z"},
                 {"id":4,"name":"late","stage":"test","status":"running","created_at":"2026-01-01T00:00:00Z","started_at":"2026-01-01T00:01:00Z","finished_at":null}]
                """)
            .On("GET /api/v4/user", """{"id":9}""")
            .On($"GET {project}/merge_requests/5/notes", (200, "[]"), (200, """[{"id":1,"body":"<!-- diffra -->","author":{"id":9}},{"id":2,"body":"<!-- diffra -->","author":{"id":8}}]"""))
            .On($"POST {project}/merge_requests/5/notes", (201, """{"id":1}"""))
            .On($"PUT {project}/merge_requests/5/notes/1", """{"id":1}""")
            .On($"POST {project}/statuses/{Head}", (201, "{}"));
        Check.Equal("a: b: c:a,b late:a", Jobs(bench));
        Check.Equal("secret", bench.Service.Requests[0].Headers["PRIVATE-TOKEN"]);
        Twice(bench, "https://gitlab.example.com/g/s/r/-/merge_requests/5#note_1", "PUT");
        Status(bench, "state", "failed");
    }

    private static void Azure()
    {
        using var bench = On($"TF_BUILD=True SYSTEM_COLLECTIONURI=https://dev.azure.com/org/ SYSTEM_TEAMPROJECT=proj BUILD_BUILDID=7 BUILD_REPOSITORY_ID=id BUILD_REPOSITORY_URI=https://dev.azure.com/org/proj/_git/r BUILD_SOURCEVERSION={Commit} SYSTEM_PULLREQUEST_PULLREQUESTID=5 SYSTEM_ACCESSTOKEN=secret");
        const string git = "/org/proj/_apis/git/repositories/id/pullRequests/5";
        bench.Service
            .On("GET /org/proj/_apis/build/builds/7/timeline", """
                {"records":[{"type":"Stage","name":"s"},{"type":"Job","name":"a","startTime":"2026-01-01T00:00:00Z","finishTime":"2026-01-01T00:01:00Z","result":"succeeded"}]}
                """)
            .On($"GET {git}/threads", (200, """{"value":[]}"""), (200, """{"value":[{"id":3,"properties":{"Diffra":{"$value":"1"}},"comments":[{"id":1}]},{"id":4,"comments":[{"id":1,"content":"<!-- diffra -->"}]}]}"""))
            .On($"POST {git}/threads", """{"id":3}""")
            .On($"PATCH {git}/threads/3/comments/1", "{}")
            .On($"POST {git}/statuses", "{}");
        Check.Equal("a:", Jobs(bench));
        Check.Equal("Bearer secret", bench.Service.Requests[0].Headers["Authorization"]);
        Twice(bench, "https://dev.azure.com/org/proj/_git/r/pullrequest/5", "PATCH");
        Status(bench, "state", "failed");
    }

    private static void Bitbucket()
    {
        using var bench = On($"BITBUCKET_BUILD_NUMBER=7 BITBUCKET_PIPELINE_UUID=u BITBUCKET_REPO_FULL_NAME=o/r BITBUCKET_COMMIT={Commit} BITBUCKET_PR_ID=5 BITBUCKET_TOKEN=secret");
        const string comments = "/2.0/repositories/o/r/pullrequests/5/comments";
        const string link = """{"links":{"html":{"href":"https://bitbucket.org/c"}}}""";
        bench.Service
            .On("GET /2.0/repositories/o/r/pipelines/u/steps/", """{"values":[{"name":"a","started_on":"2026-01-01T00:00:00Z","completed_on":"2026-01-01T00:01:00Z","state":{"result":{"name":"SUCCESSFUL"}}}]}""")
            .On("GET " + comments, (200, """{"values":[]}"""), (200, """{"values":[{"id":1,"content":{"raw":"[//]: # (diffra)"}},{"id":2,"content":{"raw":"[//]: # (diffra)"}}]}"""))
            .On("POST " + comments, (201, link))
            .On($"PUT {comments}/2", (403, "{}"))
            .On($"PUT {comments}/1", link)
            .On($"POST /2.0/repositories/o/r/commit/{Commit}/statuses/build", (201, "{}"));
        Check.Equal("a:", Jobs(bench));
        Twice(bench, "https://bitbucket.org/c", "PUT");
        Check.Absent("<details>", bench.Service.Requests[^1].Body);
        Status(bench, "state", "FAILED");
    }

    private static void Gitea()
    {
        using var bench = On($"GITEA_ACTIONS=true GITHUB_ACTIONS=true GITHUB_API_URL=https://git.example.com/api/v1 GITHUB_REPOSITORY=o/r GITHUB_SHA={Commit} GITHUB_RUN_ID=7 DIFFRA_PULL_REQUEST=5 GITHUB_TOKEN=secret");
        const string repository = "/api/v1/repos/o/r";
        bench.Service
            .On($"GET {repository}/actions/runs/7/jobs", """{"jobs":[{"name":"a","started_at":"2026-01-01T00:00:00Z","completed_at":"2026-01-01T00:01:00Z","conclusion":"success"}]}""")
            .On($"GET {repository}/issues/5/comments", (200, "[]"), (200, """[{"id":1,"body":"<!-- diffra -->"},{"id":2,"body":"<!-- diffra -->"}]"""))
            .On($"POST {repository}/issues/5/comments", (201, """{"html_url":"https://git.example.com/c"}"""))
            .On($"PATCH {repository}/issues/comments/2", (403, "{}"))
            .On($"PATCH {repository}/issues/comments/1", """{"html_url":"https://git.example.com/c"}""")
            .On($"POST {repository}/statuses/{Commit}", (201, "{}"));
        Check.Equal("a:", Jobs(bench));
        Check.Equal("token secret", bench.Service.Requests[0].Headers["Authorization"]);
        Twice(bench, "https://git.example.com/c", "PATCH");
        Status(bench, "state", "failure");
    }

    private static void Jenkins()
    {
        using var bench = On("JENKINS_URL=https://ci.example.com/ BUILD_URL=https://ci.example.com/job/r/7/ BUILD_NUMBER=7 JENKINS_USER=u JENKINS_TOKEN=secret");
        bench.Service.On("GET /job/r/7/wfapi/describe", """
            {"startTimeMillis":1767225600000,"stages":[{"name":"a","status":"SUCCESS","startTimeMillis":1767225600000,"durationMillis":60000},{"name":"b","status":"IN_PROGRESS","startTimeMillis":1767225660000,"durationMillis":5}]}
            """);
        Check.Equal("a: b:a", Jobs(bench));
        Check.Equal(Api.BasicValue("u", "secret"), bench.Service.Requests[0].Headers["Authorization"]);
    }

    private static void CircleCi()
    {
        using var bench = On("CIRCLECI=true CIRCLE_WORKFLOW_ID=7 CIRCLE_TOKEN=secret");
        bench.Service.On("GET circleci.com/api/v2/workflow/7/job", """
            {"items":[{"id":"x","name":"a","dependencies":[],"started_at":"2026-01-01T00:00:00Z","stopped_at":"2026-01-01T00:01:00Z","status":"success"},
            {"id":"y","name":"b","dependencies":["x"],"started_at":"2026-01-01T00:01:00Z","stopped_at":"2026-01-01T00:01:30Z","status":"failed"}]}
            """);
        Check.Equal("a: b:a", Jobs(bench));
        Check.Equal("secret", bench.Service.Requests[0].Headers["Circle-Token"]);
    }

    private static void Buildkite()
    {
        using var bench = On("BUILDKITE=true BUILDKITE_ORGANIZATION_SLUG=org BUILDKITE_PIPELINE_SLUG=w BUILDKITE_BUILD_NUMBER=7 BUILDKITE_API_TOKEN=secret");
        bench.Service.On("GET api.buildkite.com/v2/organizations/org/pipelines/w/builds/7", """
            {"created_at":"2026-01-01T00:00:00Z","jobs":[{"type":"waiter"},{"type":"script","name":"a","state":"passed","started_at":"2026-01-01T00:00:00Z","finished_at":"2026-01-01T00:01:00Z"}]}
            """);
        Check.Equal("a:", Jobs(bench));
    }

    private static void Drone()
    {
        using var bench = On("DRONE=true DRONE_SYSTEM_HOST=drone.example.com DRONE_REPO=o/r DRONE_BUILD_NUMBER=7 DRONE_TOKEN=secret");
        bench.Service.On("GET drone.example.com/api/repos/o/r/builds/7", """
            {"created":1767225600,"stages":[{"name":"a","status":"success","started":1767225600,"stopped":1767225660},{"name":"b","depends_on":["a"],"status":"running","started":1767225660,"stopped":0}]}
            """);
        Check.Equal("a: b:a", Jobs(bench));
    }

    private static void Remotes()
    {
        foreach (var (ci, remote, expected) in new[]
        {
            ("circleci", "git@github.com:o/r.git", "github"),
            ("buildkite", "https://bitbucket.org/o/r", "bitbucket"),
            ("jenkins", "https://gitlab.example.com/g/r.git", "gitlab"),
            ("woodpecker", "https://codeberg.org/o/r", "gitea"),
            ("teamcity", "https://dev.azure.com/org/p/_git/r", "azure-devops"),
            ("gitlab", "https://github.com/o/r", "gitlab"),
            ("drone", "https://git.example.com/o/r", null),
        })
        {
            Check.Equal(expected, HostList.FindCode(null, ci, remote)?.Name, $"{ci} {remote}");
        }
    }

    private static void WithoutHtml()
    {
        var plain = CommentReport.WithoutHtml("<!-- diffra -->\n### Quiet\n\n<details><summary>What was compared</summary>\n\n- size\n\n</details>\n");
        Check.Equal("[//]: # (diffra)\n\n### Quiet\n\n#### What was compared\n\n- size\n", plain);
    }

    private static void Examples()
    {
        var folder = Path.Combine(TemporaryFolder.Repository(), "examples/ci");
        var page = File.ReadAllText(Path.Combine(folder, "README.md"));
        foreach (var file in Directory.GetFiles(folder).Where(file => Path.GetFileName(file) != "README.md"))
        {
            var text = File.ReadAllText(file);
            Check.Contains($"({Path.GetFileName(file)})", page);
            if (file.EndsWith(".yml", StringComparison.Ordinal))
            {
                using var document = YamlJson.Convert(Encoding.UTF8.GetBytes(text));
                Check.Equal(JsonValueKind.Object, document.RootElement[0].ValueKind, file);
            }

            var used = Command().Matches(text).Select(match => match.Groups[1].Value).ToHashSet();
            Check.Equal("check comment env fetch publish", string.Join(' ', used.Order()), file);
            Check.True(used.All(Commands.Names.Contains), file);
        }
    }

    [GeneratedRegex("diffra-connect ([a-z-]+)")]
    private static partial Regex Command();

    private static Bench On(string variables)
    {
        var bench = new Bench();
        foreach (var (name, value) in Pairs(variables))
        {
            bench.Variables[name] = value;
        }

        bench.Result();
        return bench;
    }

    private static Dictionary<string, string> Pairs(string text) => text.Split(' ').Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]);

    /// <summary>The jobs the run file has, each with what it waits for, after the converter has accepted the file.</summary>
    private static string Jobs(Bench bench)
    {
        var ran = bench.Run("run-file", "-o", "run.json");
        Check.Equal(0, ran.Code, ran.Error);
        Check.Absent("secret", bench.Read("run.json"));
        GitHubTests.Convert(bench.Read("run.json"));
        return string.Join(' ', JsonDocument.Parse(bench.Read("run.json")).RootElement.GetProperty("jobs").EnumerateArray().Select(job =>
            job.GetProperty("name").GetString() + ":" + (job.TryGetProperty("needs", out var needs) ? string.Join(',', needs.EnumerateArray().Select(need => need.GetString())) : string.Empty)));
    }

    /// <summary>Comments twice: the first adds a comment, and the second replaces it.</summary>
    private static void Twice(Bench bench, string address, string method)
    {
        foreach (var expected in new[] { "POST", method })
        {
            var ran = bench.Run("comment", "result");
            Check.Equal($"Commented: {address}\n", ran.Output, ran.Error);
            Check.Equal(expected, bench.Service.Requests[^1].Method);
            Check.Contains("### Needs action", bench.Service.Requests[^1].Body);
        }
    }

    private static void Status(Bench bench, string property, string expected)
    {
        var ran = bench.Run("check", "result", "--fail-on", "fail");
        Check.Equal(0, ran.Code, ran.Error);
        Check.Equal(expected, bench.Service.Requests[^1].Json.GetProperty(property).GetString());
    }
}
