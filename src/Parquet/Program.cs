using Diffra.Parquet;

try
{
    var columns = new List<string>();
    for (var index = 0; index < args.Length; index += 2)
    {
        if (args[index] != "--column" || index + 1 == args.Length)
        {
            throw new InvalidDataException("Usage: diffra-parquet [--column <name>]... < results.parquet");
        }

        columns.Add(args[index + 1]);
    }

    using var input = new MemoryStream();
    await using (var given = Console.OpenStandardInput())
    {
        await given.CopyToAsync(input).ConfigureAwait(false);
    }

    input.Position = 0;
    using var rows = new MemoryStream();
    await ParquetRows.WriteAsync(input, rows, columns).ConfigureAwait(false);
    rows.Position = 0;
    await using var output = Console.OpenStandardOutput();
    await rows.CopyToAsync(output).ConfigureAwait(false);
    return 0;
}
#pragma warning disable CA1031 // The library throws many kinds for a bad file; each is the same failure here.
catch (Exception exception)
#pragma warning restore CA1031
{
    await Console.Error.WriteLineAsync($"diffra-parquet: {exception.Message}").ConfigureAwait(false);
    return 2;
}
