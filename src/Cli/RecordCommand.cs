using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.Converters;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Cli;

/// <summary>
/// <c>diffra record</c>: appends one entry for one dataset to the job's entries file
/// (docs/record.md). Anything wrong with what was given is saved as a rejected entry, so the final
/// step can report every problem together; the command exits non-zero only when no entry can be
/// saved at all.
/// </summary>
internal static partial class RecordCommand
{
    private const int MaximumGiven = 200;
    private const int MaximumTrimmed = 1000;
    private const int MaximumRaw = 2000;
    private const int MaximumText = 2000;
    private const int MaximumProblems = 50;
    private const int MaximumRepeats = 100;
    private const int MaximumValueLength = 100;
    private const int MaximumExponent = 100;

    internal const string Usage = "Usage: record --name <dataset> [--value <number> [--unit <unit>] [--key <key>] | --from <path-or-glob> | --skipped --reason <text> | --failed --reason <text>] [--replace] "
        + "[--project <name>] [--commit <id>] [--job <name>] [--attempt <n>] [--dimension <name>=<value>]... [--root-file <file>] [--run-dir <dir>] [--json]";

    private static readonly string[] Flags = ["skipped", "failed", "replace", "json"];

    private static readonly string[] Valued =
        ["name", "value", "unit", "from", "reason", "project", "key", "commit", "job", "attempt", "dimension", "root-file", "run-dir"];

    private static readonly string[] ContextOptions = ["name", "project", "commit", "job", "attempt", "run-dir"];
    private static readonly string[] Once = ["value", "unit", "from", "reason", "key", "skipped", "failed", "replace", "json"];
    private static readonly string[] SourceOptions = ["value", "from", "skipped", "failed"];
    private static readonly string[] ValueOnly = ["unit", "key"];

    private static readonly string[] Numeric = ["count", "integer", "decimal", "bytes", "duration", "ratio"];

