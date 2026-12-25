using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Parquet;
using Parquet.Schema;

namespace Diffra.Parquet;

/// <summary>Writes the rows of a Parquet file as a JSON array of objects.</summary>
public static class ParquetRows
{
    private const long MaximumRows = 1_000_000;
    private const long MaximumBytes = 256L * 1024 * 1024;

    /// <summary>Reads <paramref name="input"/> and writes its rows to <paramref name="output"/>.</summary>
    /// <param name="only">The columns to read, a nested one with dots; every column when null or empty.</param>
    public static async Task WriteAsync(Stream input, Stream output, IReadOnlyCollection<string>? only = null)
    {
        await using var reader = await ParquetReader.CreateAsync(input).ConfigureAwait(false);
        var metadata = reader.Metadata ?? throw new InvalidDataException("The file has no metadata.");
        if (metadata.NumRows > MaximumRows)
        {
            throw new InvalidDataException($"The file has {metadata.NumRows} rows; at most {MaximumRows} are read.");
        }

        if (metadata.RowGroups.Sum(group => group.TotalByteSize) > MaximumBytes)
        {
            throw new InvalidDataException("The file holds more than 256 MiB of uncompressed data.");
        }

        var fields = reader.Schema.GetDataFields().Where(field => field.MaxRepetitionLevel == 0 && (only is not { Count: > 0 } || only.Contains(field.Path.ToString().Replace('/', '.')))).ToArray();
        await using var writer = new Utf8JsonWriter(output);
        writer.WriteStartArray();
        for (var index = 0; index < reader.RowGroupCount; index++)
        {
            using var group = reader.OpenRowGroupReader(index);
            var rows = checked((int)group.RowCount);
            var columns = new List<(string[] Path, object?[] Cells)>();
            foreach (var field in fields)
            {
                columns.Add((field.Path.ToString().Split('/'), await ReadAsync(group, field, rows).ConfigureAwait(false)));
            }

            for (var row = 0; row < rows; row++)
            {
                WriteObject(writer, columns, 0, row);
            }
        }

        writer.WriteEndArray();
    }

    private static void WriteObject(Utf8JsonWriter writer, List<(string[] Path, object?[] Cells)> columns, int depth, int row)
    {
        writer.WriteStartObject();
        foreach (var group in columns.GroupBy(column => column.Path[depth], StringComparer.Ordinal))
        {
            writer.WritePropertyName(group.Key);
            if (group.First() is var only && only.Path.Length == depth + 1)
            {
                Write(writer, only.Cells[row]);
            }
            else
            {
                WriteObject(writer, [.. group], depth + 1, row);
            }
        }

        writer.WriteEndObject();
    }

    private static void Write(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case double number when !double.IsFinite(number):
            case float single when !float.IsFinite(single):
                writer.WriteNullValue();
                break;
            case DateTime time:
                writer.WriteStringValue(time);
                break;
            case byte[] bytes:
                writer.WriteStringValue(Convert.ToHexStringLower(bytes));
                break;
            case sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal or BigInteger:
                writer.WriteRawValue(((IFormattable)value).ToString(null, CultureInfo.InvariantCulture));
                break;
            default:
                writer.WriteStringValue(value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value.ToString());
                break;
        }
    }

    private static async Task<object?[]> ReadAsync(ParquetRowGroupReader group, DataField field, int rows)
    {
        if (field.ClrType == typeof(string))
        {
            var text = new string?[rows];
            await group.ReadAsync(field, text.AsMemory()).ConfigureAwait(false);
            return text;
        }

        if (field.ClrType == typeof(byte[]))
        {
            var bytes = new byte[]?[rows];
            await group.ReadAsync(field, bytes.AsMemory()).ConfigureAwait(false);
            return bytes;
        }

        var read = typeof(ParquetRows).GetMethod(nameof(ReadValuesAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.MakeGenericMethod(field.ClrType);
        return await ((Task<object?[]>)read.Invoke(null, [group, field, rows])!).ConfigureAwait(false);
    }

    private static async Task<object?[]> ReadValuesAsync<T>(ParquetRowGroupReader group, DataField field, int rows)
        where T : struct
    {
        var values = new T?[rows];
        await group.ReadAsync<T>(field, values.AsMemory()).ConfigureAwait(false);
        return Array.ConvertAll(values, value => (object?)value);
    }
}
