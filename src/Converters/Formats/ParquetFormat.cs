namespace Diffra.Converters.Formats;

/// <summary>Parquet files, whose rows the separate program <c>diffra-parquet</c> gives as JSON.</summary>
internal sealed class ParquetFormat() : TableFormat("parquet", "Apache Parquet files, read by the separate program diffra-parquet")
{
    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var read = context.Parquet ?? throw new ConverterException("Parquet files cannot be read here: they need the program diffra-parquet.");
        var columns = RowKeys.Of(context).Concat((context.Columns ?? []).Select(column => column.Source ?? column.Name)).Distinct(StringComparer.Ordinal).ToList();
        foreach (var file in files)
        {
            if (!file.Bytes.AsSpan().StartsWith("PAR1"u8))
            {
                throw new ConverterException($"'{file.Path}' is not a Parquet file.");
            }
        }

        return JsonTableFormat.Rows([.. files.Select(file => file with { Bytes = Run(file) })], context);

        byte[] Run(InputFile file)
        {
            try
            {
                return read(file.Bytes, columns);
            }
            catch (InvalidDataException exception)
            {
                throw new ConverterException($"'{file.Path}' cannot be read: {exception.Message}", exception);
            }
        }
    }
}
