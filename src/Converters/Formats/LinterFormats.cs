using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

internal sealed class CheckstyleFormat() : FindingFormat("checkstyle", "Checkstyle XML: Checkstyle, PHP_CodeSniffer, PHPStan, ktlint, detekt, golangci-lint")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName != "checkstyle")
        {
            throw new ConverterException($"'{file.Path}' is not Checkstyle XML: its root is '{root.Name.LocalName}'.");
        }

        foreach (var source in root.Named("file"))
        {
            foreach (var error in source.Named("error"))
            {
                findings.Add(
                    tool,
                    error.Attr("source") is { Length: > 0 } rule ? rule : "unnamed",
                    FindingCollector.Level(error.Attr("severity") ?? "error"),
                    Path(source.Attr("name"), context),
                    long.TryParse(error.Attr("line"), out var line) ? line : null,
                    error.Attr("message") ?? string.Empty);
            }
        }
    }
}

internal sealed class EslintFormat() : FindingFormat("eslint", "ESLint and Oxlint JSON")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        foreach (var source in List(document, file, "ESLint JSON"))
        {
            foreach (var message in source.Items("messages"))
            {
                findings.Add(
                    tool,
                    message.Text("ruleId") ?? "parse",
                    message.Whole("severity") >= 2 ? "error" : "warning",
                    Path(source.Text("filePath"), context),
                    message.Whole("line"),
                    message.Text("message") ?? string.Empty);
            }
        }
    }
}

internal sealed class CodeClimateFormat() : FindingFormat("codeclimate", "Code Climate and GitLab Code Quality JSON")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        foreach (var issue in List(document, file, "Code Climate JSON"))
        {
            if (issue.Text("type") is { } type && !type.Equals("issue", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var location = issue.Get("location") ?? default;
            var line = location.At("lines.begin").Number() ?? location.At("positions.begin.line").Number();
            findings.Add(
                issue.Text("engine_name") ?? tool,
                issue.Text("check_name") ?? "unnamed",
                FindingCollector.Level(issue.Text("severity")),
                Path(location.Text("path"), context),
                line is { } number ? (long)number.Digits : null,
                issue.Text("description") ?? string.Empty,
                issue.Text("fingerprint"));
        }
    }
}

internal sealed class MypyFormat() : FindingFormat("mypy", "mypy --output json")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        foreach (var item in Input.JsonLines(file))
        {
            findings.Add(tool, item.Text("code") ?? "misc", FindingCollector.Level(item.Text("severity") ?? "error"), Path(item.Text("file"), context), item.Whole("line"), item.Text("message") ?? string.Empty);
        }
    }
}

internal sealed class PylintFormat() : FindingFormat("pylint", "Pylint json and json2")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        foreach (var item in List(document, file, "Pylint JSON", "messages"))
        {
            findings.Add(tool, item.Text("symbol") ?? item.Text("message-id") ?? item.Text("messageId") ?? "unnamed", FindingCollector.Level(item.Text("type")), Path(item.Text("path"), context), item.Whole("line"), item.Text("message") ?? string.Empty);
        }
    }
}

internal sealed class RuffFormat() : FindingFormat("ruff", "Ruff --output-format json")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        foreach (var item in List(document, file, "Ruff JSON"))
        {
            findings.Add(tool, item.Text("code") ?? "syntax-error", "error", Path(item.Text("filename"), context), item.Get("location")?.Whole("row"), item.Text("message") ?? string.Empty);
        }
    }
}

internal sealed class ShellcheckFormat() : FindingFormat("shellcheck", "ShellCheck json and json1")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        foreach (var item in List(document, file, "ShellCheck JSON", "comments"))
        {
            findings.Add(tool, "SC" + item.Text("code"), FindingCollector.Level(item.Text("level")), Path(item.Text("file"), context), item.Whole("line"), item.Text("message") ?? string.Empty);
        }
    }
}

/// <summary>rustc and Clippy messages from <c>cargo build --message-format=json</c>.</summary>
internal sealed class CargoFormat() : FindingFormat("cargo", "rustc and Clippy JSON messages from Cargo")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        // A crate built for its library and its tests gives the same message twice.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in Input.JsonLines(file))
        {
            if (line.Text("reason") != "compiler-message" || line.Get("message") is not { } message || message.Get("spans") is not { } spans)
            {
                continue;
            }

            var span = ((JsonElement?)spans).Items().FirstOrDefault(item => item.Get("is_primary") is { ValueKind: JsonValueKind.True });
            if (span.ValueKind != JsonValueKind.Object || !seen.Add(message.Text("rendered") ?? message.GetRawText()))
            {
                continue;
            }

            findings.Add(tool, message.At("code.code")?.ToString() ?? "rustc", FindingCollector.Level(message.Text("level")), Path(span.Text("file_name"), context), span.Whole("line_start"), message.Text("message") ?? string.Empty);
        }
    }
}

/// <summary>One finding for each line of a compiler's text output.</summary>
internal abstract class CompilerFormat(string name, string reads, string tool) : FindingFormat(name, reads, tool)
{
    protected abstract Regex Pattern { get; }

    protected virtual string DefaultRule => "error";

    protected sealed override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        // MSBuild prints each message where it happens and again at the end, and once per target framework.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, raw) in Input.Lines(file))
        {
            if (Pattern.Match(Terminal.Plain(raw).TrimEnd()) is not { Success: true } match)
            {
                continue;
            }

            string? Part(string group) => match.Groups[group] is { Success: true, Value.Length: > 0 } found ? found.Value : null;
            var path = Path(Part("file")?.Trim(), context);
            var message = Part("message") ?? string.Empty;
            if (seen.Add(string.Join('\n', path, Part("line"), Part("column"), Part("rule"), message)))
            {
                findings.Add(tool, Part("rule") ?? DefaultRule, FindingCollector.Level(Part("level")), path, long.TryParse(Part("line"), out var line) ? line : null, message);
            }
        }
    }
}

internal sealed partial class TypeScriptFormat() : CompilerFormat("typescript", "tsc output, plain or --pretty", "tsc")
{
    protected override Regex Pattern => Line();

    [GeneratedRegex(@"^(?:(?<file>[^\s(][^(:]*(?::[\\/][^(:]*)?)(?:\((?<line>\d+),(?<column>\d+)\): |:(?<line>\d+):(?<column>\d+) - ))?(?<level>error|warning) (?<rule>TS\d+): (?<message>.*)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Line();
}

internal sealed partial class MSBuildFormat() : CompilerFormat("msbuild", "MSBuild and dotnet build output", "msbuild")
{
    protected override Regex Pattern => Line();

    [GeneratedRegex(@"^\s*(?:\d+(?::\d+)?>)?(?<file>[^\s][^(>]*?)?(?:\((?<line>\d+)(?:,(?<column>\d+)(?:,\d+,\d+)?)?\))?\s*:\s(?:[a-z ]+ )?(?<level>error|warning) (?<rule>[A-Za-z]+[0-9]+)\s*:\s(?<message>.*?)(?:\s\[[^\[\]]+\])?$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Line();
}

internal sealed partial class GccFormat() : CompilerFormat("gcc", "GCC and Clang style messages, file:line:column: level: message", "gcc")
{
    protected override Regex Pattern => Line();

    protected override string DefaultRule => "unnamed";

    [GeneratedRegex(@"^(?<file>(?:[A-Za-z]:)?[^:\s][^:]*):(?<line>\d+):(?:(?<column>\d+):)? (?<level>fatal error|error|warning|note): (?<message>.*?)(?: \[(?:-W)?(?<rule>[^\[\]]+)\])?$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Line();
}
