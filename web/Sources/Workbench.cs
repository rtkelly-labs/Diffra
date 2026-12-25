using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Diffra.Engine;

namespace Diffra.Web.Sources;

/// <summary>
/// The files somebody opened, told apart by what is in them. Nothing leaves the browser.
/// </summary>
public sealed class Workbench
{
    /// <summary>The most a file, or everything in an archive, may hold.</summary>
    public const int MaximumBytes = 64 * 1024 * 1024;

    private readonly Dictionary<(string Commit, string Workflow), CommitRecord> records = [];

    public string? RootFile { get; set; }

    /// <summary>A result that was in the files, shown as it is.</summary>
    public DiffraResult? Given { get; private set; }

    /// <summary>What could not be used, and why.</summary>
    public List<string> Problems { get; } = [];

    /// <summary>The commits there are records of, newest first.</summary>
    public IReadOnlyList<WindowCommit> Commits =>
        [.. records.Values.GroupBy(record => record.Commit, StringComparer.Ordinal).OrderByDescending(group => group.Max(record => record.Time)).ThenBy(group => group.Key, StringComparer.Ordinal).Select(group => new WindowCommit(group.Key, [.. group]))];

    public Task<IReadOnlyList<CommitRecord>> Records(string commit) => Task.FromResult<IReadOnlyList<CommitRecord>>([.. records.Values.Where(record => record.Commit == commit)]);

    public void Add(CommitRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        records[(record.Commit, record.Workflow)] = record;
    }

    public void Add(string name, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(bytes);
        try
        {
            if (bytes.AsSpan().StartsWith("PK\u0003\u0004"u8))
            {
                Unpack(name, bytes);
            }
            else if (name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase))
            {
                RootFile = Encoding.UTF8.GetString(bytes);
            }
            else if (name.EndsWith(".ndjson", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    Add(CommitRecord.Parse(Encoding.UTF8.GetBytes(line)));
                }
            }
            else
            {
                Document(name, bytes);
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or InvalidOperationException)
        {
            Problems.Add($"{name}: {exception.Message}");
        }
    }

    /// <summary>
    /// The result to show: the newest commit judged against the others by the root file, or the result that was in
    /// the files. Null when there is not enough for either.
    /// </summary>
    public DiffraResult? Compare()
    {
        var commits = Commits;
        if (RootFile is null || commits.Count == 0)
        {
            return Given;
        }

        var (root, rules) = RecordsSource.Load(RootFile);
        return Evaluation.Run(new EvaluationInput(root, rules, commits[0].Records, [.. commits.Skip(1)], PointKind.Given) { OnTarget = true });
    }

    private void Document(string name, byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var schema = document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("schema", out var given) ? given.ToString() : null;
        switch (schema)
        {
            case ResultJson.SchemaId:
                Given = ResultJson.Read(bytes);
                break;
            case CommitRecord.SchemaId:
                Add(CommitRecord.Parse(bytes));
                break;
            default:
                Problems.Add($"{name} is not a result, a record or a root file. The page Convert reads other tools' files.");
                break;
        }
    }

    // The artifact diffra-result, or a folder of records. Other files in it are left alone.
    private void Unpack(string name, byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes));
        long left = MaximumBytes;
        foreach (var entry in archive.Entries.Where(entry => Path.GetExtension(entry.Name) is ".json" or ".ndjson" or ".yml" && entry.Name is not ("index.json" or "event.json" or "otlp.json" or "shields.json" or "codequality.json")))
        {
            // The length in the archive's list is only a claim, so what is read is counted.
            using var stream = entry.Open();
            var copy = new MemoryStream();
            var buffer = new byte[81920];
            for (var read = stream.Read(buffer); read > 0; read = stream.Read(buffer))
            {
                left -= read;
                if (left < 0)
                {
                    throw new InvalidDataException($"{name} holds more than {MaximumBytes / 1024 / 1024} MiB.");
                }

                copy.Write(buffer, 0, read);
            }

            Add(entry.Name, copy.ToArray());
        }
    }
}
