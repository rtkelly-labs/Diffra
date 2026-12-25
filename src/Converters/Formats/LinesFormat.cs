using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// Counts lines per area and language (issue 159). The options <c>under</c> and <c>depth</c> make each file's
/// folder its area, <c>exclude</c> leaves files out by glob, and <c>byLanguage: false</c> joins the languages.
/// The entry records one source: the digest of every path and hash it read, since a tree outgrows the source list.
/// </summary>
internal sealed class LinesFormat() : FormatConverter("lines", DatasetCatalog.Table, "Source files, counted as code, comments and blanks")
{
    /// <summary>The most files one entry counts, and the most bytes they hold.</summary>
    public const int MaximumFiles = 20_000;

    private const long MaximumBytes = 256L * 1024 * 1024;
    private const string Version = "1";

    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
    [
        new("code", "code", MeasureKind.Count, "lines", BetterDirection.None),
        new("comments", "comments", MeasureKind.Count, "lines", BetterDirection.None),
        new("blanks", "blanks", MeasureKind.Count, "lines", BetterDirection.None),
        new("files", "files", MeasureKind.Count, "files", BetterDirection.None),
    ];

    protected override string? VersionOf(InputFile file) => Version;

    public override ConverterResult Read(string root, string glob, ConverterContext context)
    {
        var problems = new List<string>();
        var match = SourceFiles.Find(root, glob, problems, MaximumFiles, Excluded(context));
        if (match is null || problems.Count > 0)
        {
            return new ConverterResult([], null, problems);
        }

        var count = new Counting(context);
        long total = 0;
        foreach (var path in match.Files.Where(count.Wants))
        {
            try
            {
                using var stream = SourceFiles.OpenRegular(Path.Combine(root, path));
                total += stream.Length;
                if (total > MaximumBytes)
                {
                    return new ConverterResult([], null, [$"The files '{glob}' matches hold more than 256 MiB."]);
                }

                count.Add(path, SourceFiles.ReadAll(stream, stream.Length));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return new ConverterResult([], null, [$"'{path}' cannot be read: {exception.Message}"]);
            }
        }

        var output = new DatasetBuilder(context.MaximumKeys, context.MaximumTextLength);
        count.Write(output, context.Columns ?? DefaultColumns);
        var (data, truncated) = output.Build();

        // The glob without its wildcards names the folder that was counted.
        var folder = string.Join('/', glob.Split('/').TakeWhile(segment => !segment.Contains('*', StringComparison.Ordinal) && !segment.Contains('?', StringComparison.Ordinal)));
        return new ConverterResult([new ConverterSource(folder.Length == 0 ? "tree" : folder, Name, count.Digest(), Version)], data, []) { Truncated = truncated, Notes = output.Notes };
    }

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var count = new Counting(context);
        foreach (var file in files.Where(file => count.Wants(file.Path)))
        {
            count.Add(file.Path, file.Bytes);
        }

        count.Write(output, context.Columns ?? DefaultColumns);
    }

    private static List<string[]> Excluded(ConverterContext context) =>
        [.. (context.Options.GetValueOrDefault("exclude") ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(glob => glob.Split('/'))];

    private sealed class Counting(ConverterContext context)
    {
        private readonly string under = (context.Options.GetValueOrDefault("under") ?? string.Empty).Trim('/');
        private readonly int depth = int.TryParse(context.Options.GetValueOrDefault("depth") ?? "1", NumberStyles.None, CultureInfo.InvariantCulture, out var depth) ? depth : throw new ConverterException("The option 'depth' is a whole number of folders.");
        private readonly bool byLanguage = context.Options.GetValueOrDefault("byLanguage") != "false";
        private readonly List<string[]> excluded = Excluded(context);
        private readonly SortedDictionary<string, long[]> areas = new(StringComparer.Ordinal);
        private readonly StringBuilder manifest = new();
        private int unknown;

        public bool Wants(string path)
        {
            var segments = path.Split('/');
            return !excluded.Exists(glob => PathGlob.IsMatch(glob, segments));
        }

        public void Add(string path, byte[] bytes)
        {
            if (LineCounter.LanguageOf(path) is not { } language)
            {
                unknown++;
                return;
            }

            manifest.Append(path).Append('\0').Append(System.Convert.ToHexStringLower(SHA256.HashData(bytes))).Append('\n');
            var count = LineCounter.Count(bytes, language);
            var key = byLanguage ? $"{Area(path)}:{language.Name}" : Area(path);
            if (!areas.TryGetValue(key, out var held))
            {
                areas[key] = held = new long[4];
            }

            held[0] += count.Code;
            held[1] += count.Comments;
            held[2] += count.Blanks;
            held[3]++;
        }

        public string Digest() => System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(manifest.ToString())));

        public void Write(DatasetBuilder output, IReadOnlyList<ColumnDefinition> columns)
        {
            foreach (var column in columns)
            {
                var index = Array.IndexOf(["code", "comments", "blanks", "files"], column.Source ?? column.Name);
                if (index < 0)
                {
                    throw new ConverterException($"The lines converter has no '{column.Source ?? column.Name}'; it has code, comments, blanks and files.");
                }

                output.Empty(column.Name);
                foreach (var (area, counts) in areas)
                {
                    output.Keyed(column.Name, area, ExactDecimal.From(counts[index]), counts[index]);
                }
            }

            if (unknown > 0)
            {
                output.Note($"{unknown.ToString(CultureInfo.InvariantCulture)} files are in no language the counter knows and are not counted.");
            }
        }

        private string Area(string path)
        {
            var rest = under.Length > 0 && path.StartsWith(under + "/", StringComparison.Ordinal) ? path[(under.Length + 1)..] : path;
            var folders = rest.Split('/')[..^1];
            return folders.Length == 0 ? "." : string.Join('/', folders.Take(Math.Max(1, depth)));
        }
    }
}

/// <summary>Matches a path against a glob's segments, where <c>**</c> stands for any folders.</summary>
internal static class PathGlob
{
    public static bool IsMatch(ReadOnlySpan<string> glob, ReadOnlySpan<string> path)
    {
        if (glob.IsEmpty)
        {
            return path.IsEmpty;
        }

        if (glob[0] == "**")
        {
            return glob.Length == 1 || IsMatch(glob[1..], path) || (!path.IsEmpty && IsMatch(glob, path[1..]));
        }

        return !path.IsEmpty && FileGlob.IsMatch(glob[0], path[0]) && IsMatch(glob[1..], path[1..]);
    }
}
