using System.Globalization;
using System.Text;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>Delimited text with a header row, read by RFC 4180's quoting rules.</summary>
internal sealed class CsvFormat() : TableFormat("csv", "CSV or TSV with a header row")
{
    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var delimiter = context.Options.GetValueOrDefault("delimiter") switch
        {
            null => ',',
            "tab" or "\\t" or "\t" => '\t',
            { Length: 1 } text => text[0],
            var other => throw new ConverterException($"The option 'delimiter' is one character or 'tab', not '{other}'."),
        };
        var keys = RowKeys.Of(context);
        foreach (var file in files)
        {
            string[]? header = null;
            var number = 0;
            foreach (var fields in Records(Input.ParseText(file), delimiter, file.Path))
            {
                number++;
                if (header is null)
                {
                    header = fields;
                    if (header.Distinct(StringComparer.Ordinal).Count() != header.Length)
                    {
                        throw new ConverterException($"'{file.Path}' names a column twice in its header.");
                    }

                    if (keys.FirstOrDefault(key => !header.Contains(key, StringComparer.Ordinal)) is { } missing)
                    {
                        throw new ConverterException($"'{file.Path}' has no key column '{missing}'.");
                    }

                    continue;
                }

                if (fields.Length != header.Length)
                {
                    throw new ConverterException($"'{file.Path}' record {number} has {fields.Length} fields; its header has {header.Length}.");
                }

                var names = header;
                string? Cell(string source) => Array.IndexOf(names, source) is var index and >= 0 ? fields[index] : null;
                yield return new TableRow(RowKeys.Case(keys, Cell), Cell, Unit(context, Nanosecond));
            }
        }
    }

    private static IEnumerable<string[]> Records(string text, char delimiter, string path)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (quoted)
            {
                if (character != '"')
                {
                    field.Append(character);
                }
                else if (index + 1 < text.Length && text[index + 1] == '"')
                {
                    field.Append('"');
                    index++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (character == '"' && field.Length == 0)
            {
                quoted = true;
            }
            else if (character == delimiter)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else if (character is '\n' or '\r')
            {
                if (character == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                {
                    index++;
                }

                if (fields.Count > 0 || field.Length > 0)
                {
                    fields.Add(field.ToString());
                    yield return [.. fields];
                }

                fields.Clear();
                field.Clear();
            }
            else
            {
                field.Append(character);
            }
        }

        if (quoted)
        {
            throw new ConverterException($"'{path}' ends inside a quoted field.");
        }

        if (fields.Count > 0 || field.Length > 0)
        {
            fields.Add(field.ToString());
            yield return [.. fields];
        }
    }
}

/// <summary>The case of a row, from the columns the option <c>key</c> names.</summary>
internal static class RowKeys
{
    public static string[] Of(ConverterContext context) =>
        context.Options.TryGetValue("key", out var key) && key.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } keys
            ? keys
            : throw new ConverterException("Name the column or columns that identify a row with the option 'key'.");

    public static string Case(string[] keys, Func<string, string?> cell) =>
        keys.Length == 1 ? cell(keys[0]) ?? string.Empty : string.Join(", ", keys.Select(key => $"{key}={cell(key)}"));
}

/// <summary>A JSON array of objects, or JSON Lines, with dotted paths as sources.</summary>
internal sealed class JsonTableFormat() : TableFormat("json-table", "A JSON array of objects, or JSON Lines")
{
    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output) => Rows(files, context);

    internal static IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context)
    {
        var keys = RowKeys.Of(context);
        var unit = Unit(context, Nanosecond);
        foreach (var file in files)
        {
            foreach (var row in Items(file, context.Options.GetValueOrDefault("rows")))
            {
                string? Cell(string source) => row.At(source)?.ToString();
                yield return new TableRow(RowKeys.Case(keys, Cell), Cell, unit);
            }
        }
    }

    private static List<JsonElement> Items(InputFile file, string? rows)
    {
        // JSON Lines has one value per line; anything else is one document.
        var first = file.Bytes.AsSpan().TrimStart(" \t\r\n"u8);
        if (rows is null && first.Length > 0 && first[0] == (byte)'{')
        {
            return [.. Input.JsonLines(file)];
        }

        using var document = Input.ParseJson(file);
        var list = rows is null ? document.RootElement : document.RootElement.At(rows) ?? throw new ConverterException($"'{file.Path}' has no '{rows}'.");
        return list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Select(item => item.Clone())]
            : throw new ConverterException($"'{file.Path}' does not hold an array of rows{(rows is null ? "; name where it is with the option 'rows'" : $" at '{rows}'")}.");
    }
}

/// <summary>k6's end-of-test summary, from <c>--summary-export</c> or <c>handleSummary</c>. A case is a metric.</summary>
internal sealed class K6Format() : TableFormat("k6", "k6 end-of-test summary JSON")
{
    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
    [
        Duration("medianTime", "med"),
        Duration("p95Time", "p(95)"),
        new("count", "count", MeasureKind.Count, "events", BetterDirection.None),
        new("passRate", "passRate", MeasureKind.Ratio, null, BetterDirection.None),
    ];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            foreach (var metric in (document.RootElement.Get("metrics") ?? throw new ConverterException($"'{file.Path}' is not a k6 summary: it has no metrics.")).EnumerateObject())
            {
                var values = (metric.Value.Get("values") ?? metric.Value).Clone();
                var isTime = metric.Value.Text("contains") is not { } contains || contains == "time";
                yield return new TableRow(metric.Name, source => source switch
                {
                    "med" or "p(95)" when !isTime => null,
                    "passRate" when values.Get("passes") is not null => (values.Get("rate") ?? values.Get("value"))?.ToString(),
                    "passRate" => null,
                    _ => values.Get(source)?.ToString(),
                }, Millisecond);
            }
        }
    }
}

/// <summary>Lighthouse reports. A case is the page; several runs of one page give their median.</summary>
internal sealed class LighthouseFormat() : TableFormat("lighthouse", "Lighthouse JSON", duplicates: "median")
{
    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
    [
        new("performance", "categories.performance.score", MeasureKind.Ratio, null, Higher),
        new("accessibility", "categories.accessibility.score", MeasureKind.Ratio, null, Higher),
        new("bestPractices", "categories.best-practices.score", MeasureKind.Ratio, null, Higher),
        new("seo", "categories.seo.score", MeasureKind.Ratio, null, Higher),
        Duration("firstContentfulPaint", "audits.first-contentful-paint.numericValue"),
        Duration("largestContentfulPaint", "audits.largest-contentful-paint.numericValue"),
        Duration("totalBlockingTime", "audits.total-blocking-time.numericValue"),
        new("layoutShift", "audits.cumulative-layout-shift.numericValue", MeasureKind.Decimal, "score", Lower),
        new("transferSize", "audits.total-byte-weight.numericValue", MeasureKind.Bytes, null, Lower),
    ];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            var row = document.RootElement.Clone();
            if (row.Get("audits") is null)
            {
                throw new ConverterException($"'{file.Path}' is not a Lighthouse report: it has no audits.");
            }

            // The host differs between preview deployments, so only the path names the page.
            var url = row.Text("requestedUrl") ?? row.Text("finalUrl") ?? "/";
            yield return new TableRow(Uri.TryCreate(url, UriKind.Absolute, out var page) ? page.PathAndQuery : url, source => row.At(source)?.ToString(), Millisecond);
        }
    }
}
