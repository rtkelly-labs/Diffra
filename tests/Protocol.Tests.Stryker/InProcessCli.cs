using System.Reflection;

namespace Diffra.Protocol.Tests;

/// <summary>
/// Calls the CLI's entry point in this process, where it uses the mutated protocol library. It changes the current
/// directory, the environment and the console, so only one test may run at a time; <see cref="SuiteFacts"/> sees to that.
/// </summary>
internal static class InProcessCli
{
    private static readonly MethodInfo EntryPoint = Assembly.Load("Diffra.Cli").EntryPoint
        ?? throw new InvalidOperationException("Diffra.Cli has no entry point.");

    internal static (int ExitCode, string Output, string Error) Run(string workingDirectory, IReadOnlyDictionary<string, string> environment, string[] arguments)
    {
        var directory = Environment.CurrentDirectory;
        var (standardOutput, standardError) = (Console.Out, Console.Error);
        var variables = Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Where(name => name.StartsWith("DIFFRA_", StringComparison.Ordinal))
            .Concat(environment.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.Ordinal);
        using var output = new StringWriter();
        using var error = new StringWriter();
        try
        {
            foreach (var name in variables.Keys)
            {
                Environment.SetEnvironmentVariable(name, environment.GetValueOrDefault(name));
            }

            Environment.CurrentDirectory = workingDirectory;
            Console.SetOut(output);
            Console.SetError(error);
            return ((int)EntryPoint.Invoke(null, BindingFlags.DoNotWrapExceptions, null, [arguments], null)!, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(standardOutput);
            Console.SetError(standardError);
            Environment.CurrentDirectory = directory;
            foreach (var (name, value) in variables)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }
}
