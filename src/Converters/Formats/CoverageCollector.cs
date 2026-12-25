using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// Combines coverage line by line, so a line two reports count is counted once. Branches a format names are
/// combined the same way; where it gives only counts for a line, the report covering most is taken.
/// </summary>
internal sealed class CoverageCollector(ConverterContext context)
{
    private readonly string? strip = context.Options.GetValueOrDefault("strip");
    private readonly Dictionary<string, SourceFile> files = new(StringComparer.Ordinal);
    private readonly HashSet<(string Path, long Line)> estimated = [];

    /// <summary>One source file's lines and branches.</summary>
    internal sealed class SourceFile
    {
        public Dictionary<long, bool> Lines { get; } = [];

        public Dictionary<(long Line, string Id), bool> Branches { get; } = [];

        public Dictionary<long, (long Covered, long Total)> BranchCounts { get; } = [];

        public void Line(long line, bool covered) => Lines[line] = covered || Lines.GetValueOrDefault(line);

        public void Branch(long line, string id, bool covered) => Branches[(line, id)] = covered || Branches.GetValueOrDefault((line, id));

        public long CoveredBranches => Branches.Values.LongCount(covered => covered) + BranchCounts.Values.Sum(count => count.Covered);

        public long TotalBranches => Branches.Count + BranchCounts.Values.Sum(count => count.Total);
    }

    /// <summary>Whether any report can say which branches ran. False leaves the branch fields out.</summary>
    public bool HasBranches { get; set; }

    /// <summary>The file at a path a tool wrote, with the option <c>strip</c> removed from its start.</summary>
    public SourceFile File(string path, string? folder = null)
    {
        var text = strip is not null && path.StartsWith(strip, StringComparison.Ordinal) ? path[strip.Length..] : path;
        var key = Values.RepositoryPath(text, context.Root, folder);
        if (!files.TryGetValue(key, out var file))
        {
            files[key] = file = new SourceFile();
        }

        return file;
    }

    /// <summary>Adds a line's branches given only as counts, which cannot be combined exactly.</summary>
    public void BranchCount(string path, SourceFile file, long line, long covered, long total)
    {
        if (total <= 0)
        {
            return;
        }

        if (file.BranchCounts.TryGetValue(line, out var held))
        {
            if (held.Covered < held.Total && covered > 0)
            {
                estimated.Add((path, line));
            }

            if (held.Covered >= covered && held.Total >= total)
            {
                return;
            }

            (covered, total) = (Math.Max(held.Covered, covered), Math.Max(held.Total, total));
        }

        file.BranchCounts[line] = (Math.Min(covered, total), total);
    }

    public void Write(DatasetBuilder output)
    {
        long covered = 0, total = 0, coveredBranches = 0, totalBranches = 0;
        output.Empty("fileLineRate");
        if (HasBranches)
        {
            output.Empty("fileBranchRate");
        }

        foreach (var (path, file) in files)
        {
            var hits = file.Lines.Values.LongCount(hit => hit);
            var missed = file.Lines.Count - hits;
            covered += hits;
            total += file.Lines.Count;
            if (file.Lines.Count > 0)
            {
                output.Keyed("fileLineRate", path, Values.Ratio(hits, file.Lines.Count), missed);
            }

            coveredBranches += file.CoveredBranches;
            totalBranches += file.TotalBranches;
            if (HasBranches && file.TotalBranches > 0)
            {
                output.Keyed("fileBranchRate", path, Values.Ratio(file.CoveredBranches, file.TotalBranches), missed);
            }
        }

        output.Scalar("coveredLines", covered);
        output.Scalar("totalLines", total);
        if (total > 0)
        {
            output.Scalar("lineRate", Values.Ratio(covered, total));
        }

        if (HasBranches)
        {
            output.Scalar("coveredBranches", coveredBranches);
            output.Scalar("totalBranches", totalBranches);
            if (totalBranches > 0)
            {
                output.Scalar("branchRate", Values.Ratio(coveredBranches, totalBranches));
            }
        }

        if (estimated.Count > 0)
        {
            output.Note($"Several reports cover branches on {estimated.Count.ToString(CultureInfo.InvariantCulture)} lines and give only counts, so covered branches are a lower bound.");
        }
    }
}

