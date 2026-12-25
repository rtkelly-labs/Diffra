using System.Text;
using System.Text.Json;
using Diffra.Engine;
using Diffra.History;
using Diffra.RootFile;

namespace Diffra.Cli;

/// <summary><c>diffra history</c>: looks after the store of commit records (docs/history.md#stores).</summary>
internal static class HistoryCommand
{
    internal const string Usage = "Usage: history <list|show <commit>|add <record.json|records.ndjson>...|export <dir>|prune --keep <n>|rebuild> [--history-dir <dir> | --history-branch <name>] [--limit <n>] [--json]";

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["history-dir", "history-branch", "root-file", "keep", "limit"], ["json"], rest: 10_000);
        if (options.Rest.Count == 0)
        {
            throw new UsageException("history needs a subcommand.");
        }

        // A store given by name needs no root file, so that a bare clone of the history can be looked after.
        var named = options.Get("history-dir", "DIFFRA_HISTORY_DIR") ?? options.Get("history-branch", "DIFFRA_HISTORY_BRANCH");
        var store = Common.Store(options, named is null ? RootFile(options) : null);
        var rest = options.Rest.Skip(1).ToList();
        Console.OutputEncoding = new UTF8Encoding(false);
        return options.Rest[0] switch
        {
            "list" when rest.Count == 0 => List(store, options),
            "show" when rest.Count == 1 => Show(store, rest[0]),
            "add" when rest.Count > 0 => Add(store, rest),
            "export" when rest.Count == 1 => Export(store, rest[0]),
            "prune" when rest.Count == 0 && options.Get("keep") is not null => Prune(store, options.Whole("keep", 0)),
            "rebuild" when rest.Count == 0 => Rebuild(store),
            _ => throw new UsageException($"'history {string.Join(' ', options.Rest)}' is not complete or not known."),
        };
    });

    private static RootFileDocument? RootFile(Options options)
    {
        try
        {
            return Common.RootFile(options).Root;
        }
        catch (UsageException) when (options.Get("root-file", "DIFFRA_ROOT_FILE") is null)
        {
            return null;
        }
    }

    private static int List(RecordStore store, Options options)
    {
        var commits = store.Index().Commits.Take(options.Whole("limit", 20)).ToList();
        if (options.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(commits, Common.Json.IReadOnlyListIndexEntry));
            return 0;
        }

        foreach (var entry in commits)
        {
            Console.WriteLine($"{entry.Commit[..12]}  {entry.Time.UtcDateTime:yyyy-MM-dd HH:mm}  {string.Join(',', entry.Workflows)}  {entry.Subject}");
        }

        Console.WriteLine(commits.Count == 0 ? $"Nothing is recorded in {store.Description}." : $"{commits.Count} of {store.Index().Commits.Count} commits in {store.Description}.");
        return 0;
    }

    private static int Show(RecordStore store, string name)
    {
        var commit = Resolve(store, name);
        var (window, unreadable) = store.Window([commit]);
        if (window[0].Records.Count == 0)
        {
            throw new InvalidDataException(unreadable > 0 ? $"The record of {commit[..12]} cannot be read by this version." : $"{commit[..12]} has no record in {store.Description}.");
        }

        foreach (var record in window[0].Records)
        {
            Console.WriteLine(Encoding.UTF8.GetString(record.ToJson()).TrimEnd());
        }

        return 0;
    }

    private static int Add(RecordStore store, List<string> paths)
    {
        var records = paths.SelectMany(Read).ToList();
        store.Add(records);
        Console.WriteLine($"Added {TextReport.Count(records.Count, "record")} to {store.Description}.");
        return 0;
    }

    // A server's export has one record on each line (docs/server.md#leaving).
    private static IEnumerable<CommitRecord> Read(string path) => path.EndsWith(".ndjson", StringComparison.OrdinalIgnoreCase)
        ? File.ReadLines(path).Where(line => line.Length > 0).Select(line => CommitRecord.Parse(Encoding.UTF8.GetBytes(line)))
        : [CommitRecord.Parse(File.ReadAllBytes(path))];

    private static int Export(RecordStore store, string folder)
    {
        var target = new DirectoryStore(folder);
        var (window, unreadable) = store.Window([.. store.Index().Commits.Select(entry => entry.Commit)]);
        var records = window.SelectMany(commit => commit.Records).ToList();
        target.Add(records);
        Console.WriteLine($"Copied {TextReport.Count(records.Count, "record")} to {target.Description}{(unreadable > 0 ? $"; {unreadable} could not be read" : string.Empty)}.");
        return 0;
    }

    private static int Prune(RecordStore store, int keep)
    {
        Console.WriteLine($"Deleted the records of {TextReport.Count(store.Prune(keep), "commit")} from {store.Description}.");
        return 0;
    }

    private static int Rebuild(RecordStore store)
    {
        var (read, unreadable) = store.Rebuild();
        Console.WriteLine($"Wrote the index of {store.Description} from {TextReport.Count(read, "record")}{(unreadable > 0 ? $"; {unreadable} could not be read" : string.Empty)}.");
        return 0;
    }

    // A full id, a short one the index knows, or a name in the clone.
    private static string Resolve(RecordStore store, string name)
    {
        if (CommitRecord.IsCommit(name))
        {
            return name;
        }

        var found = name.Length < 4 ? [] : store.Index().Commits.Where(entry => entry.Commit.StartsWith(name, StringComparison.Ordinal)).Take(2).ToList();
        return found.Count switch
        {
            1 => found[0].Commit,
            2 => throw new UsageException($"'{name}' names more than one recorded commit."),
            _ => (RecordCommand.FindRepositoryRoot(Directory.GetCurrentDirectory()) is { } root ? new CommitGraph(new Git(root)).Resolve(name) : null) ?? throw new UsageException($"'{name}' is not a recorded commit."),
        };
    }
}
