using Diffra.Engine.Tests;
using Diffra.History;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>The commands that work on the clone, and how each reports what goes wrong.</summary>
public static class CommandTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("commands")
            .Test("env gives what diffra reads, and the merge's own target", Env)
            .Test("fetch deepens a shallow clone until the change's origin is in it", Fetch)
            .Test("publish pushes only from the default branch", Publish)
            .Test("git gets the job's credential for its own host and in no argument", Credentials)
            .Test("a repository's address names its code host", Remotes)
            .Test("mistakes exit 2 and failures exit 1", Codes);
    }

    private static void Env()
    {
        using var bench = GitHubTests.PullRequest();
        var root = bench.Commit("one");
        bench.Git.Text("checkout", "--quiet", "-b", "feature");
        var head = bench.Commit("change");
        bench.Git.Text("checkout", "--quiet", "main");
        var tip = bench.Commit("two");
        bench.Git.Text("merge", "--quiet", "--no-ff", "--no-edit", "feature");
        bench.Variables["GITHUB_SHA"] = bench.Git.Text("rev-parse", "HEAD");
        bench.Write("event.json", bench.Read("event.json").Replace(new string('b', 40), head, StringComparison.Ordinal));
        var ran = bench.Run("env");
        Check.Contains($"DIFFRA_TARGET={tip}\n", ran.Output);
        Check.Contains("DIFFRA_WORKFLOW=ci.yml\nDIFFRA_RUN_PROVIDER=github\nDIFFRA_RUN_ID=7\n", ran.Output);
        Check.Absent("DIFFRA_STORE", ran.Output);

        // Without the merge checked out, the target is the fetched branch.
        bench.Variables["GITHUB_SHA"] = head;
        bench.Git.Text("update-ref", "refs/remotes/origin/main", root);
        Check.Contains($"export DIFFRA_TARGET='{root}'\n", bench.Run("env", "--format", "shell").Output);

        bench.Variables["GITHUB_ENV"] = Path.Combine(bench.Root, "env.txt");
        bench.Variables["GITHUB_JOB"] = "a\nEVIL=1";
        bench.Run("env", "--format", "github");
        Check.Contains("DIFFRA_COMMIT=" + head, bench.Read("env.txt"));
        Check.Absent("EVIL", bench.Read("env.txt"));
    }

    private static void Fetch()
    {
        using var origin = new Bench();
        origin.Write("diffra.yml", "schema: https://diffra.net/schemas/root-file-v1.schema.json\ndatasets:\n  n: { type: count, from: { value: true } }\nprojects:\n  main: { datasets: { n: null } }\nsettings:\n  history: { commits: 3 }\n");
        for (var number = 0; number < 10; number++)
        {
            origin.Commit("base " + number);
        }

        origin.Git.Text("checkout", "--quiet", "-b", "feature");
        for (var number = 0; number < 60; number++)
        {
            origin.Commit("change " + number);
        }

        var head = origin.Git.Text("rev-parse", "HEAD");
        new GitBranchStore(origin.Git, "diffra-history").Add(World.Record(1, ("n", "1")));
        using var clone = new TemporaryFolder("diffra-shallow");
        new Git(clone.Root).Text("clone", "--quiet", "--depth", "1", "--branch", "feature", new Uri(origin.Root).AbsoluteUri, "copy");
        var root = Path.Combine(clone.Root, "copy");
        File.Copy(Path.Combine(origin.Root, "diffra.yml"), Path.Combine(root, "diffra.yml"));
        var variables = new Variables(new Dictionary<string, string> { ["GITHUB_ACTIONS"] = "true", ["GITHUB_SHA"] = head, ["GITHUB_HEAD_REF"] = "feature", ["GITHUB_BASE_REF"] = "main" });
        using var output = new StringWriter();
        using var client = new HttpClient(new FakeService());
        var code = Commands.Run(new Session(variables, client, output, output, root), ["fetch"]).GetAwaiter().GetResult();
        Check.Equal(0, code, output.ToString());
        Check.Contains("Fetched the history from diffra-history.", output.ToString());
        var git = new Git(root);
        Check.Equal(3, new CommitGraph(git).Find(head, "origin/main", 3).Window.Count);
        Check.Equal(1, new GitBranchStore(git, "diffra-history").Index().Commits.Count);
    }

    private static void Publish()
    {
        using var remote = new TemporaryFolder("diffra-remote");
        new Git(remote.Root).Text("init", "--quiet", "--bare");
        using var bench = GitHubTests.PullRequest();
        bench.Git.Text("remote", "add", "origin", remote.Root);
        bench.Write("record.json", System.Text.Encoding.UTF8.GetString(World.Record(1, ("n", "1")).ToJson()));
        Check.Contains("Not published", bench.Run("publish", "record.json").Output);
        Check.Equal(string.Empty, new Git(remote.Root).Text("branch", "--list"));
        Check.Contains("Published 1 record to diffra-history.", bench.Run("publish", "record.json", "--any-branch").Output);
        Check.Equal(1, new GitBranchStore(new Git(remote.Root), "diffra-history").Index().Commits.Count);
    }

    private static void Credentials()
    {
        using var bench = GitHubTests.PullRequest();
        bench.Git.Text("remote", "add", "origin", "https://github.com/o/r");
        bench.Git.Text("remote", "add", "other", "https://git.example.com/o/r");
        using var client = new HttpClient(new FakeService());
        var session = new Session(new Variables(bench.Variables), client, TextWriter.Null, TextWriter.Null, bench.Root);
        var git = session.RemoteGit(null, HostList.FindCi("github", new Variables(bench.Variables)), "origin");
        Check.Equal("Authorization: Basic " + Convert.ToBase64String("x-access-token:secret"u8), git.Text("config", "--get-urlmatch", "http.extraheader", "https://github.com/o/r"));
        Check.Equal(null, git.TryText("config", "--get-urlmatch", "http.extraheader", "https://git.example.com/o/r"));
        Check.Equal(null, bench.Git.TryText("config", "--get-regexp", "extraheader"), "nothing is written to the clone");
    }

    private static void Remotes()
    {
        foreach (var (address, expected) in new[]
        {
            ("https://github.com/o/r.git", "github.com o/r"), ("git@gitlab.example.com:g/sub/r.git", "gitlab.example.com g/sub/r"),
            ("ssh://git@codeberg.org/o/r", "codeberg.org o/r"), ("https://user:secret@github.com/o/r", "github.com o/r"), ("/srv/r", "none"), ("", "none"),
        })
        {
            Check.Equal(expected, Remote.Parse(address) is { } remote ? $"{remote.Host} {remote.Repository}" : "none", address);
        }

        Check.Equal("github", HostList.FindCode(null, "jenkins", "git@github.com:o/r.git")?.Name);
        Check.Equal(null, HostList.FindCode(null, null, "https://git.example.com/o/r"));
    }

    private static void Codes()
    {
        using var bench = GitHubTests.PullRequest();
        foreach (var arguments in new[] { "nothing", "env --format x", "publish", "run-file", "comment", "check result --nope 1", "env --host nowhere" })
        {
            Check.Equal(2, bench.Run(arguments.Split(' ')).Code, arguments);
        }

        Check.Equal(1, bench.Run("comment", "missing").Code);
        Check.Equal(1, bench.Run("run-file", "-o", "x.json").Code);
        Check.Contains("diffra-connect <command>", bench.Run("--help").Output);
        Check.Contains("github", bench.Run("hosts").Output);
    }
}
