using System.Text.Json;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Engine;

/// <summary>One dataset's values for one project and one set of dimension values.</summary>
public sealed class DatasetValues(string project, string dataset, IReadOnlyDictionary<string, string> dimensions)
{
    private readonly Dictionary<string, Dictionary<string, Measure>> fields = new(StringComparer.Ordinal);

    public string Project { get; } = project;

    public string Dataset { get; } = dataset;

    public IReadOnlyDictionary<string, string> Dimensions { get; } = dimensions;

    public EntryStatus Status { get; internal set; } = EntryStatus.Recorded;

    /// <summary>Why it was skipped or failed.</summary>
    public string? Reason { get; internal set; }

    /// <summary>Each field's values by key. A field that is not keyed has one value, under the empty key.</summary>
    public IReadOnlyDictionary<string, Dictionary<string, Measure>> Fields => fields;

    /// <summary>How many keys a budget left out of each field.</summary>
    public Dictionary<string, int> Truncated { get; } = new(StringComparer.Ordinal);

    public List<string> Notes { get; } = [];

    /// <summary>What names this dataset within a record.</summary>
    public string Identity => RecordEntries.IdentityOf(Project, Dataset, null, Dimensions);

    public Measure? Find(string field, string key) => fields.TryGetValue(field, out var values) ? values.GetValueOrDefault(key) : null;

    internal Dictionary<string, Measure> Field(string name)
    {
        if (!fields.TryGetValue(name, out var values))
        {
            fields[name] = values = new Dictionary<string, Measure>(StringComparer.Ordinal);
        }

        return values;
    }

    internal void Drop(string name) => fields.Remove(name);
}

/// <summary>A commit's entries, from every workflow, gathered into one <see cref="DatasetValues"/> for each dataset.</summary>
public sealed class RecordView
{
    private readonly Dictionary<string, DatasetValues> datasets = new(StringComparer.Ordinal);

    private RecordView(IReadOnlyList<CommitRecord> records) => Records = records;

    public IReadOnlyList<CommitRecord> Records { get; }

    public IReadOnlyCollection<DatasetValues> Datasets => datasets.Values;

    public DatasetValues? Find(string identity) => datasets.GetValueOrDefault(identity);

    /// <summary>
    /// Reads the entries. <paramref name="root"/> tells a custom collection's kind and which dataset is a flame
    /// graph; one the root file no longer declares keeps the values as recorded.
    /// </summary>
    public static RecordView Of(IReadOnlyList<CommitRecord> records, RootFileDocument root)
    {
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(root);
        var view = new RecordView(records);
        foreach (var entry in records.SelectMany(record => record.Entries))
        {
            var identity = RecordEntries.IdentityOf(entry.Project, entry.Dataset, null, entry.Dimensions);
            if (!view.datasets.TryGetValue(identity, out var values))
            {
                view.datasets[identity] = values = new DatasetValues(entry.Project, entry.Dataset, entry.Dimensions) { Status = entry.Status };
            }

            values.Notes.AddRange(entry.Notes);
            foreach (var (field, count) in entry.Truncated)
            {
                values.Truncated[field] = count;
            }

            root.Datasets.TryGetValue(entry.Dataset, out var declared);
            if (entry.Status != EntryStatus.Recorded)
            {
                values.Status = entry.Status;
                using var document = JsonDocument.Parse(entry.Json);
                values.Reason = document.RootElement.TryGetProperty("reason", out var reason) ? reason.GetString() : null;
            }
            else if (entry.Value is { } given)
            {
                values.Field(Definitions.CustomField)[entry.Key ?? string.Empty] = Given(given, declared);
            }
            else if (entry.Data is { } data)
            {
                Read(data, values);
                if (declared?.TypeName == DatasetCatalog.FlameGraph)
                {
                    Frames(values);
                }
            }
        }

        return view;
    }

    // Converters write every duration in nanoseconds. One given with --value keeps the unit it was given in.
    private static Measure Given(EntryValue given, RootDataset? declared) =>
        declared?.TypeName == "duration" && ExactDecimal.TryParse(given.Value, out var number) && RuleReader.Nanoseconds(given.Unit ?? declared.Unit) is { } size
            ? Measure.Of((number * ExactDecimal.From(size)).ToString())
            : Measure.Of(given.Value);

    private static void Read(JsonElement data, DatasetValues values)
    {
        foreach (var field in data.EnumerateObject())
        {
            var target = values.Field(field.Name);
            if (field.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // A field's own value and a key called "value" look alike, but a keyed one holds an object.
            if (field.Value.TryGetProperty("value", out var single) && !IsKey(field.Value, single))
            {
                target[string.Empty] = Measure.From(single);
                continue;
            }

            foreach (var key in field.Value.EnumerateObject())
            {
                if (key.Value.ValueKind == JsonValueKind.Object && key.Value.TryGetProperty("value", out var value))
                {
                    target[key.Name] = Measure.From(value);
                }
            }
        }
    }

    private static bool IsKey(JsonElement field, JsonElement value) =>
        value.ValueKind == JsonValueKind.Object
        && value.TryGetProperty("value", out _)
        && (field.EnumerateObject().Count() > 1 || value.EnumerateObject().Count() == 1);

    /// <summary>
    /// Replaces a flame graph's stacks with each frame's share of all samples: on its own, and with everything it
    /// calls. Two runs take different numbers of samples, so only shares can be compared.
    /// </summary>
    private static void Frames(DatasetValues values)
    {
        if (!values.Fields.TryGetValue("stacks", out var stacks) || values.Find("total", string.Empty)?.Number is not { IsZero: false } total)
        {
            return;
        }

        var self = new Dictionary<string, ExactDecimal>(StringComparer.Ordinal);
        var all = new Dictionary<string, ExactDecimal>(StringComparer.Ordinal);
        foreach (var (stack, count) in stacks)
        {
            var frames = stack.Split(';');
            var samples = count.Number ?? ExactDecimal.Zero;
            self[frames[^1]] = self.GetValueOrDefault(frames[^1], ExactDecimal.Zero) + samples;
            foreach (var frame in frames.Distinct(StringComparer.Ordinal))
            {
                all[frame] = all.GetValueOrDefault(frame, ExactDecimal.Zero) + samples;
            }
        }

        var target = values.Field(Definitions.Frames);
        foreach (var (frame, samples) in all)
        {
            target[frame] = Measure.Of(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["total"] = samples.DivideBy(total, 6).ToString(),
                ["self"] = self.GetValueOrDefault(frame, ExactDecimal.Zero).DivideBy(total, 6).ToString(),
            });
        }

        if (values.Truncated.TryGetValue("stacks", out var left))
        {
            values.Truncated[Definitions.Frames] = left;
        }

        values.Drop("stacks");
    }
}
