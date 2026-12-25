using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// Gathers findings as every linter and scanner format gives them, in the shape and with the keys the SARIF
/// converter uses (docs/datasets.md#findings-diffrafindings1), so a repository can change format without its
/// findings all appearing new.
/// </summary>
internal sealed class FindingCollector
{
    public const string NoPath = "<none>";

    private readonly Dictionary<string, Finding> findings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> byRule = new(StringComparer.Ordinal);
    private long total;

    private sealed record Finding(string Tool, string Rule, string Path, string Level, long? Line, string Message, long Occurrences);

    /// <summary>Adds a finding. Without a fingerprint, the message with its digits removed identifies it.</summary>
    public void Add(string tool, string rule, string level, string? path, long? line, string message, string? fingerprint = null)
    {
        total++;
        var ruleKey = $"{tool}/{rule}";
        byRule[ruleKey] = byRule.GetValueOrDefault(ruleKey) + 1;
        var place = string.IsNullOrWhiteSpace(path) ? NoPath : path;
        var key = $"{ruleKey}/{place}/{fingerprint ?? Values.Digest(new string([.. message.Where(character => !char.IsAsciiDigit(character))]), 64)}";
        var added = new Finding(tool, rule, place, level, line > 0 ? line : null, message, 1);
        if (!findings.TryGetValue(key, out var held))
        {
            findings[key] = added;
            return;
        }

        // The most severe is kept, then the first by line, then by message, whatever order they came in.
        var kept = Compare(added, held) < 0 ? added : held;
        findings[key] = kept with { Occurrences = held.Occurrences + 1 };
    }

    public void Write(DatasetBuilder output)
    {
        output.Empty("results");
        output.Empty("byRule");
        foreach (var (key, finding) in findings)
        {
            output.Keyed(
                "results",
                key,
                [
                    ("tool", finding.Tool),
                    ("rule", finding.Rule),
                    ("level", finding.Level),
                    ("path", finding.Path),
                    ("line", finding.Line),
                    ("message", finding.Message),
                    ("occurrences", finding.Occurrences > 1 ? finding.Occurrences : null),
                ],
                Rank(finding.Level));
        }

        foreach (var (rule, count) in byRule)
        {
            output.Keyed("byRule", rule, ExactDecimal.From(count), count);
        }

        output.Scalar("total", total);
    }

    /// <summary>The level a tool's own severity word stands for.</summary>
    public static string Level(string? severity) => severity?.ToUpperInvariant() switch
    {
        "ERROR" or "FATAL" or "CRITICAL" or "HIGH" or "BLOCKER" or "MAJOR" => "error",
        "WARNING" or "WARN" or "MEDIUM" or "MODERATE" or "MINOR" => "warning",
        "INFO" or "INFORMATION" or "NOTE" or "LOW" or "STYLE" or "HELP" or "NOTICE" or "SUGGESTION" or "NEGLIGIBLE" or "REFACTOR" or "CONVENTION" => "note",
        "IGNORE" or "NONE" => "none",
        _ => "warning",
    };

    private static int Compare(Finding left, Finding right)
    {
        var level = Rank(right.Level).CompareTo(Rank(left.Level));
        var line = level != 0 ? level : (left.Line ?? long.MaxValue).CompareTo(right.Line ?? long.MaxValue);
        return line != 0 ? line : string.CompareOrdinal(left.Message, right.Message);
    }

    private static int Rank(string level) => level switch { "error" => 3, "warning" => 2, "note" => 1, _ => 0 };
}

/// <summary>A converter for one findings format.</summary>
internal abstract class FindingFormat(string name, string reads, string? tool = null) : FormatConverter(name, DatasetCatalog.Findings, reads)
{
    protected sealed override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var findings = new FindingCollector();
        foreach (var file in files)
        {
            Read(file, context, context.Options.GetValueOrDefault("tool") ?? tool ?? Name, findings);
        }

        findings.Write(output);
    }

    /// <param name="tool">The tool's name: the option <c>tool</c>, or the converter's own.</param>
    protected abstract void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings);

    /// <summary>The items of a file that is either an array or an object holding one.</summary>
    protected static IEnumerable<JsonElement> List(JsonDocument document, InputFile file, string what, params string[] members)
    {
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root.EnumerateArray();
        }

        foreach (var member in members)
        {
            if (root.Get(member) is { ValueKind: JsonValueKind.Array } list)
            {
                return list.EnumerateArray();
            }
        }

        throw new ConverterException($"'{file.Path}' is not {what}.");
    }

    protected static string Path(string? path, ConverterContext context) => string.IsNullOrWhiteSpace(path) ? FindingCollector.NoPath : Values.RepositoryPath(path, context.Root);
}
