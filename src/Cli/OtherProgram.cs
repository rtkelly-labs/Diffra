using System.ComponentModel;
using System.Diagnostics;

namespace Diffra.Cli;

/// <summary>
/// Runs the programs that hold what this one leaves out: <c>diffra-parquet</c> its library, <c>diffra-serve</c> the web
/// framework (docs/adr/0015-a-native-cli.md). A native build loads no assembly, so each is a process of its own.
/// </summary>
internal static class OtherProgram
{
    /// <summary>How to start the program: the one the variable names, or the one on <c>PATH</c>.</summary>
    public static ProcessStartInfo Start(string name, string variable, IEnumerable<string> arguments)
    {
        var program = Environment.GetEnvironmentVariable(variable) is { Length: > 0 } given ? given : name;

        // A framework-dependent build is a .dll, which the dotnet host runs.
        var hosted = program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        return new ProcessStartInfo(hosted ? "dotnet" : program, hosted ? [program, .. arguments] : arguments) { UseShellExecute = false };
    }

    /// <summary>Starts it. Throws <see cref="InvalidDataException"/>, which says how to install it, when it is not there.</summary>
    public static Process Run(ProcessStartInfo start, string package)
    {
        var program = start.FileName == "dotnet" ? start.ArgumentList[0] : start.FileName;
        try
        {
            return Process.Start(start) ?? throw new InvalidDataException($"{program} did not start.");
        }
        catch (Win32Exception exception)
        {
            throw new InvalidDataException($"{program} is not installed. Install it with: dotnet tool install --global {package}", exception);
        }
    }
}
