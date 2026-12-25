using System.Diagnostics;
using Diffra.History;
using Diffra.Testing;

namespace Diffra.Cli.Tests;

/// <summary>What a run of the program gave.</summary>
public sealed record Ran(int Code, string Output, string Error);

/// <summary>A git repository in a temporary folder, and the built program to run in it.</summary>
public sealed class Repository : IDisposable
{
    private readonly TemporaryFolder folder = new("diffra-cli");

    public Repository()
    {
        Git = new Git(Root);
        Git.Text("init", "--quiet", "--initial-branch=main");
        Git.Text("config", "user.email", "test@diffra.invalid");
        Git.Text("config", "user.name", "Test");
        Git.Text("config", "commit.gpgsign", "false");
    }

    public string Root => folder.Root;

    public Git Git { get; }

    /// <summary>Variables every run gets.</summary>
    public Dictionary<string, string> Environment { get; } = new() { ["DIFFRA_JOB"] = "build", ["DIFFRA_PROJECT"] = "main" };

    public string Write(string path, string text) => folder.Write(path, text);

    /// <summary>Commits everything and returns the commit.</summary>
    public string Commit(string message)
    {
        Git.Text("add", "--all");
        Git.Text("commit", "--quiet", "--allow-empty", "--message", message);
        return Head;
    }

    public string Head => Git.Text("rev-parse", "HEAD");

    /// <summary>Records datasets for the checked-out commit as one job, and forgets what an earlier commit recorded.</summary>
    public void Record(params string[][] datasets)
    {
        var run = Path.Combine(Root, ".git", "diffra");
        if (Directory.Exists(run))
        {
            Directory.Delete(run, recursive: true);
        }

        foreach (var dataset in datasets)
        {
            var ran = Run(["record", "--commit", Head, "--name", .. dataset]);
            Check.True(ran.Code == 0 && !ran.Output.Contains("Rejected", StringComparison.Ordinal), $"record failed: {ran.Output}{ran.Error}");
        }
    }

    public Ran Run(params string[] arguments) => Feed(null, arguments);

    /// <summary>Runs the program with text on its standard input.</summary>
    public Ran Feed(string? input, params string[] arguments)
    {
        var native = !Tested.EndsWith(".dll", StringComparison.Ordinal);
        var start = new ProcessStartInfo(native ? Tested : "dotnet") { WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = input is not null };
        if (!native)
        {
            start.ArgumentList.Add(Tested);
        }

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // The suite itself may run in CI, whose variables would change what the program does.
        foreach (var name in start.Environment.Keys.Where(name => name.StartsWith("DIFFRA_", StringComparison.Ordinal) || name.StartsWith("GITHUB_", StringComparison.Ordinal)).ToList())
        {
            start.Environment.Remove(name);
        }

        foreach (var (name, value) in Environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        if (input is not null)
        {
            process.StandardInput.Write(input);
            process.StandardInput.Close();
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return new Ran(process.ExitCode, output.Result.ReplaceLineEndings("\n"), error.Result.ReplaceLineEndings("\n"));
    }

    public void Dispose() => folder.Dispose();

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    /// <summary>The program under test. CI also names a native build here, which must do all that this one does.</summary>
    internal static string Tested => System.Environment.GetEnvironmentVariable("DIFFRA_TEST_PROGRAM") is { Length: > 0 } native ? native : Program;

    internal static string Program => Path.Combine(TemporaryFolder.Repository(), "src", "Cli", "bin", Configuration, "net10.0", "Diffra.Cli.dll");
}