/// <summary>A converter for one coverage format.</summary>
internal abstract class CoverageFormat(string name, string reads) : FormatConverter(name, DatasetCatalog.Coverage, reads)
{
    protected sealed override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var coverage = new CoverageCollector(context);
        foreach (var file in files)
        {
            Read(file, context, coverage);
        }

        coverage.Write(output);
    }

    protected abstract void Read(InputFile file, ConverterContext context, CoverageCollector coverage);

    protected static long Whole(string? text) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) ? value : 0;
}

internal sealed partial class CoberturaFormat() : CoverageFormat("cobertura", "Cobertura XML: coverlet, coverage.py, Istanbul, Vitest, gcovr")
{
    [GeneratedRegex(@"\((?<covered>\d+)/(?<total>\d+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex Condition();

    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName != "coverage" || root.Named("project").Any())
        {
            throw new ConverterException($"'{file.Path}' is not Cobertura XML.");
        }

        var folders = root.Named("sources").SelectMany(sources => sources.Named("source")).Select(source => source.Value.Trim()).Where(source => source.Length > 0).ToList();
        coverage.HasBranches = true;
        foreach (var type in root.Below("class"))
        {
            if (type.Attr("filename") is not { Length: > 0 } name)
            {
                continue;
            }

            // A report may list several source folders; the one that holds the file is used.
            var folder = folders.Count > 1 && context.Root is { } root2
                ? folders.FirstOrDefault(candidate => System.IO.File.Exists(Path.Combine(root2, Values.RepositoryPath(name, root2, candidate)))) ?? folders[0]
                : folders.FirstOrDefault();
            var source = coverage.File(name, folder is "." ? null : folder);
            foreach (var line in type.Named("lines").SelectMany(lines => lines.Named("line")))
            {
                var number = Whole(line.Attr("number"));
                source.Line(number, Whole(line.Attr("hits")) > 0);
                if (Condition().Match(line.Attr("condition-coverage") ?? string.Empty) is { Success: true } condition)
                {
                    coverage.BranchCount(name, source, number, Whole(condition.Groups["covered"].Value), Whole(condition.Groups["total"].Value));
                }
            }
        }
    }
}

internal sealed class OpenCoverFormat() : CoverageFormat("opencover", "OpenCover XML: OpenCover, coverlet, AltCover")
{
    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName != "CoverageSession")
        {
            throw new ConverterException($"'{file.Path}' is not OpenCover XML: its root is '{root.Name.LocalName}'.");
        }

        coverage.HasBranches = true;
        foreach (var module in root.Below("Module"))
        {
            var sources = new Dictionary<string, CoverageCollector.SourceFile>(StringComparer.Ordinal);
            foreach (var item in module.Named("Files").SelectMany(files => files.Named("File")))
            {
                if (item.Attr("uid") is { } id && item.Attr("fullPath") is { Length: > 0 } path)
                {
                    sources[id] = coverage.File(path);
                }
            }

            foreach (var method in module.Below("Method"))
            {
                var usual = method.Named("FileRef").FirstOrDefault()?.Attr("uid");
                foreach (var point in method.Below("SequencePoint"))
                {
                    // 0xFEEFEE marks a sequence point the compiler hides.
                    var start = Whole(point.Attr("sl"));
                    if (start == 0xFEEFEE || Source(sources, point.Attr("fileid") ?? usual) is not { } source)
                    {
                        continue;
                    }

                    var last = Math.Min(Math.Max(start, Whole(point.Attr("el"))), start + 100_000);
                    for (var line = start; line <= last; line++)
                    {
                        source.Line(line, Whole(point.Attr("vc")) > 0);
                    }
                }

                foreach (var point in method.Below("BranchPoint"))
                {
                    if (Source(sources, point.Attr("fileid") ?? usual) is { } source)
                    {
                        source.Branch(Whole(point.Attr("sl")), $"{point.Attr("offset")}/{point.Attr("ordinal")}/{point.Attr("path")}", Whole(point.Attr("vc")) > 0);
                    }
                }
            }
        }
    }

    private static CoverageCollector.SourceFile? Source(Dictionary<string, CoverageCollector.SourceFile> sources, string? id) => id is null ? null : sources.GetValueOrDefault(id);
}

