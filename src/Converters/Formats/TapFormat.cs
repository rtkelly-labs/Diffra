using System.Text.RegularExpressions;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// Test Anything Protocol, versions 12 to 14, with nested subtests as node:test and tap write them. A subtest's
/// results come before the line that sums it up, so they are held until that line gives their name.
/// </summary>
internal sealed partial class TapFormat() : TestFormat("tap", "Test Anything Protocol: node:test, tap, Bats, prove")
{
    private const int Indent = 4;

    [GeneratedRegex(@"^(?<not>not )?ok\b(?:\s+\d+)?(?:\s*-)?\s*(?<name>(?:[^#\\]|\\.|#(?!\s*(?i:skip|todo)))*?)\s*(?:#\s*(?<directive>(?i:skip\w*|todo))\b:?\s*(?<reason>.*))?$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Result();

    [GeneratedRegex(@"^1\.\.(?<count>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Plan();

    private sealed class Node(string name, bool passed, string? directive, string? reason)
    {
        public string Name { get; } = name;

        public bool Passed { get; } = passed;

        public string? Directive { get; } = directive;

        public string? Reason { get; } = reason;

        public ExactDecimal? Duration { get; set; }

        public string? Message { get; set; }

        public string? FailureType { get; set; }

        public List<Node> Children { get; set; } = [];
    }

    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        var levels = new List<List<Node>> { new() };
        Node? last = null;
        var block = -1;
        long? planned = null;
        foreach (var (_, text) in Input.Lines(file))
        {
            var spaces = text.Length - text.TrimStart(' ').Length;
            var line = text[spaces..];
            if (block >= 0)
            {
                if (line == "..." && spaces == block)
                {
                    block = -1;
                }
                else
                {
                    Diagnostic(line, last!);
                }

                continue;
            }

            if (line.TrimEnd() == "---" && last is not null)
            {
                block = spaces;
                continue;
            }

            if (line.StartsWith("Bail out!", StringComparison.Ordinal))
            {
                tests.Failed("<bail out>", null, "exception", line);
                continue;
            }

            if (spaces == 0 && Plan().Match(line) is { Success: true } plan)
            {
                planned = long.Parse(plan.Groups["count"].Value, System.Globalization.CultureInfo.InvariantCulture);
                continue;
            }

            if (Result().Match(line) is not { Success: true } match)
            {
                continue;
            }

            var depth = spaces / Indent;
            while (levels.Count <= depth + 1)
            {
                if (levels.Count > 256)
                {
                    throw new ConverterException($"'{file.Path}' nests more than 256 subtests deep.");
                }

                levels.Add([]);
            }

            var name = match.Groups["name"].Value.Replace("\\#", "#", StringComparison.Ordinal);
            last = new Node(
                name.Length == 0 ? $"test {levels[depth].Count + 1}" : name,
                !match.Groups["not"].Success,
                match.Groups["directive"] is { Success: true } directive ? directive.Value : null,
                match.Groups["reason"].Value) { Children = levels[depth + 1] };
            levels[depth].Add(last);
            levels[depth + 1] = [];
        }

        if (planned is { } expected && expected != levels[0].Count)
        {
            output.Note($"'{file.Path}' planned {expected} tests and reported {levels[0].Count}.");
        }

        levels[0].ForEach(node => Emit(node, null, tests));
    }

    private static void Diagnostic(string line, Node node)
    {
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return;
        }

        var value = line[(colon + 1)..].Trim().Trim('\'', '"');
        switch (line[..colon])
        {
            case "duration_ms" when Values.Number(value) is { } time:
                node.Duration = Values.Milliseconds(time);
                break;
            case "error" or "message" when value.Length > 0 && value[0] is not ('|' or '>'):
                node.Message ??= value;
                break;
            case "failureType":
                node.FailureType = value;
                break;
        }
    }

    private static void Emit(Node node, string? path, TestCollector tests)
    {
        var name = path is null ? node.Name : $"{path} > {node.Name}";
        var directive = node.Directive?.ToUpperInvariant();
        var summary = node.Children.Count > 0 && (node.Passed || node.Children.Exists(Failing));
        node.Children.ForEach(child => Emit(child, name, tests));
        if (summary)
        {
            return;
        }

        if (directive is not null && (directive.StartsWith("SKIP", StringComparison.Ordinal) || !node.Passed))
        {
            tests.Skipped(name, string.IsNullOrWhiteSpace(node.Reason) ? directive : node.Reason);
        }
        else if (node.Passed)
        {
            tests.Passed(name, node.Duration);
        }
        else
        {
            tests.Failed(name, node.Duration, node.FailureType?.Contains("imeout", StringComparison.Ordinal) == true ? "timeout" : "assertion", node.Message);
        }
    }

    private static bool Failing(Node node) => (!node.Passed && node.Directive is null) || node.Children.Exists(Failing);
}
