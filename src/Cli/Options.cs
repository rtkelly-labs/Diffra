using System.Globalization;

namespace Diffra.Cli;

/// <summary>What was typed is wrong: the message is shown with the usage, and the exit code is 2.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>A command's arguments: options with a value, flags, and what is left.</summary>
internal sealed class Options
{
    private readonly Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
    private readonly HashSet<string> flags = new(StringComparer.Ordinal);

    public List<string> Rest { get; } = [];

    /// <param name="valued">Options that take a value. One ending in <c>*</c> may be given several times.</param>
    /// <param name="flags">Options that take none.</param>
    /// <param name="rest">How many other arguments may be given.</param>
    public static Options Parse(string[] args, string[] valued, string[] flags, int rest = 0)
    {
        var options = new Options();
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (!argument.StartsWith('-') || argument == "-")
            {
                options.Rest.Add(argument);
                continue;
            }

            var name = argument == "-o" ? "out" : argument.StartsWith("--", StringComparison.Ordinal) ? argument[2..] : argument;
            if (flags.Contains(name, StringComparer.Ordinal))
            {
                options.flags.Add(name);
                continue;
            }

            var many = valued.Contains(name + "*", StringComparer.Ordinal);
            if (!many && !valued.Contains(name, StringComparer.Ordinal))
            {
                throw new UsageException($"Unknown option '{argument}'.");
            }

            if (index + 1 >= args.Length || args[index + 1].Length == 0)
            {
                throw new UsageException($"{argument} needs a value.");
            }

            if (!options.values.TryGetValue(name, out var given))
            {
                options.values[name] = given = [];
            }
            else if (!many)
            {
                throw new UsageException($"{argument} was given more than once.");
            }

            given.Add(args[++index]);
        }

        return options.Rest.Count <= rest ? options : throw new UsageException($"Unexpected argument '{options.Rest[rest]}'.");
    }

    public bool Has(string flag) => flags.Contains(flag);

    /// <summary>The option's value, else the environment variable's when it is not empty, else null.</summary>
    public string? Get(string name, string? variable = null) =>
        values.TryGetValue(name, out var given) ? given[0]
        : variable is not null && Environment.GetEnvironmentVariable(variable) is { Length: > 0 } text ? text
        : null;

    public IReadOnlyList<string> All(string name) => values.GetValueOrDefault(name) ?? [];

    public int Whole(string name, int otherwise, int least = 1) =>
        Get(name) is not { } text ? otherwise
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number >= least ? number
        : throw new UsageException($"--{name} needs a whole number of at least {least}, not '{text}'.");

    /// <summary>The options as the older commands read them.</summary>
    public Dictionary<string, List<string>> Given => values;
}