internal sealed class LcovFormat() : CoverageFormat("lcov", "LCOV tracefiles: gcov, Istanbul, cargo-llvm-cov, Dart, Flutter")
{
    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        CoverageCollector.SourceFile? source = null;
        var any = false;
        foreach (var (number, line) in Input.Lines(file))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var fields = colon < 0 ? [] : line[(colon + 1)..].Split(',');
            switch (colon < 0 ? line.Trim() : line[..colon])
            {
                case "SF":
                    any = true;
                    source = coverage.File(line[(colon + 1)..].Trim());
                    break;
                case "DA" when source is not null && fields.Length >= 2:
                    source.Line(Whole(fields[0]), Whole(fields[1]) > 0);
                    break;
                case "BRDA" when source is not null && fields.Length >= 4:
                    coverage.HasBranches = true;
                    source.Branch(Whole(fields[0]), $"{fields[1]}/{string.Join(',', fields[2..^1])}", fields[^1] != "-" && Whole(fields[^1]) > 0);
                    break;
                case "end_of_record":
                    source = null;
                    break;
                case "DA" or "BRDA":
                    throw new ConverterException($"'{file.Path}' line {number} is not a valid LCOV record.");
            }
        }

        if (!any && file.Bytes.Length > 0)
        {
            throw new ConverterException($"'{file.Path}' is not an LCOV tracefile: it names no source file.");
        }
    }
}

internal sealed class JacocoFormat() : CoverageFormat("jacoco", "JaCoCo XML, and Kover's")
{
    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName != "report")
        {
            throw new ConverterException($"'{file.Path}' is not JaCoCo XML: its root is '{root.Name.LocalName}'.");
        }

        // JaCoCo gives a package and a file name, not a path; the option 'sources' names their folder.
        var folder = context.Options.GetValueOrDefault("sources");
        coverage.HasBranches = true;
        foreach (var source in root.Below("sourcefile"))
        {
            var package = source.Parent?.Attr("name");
            var path = string.IsNullOrEmpty(package) ? source.Attr("name")! : $"{package}/{source.Attr("name")}";
            var target = coverage.File(path, folder);
            foreach (var line in source.Named("line"))
            {
                var number = Whole(line.Attr("nr"));
                target.Line(number, Whole(line.Attr("ci")) > 0);
                coverage.BranchCount(path, target, number, Whole(line.Attr("cb")), Whole(line.Attr("cb")) + Whole(line.Attr("mb")));
            }
        }
    }
}

internal sealed class CloverFormat() : CoverageFormat("clover", "Clover XML: PHPUnit, Istanbul, OpenClover")
{
    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName != "coverage" || !root.Named("project").Any())
        {
            throw new ConverterException($"'{file.Path}' is not Clover XML.");
        }

        foreach (var source in root.Below("file"))
        {
            var path = source.Attr("path") ?? source.Attr("name") ?? "unknown";
            var target = coverage.File(path);
            foreach (var line in source.Named("line"))
            {
                var number = Whole(line.Attr("num"));
                target.Line(number, Whole(line.Attr("count")) > 0);
                if (line.Attr("type") == "cond")
                {
                    coverage.HasBranches = true;
                    coverage.BranchCount(path, target, number, (Whole(line.Attr("truecount")) > 0 ? 1 : 0) + (Whole(line.Attr("falsecount")) > 0 ? 1 : 0), 2);
                }
            }
        }
    }
}

