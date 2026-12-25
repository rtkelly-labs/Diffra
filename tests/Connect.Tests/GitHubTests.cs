using System.Text.Json;
using Diffra.Connect.Hosts;
using Diffra.Converters;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>GitHub: its variables, a run's jobs, the comment and the check.</summary>
public static class GitHubTests
{
    private const string Comments = "/repos/o/r/issues/5/comments";

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("github")
            .Test("a push and a pull request are understood", Reads)
            .Test("a fork is noticed", Forks)
            .Test("shown job names lead back to the workflow file", Graph)
            .Test("the run file is read by the ci-run converter", Jobs)
            .Test("one comment is written and then replaced", Comment)
            .Test("a quiet result adds no comment but updates one", Quiet)
            .Test("a credential that may only read does not fail the job", ReadOnly)
            .Test("the check is neutral unless enforcement is on", Checks);
    }

    public static Bench PullRequest(string repository = "o/r")
    {
        var bench = new Bench();
        bench.Write("event.json", """{"pull_request":{"number":5,"head":{"sha":"HEAD","repo":{"full_name":"REPOSITORY"}}},"repository":{"default_branch":"main"}}"""
            .Replace("HEAD", new string('b', 40), StringComparison.Ordinal).Replace("REPOSITORY", repository, StringComparison.Ordinal));
        foreach (var (name, value) in new Dictionary<string, string>
        {
            ["GITHUB_ACTIONS"] = "true",
            ["GITHUB_EVENT_PATH"] = Path.Combine(bench.Root, "event.json"),
            ["GITHUB_SERVER_URL"] = "https://github.com",
            ["GITHUB_API_URL"] = "https://api.github.com",
            ["GITHUB_REPOSITORY"] = "o/r",
            ["GITHUB_SHA"] = new string('a', 40),
            ["GITHUB_REF_NAME"] = "5/merge",
            ["GITHUB_REF_TYPE"] = "branch",
            ["GITHUB_HEAD_REF"] = "feature",
            ["GITHUB_BASE_REF"] = "main",
            ["GITHUB_RUN_ID"] = "7",
            ["GITHUB_RUN_ATTEMPT"] = "2",
            ["GITHUB_JOB"] = "test",
            ["GITHUB_WORKFLOW_REF"] = "o/r/.github/workflows/ci.yml@refs/pull/5/merge",
            ["GITHUB_TOKEN"] = "secret",
        })
        {
            bench.Variables[name] = value;
        }

        return bench;
    }

    private static void Reads()
    {
        using var bench = PullRequest();
        var context = new GitHubActions().Read(new Variables(bench.Variables));
        Check.Equal(5, context.PullRequest);
        Check.Equal("feature main ci.yml test 2", $"{context.Branch} {context.TargetBranch} {context.Workflow} {context.Job} {context.Attempt}");
        Check.Equal("https://github.com/o/r/actions/runs/7/attempts/2", context.RunUrl);
        Check.True(!context.OnDefaultBranch && !context.Fork, "a pull request is not on the default branch");
        Check.Absent("DIFFRA_BRANCH", string.Join(' ', context.ToVariables()));

        bench.Write("event.json", """{"repository":{"default_branch":"main"}}""");
        bench.Variables["GITHUB_REF_NAME"] = "main";
        bench.Variables["GITHUB_HEAD_REF"] = bench.Variables["GITHUB_BASE_REF"] = "";
        context = new GitHubActions().Read(new Variables(bench.Variables));
        Check.True(context.OnDefaultBranch, "a push to main is");
        bench.Variables["GITHUB_REF_TYPE"] = "tag";
        Check.True(!new GitHubActions().Read(new Variables(bench.Variables)).OnDefaultBranch, "a tag named main is not");
    }

    private static void Forks()
    {
        using var bench = PullRequest("someone/r");
        Check.True(new GitHubActions().Read(new Variables(bench.Variables)).Fork, "another repository's branch");
    }

    private static void Graph()
    {
        var graph = WorkflowGraph.Read("""
            jobs:
              lint: { runs-on: x }
              test: { needs: lint, strategy: {} }
              pack: { name: "Pack it", needs: [lint, test] }
              deep: { uses: ./a.yml }
              legs: { name: "Leg ${{ matrix.os }}" }
            """);
        foreach (var (shown, expected) in new[] { ("lint", "lint:"), ("test (linux, 10)", "test:lint"), ("Pack it", "pack:lint,test"), ("deep / fuzz (a)", "deep:"), ("Leg windows", "legs:"), ("other", "none") })
        {
            Check.Equal(expected, graph.Find(shown) is { } job ? $"{job.Id}:{string.Join(',', job.Needs)}" : "none", shown);
        }

        Check.Equal(null, WorkflowGraph.Read("a: [").Find("a"));
        Check.Equal(null, WorkflowGraph.Read(null).Find("a"));
    }

    private static void Jobs()
    {
        using var bench = PullRequest();
        bench.Write(".github/workflows/ci.yml", "jobs:\n  a: {}\n  b: { needs: a }\n");
        bench.Variables["GITHUB_WORKSPACE"] = bench.Root;
        bench.Service
            .On("GET /repos/o/r/actions/runs/7", """{"path":".github/workflows/ci.yml@main","run_started_at":"2026-01-01T00:00:00Z"}""")
            .On("GET /repos/o/r/actions/runs/7/attempts/2/jobs", """
                {"jobs":[
                {"name":"a","created_at":"2026-01-01T00:00:00Z","started_at":"2026-01-01T00:00:05Z","completed_at":"2026-01-01T00:01:05Z","conclusion":"success"},
                {"name":"b","created_at":"2026-01-01T00:01:06Z","started_at":"2026-01-01T00:01:10Z","completed_at":"2026-01-01T00:01:40Z","conclusion":"success"},
                {"name":"collect","created_at":"2026-01-01T00:01:41Z","started_at":"2026-01-01T00:01:42Z","completed_at":null,"conclusion":null}]}
                """);
        var ran = bench.Run("run-file", "-o", "artifacts/run.json");
        Check.Equal(0, ran.Code, ran.Error);
        Check.Equal("Bearer secret", bench.Service.Requests[0].Headers["Authorization"]);
        var data = Convert(bench.Read("artifacts/run.json"));
        Check.Equal("90000000000", data.GetProperty("pathExecution").GetProperty("value").GetString(), "a then b, 60 s and 30 s");
        Check.Contains("\"needs\":[\"a\"]", bench.Read("artifacts/run.json"));
    }

    private static void Comment()
    {
        using var bench = PullRequest();
        bench.Result();
        bench.Service
            .On("GET " + Comments, (200, "[]"), (200, """[{"id":1,"body":"<!-- diffra -->\nmine","user":{"type":"User"}},{"id":2,"body":"<!-- diffra -->\nold","user":{"type":"Bot"}}]"""))
            .On("POST " + Comments, (201, """{"html_url":"https://github.com/o/r/pull/5#1"}"""))
            .On("PATCH /repos/o/r/issues/comments/2", """{"html_url":"https://github.com/o/r/pull/5#2"}""");
        var ran = bench.Run("comment", "result", "--download", "gh run download 7");
        Check.Equal("Commented: https://github.com/o/r/pull/5#1\n", ran.Output, ran.Error);
        Check.Contains("### Needs action", bench.Service.Requests[^1].Json.GetProperty("body").GetString()!);
        Check.Equal("Commented: https://github.com/o/r/pull/5#2\n", bench.Run("comment", "result").Output, "a person's comment with the marker is left alone");
    }

    private static void Quiet()
    {
        using var bench = PullRequest();
        bench.Result(null);
        bench.Service.On("GET " + Comments, (200, "[]"), (200, """[{"id":2,"body":"<!-- diffra -->\nold","user":{"type":"Bot"}}]""")).On("PATCH /repos/o/r/issues/comments/2", """{"html_url":"https://github.com/2"}""");
        Check.Contains("No comment: the result is quiet.", bench.Run("comment", "result").Output);
        Check.Equal(1, bench.Service.Requests.Count);
        Check.Equal("Commented: https://github.com/2\n", bench.Run("comment", "result").Output);
        Check.Contains("### Quiet", bench.Service.Requests[^1].Json.GetProperty("body").GetString()!);
    }

    private static void ReadOnly()
    {
        using var bench = PullRequest("someone/r");
        bench.Result();
        bench.Service.On("GET " + Comments, "[]").On("POST " + Comments, (403, """{"message":"Resource not accessible by integration"}"""));
        var ran = bench.Run("comment", "result");
        Check.Equal(0, ran.Code);
        Check.Contains("may only read", ran.Error);
        Check.Absent("secret", ran.Error);
    }

    private static void Checks()
    {
        using var bench = PullRequest();
        bench.Result();
        bench.Service.On("POST /repos/o/r/check-runs", (201, "{}"));
        foreach (var (arguments, expected) in new[] { ("check result", "neutral"), ("check result --fail-on fail", "failure") })
        {
            Check.Equal(0, bench.Run(arguments.Split(' ')).Code);
            var body = bench.Service.Requests[^1].Json;
            Check.Equal(expected, body.GetProperty("conclusion").GetString());
            Check.Equal(new string('b', 40), body.GetProperty("head_sha").GetString(), "the check is on the pull request's own commit");
        }

        bench.Result(null);
        bench.Run("check", "result");
        Check.Equal("success", bench.Service.Requests[^1].Json.GetProperty("conclusion").GetString());
    }

    /// <summary>What the ci-run converter makes of a run file.</summary>
    public static JsonElement Convert(string json)
    {
        var converter = ConverterRegistry.Find("diffra/ci-timing@1", "ci-run")!;
        var result = converter.Convert([new InputFile("run.json", System.Text.Encoding.UTF8.GetBytes(json))], new ConverterContext());
        Check.Equal(string.Empty, string.Join(' ', result.Problems));
        return JsonDocument.Parse(result.Data!).RootElement;
    }
}
