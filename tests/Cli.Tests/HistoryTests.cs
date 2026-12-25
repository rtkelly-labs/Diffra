using System.Text;
using Diffra.Engine;
using Diffra.Engine.Tests;
using Diffra.History;
using Diffra.Testing;

namespace Diffra.Cli.Tests;

/// <summary>The stores, and finding the commit to compare with.</summary>
public static class HistoryTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("history")
            .Test("a folder and a branch keep the same records", BothStores)
            .Test("a branch store leaves the working tree and index alone", LeavesTheCloneAlone)
            .Test("a record this version cannot read is counted and skipped", Unreadable)
            .Test("a workflow's name cannot leave its folder", Names)
            .Test("pruning keeps the newest and rebuilding restores the index", PruneAndRebuild)
            .Test("commits of the same second are in their own order", SameSecond)
            .Test("two jobs that push at once both keep their record", Collide)
            .Test("the comparison point follows ancestry", Points)
            .Test("five ways of branching each compare with the right commit", Branching)
            .Test("a shallow clone is noticed", Shallow);
    }

    private static void BothStores()
    {
        using var repository = new Repository();
        using var folder = new TemporaryFolder("diffra-store");
        foreach (RecordStore store in new RecordStore[] { new DirectoryStore(folder.Root), new GitBranchStore(repository.Git, "diffra-history") })
        {
            Check.Equal(0, store.Index().Commits.Count);
            store.Add(World.Record(1, ("size", "10")));
            store.Add(World.Record(2, ("size", "11")) with { Workflow = "ci.yml", Subject = "second" }, World.Record(2, ("size", "12")) with { Workflow = "nightly.yml" });
            Check.Equal($"{World.Commit(2)[^1]}:ci.yml,nightly.yml {World.Commit(1)[^1]}:default", string.Join(' ', store.Index().Commits.Select(entry => $"{entry.Commit[^1]}:{string.Join(',', entry.Workflows)}")));
            var (window, unreadable) = store.Window([World.Commit(2), World.Commit(3), World.Commit(1)]);
            Check.Equal("2 0 1", string.Join(' ', window.Select(commit => commit.Records.Count)));
            Check.Equal(0, unreadable);
            Check.Equal("second", window[0].Records[0].Subject);
        }
    }

    private static void LeavesTheCloneAlone()
    {
        using var repository = new Repository();
        repository.Write("a.txt", "one");
        repository.Commit("one");
        repository.Write("a.txt", "two");
        repository.Write("b.txt", "staged");
        repository.Git.Text("add", "b.txt");
        var before = repository.Git.Text("status", "--porcelain");
        var store = new GitBranchStore(repository.Git, "diffra-history");
        store.Add(World.Record(1, ("size", "10")));
        var tip = store.Tip();
        store.Add(World.Record(1, ("size", "10")));
        Check.Equal(before, repository.Git.Text("status", "--porcelain"));
        Check.Equal("main", repository.Git.Text("branch", "--show-current"));
        Check.Equal(tip, store.Tip(), "the same record again makes no commit");
        Check.Equal(string.Empty, repository.Git.TryText("merge-base", "main", "diffra-history") ?? string.Empty, "the branch shares no commit with the code");
    }

    // A rebase gives several commits one time, and an order by hash would draw a trend that never happened.
    private static void SameSecond()
    {
        var time = World.Record(1, ("size", "10")).Time;
        var records = Enumerable.Range(1, 6).Select(number => World.Record(number, ("size", "10")) with { Time = time, Parents = number == 1 ? [] : [World.Commit(number - 1)] }).ToList();
        foreach (var order in new[] { records, records.AsEnumerable().Reverse().ToList() })
        {
            var index = order.Aggregate(HistoryIndex.Empty, (index, record) => index.With(record));
            Check.Equal("6 5 4 3 2 1", string.Join(' ', index.Commits.Select(entry => entry.Commit[^1])));
        }
    }

    private static void Unreadable()
    {
        using var folder = new TemporaryFolder("diffra-store");
        var store = new DirectoryStore(folder.Root);
        store.Add(World.Record(1, ("size", "10")), World.Record(2, ("size", "10")));
        folder.Write(RecordStore.PathOf(World.Commit(2), "default"), """{"schema":"https://diffra.net/schemas/record-v9.schema.json"}""");
        folder.Write(RecordStore.PathOf(World.Commit(2), "other"), "not json");
        var (window, unreadable) = store.Window([World.Commit(2), World.Commit(1)]);
        Check.Equal("0 1", string.Join(' ', window.Select(commit => commit.Records.Count)));
        Check.Equal(2, unreadable);
    }

    private static void Names()
    {
        var commit = World.Commit(1);
        Check.Equal($"records/00/{commit}/%2E.%2F.git%2Fconfig.json", RecordStore.PathOf(commit, "../.git/config"));
        Check.Equal($"records/00/{commit}/ci.yml.json", RecordStore.PathOf(commit, "ci.yml"));
        Check.Throws<ArgumentException>(() => RecordStore.PathOf("main", "ci.yml"));
    }

    private static void PruneAndRebuild()
    {
        using var repository = new Repository();
        var store = new GitBranchStore(repository.Git, "h");
        store.Add([.. Enumerable.Range(1, 5).Select(number => World.Record(number, ("size", "10")))]);
        Check.Equal(3, store.Prune(2));
        Check.Equal(0, store.Prune(2));
        Check.Equal("5 4", string.Join(' ', store.Index().Commits.Select(entry => entry.Commit[^1])));
        Check.Equal("1 1 0", string.Join(' ', store.Window([World.Commit(5), World.Commit(4), World.Commit(3)]).Window.Select(commit => commit.Records.Count)));
        Check.Equal((2, 0), store.Rebuild());
        Check.Equal(0, HistoryIndex.Parse("[]"u8).Commits.Count);
        Check.Equal(0, HistoryIndex.Parse("""{"schema":"other","commits":[]}"""u8).Commits.Count);
    }

    private static void Collide()
    {
        using var remote = new TemporaryFolder("diffra-remote");
        new Git(remote.Root).Text("init", "--quiet", "--bare");
        using var first = new Repository();
        using var second = new Repository();
        new GitRemote(first.Git, remote.Root).Push("h", [World.Record(1, ("size", "10"))]);
        var clash = new GitRemote(second.Git, remote.Root);
        Check.True(clash.Fetch("h"), "the branch is there");
        Check.True(!clash.Fetch("none"), "another is not");

        // Several jobs push at the same moment; each refused push takes the others' records in and tries again.
        Parallel.Invoke(
            () => new GitRemote(first.Git, remote.Root).Push("h", [World.Record(2, ("size", "10"))]),
            () => new GitRemote(second.Git, remote.Root).Push("h", [World.Record(3, ("size", "10"))]));
        var store = new GitBranchStore(new Git(remote.Root), "h");
        Check.Equal("3 2 1", string.Join(' ', store.Index().Commits.Select(entry => entry.Commit[^1])));
        Check.Equal("1 1 1", string.Join(' ', store.Window([World.Commit(1), World.Commit(2), World.Commit(3)]).Window.Select(commit => commit.Records.Count)));
    }

    private static void Points()
    {
        using var repository = new Repository();
        var git = repository.Git;
        var one = repository.Commit("one");
        var two = repository.Commit("two");
        git.Text("checkout", "--quiet", "-b", "change");
        var change = repository.Commit("change");
        git.Text("checkout", "--quiet", "main");
        var three = repository.Commit("three");
        git.Text("checkout", "--quiet", "--detach");
        git.Text("merge", "--quiet", "--no-ff", "--no-edit", "change");
        var merged = repository.Head;
        var graph = new CommitGraph(git);

        Check.Equal("Target " + three, Point(graph.Find(merged, "main", 10)), "CI tested the change merged into the tip");
        Check.Equal("MergeBase " + two, Point(graph.Find(change, "main", 10)), "CI tested the change alone");
        Check.Equal("Parent " + two, Point(graph.Find(three, "main", 10)), "the commit is the target's tip");
        Check.Equal("Parent " + one, Point(graph.Find(two, null, 10)));
        Check.Equal("Parent none", Point(graph.Find(one, null, 10)));
        Check.Equal("Given " + one, Point(graph.From(one[..10], 10)));
        Check.Equal(2, graph.Find(merged, "main", 2).Window.Count);
        Check.Throws<GitException>(() => graph.Find(three, "nowhere", 10));
        Check.Equal(null, graph.Resolve("--all"));
        var info = graph.Info(merged);
        Check.Equal(2, info.Parents.Count);
    }

    private static void Shallow()
    {
        using var repository = new Repository();
        repository.Commit("one");
        repository.Commit("two");
        repository.Commit("three");
        using var clone = new TemporaryFolder("diffra-shallow");
        new Git(clone.Root).Text("clone", "--quiet", "--depth", "2", new Uri(repository.Root).AbsoluteUri, "copy");
        var graph = new CommitGraph(new Git(Path.Combine(clone.Root, "copy")));
        var head = graph.Resolve("HEAD")!;
        Check.True(graph.Find(head, null, 10).Shallow, "the window goes past the end of the clone");
        Check.True(!new CommitGraph(repository.Git).Find(head, null, 10).Shallow, "a whole clone is not shallow");
    }

    // The shapes of docs/adr/0003-comparison-history-and-noise.md, decision 8.
    private static void Branching()
    {
        using var repository = new Repository();
        var git = repository.Git;
        var graph = new CommitGraph(git);
        void On(string branch, string? from = null) => git.Text(from is null ? ["checkout", "--quiet", branch] : ["checkout", "--quiet", "-B", branch, from]);
        string Merge(string branch)
        {
            git.Text("merge", "--quiet", "--no-ff", "--no-edit", branch);
            return repository.Head;
        }

        // Trunk with squash merges: the change's own commits never reach main.
        var one = repository.Commit("one");
        On("squashed", one);
        repository.Write("a.txt", "a");
        var change = repository.Commit("change");
        On("main");
        git.Text("merge", "--quiet", "--squash", "squashed");
        var squash = repository.Commit("squash");
        Check.Equal("MergeBase " + one, Point(graph.Find(change, "main", 10)));
        Check.Equal("Parent " + one, Point(graph.Find(squash, null, 10)));

        // Trunk with merge commits: a merge is compared with the main it went into, not with the branch.
        On("merged", squash);
        repository.Commit("first");
        var second = repository.Commit("second");
        On("main");
        var merge = Merge("merged");
        Check.Equal("Parent " + squash, Point(graph.Find(merge, null, 10)));
        Check.True(!graph.Find(merge, null, 10).Window.Contains(second), "the branch's own commits are not in the window");

        // Stacked pull requests: each is compared with the one below it, which is its target.
        On("lower", merge);
        var lower = repository.Commit("lower");
        On("upper", lower);
        var upper = repository.Commit("upper");
        Check.Equal("MergeBase " + lower, Point(graph.Find(upper, "lower", 10)));
        Check.Equal("MergeBase " + merge, Point(graph.Find(lower, "main", 10)));

        // Release branches: a fix is compared with the release and not with main, which has moved on.
        On("release", squash);
        var released = repository.Commit("released");
        On("fix", released);
        var fix = repository.Commit("fix");
        Check.Equal("MergeBase " + released, Point(graph.Find(fix, "release", 10)));

        // A merge queue: the second in the queue is tested on top of the first.
        On("queue-1", merge);
        var queued = Merge("lower");
        On("other", merge);
        repository.Commit("other");
        On("queue-2", queued);
        var next = Merge("other");
        Check.Equal("Target " + merge, Point(graph.Find(queued, "main", 10)));
        Check.Equal("Target " + queued, Point(graph.Find(next, "queue-1", 10)));
    }

    private static string Point(WantedPoint point) => $"{point.Kind} {(point.Window.Count == 0 ? "none" : point.Window[0])}";
}
