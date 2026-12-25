namespace Diffra.Cli;

/// <summary>Runs <c>diffra-parquet</c>, which keeps the Parquet library out of this program (ADR 0009, decision 7).</summary>
internal static class ParquetProgram
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    /// <summary>The rows of a Parquet file as JSON. Throws <see cref="InvalidDataException"/> when they cannot be read.</summary>
    public static byte[] Rows(byte[] file, IReadOnlyList<string> columns)
    {
        const string Program = "diffra-parquet";
        var start = OtherProgram.Start(Program, "DIFFRA_PARQUET", columns.SelectMany(column => new[] { "--column", column }));
        (start.RedirectStandardInput, start.RedirectStandardOutput, start.RedirectStandardError) = (true, true, true);
        using (var process = OtherProgram.Run(start, "Diffra.Parquet"))
        {
            using var output = new MemoryStream();
            var read = process.StandardOutput.BaseStream.CopyToAsync(output);
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                process.StandardInput.BaseStream.Write(file);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It stopped before reading everything; its exit code and message say why.
            }

            if (!Task.WhenAll(read, errors).Wait(Limit))
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidDataException($"{Program} took longer than {Limit.TotalMinutes} minutes.");
            }

            process.WaitForExit();
            return process.ExitCode == 0 ? output.ToArray() : throw new InvalidDataException(errors.Result.Trim() is { Length: > 0 } message ? message : $"{Program} exited with {process.ExitCode}.");
        }
    }
}
