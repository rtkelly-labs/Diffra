using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Diffra.Engine;

namespace Diffra.History;

/// <summary>One commit of the index.</summary>
public sealed record IndexEntry(string Commit, DateTimeOffset Time, string? Subject, IReadOnlyList<string> Parents, IReadOnlyList<string> Workflows)
{
    /// <summary>The branch it was recorded on.</summary>
    public string? Branch { get; init; }
}

/// <summary>
/// What a store holds, newest first, so that a reader need not list its files. It repeats what the records say, and
/// is written again from them when it is lost.
/// </summary>
public sealed record HistoryIndex(string Schema, IReadOnlyList<IndexEntry> Commits)
{
    public const string SchemaId = "https://diffra.net/schemas/history-index-v1.schema.json";

    /// <summary>How many commits the index lists. Older records stay in the store.</summary>
    public const int MaximumCommits = 5000;

    public static HistoryIndex Empty { get; } = new(SchemaId, []);

    private static IndexContext Relaxed { get; } = new(new JsonSerializerOptions(IndexContext.Default.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>The index with one record added, or replaced when the same workflow recorded the commit before.</summary>
    public HistoryIndex With(CommitRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var known = Commits.Where(entry => entry.Commit == record.Commit).SelectMany(entry => entry.Workflows);
        var entry = new IndexEntry(record.Commit, record.Time, record.Subject, record.Parents, [.. known.Append(record.Workflow).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]) { Branch = record.Branch };
        return this with
        {
            Commits =
            [
                .. Commits.Where(other => other.Commit != record.Commit).Append(entry)
                    .GroupBy(other => other.Time).OrderByDescending(group => group.Key).SelectMany(Newest).Take(MaximumCommits),
            ],
        };
    }

    // Git keeps whole seconds, so the commits of a rebase often share a time. A commit then comes before its parents.
    private static IEnumerable<IndexEntry> Newest(IEnumerable<IndexEntry> sameTime)
    {
        var left = sameTime.OrderBy(entry => entry.Commit, StringComparer.Ordinal).ToList();
        while (left.Count > 1)
        {
            var parents = left.SelectMany(entry => entry.Parents).ToHashSet(StringComparer.Ordinal);
            var next = left.Find(entry => !parents.Contains(entry.Commit)) ?? left[0];
            left.Remove(next);
            yield return next;
        }

        yield return left[0];
    }

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(this, Relaxed.HistoryIndex);

    /// <summary>Reads an index, or gives an empty one when it is not one this version knows.</summary>
    public static HistoryIndex Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, Relaxed.HistoryIndex) is { Schema: SchemaId, Commits: not null } index ? index : Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }
}

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HistoryIndex))]
internal sealed partial class IndexContext : JsonSerializerContext;

/// <summary>
/// Where records are kept (docs/history.md#stores). A store is a tree of files laid out the same way wherever it is:
/// <c>records/ab/abcd…/ci.yml.json</c>, one for each workflow, and <c>index.json</c>.
/// </summary>
public abstract class RecordStore
{
    public const string IndexPath = "index.json";
    private const string Folder = "records/";
    private const string Extension = ".json";

    /// <summary>What the store is, for messages.</summary>
    public abstract string Description { get; }

    /// <summary>Every path in the store.</summary>
    protected abstract IReadOnlyCollection<string> Paths();

    protected abstract byte[]? Read(string path);

    /// <summary>Writes files and deletes others, as one change where the store can.</summary>
    protected abstract void Write(IReadOnlyDictionary<string, byte[]> files, IReadOnlyCollection<string> deleted, string message);

    public HistoryIndex Index() => Read(IndexPath) is { } bytes ? HistoryIndex.Parse(bytes) : HistoryIndex.Empty;

    /// <summary>
    /// The records of each commit, in the order given. A record that cannot be read is left out and counted, so
    /// that one written by a newer version never stops a comparison.
    /// </summary>
    public (IReadOnlyList<WindowCommit> Window, int Unreadable) Window(IReadOnlyList<string> commits)
    {
        ArgumentNullException.ThrowIfNull(commits);
        var wanted = commits.ToHashSet(StringComparer.Ordinal);
        var paths = Paths().Select(path => (Path: path, Commit: CommitOf(path))).Where(file => file.Commit is not null && wanted.Contains(file.Commit)).ToLookup(file => file.Commit!, file => file.Path);
        var unreadable = 0;
        var window = new List<WindowCommit>();
        foreach (var commit in commits)
        {
            var records = new List<CommitRecord>();
            foreach (var path in paths[commit].Order(StringComparer.Ordinal))
            {
                try
                {
                    if (Read(path) is { } bytes && CommitRecord.Parse(bytes) is var record && record.Commit == commit)
                    {
                        records.Add(record);
                    }
                }
                catch (InvalidDataException)
                {
                    unreadable++;
                }
            }

            window.Add(new WindowCommit(commit, records));
        }

        return (window, unreadable);
    }

