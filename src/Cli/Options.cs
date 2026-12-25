using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;
using Diffra.Reports;
using Diffra.RootFile;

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

/// <summary>What several commands read the same way.</summary>
internal static class Common
{
    /// <summary>Runs a command and turns what it throws into its message and exit code.</summary>
    public static int Run(string[] args, string usage, Func<int> run)
    {
        if (args is ["--help" or "-h", ..])
        {
            Console.WriteLine(usage);
            return 0;
        }

        try
        {
            return run();
        }
        catch (UsageException exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine(usage);
            return 2;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or GitException or NotSupportedException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    /// <summary>How commands write JSON: readable, with the names in camel case.</summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    /// <summary>The version of this program, without the commit it was built from.</summary>
    public static string ToolVersion { get; } =
        (typeof(Common).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0.0.0").Split('+')[0];

    public static Git Repository() => new(RecordCommand.FindRepositoryRoot(Directory.GetCurrentDirectory())
        ?? throw new UsageException("Run this inside a git repository."));

    /// <summary>The root file, with its text and its rules. A problem in it is an error.</summary>
    public static (RootFileDocument Root, RuleBook Rules, string Path, string Text) RootFile(Options options)
    {
        var path = options.Get("root-file", "DIFFRA_ROOT_FILE")
            ?? (RecordCommand.FindRepositoryRoot(Directory.GetCurrentDirectory()) is { } repository && Path.Combine(repository, RootFileLoader.DefaultFileName) is var found && File.Exists(found) ? found : null)
            ?? throw new UsageException($"No root file was found: give --root-file, set DIFFRA_ROOT_FILE, or add {RootFileLoader.DefaultFileName} at the repository root.");
        var loaded = RootFileLoader.LoadFile(path);
        var text = File.ReadAllText(path);
        if (loaded.Document is null)
        {
            throw new UsageException($"The root file '{path}' is not valid:{string.Concat(loaded.Problems.Select(problem => $"\n  {problem}"))}");
        }

        var rules = RuleReader.Read(loaded.Document, text);
        return rules.Problems.Count == 0
            ? (loaded.Document, rules, path, text)
            : throw new UsageException($"The rules in '{path}' are not valid:{string.Concat(rules.Problems.Select(problem => $"\n  {problem}"))}");
    }

    /// <summary>The store that <c>--history-dir</c> names, or the branch of the clone that history is kept on.</summary>
    public static RecordStore Store(Options options, RootFileDocument? root) =>
        options.Get("history-dir", "DIFFRA_HISTORY_DIR") is { } folder
            ? new DirectoryStore(folder)
            : new GitBranchStore(Repository(), Branch(options, root));

    public static string Branch(Options options, RootFileDocument? root)
    {
        var name = options.Get("history-branch", "DIFFRA_HISTORY_BRANCH") ?? root?.Settings.HistoryBranch ?? RootSettings.DefaultHistoryBranch;
        return name.StartsWith('-') || name.Contains("..", StringComparison.Ordinal) || name.Any(character => char.IsWhiteSpace(character) || char.IsControl(character) || "~^:?*[\\".Contains(character, StringComparison.Ordinal))
            ? throw new UsageException($"'{name}' is not a branch name.")
            : name;
    }

    public static FailOn FailOn(Options options) =>
        Enforcement.TryParse(options.Get("fail-on", "DIFFRA_FAIL_ON"), out var setting) ? setting : throw new UsageException("fail-on must be never, fail or warn.");

    /// <summary>The limits the root file sets, and where the rest of a report is.</summary>
    public static ReportOptions Reports(Options options, RootFileDocument? root) => new()
    {
        Limits = new OutputLimits(
            Math.Max(OutputLimits.MinimumLines, root?.Settings.OutputLines ?? OutputLimits.Default.Lines),
            root?.Settings.OutputFindings ?? OutputLimits.Default.Findings,
            root?.Settings.OutputColumns ?? OutputLimits.Default.Columns,
            Math.Max(OutputLimits.MinimumAgentTokens, root?.Settings.OutputAgentTokens ?? OutputLimits.Default.AgentTokens)),
        Link = options.Get("link", "DIFFRA_REPORT_URL"),
        Download = options.Get("download", "DIFFRA_DOWNLOAD"),
    };

    /// <summary>Writes a file whole or not at all.</summary>
    public static void Write(string path, string text)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, full, overwrite: true);
    }
}
