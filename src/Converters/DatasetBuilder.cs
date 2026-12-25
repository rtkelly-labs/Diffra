using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters;

/// <summary>
/// Collects the typed values a converter reads and writes them as an entry's <c>data</c>: fields and
/// keys in ordinal order, numbers canonical, and each keyed field cut to its budget.
/// </summary>
public sealed class DatasetBuilder(int? maximumKeys, int? maximumTextLength)
{
    /// <summary>The keys one field keeps when the root file sets no <c>maxKeys</c>.</summary>
    public const int DefaultMaximumKeys = 10_000;

    /// <summary>The length of one text when the root file sets no <c>maxTextLength</c>.</summary>
    public const int DefaultMaximumTextLength = 1_000;

    private const int MaximumNotes = 50;

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly int keyBudget = maximumKeys ?? DefaultMaximumKeys;
    private readonly int textBudget = maximumTextLength ?? DefaultMaximumTextLength;
    private readonly SortedDictionary<string, object> fields = new(StringComparer.Ordinal);
    private readonly List<string> notes = [];

    /// <summary>What the entry says beside its data. The first 50 are kept.</summary>
    public IReadOnlyList<string> Notes => notes;

    public void Note(string text)
    {
        if (notes.Count < MaximumNotes)
        {
            notes.Add(Cut(text, 2000));
        }
    }

    public void Scalar(string field, ExactDecimal value) => fields[field] = value.ToString();

    public void Scalar(string field, long value) => Scalar(field, ExactDecimal.From(value));

    public void Scalar(string field, string text) => fields[field] = Text(text);

    public void Scalar(string field, IReadOnlyList<string> list) => fields[field] = list;

    /// <summary>Sets a field that is one record or variant. A part that is null is left out.</summary>
    public void Scalar(string field, IEnumerable<(string Name, object? Value)> parts) => fields[field] = Parts(parts);

    /// <summary>Sets one keyed number. A key with a higher <paramref name="priority"/> is kept first.</summary>
    public void Keyed(string field, string key, ExactDecimal value, double priority = 0) =>
        Members(field)[Key(key)] = (value.ToString(), priority);

    /// <summary>Sets one keyed record or variant. A part that is null is left out.</summary>
    public void Keyed(string field, string key, IEnumerable<(string Name, object? Value)> parts, double priority = 0) =>
        Members(field)[Key(key)] = (Parts(parts), priority);

    /// <summary>Whether a keyed field already has the key.</summary>
    public bool Has(string field, string key) => fields.TryGetValue(field, out var members) && ((Dictionary<string, (object, double)>)members).ContainsKey(Key(key));

    /// <summary>Makes sure a keyed field is written even when it holds nothing.</summary>
    public void Empty(string field) => Members(field);

    /// <summary>The data as JSON, and how many keys each field dropped.</summary>
    public (string Data, IReadOnlyDictionary<string, int> Truncated) Build()
    {
        var truncated = new SortedDictionary<string, int>(StringComparer.Ordinal);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            foreach (var (field, content) in fields)
            {
                writer.WriteStartObject(field);
                if (content is Dictionary<string, (object Value, double Priority)> members)
                {
                    var kept = members.AsEnumerable();
                    if (members.Count > keyBudget)
                    {
                        truncated[field] = members.Count - keyBudget;
                        kept = members.OrderByDescending(member => member.Value.Priority).ThenBy(member => member.Key, StringComparer.Ordinal).Take(keyBudget);
                    }

                    foreach (var (key, member) in kept.OrderBy(member => member.Key, StringComparer.Ordinal))
                    {
                        writer.WriteStartObject(key);
                        Write(writer, member.Value);
                        writer.WriteEndObject();
                    }
                }
                else
                {
                    Write(writer, content);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return (Encoding.UTF8.GetString(stream.ToArray()), truncated);
    }

    /// <summary>Text cut to a length in characters, ending with <c>…</c> when it was cut, and valid Unicode.</summary>
    public static string Cut(string text, int length)
    {
        ArgumentNullException.ThrowIfNull(text);
        var builder = new StringBuilder(Math.Min(text.Length, length + 1));
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (++count > length)
            {
                // The last character makes room for the mark that says the text was cut.
                builder.Length -= builder.Length > 1 && char.IsLowSurrogate(builder[^1]) ? 2 : 1;
                return builder.Append('…').ToString();
            }

            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    private List<(string Name, object Value)> Parts(IEnumerable<(string Name, object? Value)> parts) =>
        [.. parts.Where(part => part.Value is not null).OrderBy(part => part.Name, StringComparer.Ordinal).Select(part => (part.Name, Part(part.Value!)))];

    private string Text(string text) => Cut(text, textBudget);

    private object Part(object value) => value switch
    {
        string text => Text(text),
        ExactDecimal number => number.ToString(),
        long number => number.ToString(CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        IReadOnlyList<string> list => list,
        _ => throw new ArgumentException($"A {value.GetType().Name} is not a recorded value.", nameof(value)),
    };

    // A key holds no control character and no lone surrogate, and is at most 1,000 characters.
    private static string Key(string key)
    {
        var clean = new StringBuilder(key.Length);
        foreach (var rune in key.EnumerateRunes())
        {
            clean.Append(Rune.IsControl(rune) ? " " : rune.ToString());
        }

        var text = clean.ToString().Trim();
        return text.Length == 0 ? "<empty>" : Cut(text, 1000);
    }

    private Dictionary<string, (object Value, double Priority)> Members(string field)
    {
        if (!fields.TryGetValue(field, out var members))
        {
            fields[field] = members = new Dictionary<string, (object, double)>(StringComparer.Ordinal);
        }

        return (Dictionary<string, (object, double)>)members;
    }

    private static void Write(Utf8JsonWriter writer, object value)
    {
        writer.WritePropertyName("value");
        if (value is List<(string Name, object Value)> parts)
        {
            writer.WriteStartObject();
            foreach (var part in parts)
            {
                writer.WritePropertyName(part.Name);
                WriteLeaf(writer, part.Value);
            }

            writer.WriteEndObject();
            return;
        }

        WriteLeaf(writer, value);
    }

    private static void WriteLeaf(Utf8JsonWriter writer, object value)
    {
        if (value is IReadOnlyList<string> list)
        {
            writer.WriteStartArray();
            foreach (var item in list)
            {
                writer.WriteStringValue(item);
            }

            writer.WriteEndArray();
            return;
        }

        writer.WriteStringValue((string)value);
    }
}