    // The units a duration literal in the root file may have.
    private static readonly string[] DurationUnits = ["ns", "us", "ms", "s", "m", "h", "d"];

    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex("^(?:[0-9a-f]{40}|[0-9a-f]{64})\\z", RegexOptions.CultureInvariant)]
    internal static partial Regex CommitPattern();

    [GeneratedRegex("^([+-]?)([0-9]*)(?:\\.([0-9]*))?(?:[eE]([+-]?[0-9]{1,4}))?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    /// <summary>Runs the command and returns its exit code: 0 when an entry was saved, rejected or not.</summary>
    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is ["--help" or "-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }

        var problems = new List<string>();
        var given = Parse(args, problems);

        // What the entry is saved under. Without these there is nothing to save, so the command fails.
        if (!TryContext(given, out var context, out var failure))
        {
            Console.Error.WriteLine(failure);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (!TryRunDirectory(given, out var runDirectory, out failure))
        {
            Console.Error.WriteLine(failure);
            return 1;
        }

        // Everything else is checked in full, and a problem is saved as a rejected entry.
        var json = given.ContainsKey("json");
        var document = LoadRootFile(given, problems);
        var dimensions = ReadDimensions(given, context.Dataset, document, problems);
        var source = Check(given, context, document, dimensions, problems);
        var entry = problems.Count == 0
            ? Stated(context, dimensions, source)
            : Rejected(context, dimensions, given, problems, source.Sources);

        var path = Path.Combine(runDirectory, "entries", EntriesFile.FileName(context.Job, context.Attempt));
        // An entry that would make the file larger than diffra merge reads is saved as a short
        // rejected entry instead, so that merge still reads the file and sees why.
        string? oversized = null;
        string TooLarge() => oversized = Rejected(context, dimensions, given, [TooLargeProblem], source.Sources);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (problems.Count == 0 && source.Status == EntryStatus.Recorded)
            {
                string? rejection = null;
                if (!EntriesFile.AppendUnlessConflicting(path, entry, held => rejection = Conflicting(context, dimensions, given, held, source.Sources), MergeCommand.MaximumFileBytes, TooLarge))
                {
                    entry = rejection!;
                }
            }
            else
            {
                EntriesFile.Append(path, entry, MergeCommand.MaximumFileBytes, TooLarge);
            }

            entry = oversized ?? entry;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.Error.WriteLine($"The entries file '{path}' cannot be written: {exception.Message}");
            return 1;
        }
        catch (JsonException exception)
        {
            // The checks above should make this unreachable; nothing was written.
            Console.Error.WriteLine($"The entry is not valid and was not saved: {exception.Message}");
            return 1;
        }

        Report(RecordEntries.Parse(entry), path, json);
        return 0;
    }

    private static readonly string TooLargeProblem =
        $"The entry would make the entries file larger than {MergeCommand.MaximumFileBytes.ToString(CultureInfo.InvariantCulture)} bytes, the most diffra merge reads; it was not recorded.";

    private sealed record Context(string Dataset, string Project, string Commit, string Job, int Attempt);

    // What the entry states: a value, or the sources and data a converter read, or a reason.
    private sealed record Source(
        EntryStatus Status,
        string? Value,
        string? Unit,
        string? Key,
        string? Reason,
        bool Replaces,
        IReadOnlyList<ConverterSource> Sources,
        string? Data,
        IReadOnlyDictionary<string, int> Truncated,
        IReadOnlyList<string> Notes);

    // Every option, by name without the dashes, with its values in the order given. A flag has
    // one empty value per use.
    private static Dictionary<string, List<string>> Parse(string[] args, List<string> problems)
    {
        var given = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var token = Clean(args[index]);
            var name = token.StartsWith("--", StringComparison.Ordinal) ? token[2..] : null;
            if (name is not null && Array.IndexOf(Flags, name) >= 0)
            {
                Add(given, name, string.Empty);
            }
            else if (name is not null && Array.IndexOf(Valued, name) >= 0)
            {
                if (index + 1 < args.Length)
                {
                    Add(given, name, Clean(args[++index]));
                }
                else
                {
                    problems.Add($"--{name} needs a value.");
                }
            }
            else if (name is not null)
            {
                problems.Add($"Unknown option '{Cut(token, 200)}'.");
            }
            else
            {
                problems.Add($"Unexpected argument '{Cut(token, 200)}'.");
            }
        }

        return given;
    }

    private static void Add(Dictionary<string, List<string>> given, string name, string value)
    {
        if (!given.TryGetValue(name, out var values))
        {
            given[name] = values = [];
        }

        values.Add(value);
    }

    private static bool TryContext(Dictionary<string, List<string>> given, out Context context, out string failure)
    {
        context = new Context(string.Empty, string.Empty, string.Empty, string.Empty, 1);
        foreach (var name in ContextOptions)
        {
            if (given.TryGetValue(name, out var values) && values.Count > 1)
            {
                failure = $"--{name} was given more than once.";
                return false;
            }
        }

        var dataset = First(given, "name");
        if (string.IsNullOrEmpty(dataset) || Length(dataset) > MaximumGiven)
        {
            failure = dataset is null ? "record needs --name, the dataset to record." : $"The dataset name must be 1 to {MaximumGiven} characters.";
            return false;
        }

        var project = First(given, "project") ?? Environment("DIFFRA_PROJECT");
        var missing = new List<string>();
        foreach (var (name, variable) in new[] { ("project", "DIFFRA_PROJECT"), ("commit", "DIFFRA_COMMIT"), ("job", "DIFFRA_JOB") })
        {
            if (First(given, name) is null && Environment(variable) is null)
            {
                missing.Add($"a {name}: give --{name} or set {variable}");
            }
        }

        if (missing.Count > 0)
        {
            failure = $"record needs {string.Join(", and ", missing)}.{(missing.Exists(one => one.StartsWith("a commit", StringComparison.Ordinal)) ? " The commit is not read from the checkout." : string.Empty)}";
            return false;
        }

        if (string.IsNullOrEmpty(project) || Length(project) > MaximumGiven)
        {
            failure = $"The project name must be 1 to {MaximumGiven} characters.";
            return false;
        }

        var commit = First(given, "commit") ?? Environment("DIFFRA_COMMIT");
        if (commit is null || !CommitPattern().IsMatch(commit))
        {
            failure = "The commit must be a full commit ID: 40 or 64 lower-case hexadecimal characters.";
            return false;
        }

        var job = First(given, "job") ?? Environment("DIFFRA_JOB");
        if (job is null || !IsTrimmed(job) || Length(job) > MaximumGiven)
        {
            failure = $"The job name must be 1 to {MaximumGiven} characters, with no surrounding whitespace and no control characters.";
            return false;
        }

        var attemptText = First(given, "attempt") ?? Environment("DIFFRA_JOB_ATTEMPT") ?? "1";
        if (!int.TryParse(attemptText, NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) || attempt < 1)
        {
            failure = $"The job attempt '{Cut(attemptText, 200)}' is not a positive whole number.";
            return false;
        }

        context = new Context(dataset, project, commit, job, attempt);
        failure = string.Empty;
        return true;
    }

    internal static bool TryRunDirectory(Dictionary<string, List<string>> given, out string directory, out string failure)
    {
        directory = string.Empty;
        failure = string.Empty;
        if (given.TryGetValue("run-dir", out var values) && values.Count > 1)
        {
            failure = "--run-dir was given more than once.";
            return false;
        }

        var stated = First(given, "run-dir") is { Length: > 0 } option ? option : Environment("DIFFRA_RUN_DIR");
        if (!string.IsNullOrEmpty(stated))
        {
            directory = Path.GetFullPath(stated);
            return true;
        }

        string? gitDirectory;
        try
        {
            gitDirectory = FindGitDirectory(Directory.GetCurrentDirectory());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            failure = $"No run folder: the Git directory cannot be read ({exception.Message}). Give --run-dir or set DIFFRA_RUN_DIR.";
            return false;
        }

        if (gitDirectory is null)
        {
            failure = "No run folder: give --run-dir or set DIFFRA_RUN_DIR, or run inside a Git repository.";
            return false;
        }

        directory = Path.Combine(gitDirectory, "diffra", "run");
        return true;
    }

    // The repository root: the nearest folder, from the current one up, that holds .git, a folder
    // or, in a linked worktree, a file.
    internal static string? FindRepositoryRoot(string start)
    {
        for (var current = new DirectoryInfo(start); current is not null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, ".git");
            if (Directory.Exists(candidate) || File.Exists(candidate))
            {
                return current.FullName;
            }
        }

        return null;
    }

    // The repository's Git directory. In a linked worktree, .git is a file that names it.
    private static string? FindGitDirectory(string start)
    {
        for (var current = new DirectoryInfo(start); current is not null; current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, ".git");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            if (File.Exists(candidate))
            {
                var line = File.ReadLines(candidate).FirstOrDefault() ?? string.Empty;
                const string prefix = "gitdir:";
                var target = line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..].Trim() : string.Empty;
                return target.Length == 0 ? null : Path.GetFullPath(target, current.FullName);
            }
        }

        return null;
    }

    internal static RootFileDocument? LoadRootFile(Dictionary<string, List<string>> given, List<string> problems)
    {
        if (given.TryGetValue("root-file", out var values) && values.Count > 1)
        {
            problems.Add("--root-file was given more than once.");
            return null;
        }

        var path = First(given, "root-file") ?? Environment("DIFFRA_ROOT_FILE");
        if (string.IsNullOrEmpty(path))
        {
            var found = DefaultRootFile();
            if (found is null)
            {
                problems.Add($"No root file was given: give --root-file, set DIFFRA_ROOT_FILE, or add {RootFileLoader.DefaultFileName} at the repository root.");
                return null;
            }

            path = found;
        }

        RootFileLoadResult result;
        try
        {
            result = RootFileLoader.LoadFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            problems.Add($"The root file '{Cut(path, 500)}' cannot be read: {exception.Message}");
            return null;
        }

        if (result.Document is null)
        {
            var more = result.Problems.Count > 1 ? $" ({result.Problems.Count - 1} more)" : string.Empty;
            problems.Add($"The root file '{Cut(path, 500)}' is not valid: {result.Problems[0]}{more}");
        }

        return result.Document;
    }

    // diffra.yml at the repository root, or null when there is none.
    private static string? DefaultRootFile()
    {
        try
        {
            var root = FindRepositoryRoot(Directory.GetCurrentDirectory());
            var path = root is null ? null : Path.Combine(root, RootFileLoader.DefaultFileName);
            return File.Exists(path) ? path : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The dimensions as given: each --dimension, then DIFFRA_DIMENSION_<NAME> for each dimension the
    // dataset is stratified by and no --dimension gave. Values that cannot be kept even in a
    // rejected entry are left out, with the reason.
    private static SortedDictionary<string, string> ReadDimensions(
        Dictionary<string, List<string>> given,
        string datasetName,
        RootFileDocument? document,
        List<string> problems)
    {
        var dimensions = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in given.GetValueOrDefault("dimension") ?? [])
        {
            var separator = text.IndexOf('=', StringComparison.Ordinal);
            if (separator < 1)
            {
                problems.Add($"--dimension '{Cut(text, 200)}' is not <name>=<value>.");
                continue;
            }

            var name = text[..separator];
            var value = text[(separator + 1)..];
            if (Length(name) > MaximumGiven)
            {
                problems.Add($"A dimension name is longer than {MaximumGiven} characters.");
            }
            else if (dimensions.ContainsKey(name))
            {
                problems.Add($"Dimension '{name}' was given more than once.");
            }
            else
            {
                dimensions[name] = CutTo(value, MaximumTrimmed, $"The value of dimension '{name}'", problems);
            }
        }

        if (document is not null && document.Datasets.TryGetValue(datasetName, out var dataset))
        {
            foreach (var name in dataset.Stratify)
            {
                var variable = "DIFFRA_DIMENSION_" + name.ToUpperInvariant();
                if (!dimensions.ContainsKey(name) && Environment(variable) is { } value)
                {
                    dimensions[name] = CutTo(value, MaximumTrimmed, $"The value of dimension '{name}'", problems);
                }
            }
        }

        return dimensions;
    }

    // Checks what was given against the root file and returns what the entry states.
    private static Source Check(
        Dictionary<string, List<string>> given,
        Context context,
        RootFileDocument? document,
        SortedDictionary<string, string> dimensions,
        List<string> problems)
    {
        foreach (var name in Once)
        {
            if (given.TryGetValue(name, out var values) && values.Count > 1)
            {
                problems.Add($"--{name} was given more than once.");
            }
        }

        var sources = SourceOptions.Where(given.ContainsKey).ToList();
        var value = First(given, "value");
        var unit = First(given, "unit");
        var key = First(given, "key");
        var reason = First(given, "reason");
        var replaces = given.ContainsKey("replace");
        var status = given.ContainsKey("skipped") ? EntryStatus.Skipped : given.ContainsKey("failed") ? EntryStatus.Failed : EntryStatus.Recorded;

        if (sources.Count > 1)
        {
            problems.Add($"Give at most one source; {string.Join(", ", sources.Select(name => "--" + name))} were given.");
        }

        var readsFiles = sources.Count == 0 || sources is ["from"];

        if (value is null)
        {
            foreach (var name in ValueOnly)
            {
                if (given.ContainsKey(name))
                {
                    problems.Add($"--{name} applies to --value only.");
                }
            }
        }

        if (status is EntryStatus.Skipped or EntryStatus.Failed)
        {
            if (replaces)
            {
                problems.Add("--replace applies to a value or to files read, not to --skipped or --failed.");
            }

            if (string.IsNullOrEmpty(reason))
            {
                problems.Add($"--{RecordEntries.Token(status)} needs --reason <text>.");
            }
            else if (Length(reason) > MaximumText)
            {
                problems.Add($"--reason is longer than {MaximumText} characters.");
            }
        }
        else if (reason is not null)
        {
            problems.Add("--reason applies to --skipped and --failed only.");
        }

        var canonical = value is null ? null : Canonical(value, problems);
        if (unit is not null && (!IsTrimmed(unit) || Length(unit) > MaximumGiven))
        {
            problems.Add($"--unit must be 1 to {MaximumGiven} characters, with no surrounding whitespace and no control characters.");
        }

        if (key is not null && (!IsTrimmed(key) || Length(key) > MaximumTrimmed))
        {
            problems.Add($"--key must be 1 to {MaximumTrimmed} characters, with no surrounding whitespace and no control characters.");
        }

        if (document is not null)
        {
            CheckDeclared(context, document, dimensions, value is null ? null : canonical, unit, key, problems);

            // The declared unit applies when none is given, so stating it is the same as leaving it out.
            if (unit is not null && document.Datasets.TryGetValue(context.Dataset, out var declared) && string.Equals(unit, DeclaredUnit(declared), StringComparison.Ordinal))
            {
                unit = null;
            }
        }

        ConverterResult? read = null;
        if (readsFiles && document is not null && document.Datasets.TryGetValue(context.Dataset, out var target))
        {
            read = ReadFiles(target, First(given, "from"), document.Settings, problems);
        }

        return new Source(status, canonical, unit, key, reason, replaces, read?.Sources ?? [], read?.Data, read?.Truncated ?? new Dictionary<string, int>(), read?.Notes ?? []);
    }

    // Reads the files the dataset's from names, or --from instead of its glob, with the converter
    // from names. Globs are relative to the repository root.
    private static ConverterResult? ReadFiles(RootDataset dataset, string? from, RootSettings settings, List<string> problems)
    {
        var custom = DatasetCatalog.Find(dataset.TypeName) is null;
        var available = custom ? [ConverterRegistry.Payload] : ConverterRegistry.For(dataset.TypeName);
        var matched = available.Where(candidate => dataset.From.ContainsKey(candidate.Name)).ToList();
        if (matched.Count != 1)
        {
            var names = string.Join(", ", available.Select(candidate => candidate.Name));
            problems.Add(dataset.From.ContainsKey("value")
                ? $"Dataset '{dataset.Name}' is not read from a file; give the number with --value."
                : matched.Count == 0
                    ? $"Dataset '{dataset.Name}' does not read from a converter for {dataset.TypeName}: {names}."
                    : $"Dataset '{dataset.Name}' declares multiple converters ({string.Join(", ", matched.Select(candidate => candidate.Name))}); declare exactly one for {dataset.TypeName}.");
            return null;
        }

        var converter = matched[0];
        var glob = dataset.From[converter.Name];
        string? root;
        try
        {
            root = FindRepositoryRoot(Directory.GetCurrentDirectory());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            problems.Add($"The repository root cannot be found ({exception.Message}), so no file can be read.");
            return null;
        }

        if (root is null)
        {
            problems.Add("Files are read relative to the repository root, and no Git repository holds the current folder.");
            return null;
        }

        var result = converter.Read(root, from ?? glob, new ConverterContext
        {
            Root = root,
            Dataset = dataset.Name,
            MaximumKeys = settings.MaxKeys,
            MaximumTextLength = settings.MaxTextLength,
            Columns = Columns(dataset, converter, problems),
            Options = dataset.Options,
            Yaml = YamlJson.Convert,
            Parquet = ParquetProgram.Rows,
        });
        problems.AddRange(result.Problems);
        return result;
    }

    // The columns the dataset declares, each completed from the converter's default of the same name.
    internal static List<ColumnDefinition>? Columns(RootDataset dataset, FormatConverter converter, List<string> problems)
    {
        if (dataset.Columns is null)
        {
            return null;
        }

        var columns = new List<ColumnDefinition>();
        foreach (var column in dataset.Columns)
        {
            var known = converter.DefaultColumns.FirstOrDefault(candidate => candidate.Name == column.Name);
            if (known is null && column.Kind is null)
            {
                problems.Add($"Column '{column.Name}' of dataset '{dataset.Name}' is not one of {converter.Name}'s default columns, so it must give a 'type'.");
                continue;
            }

            columns.Add(new ColumnDefinition(
                column.Name,
                column.Source ?? known?.Source ?? column.Name,
                column.Kind ?? known!.Kind,
                column.Unit ?? known?.Unit,
                column.Better ?? known?.Better ?? BetterDirection.None));
        }

        return columns;
    }

    // The unit a dataset is measured in: the one it declares, or B for bytes, whose unit is fixed.
    // A duration or ratio declares none.
    private static string? DeclaredUnit(RootDataset dataset) => dataset.Unit ?? (dataset.TypeName == "bytes" ? "B" : null);

    private static void CheckDeclared(
        Context context,
        RootFileDocument document,
        SortedDictionary<string, string> dimensions,
        string? value,
        string? unit,
        string? key,
        List<string> problems)
    {
        if (!document.Projects.TryGetValue(context.Project, out var project))
        {
            problems.Add($"The root file declares no project '{context.Project}'.");
        }

        if (!document.Datasets.TryGetValue(context.Dataset, out var dataset))
        {
            problems.Add($"The root file declares no dataset '{context.Dataset}'.");
            return;
        }

        if (project is not null && !project.Datasets.ContainsKey(dataset.Name))
        {
            problems.Add($"Project '{project.Name}' does not select dataset '{dataset.Name}'.");
        }

        foreach (var (name, given) in dimensions)
        {
            if (!document.Dimensions.TryGetValue(name, out var dimension))
            {
                problems.Add($"The root file declares no dimension '{name}'.");
            }
            else if (!dataset.Stratify.Contains(name, StringComparer.Ordinal))
            {
                problems.Add($"Dataset '{dataset.Name}' is not stratified by '{name}'.");
            }
            else if (!IsTrimmed(given))
            {
                problems.Add($"The value of dimension '{name}' must be text with no surrounding whitespace and no control characters.");
            }
            else if (dimension.Values is not null && !dimension.Values.Contains(given, StringComparer.Ordinal))
            {
                problems.Add($"Dimension '{dimension.Name}' has no value '{given}'; the root file plans for {string.Join(", ", dimension.Values)}.");
            }
        }

        foreach (var name in dataset.Stratify)
        {
            if (!dimensions.ContainsKey(name))
            {
                problems.Add($"Dataset '{dataset.Name}' is stratified by '{name}', but no value was given: give --dimension {name}=<value> or set DIFFRA_DIMENSION_{name.ToUpperInvariant()}.");
            }
        }

        if (value is null)
        {
            return;
        }

        if (Array.IndexOf(Numeric, dataset.TypeName) < 0)
        {
            problems.Add($"Dataset '{dataset.Name}' has type '{dataset.TypeName}'; --value takes a number, for a count, integer, decimal, bytes, duration or ratio dataset.");
        }
        else if (dataset.TypeName is "count" or "integer" or "bytes" && value.Contains('.', StringComparison.Ordinal))
        {
            problems.Add($"Dataset '{dataset.Name}' has type '{dataset.TypeName}', which takes whole numbers only.");
        }
        else if (dataset.TypeName is "count" or "bytes" && value.StartsWith('-'))
        {
            problems.Add($"Dataset '{dataset.Name}' has type '{dataset.TypeName}', which cannot be negative.");
        }

        if (unit is not null)
        {
            var declared = DeclaredUnit(dataset);
            if (declared is not null && !string.Equals(unit, declared, StringComparison.Ordinal))
            {
                problems.Add($"Dataset '{dataset.Name}' is measured in '{declared}', not '{unit}'.");
            }
            else if (dataset.TypeName == "ratio")
            {
                problems.Add($"Dataset '{dataset.Name}' is a ratio, which has no unit.");
            }
            else if (dataset.TypeName == "duration" && Array.IndexOf(DurationUnits, unit) < 0)
            {
                problems.Add($"Dataset '{dataset.Name}' is a duration; its unit is one of {string.Join(", ", DurationUnits)}, not '{unit}'.");
            }
        }

        if (dataset.Keyed && key is null)
        {
            problems.Add($"Dataset '{dataset.Name}' is keyed; give the member with --key.");
        }
        else if (!dataset.Keyed && key is not null)
        {
            problems.Add($"Dataset '{dataset.Name}' is not keyed, so --key does not apply.");
        }
    }

    // The canonical form of a number: no exponent, plus sign, leading zeros, trailing zeros after
    // the point or negative zero.
    internal static string? Canonical(string text, List<string> problems)
    {
        var match = NumberPattern().Match(text);
        var whole = match.Groups[2].Value;
        var fraction = match.Groups[3].Value;
        if (!match.Success || whole.Length + fraction.Length == 0)
        {
            problems.Add($"'{Cut(text, 200)}' is not a number.");
            return null;
        }

        var exponent = match.Groups[4].Success ? int.Parse(match.Groups[4].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
        if (Math.Abs(exponent) > MaximumExponent)
        {
            problems.Add($"'{Cut(text, 200)}' has an exponent outside -{MaximumExponent} to {MaximumExponent}.");
            return null;
        }

        var digits = whole + fraction;
        var point = whole.Length + exponent;
        if (point < 0)
        {
            digits = new string('0', -point) + digits;
            point = 0;
        }
        else if (point > digits.Length)
        {
            digits += new string('0', point - digits.Length);
        }

        var integral = digits[..point].TrimStart('0');
        var fractional = digits[point..].TrimEnd('0');
        if (integral.Length == 0 && fractional.Length == 0)
        {
            return "0";
        }

        var result = (match.Groups[1].Value == "-" ? "-" : string.Empty)
            + (integral.Length == 0 ? "0" : integral)
            + (fractional.Length == 0 ? string.Empty : "." + fractional);
        if (result.Length > MaximumValueLength)
        {
            problems.Add($"The number is longer than {MaximumValueLength} characters in canonical form.");
            return null;
        }

        return result;
    }

    private static string Stated(Context context, SortedDictionary<string, string> dimensions, Source source) =>
        Write(context, dimensions, writer =>
        {
            writer.WriteString("status", RecordEntries.Token(source.Status));
            if (source.Status == EntryStatus.Recorded)
            {
                if (source.Key is not null)
                {
                    writer.WriteString("key", source.Key);
                }

                if (source.Replaces)
                {
                    writer.WriteBoolean("replaces", true);
                }

                if (source.Data is not null)
                {
                    WriteSources(writer, source.Sources);
                    writer.WritePropertyName("data");
                    writer.WriteRawValue(source.Data);
                    WriteAbout(writer, source);
                    return;
                }

                writer.WriteStartObject("value");
                writer.WriteString("value", source.Value);
                if (source.Unit is not null)
                {
                    writer.WriteString("unit", source.Unit);
                }

                writer.WriteEndObject();
            }
            else
            {
                writer.WriteString("reason", source.Reason);
            }
        });

    private static string Conflicting(
        Context context,
        SortedDictionary<string, string> dimensions,
        Dictionary<string, List<string>> given,
        RecordEntry held,
        IReadOnlyList<ConverterSource> sources)
    {
        var earlier = held.Value is { } value ? value.Value + (value.Unit is null ? string.Empty : " " + value.Unit) : "a different value";
        return Rejected(context, dimensions, given,
        [
            $"Job '{context.Job}' attempt {context.Attempt.ToString(CultureInfo.InvariantCulture)} already recorded {earlier} for this dataset; give --replace to replace it.",
        ], sources);
    }

    // A rejected entry keeps every option as given, cut to the schema's limits, with each cut stated.
    private static string Rejected(
        Context context,
        SortedDictionary<string, string> dimensions,
        Dictionary<string, List<string>> given,
        List<string> problems,
        IReadOnlyList<ConverterSource>? sources = null)
    {
        var stated = new List<string>(problems);
        var input = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (name, values) in given)
        {
            if (values.Count > MaximumRepeats)
            {
                stated.Add($"--{name} was given {values.Count} times; the first {MaximumRepeats} are kept.");
            }

            input[name] = values.Take(MaximumRepeats).Select(value => CutTo(value, MaximumRaw, $"--{name}", stated)).ToList();
        }

        if (stated.Count > MaximumProblems)
        {
            var dropped = stated.Count - (MaximumProblems - 1);
            stated = [.. stated.Take(MaximumProblems - 1), $"{dropped} more problems are not listed."];
        }

        return Write(context, dimensions, writer =>
        {
            writer.WriteString("status", "rejected");
            writer.WriteStartObject("input");
            foreach (var (name, values) in input)
            {
                if (values.Count == 1)
                {
                    writer.WriteString(name, values[0]);
                }
                else
                {
                    writer.WriteStartArray(name);
                    foreach (var value in values)
                    {
                        writer.WriteStringValue(value);
                    }

                    writer.WriteEndArray();
                }
            }

            writer.WriteEndObject();
            if (sources is { Count: > 0 })
            {
                WriteSources(writer, sources);
            }

            writer.WriteStartArray("problems");
            foreach (var problem in stated)
            {
                writer.WriteStringValue(Cut(problem, MaximumText));
            }

            writer.WriteEndArray();
        });
    }

    // What a budget dropped, and what the converter noted.
    private static void WriteAbout(Utf8JsonWriter writer, Source source)
    {
        if (source.Truncated.Count > 0)
        {
            writer.WriteStartObject("truncated");
            foreach (var (field, count) in source.Truncated.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WriteNumber(field, count);
            }

            writer.WriteEndObject();
        }

        if (source.Notes.Count > 0)
        {
            writer.WriteStartArray("notes");
            foreach (var note in source.Notes)
            {
                writer.WriteStringValue(note);
            }

            writer.WriteEndArray();
        }
    }

    private static void WriteSources(Utf8JsonWriter writer, IReadOnlyList<ConverterSource> sources)
    {
        writer.WriteStartArray("sources");
        foreach (var source in sources)
        {
            writer.WriteStartObject();
            writer.WriteString("path", source.Path);
            writer.WriteString("format", source.Format);
            writer.WriteString("sha256", source.Sha256);
            if (source.FormatVersion is not null)
            {
                writer.WriteString("formatVersion", source.FormatVersion);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static string Write(Context context, SortedDictionary<string, string> dimensions, Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("schema", RecordEntries.SchemaId);
            writer.WriteString("project", context.Project);
            writer.WriteString("dataset", context.Dataset);
            writer.WriteString("commit", context.Commit);
            writer.WriteStartObject("job");
            writer.WriteString("name", context.Job);
            writer.WriteNumber("attempt", context.Attempt);
            writer.WriteEndObject();
            if (dimensions.Count > 0)
            {
                writer.WriteStartObject("dimensions");
                foreach (var (name, value) in dimensions)
                {
                    writer.WriteString(name, value);
                }

                writer.WriteEndObject();
            }

            body(writer);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Report(RecordEntry entry, string path, bool json)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        if (json)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                writer.WriteStartObject();
                writer.WriteString("status", RecordEntries.Token(entry.Status));
                writer.WriteString("entriesFile", path);
                writer.WritePropertyName("entry");
                writer.WriteRawValue(entry.Json);
                writer.WriteEndObject();
            }

            Console.WriteLine(Encoding.UTF8.GetString(stream.ToArray()));
            return;
        }

        var what = $"{entry.Project}/{entry.Dataset}";
        Console.WriteLine(entry.Status switch
        {
            EntryStatus.Recorded when entry.Value is null => $"Recorded {what} from {Read(entry)}.",
            EntryStatus.Recorded => $"Recorded {what}{(entry.Key is null ? string.Empty : $" key '{entry.Key}'")} = {entry.Value.Value}{(entry.Value.Unit is null ? string.Empty : " " + entry.Value.Unit)}.",
            EntryStatus.Rejected => $"Rejected {what}: {string.Join(" ", Problems(entry))}",
            _ => $"{(entry.Status == EntryStatus.Skipped ? "Skipped" : "Failed")} {what}.",
        });
    }

    // What a converter read, for the one-line report: how many files and their total, in bytes
    // for a size and in findings for findings.
    private static string Read(RecordEntry entry)
    {
        using var document = JsonDocument.Parse(entry.Json);
        var sources = document.RootElement.GetProperty("sources");
        var count = sources.GetArrayLength();
        var files = count == 1 ? "1 file" : $"{count.ToString(CultureInfo.InvariantCulture)} files";
        if (document.RootElement.GetProperty("data") is not { ValueKind: JsonValueKind.Object } data
            || !data.TryGetProperty("total", out var total)
            || total.ValueKind != JsonValueKind.Object
            || !total.TryGetProperty("value", out var value))
        {
            return files;
        }

        var format = sources[0].GetProperty("format").GetString();
        var type = ConverterRegistry.All.FirstOrDefault(converter => converter.Name == format)?.DatasetType;
        var unit = type is null ? null : DatasetCatalog.Find(type)?.Field("total")?.Unit;
        return unit is null
            ? $"{files}, {value.GetString()} B in total"
            : $"{files}, {value.GetString()} {(value.GetString() == "1" ? unit[..^1] : unit)}";
    }

    private static IEnumerable<string> Problems(RecordEntry entry)
    {
        using var document = JsonDocument.Parse(entry.Json);
        return [.. document.RootElement.GetProperty("problems").EnumerateArray().Select(problem => problem.GetString()!)];
    }

    private static string? First(Dictionary<string, List<string>> given, string name) =>
        given.TryGetValue(name, out var values) ? values[0] : null;

    private static string? Environment(string name)
    {
        // An empty variable, as CI templating often leaves, counts as not set.
        var value = System.Environment.GetEnvironmentVariable(name);
        return string.IsNullOrEmpty(value) ? null : Clean(value);
    }

    // Text with unpaired surrogates replaced, so that it can always be written as JSON.
    private static string Clean(string text)
    {
        if (!text.Any(char.IsSurrogate))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }

    // The entry schema's rule for names, keys, units and dimension values, and no control
    // character of any kind.
    private static bool IsTrimmed(string text) =>
        RecordEntries.IsTrimmed(text) && text.EnumerateRunes().All(rune => !Rune.IsControl(rune));

    private static int Length(string text) => text.EnumerateRunes().Count();

    private static string CutTo(string text, int limit, string what, List<string> problems)
    {
        if (Length(text) <= limit)
        {
            return text;
        }

        problems.Add($"{what} was cut to its first {limit} characters.");
        return Cut(text, limit);
    }

    private static string Cut(string text, int limit)
    {
        if (Length(text) <= limit)
        {
            return text;
        }

        var builder = new StringBuilder();
        foreach (var rune in text.EnumerateRunes().Take(limit))
        {
            builder.Append(rune.ToString());
        }

        return builder.ToString();
    }
}
