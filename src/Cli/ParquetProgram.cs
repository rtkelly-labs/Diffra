using System.ComponentModel;
using System.Diagnostics;

namespace Diffra.Cli;

/// <summary>Runs <c>diffra-parquet</c>, which keeps the Parquet library out of this program (ADR 0009, decision 7).</summary>
internal static class ParquetProgram
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    /// <summary>The rows of a Parquet file as JSON. Throws <see cref="InvalidDataException"/> when they cannot be read.</summary>
    public static byte[] Rows(byte[] file, IReadOnlyList<string> columns)
    {
        var program = Environment.GetEnvironmentVariable("DIFFRA_PARQUET") is { Length: > 0 } given ? given : "diffra-parquet";
        var start = new ProcessStartInfo { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

        // A framework-dependent build is a .dll, which the dotnet host runs.
        start.FileName = program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? "dotnet" : program;
        if (start.FileName == "dotnet")
        {
            start.ArgumentList.Add(program);
        }

        foreach (var column in columns)
        {
            start.ArgumentList.Add("--column");
            start.ArgumentList.Add(column);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidDataException($"{program} did not start.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidDataException($"{program} is not installed. Install it with: dotnet tool install --global Diffra.Parquet", exception);
        }

        using (process)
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
                throw new InvalidDataException($"{program} took longer than {Limit.TotalMinutes} minutes.");
            }

            process.WaitForExit();
            return process.ExitCode == 0 ? output.ToArray() : throw new InvalidDataException(errors.Result.Trim() is { Length: > 0 } message ? message : $"{program} exited with {process.ExitCode}.");
        }
    }
}