internal sealed partial class GoCoverFormat() : CoverageFormat("go-cover", "Go cover profiles, from go test -coverprofile")
{
    [GeneratedRegex(@"^(?<file>.+):(?<start>\d+)\.\d+,(?<end>\d+)\.\d+ (?<statements>\d+) (?<count>\d+)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Block();

    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        foreach (var (number, line) in Input.Lines(file))
        {
            if (number == 1)
            {
                if (!line.StartsWith("mode: ", StringComparison.Ordinal))
                {
                    throw new ConverterException($"'{file.Path}' is not a Go cover profile: its first line is not 'mode: ...'.");
                }

                continue;
            }

            if (line.Length == 0 || line.StartsWith("mode: ", StringComparison.Ordinal))
            {
                continue;
            }

            if (Block().Match(line) is not { Success: true } block)
            {
                throw new ConverterException($"'{file.Path}' line {number} is not a cover block.");
            }

            if (block.Groups["statements"].Value == "0")
            {
                continue;
            }

            var source = coverage.File(block.Groups["file"].Value);
            var start = Whole(block.Groups["start"].Value);
            for (var at = start; at <= Math.Min(Whole(block.Groups["end"].Value), start + 100_000); at++)
            {
                source.Line(at, Whole(block.Groups["count"].Value) > 0);
            }
        }
    }
}

internal sealed class CoveragePyFormat() : CoverageFormat("coveragepy", "coverage.py JSON")
{
    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("files") is not { ValueKind: JsonValueKind.Object } files || document.RootElement.Get("meta") is null)
        {
            throw new ConverterException($"'{file.Path}' is not coverage.py JSON.");
        }

        coverage.HasBranches |= document.RootElement.At("meta.branch_coverage") is { ValueKind: JsonValueKind.True };
        foreach (var item in files.EnumerateObject())
        {
            var source = coverage.File(item.Name);
            foreach (var (member, covered) in new[] { ("executed_lines", true), ("missing_lines", false) })
            {
                foreach (var line in item.Value.Items(member))
                {
                    source.Line(line.GetInt64(), covered);
                }
            }

            foreach (var (member, covered) in new[] { ("executed_branches", true), ("missing_branches", false) })
            {
                foreach (var branch in item.Value.Items(member).Where(branch => branch.ValueKind == JsonValueKind.Array && branch.GetArrayLength() == 2))
                {
                    source.Branch(branch[0].GetInt64(), branch[1].GetRawText(), covered);
                }
            }
        }
    }
}

internal sealed class IstanbulFormat() : CoverageFormat("istanbul", "Istanbul coverage-final.json: nyc, c8, Vitest, Jest")
{
    protected override void Read(InputFile file, ConverterContext context, CoverageCollector coverage)
    {
        using var document = Input.ParseJson(file);
        foreach (var item in ((JsonElement?)document.RootElement).Members())
        {
            if (item.Value.Get("statementMap") is not { ValueKind: JsonValueKind.Object } statements)
            {
                throw new ConverterException($"'{file.Path}' is not Istanbul's coverage-final.json; a coverage summary has no lines to combine.");
            }

            var source = coverage.File(item.Value.Text("path") ?? item.Name);
            foreach (var count in item.Value.Get("s").Members())
            {
                if (statements.Get(count.Name)?.At("start.line").Number() is { } line)
                {
                    source.Line((long)line.Digits, count.Value.GetDouble() > 0);
                }
            }

            foreach (var branch in item.Value.Get("b").Members())
            {
                coverage.HasBranches = true;
                var map = item.Value.Get("branchMap")?.Get(branch.Name) ?? default;
                var line = map.At("loc.start.line").Number() ?? map.Number("line") ?? ExactDecimal.Zero;
                var index = 0;
                foreach (var count in branch.Value.EnumerateArray())
                {
                    source.Branch((long)line.Digits, $"{map.At("loc.start.column")}/{map.Text("type")}/{index++}", count.GetDouble() > 0);
                }
            }
        }
    }
}
