using System.Runtime.InteropServices;
using Diffra.Protocol;

namespace Diffra.Cli;

/// <summary>Builds a review bundle, and runs <c>diffra-serve</c> to show one.</summary>
internal static class PresentCommand
{
    private const string Usage = "Usage: diffra present <bundle|serve> [options]\n" +
        "  bundle --delta <delta.json> -o <output-dir> [--assessment <file>] [--baseline-ref <file>] [--manifest <file>] [--artifacts-dir <dir>] [--store <cas-path>]\n" +
        "  serve <bundle-directory> [--port <port>]";

    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
        {
            Console.Error.WriteLine(Usage);
            return 0;
        }

        var subcommand = args[0];
        var remaining = args[1..];

        if (string.Equals(subcommand, "bundle", StringComparison.Ordinal))
        {
            return RunBundle(remaining);
        }

        if (string.Equals(subcommand, "serve", StringComparison.Ordinal))
        {
            return RunServe(remaining);
        }

        Console.Error.WriteLine($"Unknown present subcommand '{subcommand}'.");
        Console.Error.WriteLine(Usage);
        return 2;
    }

    private static int RunBundle(string[] args)
    {
        string? deltaPath = null;
        string? outputPath = null;
        string? assessmentPath = null;
        string? baselineRefPath = null;
        string? manifestPath = null;
        string? deliveryIndexPath = null;
        string? artifactsDir = null;
        string? storePath = null;

        for (var i = 0; i < args.Length; i++)
        {
            var opt = args[i];
            if (i + 1 >= args.Length || args[i + 1].StartsWith('-'))
            {
                Console.Error.WriteLine($"Option '{opt}' requires a value.");
                return 2;
            }

            var val = args[++i];
            switch (opt)
            {
                case "--delta": deltaPath = val; break;
                case "-o": case "--output": outputPath = val; break;
                case "--assessment": assessmentPath = val; break;
                case "--baseline-ref": baselineRefPath = val; break;
                case "--manifest": manifestPath = val; break;
                case "--delivery-index": deliveryIndexPath = val; break;
                case "--artifacts-dir": artifactsDir = val; break;
                case "--store": storePath = val; break;
                default:
                    Console.Error.WriteLine($"Unknown bundle option '{opt}'.");
                    return 2;
            }
        }

        if (deltaPath is null || outputPath is null)
        {
            Console.Error.WriteLine("Both --delta and -o/--output are required.");
            return 2;
        }

        try
        {
            var options = new PresentationBundle.MaterializeOptions(
                outputPath,
                deltaPath,
                assessmentPath,
                baselineRefPath,
                manifestPath,
                deliveryIndexPath,
                artifactsDir,
                storePath);

            var res = PresentationBundle.Materialize(options);
            Console.WriteLine($"Successfully materialized review bundle in {res.OutputDirectory} ({res.DocumentsCount} documents, {res.AssetsCount} assets).");
            return 0;
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine($"Bundle creation failed: {ex.Message}");
            return 2;
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"Bundle validation failed: {ex.Message}");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Bundle creation failed: {ex.Message}");
            return 1;
        }
    }

    // The server is a program of its own, so that this one needs no web framework.
    private static int RunServe(string[] args)
    {
        var start = OtherProgram.Start("diffra-serve", "DIFFRA_SERVE", args);
        try
        {
            using var process = OtherProgram.Run(start, "Diffra.Serve");

            // Ctrl+C reaches both programs. This one waits, so that the prompt returns when the server has stopped.
            using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, context => context.Cancel = true);
            using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                process.Kill();
            });
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (InvalidDataException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