    /// <summary>Adds records and brings the index up to date. The same record again changes nothing.</summary>
    public void Add(params IReadOnlyList<CommitRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var index = Index();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            files[PathOf(record.Commit, record.Workflow)] = record.ToJson();
            index = index.With(record);
        }

        files[IndexPath] = index.ToJson();
        Write(files, [], records.Count == 1 ? $"record {records[0].Commit[..12]} ({records[0].Workflow})" : $"record {records.Count} commits");
    }

    /// <summary>Deletes the records of all but the newest commits. Returns how many commits it deleted.</summary>
    public int Prune(int keep)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keep);
        var index = Index();
        var kept = index.Commits.Take(keep).ToList();
        var names = kept.Select(entry => entry.Commit).ToHashSet(StringComparer.Ordinal);
        var old = Paths().Where(path => CommitOf(path) is { } commit && !names.Contains(commit)).ToList();
        if (old.Count > 0)
        {
            Write(new Dictionary<string, byte[]> { [IndexPath] = (index with { Commits = kept }).ToJson() }, old, $"keep the newest {keep} commits");
        }

        return old.Select(CommitOf).Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>Writes the index again from the records. Returns how many it could and could not read.</summary>
    public (int Read, int Unreadable) Rebuild()
    {
        var index = HistoryIndex.Empty;
        var (read, unreadable) = (0, 0);
        foreach (var path in Paths().Where(path => CommitOf(path) is not null).Order(StringComparer.Ordinal))
        {
            try
            {
                index = index.With(CommitRecord.Parse(Read(path)!));
                read++;
            }
            catch (InvalidDataException)
            {
                unreadable++;
            }
        }

        Write(new Dictionary<string, byte[]> { [IndexPath] = index.ToJson() }, [], "rebuild the index");
        return (read, unreadable);
    }

    /// <summary>
    /// Where a workflow's record for a commit is. A name that is not a plain file name is escaped, so that a
    /// workflow cannot write outside its commit's folder.
    /// </summary>
    public static string PathOf(string commit, string workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        if (!CommitRecord.IsCommit(commit))
        {
            throw new ArgumentException("A full commit id is needed.", nameof(commit));
        }

        var name = new StringBuilder();
        foreach (var value in Encoding.UTF8.GetBytes(workflow))
        {
            var character = (char)value;
            var plain = char.IsAsciiLetterOrDigit(character) || character is '-' or '_' || (character == '.' && name.Length > 0);
            name.Append(plain ? character.ToString() : $"%{value:X2}");
        }

        return $"{Folder}{commit[..2]}/{commit}/{name}{Extension}";
    }

    private static string? CommitOf(string path)
    {
        var parts = path.Split('/');
        return parts.Length == 4 && parts[0] + "/" == Folder && parts[3].EndsWith(Extension, StringComparison.Ordinal) && CommitRecord.IsCommit(parts[2]) && parts[2].StartsWith(parts[1], StringComparison.Ordinal) ? parts[2] : null;
    }
}

/// <summary>A store in a folder, such as one a CI cache or an artifact carries.</summary>
public sealed class DirectoryStore(string root) : RecordStore
{
    private readonly string root = Path.GetFullPath(root);

    public override string Description => $"the folder {root}";

    protected override IReadOnlyCollection<string> Paths() => !Directory.Exists(root)
        ? []
        : [.. Directory.EnumerateFiles(root, "*.json", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, AttributesToSkip = FileAttributes.ReparsePoint }).Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))];

    protected override byte[]? Read(string path)
    {
        var file = new FileInfo(Path.Combine(root, path));
        return !file.Exists ? null
            : file.Length > CommitRecord.MaximumBytes ? throw new InvalidDataException($"'{path}' is too large.")
            : File.ReadAllBytes(file.FullName);
    }

    protected override void Write(IReadOnlyDictionary<string, byte[]> files, IReadOnlyCollection<string> deleted, string message)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(deleted);

        // The index goes last, so that it never lists a record that is not there yet.
        foreach (var (path, bytes) in files.OrderBy(file => file.Key == IndexPath))
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, full, overwrite: true);
        }

        foreach (var path in deleted)
        {
            var full = Path.Combine(root, path);
            File.Delete(full);
            if (Path.GetDirectoryName(full) is { } folder && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
    }
}

/// <summary>
/// A store on a branch of the local clone that shares no commit with the code. It is written with git's plumbing, so
/// neither the working tree nor the index the person is using is touched. It is never fetched or pushed here.
/// </summary>
public sealed class GitBranchStore(Git git, string branch) : RecordStore
{
    private Dictionary<string, string>? blobs;

    public string Branch { get; } = branch;

    /// <summary>The local ref the store reads and writes.</summary>
    public string Ref => "refs/heads/" + Branch;

    public override string Description => $"the branch {Branch}";

    /// <summary>The branch's tip, or null when it does not exist yet.</summary>
    public string? Tip() => git.TryText("rev-parse", "--verify", "--quiet", Ref) is { Length: > 0 } tip ? tip : null;

    protected override IReadOnlyCollection<string> Paths() => Blobs().Keys;

