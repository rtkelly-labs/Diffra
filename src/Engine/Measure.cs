using System.Globalization;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Engine;

/// <summary>
/// One recorded value: a number, text, a list of text, or several named parts, one of which may be the
/// <c>tag</c> of a variant such as a test's outcome.
/// </summary>
public sealed class Measure : IEquatable<Measure>
{
    private const string TagPart = "tag";
    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    private Measure(string? text, IReadOnlyDictionary<string, string>? parts)
    {
        Text = text;
        Parts = parts ?? None;
        Number = ExactDecimal.TryParse(text, out var number) ? number : null;
    }

    /// <summary>The value as recorded, or null when it has parts.</summary>
    public string? Text { get; }

    /// <summary>The value as a number, or null when it is not one.</summary>
    public ExactDecimal? Number { get; }

    public IReadOnlyDictionary<string, string> Parts { get; }

    public string? Tag => Parts.GetValueOrDefault(TagPart);

    public static Measure Of(string text) => new(text, null);

    public static Measure Of(IReadOnlyDictionary<string, string> parts) => new(null, parts);

    /// <summary>The part of a record as a value of its own, or null.</summary>
    public Measure? Part(string name) => Parts.TryGetValue(name, out var text) ? Of(text) : null;

    /// <summary>Reads what a record holds in a <c>value</c> member.</summary>
    public static Measure From(JsonElement value) => value.ValueKind == JsonValueKind.Object
        ? Of(value.EnumerateObject().ToDictionary(part => part.Name, part => Flat(part.Value), StringComparer.Ordinal))
        : Of(Flat(value));

    private static string Flat(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => string.Join(" → ", value.EnumerateArray().Select(Flat)),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => value.ToString(),
    };

    public bool Equals(Measure? other)
    {
        if (other is null)
        {
            return false;
        }

        if (Number is { } mine && other.Number is { } theirs)
        {
            return mine.CompareTo(theirs) == 0;
        }

        return Text == other.Text && Parts.Count == other.Parts.Count && Parts.All(part => other.Parts.TryGetValue(part.Key, out var value) && value == part.Value);
    }

    public override bool Equals(object? obj) => Equals(obj as Measure);

    public override int GetHashCode() => Number is { } number
        ? number.ToDouble().GetHashCode()
        : HashCode.Combine(Text, Parts.Count);

    public override string ToString() => Text ?? Tag ?? string.Join(", ", Parts.OrderBy(part => part.Key, StringComparer.Ordinal).Select(part => $"{part.Key} {part.Value}"));
}

/// <summary>Writes values for people: <c>1.2 MiB</c>, <c>350 ms</c>, <c>81.4%</c>.</summary>
public static class Show
{
    private static readonly (string Unit, double Size)[] Bytes = [("GiB", 1024d * 1024 * 1024), ("MiB", 1024d * 1024), ("KiB", 1024d)];
    private static readonly (string Unit, double Size)[] Durations = [("h", 3600e9), ("min", 60e9), ("s", 1e9), ("ms", 1e6), ("µs", 1e3)];

    /// <summary>A value in the largest unit that keeps it above one.</summary>
    public static string Value(Measure? value, FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (value is null)
        {
            return "none";
        }

        if (value.Number is { } number && field.Numeric)
        {
            return Number(number, field);
        }

        // Of a record, the parts that are compared, each in its own unit.
        var parts = field.Kind != MeasureKind.Record ? [] : (field.Parts ?? []).Where(part => value.Parts.GetValueOrDefault(part.Name) is { Length: > 0 }).Select(part => $"{part.Name} {Value(value.Part(part.Name), part)}").ToList();
        return Short(parts.Count > 0 ? string.Join(", ", parts) : value.ToString());
    }

    /// <summary>A number with its unit.</summary>
    public static string Number(ExactDecimal number, FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return field.Kind switch
        {
            MeasureKind.Bytes => Scaled(number.ToDouble(), Bytes, "B"),
            MeasureKind.Duration => Scaled(number.ToDouble(), Durations, "ns"),
            MeasureKind.Ratio => Round(number.ToDouble() * 100) + "%",
            _ => number.Places == 0
                ? number.Digits.ToString("N0", CultureInfo.InvariantCulture)
                : Round(number.ToDouble()),
        };
    }

    /// <summary>A difference with its sign, and in percent of what it was when that says more.</summary>
    public static string Change(ExactDecimal before, ExactDecimal after, FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var delta = after - before;
        var sign = delta.Sign > 0 ? "+" : delta.Sign < 0 ? "−" : string.Empty;
        if (field.Kind == MeasureKind.Ratio)
        {
            return $"{sign}{Round(Math.Abs(delta.ToDouble() * 100))} points";
        }

        return Relative(before, after) is { } relative
            ? $"{sign}{Round(Math.Abs(relative))}%"
            : sign + Number(delta.Abs(), field);
    }

    /// <summary>The difference in percent of what it was, or null when it was nothing.</summary>
    public static double? Relative(ExactDecimal before, ExactDecimal after) =>
        before.IsZero ? null : ((after - before) * ExactDecimal.From(100)).DivideBy(before.Abs(), 6).ToDouble();

    private static string Scaled(double value, (string Unit, double Size)[] units, string smallest)
    {
        foreach (var (unit, size) in units)
        {
            if (Math.Abs(value) >= size)
            {
                return $"{Round(value / size)} {unit}";
            }
        }

        return $"{Round(value)} {smallest}";
    }

    /// <summary>Three significant digits, or every whole digit when there are more.</summary>
    private static string Round(double value)
    {
        var size = Math.Abs(value);
        var places = size >= 100 || size == 0 ? 0 : size >= 10 ? 1 : size >= 1 ? 2 : Math.Min(6, 2 - (int)Math.Floor(Math.Log10(size)));
        var text = Math.Round(value, places).ToString("N" + places.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return text.Contains('.', StringComparison.Ordinal) ? text.TrimEnd('0').TrimEnd('.') : text;
    }

    private static string Short(string text) => text.Length <= 200 ? text : text[..199] + "…";
}
