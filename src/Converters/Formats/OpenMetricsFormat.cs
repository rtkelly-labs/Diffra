using System.Globalization;
using System.Text;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// OpenMetrics text, and the Prometheus text format it grew from. A row is a label set, a column a metric.
/// The rules are in docs/datasets.md#default-columns.
/// </summary>
internal sealed class OpenMetricsFormat() : TableFormat("openmetrics", "OpenMetrics and Prometheus text")
{
    private sealed record Family(string Type, string? Unit);

    /// <summary>A row, with every metric the files hold and its family, which choose the default columns.</summary>
    private sealed record MetricRow(string Case, Func<string, string?> Read, ExactDecimal Unit, IReadOnlyDictionary<string, (string Name, Family Family)> Metrics) : TableRow(Case, Read, Unit);

    protected override IReadOnlyList<ColumnDefinition> ColumnsOf(IReadOnlyList<TableRow> rows, ConverterContext context)
    {
        if (context.Columns is { } declared)
        {
            return declared;
        }

        var columns = new List<ColumnDefinition>();
        foreach (var (sample, (family, definition)) in rows.OfType<MetricRow>().Take(1).SelectMany(row => row.Metrics).OrderBy(item => item.Key, StringComparer.Ordinal))
        {
            var usable = definition.Type is "gauge" or "unknown" or "untyped" ? sample == family : definition.Type == "counter" && (sample == family + "_total" || sample == family);
            if (!usable)
            {
                continue;
            }

            var name = Camel(family);
            if (columns.Exists(column => column.Name == name))
            {
                throw new ConverterException($"Two metric families give the column '{name}'; declare the columns.");
            }

            columns.Add(new ColumnDefinition(name, sample, MeasureKind.Decimal, definition.Unit, BetterDirection.None));
        }

        return columns;
    }

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var found = new Dictionary<string, (string Name, Family Family)>(StringComparer.Ordinal);
        var skipped = 0;
        var rows = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var families = new Dictionary<string, Family>(StringComparer.Ordinal);
            var ended = false;
            foreach (var (number, line) in Input.Lines(file))
            {
                if (ended && line.Length > 0)
                {
                    throw new ConverterException($"'{file.Path}' line {number} follows '# EOF'.");
                }

                if (line.StartsWith('#'))
                {
                    ended = line == "# EOF";
                    Describe(line, families);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var (name, labels, value) = Sample(line, file.Path, number);
                if (value is "NaN" or "+Inf" or "-Inf" or "Inf")
                {
                    skipped++;
                    continue;
                }

                var family = FamilyOf(name, families);
                found[name] = (family ?? name, family is null ? new Family("unknown", null) : families[family]);
                if (!rows.TryGetValue(labels, out var cells))
                {
                    rows[labels] = cells = new Dictionary<string, string>(StringComparer.Ordinal);
                }

                if (!cells.TryAdd(name, value))
                {
                    throw new ConverterException($"'{file.Path}' line {number} gives {name} for {labels} a second time.");
                }
            }
        }

        if (skipped > 0)
        {
            output.Note($"{skipped.ToString(CultureInfo.InvariantCulture)} samples are NaN or infinite and are left out.");
        }

        return rows.Select(row => new MetricRow(row.Key, source => row.Value.GetValueOrDefault(source), Unit(context, Second), found));
    }

    private static void Describe(string line, Dictionary<string, Family> families)
    {
        var parts = line.Split(' ', 4);
        if (parts.Length < 4 || parts[1] is not ("TYPE" or "UNIT"))
        {
            return;
        }

        var held = families.GetValueOrDefault(parts[2]) ?? new Family("unknown", null);
        families[parts[2]] = parts[1] == "TYPE" ? held with { Type = parts[3].Trim() } : held with { Unit = parts[3].Trim() is { Length: > 0 } unit ? unit : null };
    }

    private static string? FamilyOf(string sample, Dictionary<string, Family> families)
    {
        if (families.ContainsKey(sample))
        {
            return sample;
        }

        foreach (var suffix in (string[])["_total", "_created", "_bucket", "_count", "_sum", "_info", "_gcount", "_gsum"])
        {
            if (sample.EndsWith(suffix, StringComparison.Ordinal) && families.ContainsKey(sample[..^suffix.Length]))
            {
                return sample[..^suffix.Length];
            }
        }

        return null;
    }

    private static (string Name, string Labels, string Value) Sample(string line, string path, int number)
    {
        ConverterException Bad() => new($"'{path}' line {number} is not a sample.");
        var at = 0;
        while (at < line.Length && (char.IsAsciiLetterOrDigit(line[at]) || line[at] is '_' or ':'))
        {
            at++;
        }

        if (at == 0 || at == line.Length || char.IsAsciiDigit(line[0]))
        {
            throw Bad();
        }

        var name = line[..at];
        var labels = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (line[at] == '{')
        {
            at++;
            while (true)
            {
                while (at < line.Length && line[at] is ' ' or ',')
                {
                    at++;
                }

                if (at < line.Length && line[at] == '}')
                {
                    at++;
                    break;
                }

                var equals = line.IndexOf('=', at);
                if (equals < 0 || equals + 1 >= line.Length || line[equals + 1] != '"')
                {
                    throw Bad();
                }

                // The value is kept as written, with its escapes, so a comma or quote in it is no separator.
                var end = equals + 2;
                while (end < line.Length && line[end] != '"')
                {
                    end += line[end] == '\\' ? 2 : 1;
                }

                if (end >= line.Length || !labels.TryAdd(line[at..equals].Trim(), line[(equals + 2)..end]))
                {
                    throw Bad();
                }

                at = end + 1;
            }
        }

        var rest = line[at..].Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (rest.Length == 0 || (rest[0] is not ("NaN" or "+Inf" or "-Inf" or "Inf") && Values.Number(rest[0]) is null))
        {
            throw Bad();
        }

        return (name, labels.Count == 0 ? "{}" : string.Join(',', labels.Select(label => $"{label.Key}=\"{label.Value}\"")), rest[0]);
    }

    private static string Camel(string family)
    {
        var name = new StringBuilder();
        var raise = false;
        foreach (var character in family)
        {
            if (character is '_' or ':')
            {
                raise = name.Length > 0;
                continue;
            }

            name.Append(raise ? char.ToUpperInvariant(character) : character);
            raise = false;
        }

        return name.ToString();
    }
}
