using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Diffra.History;

/// <summary>A git command that failed, with what it said.</summary>
public sealed class GitException(string message) : Exception(message);

/// <summary>Runs git in one repository. Arguments are passed as they are, never through a shell.</summary>
public sealed class Git(string directory)
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    public string Directory { get; } = directory;

    /// <summary>Variables every command gets, such as a credential, which must not be an argument.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Runs a command and returns its output as text, without the last line break.</summary>
    public string Text(params string[] arguments) => Encoding.UTF8.GetString(Run(arguments)).TrimEnd('\n', '\r');

    /// <summary>The output as text, or null when the command fails.</summary>
    public string? TryText(params string[] arguments)
    {
        try
        {
            return Text(arguments);
        }
        catch (GitException)
        {
            return null;
        }
    }

    /// <summary>Runs a command and returns the bytes it wrote. Throws <see cref="GitException"/> when it fails.</summary>
    public byte[] Run(IReadOnlyList<string> arguments, byte[]? input = null, IReadOnlyDictionary<string, string>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo("git") { WorkingDirectory = Directory, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        // Git must never stop to ask for a password in CI, and its messages are read, so they stay in English.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["LC_ALL"] = "C";
        foreach (var (name, value) in Environment.Concat(environment ?? new Dictionary<string, string>()))
        {
            start.Environment[name] = value;
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new GitException("git did not start.");
        }
        catch (Win32Exception exception)
        {
            throw new GitException($"git is not installed or cannot be run: {exception.Message}");
        }

        using (process)
        {
            using var output = new MemoryStream();
            var read = process.StandardOutput.BaseStream.CopyToAsync(output);
            var errors = process.StandardError.ReadToEndAsync();
            try
            {
                process.StandardInput.BaseStream.Write(input ?? []);
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It ended before reading all of its input; its exit code says why.
            }

            if (!Task.WhenAll(read, errors).Wait(Limit))
            {
                process.Kill(entireProcessTree: true);
                throw new GitException($"git {arguments[0]} took longer than {Limit.TotalMinutes} minutes.");
            }

            process.WaitForExit();
            return process.ExitCode == 0
                ? output.ToArray()
                : throw new GitException($"git {arguments[0]} failed: {(errors.Result.Trim() is { Length: > 0 } message ? message : $"exit code {process.ExitCode}")}");
        }
    }
}
