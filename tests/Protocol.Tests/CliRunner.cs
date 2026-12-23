using System.Diagnostics;

namespace Diffra.Protocol.Tests;

/// <summary>Runs a <c>diffra</c> command: as a process, the way a user does, unless <see cref="InProcess"/> is set.</summary>
internal static class CliRunner
{
    /// <summary>
    /// Runs a command without a process, for mutation testing. A CLI process loads its own copy of the protocol library,
    /// without the mutants, so it takes time and can catch none of them.
    /// </summary>
    internal static Func<string, IReadOnlyDictionary<string, string>, string[], (int ExitCode, string Output, string Error)>? InProcess { get; set; }

    internal static (int ExitCode, string Output, string Error) Run(string workingDirectory, IReadOnlyDictionary<string, string> environment, params string[] arguments)
    {
        if (InProcess is { } inProcess)
        {
            return inProcess(workingDirectory, environment, arguments);
        }

        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
        };
        foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("DIFFRA_", StringComparison.Ordinal)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        foreach (var (name, value) in environment)
        {
            startInfo.Environment[name] = value;
        }

        startInfo.ArgumentList.Add(CliAssembly());
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the Diffra CLI process.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Result, error);
    }

    // The CLI built in the same configuration as these tests.
    private static string CliAssembly()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent?.Name ?? "Debug";
        var assembly = Path.Combine(RepositoryRoot(), "src", "Cli", "bin", configuration, "net10.0", "Diffra.Cli.dll");
        return File.Exists(assembly) ? assembly : throw new FileNotFoundException("Build Diffra.slnx before running the CLI tests.", assembly);
    }

    internal static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Diffra.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Could not find the repository root.");
    }
}
