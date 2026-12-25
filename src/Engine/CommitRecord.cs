using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Engine;

/// <summary>Where a record was collected. Every part is optional: a record made by hand has none.</summary>
public sealed record RunInfo(string? Provider = null, string? Id = null, int? Attempt = null, string? Url = null);

/// <summary>
/// What one workflow recorded for one commit: the merged entries of its jobs and what the merge found. Its form is
/// <c>schemas/record-v1.schema.json</c>, and docs/history.md#records describes it.
/// </summary>
public sealed record CommitRecord(string Commit, DateTimeOffset Time, IReadOnlyList<RecordEntry> Entries)
{
    public const string SchemaId = "https://diffra.net/schemas/record-v1.schema.json";

    /// <summary>The name used when a repository does not name its workflows.</summary>
    public const string DefaultWorkflow = "default";

    /// <summary>The largest record read, in bytes.</summary>
    public const int MaximumBytes = 64 * 1024 * 1024;

    private static readonly JsonWriterOptions Writing = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public string Workflow { get; init; } = DefaultWorkflow;

    /// <summary>The commit's parents, so that ancestry can be followed without a clone.</summary>
    public IReadOnlyList<string> Parents { get; init; } = [];

    /// <summary>The first line of the commit's message.</summary>
    public string? Subject { get; init; }

    /// <summary>The branch it was recorded on, when it was one.</summary>
    public string? Branch { get; init; }

    public RunInfo? Run { get; init; }

    /// <summary>The SHA-256 of the root file the values were collected under.</summary>
    public string? RootFile { get; init; }

    /// <summary>The version of Diffra that wrote the record.</summary>
    public string? Tool { get; init; }

    /// <summary>What the merge of the jobs' entries found.</summary>
    public IReadOnlyList<MergeFinding> Findings { get; init; } = [];

    /// <summary>Writes the record as one JSON object, the same bytes for the same record.</summary>
    public byte[] ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, Writing))
        {
            writer.WriteStartObject();
            writer.WriteString("schema", SchemaId);
            writer.WriteString("commit", Commit);
            writer.WriteString("workflow", Workflow);
            writer.WriteString("time", Time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            writer.WriteStartArray("parents");
            foreach (var parent in Parents)
            {
                writer.WriteStringValue(parent);
            }

            writer.WriteEndArray();
            Optional(writer, "subject", Subject);
            Optional(writer, "branch", Branch);
            Optional(writer, "rootFile", RootFile);
            Optional(writer, "tool", Tool);
            if (Run is { } run)
            {
                writer.WriteStartObject("run");
                Optional(writer, "provider", run.Provider);
                Optional(writer, "id", run.Id);
                if (run.Attempt is { } attempt)
                {
                    writer.WriteNumber("attempt", attempt);
                }

                Optional(writer, "url", run.Url);
                writer.WriteEndObject();
            }

            writer.WriteStartArray("findings");
            foreach (var finding in Findings)
            {
                writer.WriteStartObject();
                writer.WriteString("kind", JsonNamingPolicy.KebabCaseLower.ConvertName(finding.Kind.ToString()));
                writer.WriteString("message", finding.Message);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("entries");
            foreach (var entry in Entries)
            {
                writer.WriteRawValue(entry.Json);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>
    /// Reads a record. Throws <see cref="InvalidDataException"/> when it is not one, or when a newer Diffra wrote
    /// it in a form this one does not know.
    /// </summary>
    public static CommitRecord Parse(ReadOnlyMemory<byte> json)
    {
        if (json.Length > MaximumBytes)
        {
            throw new InvalidDataException($"The record is larger than {MaximumBytes / 1024 / 1024} MiB.");
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = RecordEntries.MaximumDepth, AllowDuplicateProperties = false });
            var root = document.RootElement;
            var schema = Text(root, "schema");
            if (schema != SchemaId)
            {
                throw new InvalidDataException($"The record has the schema '{schema}', which this version does not read.");
            }

            var commit = Text(root, "commit");
            if (commit is null || !IsCommit(commit) || !DateTimeOffset.TryParse(Text(root, "time"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time))
            {
                throw new InvalidDataException("The record has no valid commit and time.");
            }

            var entries = root.GetProperty("entries").EnumerateArray().Select(entry => RecordEntries.Parse(entry.GetRawText())).ToList();
            if (entries.Exists(entry => entry.Commit != commit))
            {
                throw new InvalidDataException("The record holds an entry for another commit.");
            }

            var run = root.TryGetProperty("run", out var given) ? given : default;
            return new CommitRecord(commit, time, entries)
            {
                Workflow = Text(root, "workflow") ?? DefaultWorkflow,
                Parents = [.. Items(root, "parents").Select(parent => parent.GetString()!).Where(IsCommit)],
                Subject = Text(root, "subject"),
                Branch = Text(root, "branch"),
                RootFile = Text(root, "rootFile"),
                Tool = Text(root, "tool"),
                Run = run.ValueKind != JsonValueKind.Object ? null : new RunInfo(
                    Text(run, "provider"),
                    Text(run, "id"),
                    run.TryGetProperty("attempt", out var attempt) && attempt.TryGetInt32(out var number) ? number : null,
                    Text(run, "url")),
                Findings =
                [
                    .. Items(root, "findings").Select(finding => new MergeFinding(
                        Enum.TryParse<MergeFindingKind>(Text(finding, "kind")?.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var kind) ? kind : MergeFindingKind.Rejected,
                        Text(finding, "message") ?? string.Empty)),
                ],
            };
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException($"The record is not valid: {exception.Message}", exception);
        }
    }

    /// <summary>Whether text is a full commit id, SHA-1 or SHA-256.</summary>
    public static bool IsCommit(string? text) => text is { Length: 40 or 64 } && text.All(char.IsAsciiHexDigitLower);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static JsonElement.ArrayEnumerator Items(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : default;

    private static void Optional(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is not null)
        {
            writer.WriteString(name, value);
        }
    }
}