    protected override byte[]? Read(string path)
    {
        if (!Blobs().TryGetValue(path, out var blob))
        {
            return null;
        }

        return long.Parse(git.Text("cat-file", "-s", blob), System.Globalization.CultureInfo.InvariantCulture) > CommitRecord.MaximumBytes
            ? throw new InvalidDataException($"'{path}' is too large.")
            : git.Run(["cat-file", "blob", blob]);
    }

    protected override void Write(IReadOnlyDictionary<string, byte[]> files, IReadOnlyCollection<string> deleted, string message)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(deleted);
        var tip = Tip();
        var index = Path.Combine(Path.GetTempPath(), "diffra-index-" + Guid.NewGuid().ToString("N"));
        var environment = new Dictionary<string, string>
        {
            ["GIT_INDEX_FILE"] = index,
            ["GIT_AUTHOR_NAME"] = "Diffra",
            ["GIT_AUTHOR_EMAIL"] = "history@diffra.invalid",
            ["GIT_COMMITTER_NAME"] = "Diffra",
            ["GIT_COMMITTER_EMAIL"] = "history@diffra.invalid",
        };
        try
        {
            if (tip is not null)
            {
                git.Run(["read-tree", tip], environment: environment);
            }

            // Mode 0 deletes a path. Every change goes in one call, whatever the number of files.
            var changes = new StringBuilder();
            var zero = string.Empty;
            foreach (var (path, bytes) in files)
            {
                var blob = Encoding.ASCII.GetString(git.Run(["hash-object", "-w", "--stdin"], bytes)).Trim();
                zero = new string('0', blob.Length);
                changes.Append("100644 ").Append(blob).Append('\t').Append(path).Append('\n');
            }

            foreach (var path in deleted)
            {
                changes.Append("0 ").Append('0', zero.Length).Append('\t').Append(path).Append('\n');
            }

            git.Run(["update-index", "--index-info"], Encoding.UTF8.GetBytes(changes.ToString()), environment);
            var tree = Encoding.ASCII.GetString(git.Run(["write-tree"], environment: environment)).Trim();
            if (tip is not null && git.Text("rev-parse", tip + "^{tree}") == tree)
            {
                return;
            }

            string[] commit = tip is null ? ["commit-tree", tree, "-m", message] : ["commit-tree", tree, "-p", tip, "-m", message];
            var made = Encoding.ASCII.GetString(git.Run(commit, environment: environment)).Trim();

            // The old value is given, so that two writers on one clone cannot lose each other's record.
            git.Run(["update-ref", "-m", "diffra: " + message, Ref, made, tip ?? zero]);
        }
        finally
        {
            File.Delete(index);
            blobs = null;
        }
    }

    private Dictionary<string, string> Blobs()
    {
        if (blobs is not null)
        {
            return blobs;
        }

        blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Tip() is { } tip)
        {
            foreach (var line in Encoding.UTF8.GetString(git.Run(["ls-tree", "-r", "-z", tip])).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var tab = line.IndexOf('\t', StringComparison.Ordinal);
                var parts = line[..tab].Split(' ');
                if (parts[1] == "blob" && parts[0] != "120000")
                {
                    blobs[line[(tab + 1)..]] = parts[2];
                }
            }
        }

        return blobs;
    }

    /// <summary>Forgets what was read, after something else moved the branch.</summary>
    public void Refresh() => blobs = null;
}

/// <summary>
/// Moves a history branch between a clone and its remote. Only the companion program uses this: the core program
/// does not reach the network (docs/adr/0007-packaging-providers-and-the-action.md, decision 3).
/// </summary>
public sealed class GitRemote(Git git, string remote)
{
    private const int Attempts = 6;

    /// <summary>Brings the remote's branch into the clone. Returns false when the remote has none.</summary>
    public bool Fetch(string branch)
    {
        if (git.Text("ls-remote", "--heads", remote, "refs/heads/" + branch).Length == 0)
        {
            return false;
        }

        git.Run(["fetch", "--no-tags", "--force", remote, $"refs/heads/{branch}:refs/heads/{branch}"]);
        return true;
    }

    /// <summary>
    /// Adds records and pushes them. When another job pushed first, this takes that job's branch and adds the
    /// records again, so neither is lost. The branch is never forced.
    /// </summary>
    public void Push(string branch, IReadOnlyList<CommitRecord> records, Action<TimeSpan>? wait = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            Fetch(branch);
            var store = new GitBranchStore(git, branch);
            store.Add(records);
            try
            {
                git.Run(["push", remote, $"{store.Ref}:{store.Ref}"]);
                return;
            }
            catch (GitException exception) when (attempt < Attempts && (exception.Message.Contains("rejected", StringComparison.Ordinal) || exception.Message.Contains("cannot lock ref", StringComparison.Ordinal)))
            {
                // Jobs that collided once must not collide again in step.
                var delay = TimeSpan.FromMilliseconds(Random.Shared.Next(200, 1000 * attempt));
                (wait ?? Thread.Sleep)(delay);
            }
        }
    }
}
