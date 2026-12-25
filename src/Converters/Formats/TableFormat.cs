using System.Globalization;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>One row a table converter read: its case, and the number each source name holds.</summary>
/// <param name="Read">Gives the raw text of a source, or null when the row has none.</param>
/// <param name="Unit">Nanoseconds in one of the row's time unit, for a duration column.</param>
internal record TableRow(string Case, Func<string, string?> Read, ExactDecimal Unit);

/// <summary>
/// A converter for one table format. It selects the declared columns, or the converter's own, and holds each
/// number exactly. A case found twice is rejected unless the option <c>duplicates</c> says how to combine it.
/// </summary>
internal abstract class TableFormat(string name, string reads, string duplicates = "reject") : FormatConverter(name, DatasetCatalog.Table, reads)
{
    protected const BetterDirection Lower = BetterDirection.Lower;
    protected const BetterDirection Higher = BetterDirection.Higher;

    protected static readonly ExactDecimal Nanosecond = ExactDecimal.From(1);
    protected static readonly ExactDecimal Millisecond = ExactDecimal.From(1_000_000);
    protected static readonly ExactDecimal Second = ExactDecimal.From(1_000_000_000);

    protected abstract IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output);

    /// <summary>The columns to read, for a format whose own columns depend on what the file holds.</summary>
    protected virtual IReadOnlyList<ColumnDefinition> ColumnsOf(IReadOnlyList<TableRow> rows, ConverterContext context) =>
        context.Columns ?? (DefaultColumns.Count > 0 ? DefaultColumns : throw new ConverterException($"The {Name} converter has no columns of its own; declare them under 'columns'."));

    protected static ColumnDefinition Duration(string name, string source, BetterDirection better = Lower) => new(name, source, MeasureKind.Duration, null, better);

    protected sealed override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var combine = context.Options.GetValueOrDefault("duplicates") ?? duplicates;
        var rows = Rows(files, context, output).ToList();
        foreach (var column in ColumnsOf(rows, context))
        {
            output.Empty(column.Name);
            var values = new Dictionary<string, List<ExactDecimal>>(StringComparer.Ordinal);
            var unread = 0;
            foreach (var row in rows)
            {
                if (row.Read(column.Source ?? column.Name) is not { Length: > 0 } text)
                {
                    continue;
                }

                if (Values.Number(text) is not { } number)
                {
                    unread++;
                    continue;
                }

                if (column.Kind == MeasureKind.Duration)
                {
                    number *= row.Unit;
                }

                if (!values.TryGetValue(row.Case, out var held))
                {
                    values[row.Case] = held = [];
                }

                held.Add(number);
            }

            foreach (var (key, held) in values)
            {
                output.Keyed(column.Name, key, Combine(combine, held, key).Round(Values.Places));
            }

            if (unread > 0)
            {
                output.Note($"Column '{column.Name}' has {unread.ToString(CultureInfo.InvariantCulture)} cells that are not numbers; they are left out.");
            }
        }
    }

    private static ExactDecimal Combine(string how, List<ExactDecimal> values, string key)
    {
        if (values.Count == 1)
        {
            return values[0];
        }

        values.Sort();
        var middle = values.Count / 2;
        return how switch
        {
            "median" => values.Count % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]).DivideBy(ExactDecimal.From(2), Values.Places + 1),
            "mean" => values.Aggregate((sum, value) => sum + value).DivideBy(ExactDecimal.From(values.Count), Values.Places + 1),
            "min" => values[0],
            "max" => values[^1],
            "sum" => values.Aggregate((sum, value) => sum + value),
            "reject" => throw new ConverterException($"The case '{key}' occurs {values.Count} times. Set the option 'duplicates' to median, mean, min, max or sum to combine them."),
            _ => throw new ConverterException($"The option 'duplicates' is reject, median, mean, min, max or sum, not '{how}'."),
        };
    }

    /// <summary>The time unit the option <c>durationUnit</c> names, or the format's own.</summary>
    protected static ExactDecimal Unit(ConverterContext context, ExactDecimal usual) =>
        context.Options.TryGetValue("durationUnit", out var unit)
            ? Values.Nanoseconds(unit) ?? throw new ConverterException($"The option 'durationUnit' is ns, us, ms, s or min, not '{unit}'.")
            : usual;
}
