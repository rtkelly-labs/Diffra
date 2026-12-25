using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

internal sealed class BenchmarkDotNetFormat() : TableFormat("benchmarkdotnet", "BenchmarkDotNet JSON, brief or full")
{
    private const string PerThousand = "count/1000-ops";

    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
    [
        Duration("meanTime", "Statistics.Mean"),
        new("allocatedBytes", "Memory.BytesAllocatedPerOperation", MeasureKind.Bytes, null, Lower),
        new("gen0PerKOps", "gen0PerKOps", MeasureKind.Decimal, PerThousand, Lower),
        new("gen1PerKOps", "gen1PerKOps", MeasureKind.Decimal, PerThousand, Lower),
        new("gen2PerKOps", "gen2PerKOps", MeasureKind.Decimal, PerThousand, Lower),
    ];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var read = new List<(string Name, string? Job, JsonElement Benchmark)>();
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            if (document.RootElement.Get("Benchmarks") is not { ValueKind: JsonValueKind.Array } benchmarks)
            {
                throw new ConverterException($"'{file.Path}' is not BenchmarkDotNet JSON: it has no Benchmarks.");
            }

            foreach (var benchmark in benchmarks.EnumerateArray())
            {
                var name = benchmark.Text("FullName") ?? throw new ConverterException($"'{file.Path}' has a benchmark with no FullName.");
                read.Add((name, Job(benchmark.Text("DisplayInfo")), benchmark.Clone()));
            }
        }

        // One benchmark under several jobs, such as two runtimes, gives one case for each job.
        var repeated = read.GroupBy(item => item.Name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var failed = read.Count(item => item.Benchmark.Get("Statistics") is null);
        if (failed > 0)
        {
            output.Note($"{failed.ToString(CultureInfo.InvariantCulture)} benchmarks have no statistics, so they did not finish.");
        }

        return read.Select(item => new TableRow(
            repeated.Contains(item.Name) && item.Job is not null ? $"{item.Name} [{item.Job}]" : item.Name,
            source => Cell(item.Benchmark, source),
            Nanosecond));
    }

    private static string? Cell(JsonElement benchmark, string source)
    {
        if (source is not ("gen0PerKOps" or "gen1PerKOps" or "gen2PerKOps"))
        {
            return benchmark.At(source)?.ToString();
        }

        var memory = benchmark.Get("Memory") ?? default;
        return memory.Number($"Gen{source[3]}Collections") is { } collections && memory.Number("TotalOperations") is { Sign: > 0 } operations
            ? (collections * ExactDecimal.From(1000)).DivideBy(operations, Values.Places).ToString()
            : null;
    }

    // DisplayInfo is "Type.Method: Job-ABCDEF(Runtime=.NET 10.0) [N=1]".
    private static string? Job(string? display)
    {
        var colon = display?.IndexOf(": ", StringComparison.Ordinal) ?? -1;
        if (colon < 0)
        {
            return null;
        }

        var job = display![(colon + 2)..];
        var parameters = job.IndexOf(" [", StringComparison.Ordinal);
        job = parameters < 0 ? job : job[..parameters];
        var open = job.IndexOf('(', StringComparison.Ordinal);
        return open >= 0 && job.EndsWith(')') ? job[(open + 1)..^1] : job;
    }
}

internal sealed class HyperfineFormat() : TableFormat("hyperfine", "hyperfine --export-json")
{
    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } = [Duration("meanTime", "mean"), Duration("userTime", "user"), Duration("systemTime", "system")];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            foreach (var result in (document.RootElement.Get("results") ?? throw new ConverterException($"'{file.Path}' is not hyperfine JSON: it has no results.")).EnumerateArray())
            {
                var row = result.Clone();
                yield return new TableRow(row.Text("command") ?? "unnamed", source => row.At(source)?.ToString(), Second);
            }
        }
    }
}

internal sealed class GoogleBenchmarkFormat() : TableFormat("google-benchmark", "Google Benchmark --benchmark_format=json")
{
    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
    [
        Duration("realTime", "real_time"),
        Duration("cpuTime", "cpu_time"),
        new("itemsPerSecond", "items_per_second", MeasureKind.Decimal, "items/s", Higher),
        new("bytesPerSecond", "bytes_per_second", MeasureKind.Decimal, "B/s", Higher),
    ];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            var benchmarks = (document.RootElement.Get("benchmarks") ?? throw new ConverterException($"'{file.Path}' is not Google Benchmark JSON: it has no benchmarks."))
                .EnumerateArray().Select(item => item.Clone()).ToList();

            // With repetitions, the median stands for its runs.
            var medians = benchmarks.Where(item => item.Text("aggregate_name") == "median").Select(item => item.Text("run_name")).ToHashSet();
            foreach (var row in benchmarks)
            {
                var name = row.Text("run_name") ?? row.Text("name") ?? "unnamed";
                var aggregate = row.Text("aggregate_name");
                if (row.Get("error_occurred") is { ValueKind: JsonValueKind.True } || (medians.Contains(name) ? aggregate != "median" : aggregate is not null))
                {
                    continue;
                }

                yield return new TableRow(name, source => row.At(source)?.ToString(), Values.Nanoseconds(row.Text("time_unit") ?? "ns") ?? Nanosecond);
            }
        }
    }
}

internal sealed class PytestBenchmarkFormat() : TableFormat("pytest-benchmark", "pytest-benchmark --benchmark-json")
{
    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } = [Duration("medianTime", "stats.median"), Duration("meanTime", "stats.mean")];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            foreach (var item in (document.RootElement.Get("benchmarks") ?? throw new ConverterException($"'{file.Path}' is not pytest-benchmark JSON: it has no benchmarks.")).EnumerateArray())
            {
                var row = item.Clone();
                yield return new TableRow(row.Text("fullname") ?? row.Text("name") ?? "unnamed", source => row.At(source)?.ToString(), Second);
            }
        }
    }
}

internal sealed class VitestBenchFormat() : TableFormat("vitest-bench", "vitest bench --outputJson")
{
    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
        [Duration("meanTime", "mean"), Duration("p99Time", "p99"), new("throughput", "hz", MeasureKind.Decimal, "ops/s", Higher)];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            foreach (var source in (document.RootElement.Get("files") ?? throw new ConverterException($"'{file.Path}' is not Vitest benchmark JSON: it has no files.")).EnumerateArray())
            {
                foreach (var group in source.Items("groups"))
                {
                    foreach (var item in group.Items("benchmarks"))
                    {
                        var row = item.Clone();
                        yield return new TableRow($"{group.Text("fullName")} > {row.Text("name")}", name => row.At(name)?.ToString(), Millisecond);
                    }
                }
            }
        }
    }
}

internal sealed partial class GoBenchFormat() : TableFormat("go-bench", "go test -bench output", duplicates: "median")
{
    [GeneratedRegex(@"^(?<name>Benchmark\S*?)(?:-\d+)?\s+\d+\s+(?<rest>.+)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Result();

    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
    [
        Duration("time", "ns/op"),
        new("allocatedBytes", "B/op", MeasureKind.Bytes, null, Lower),
        new("allocations", "allocs/op", MeasureKind.Decimal, "allocs/op", Lower),
        new("megabytesPerSecond", "MB/s", MeasureKind.Decimal, "MB/s", Higher),
    ];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            var package = string.Empty;
            foreach (var (_, line) in Input.Lines(file))
            {
                if (line.StartsWith("pkg: ", StringComparison.Ordinal))
                {
                    package = line["pkg: ".Length..].Trim() + ".";
                }
                else if (Result().Match(line) is { Success: true } match)
                {
                    var parts = match.Groups["rest"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    var cells = new Dictionary<string, string>(StringComparer.Ordinal);
                    for (var index = 0; index + 1 < parts.Length; index += 2)
                    {
                        cells[parts[index + 1]] = parts[index];
                    }

                    yield return new TableRow(package + match.Groups["name"].Value, source => cells.GetValueOrDefault(source), Nanosecond);
                }
            }
        }
    }
}

internal sealed class JmhFormat() : TableFormat("jmh", "JMH -rf json")
{
    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } =
        [Duration("time", "time"), new("throughput", "throughput", MeasureKind.Decimal, "ops/s", Higher), new("allocatedBytes", "gc.alloc.rate.norm", MeasureKind.Bytes, null, Lower)];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new ConverterException($"'{file.Path}' is not JMH JSON.");
            }

            foreach (var item in document.RootElement.EnumerateArray())
            {
                var row = item.Clone();
                var parameters = string.Join(", ", row.Get("params").Members().Select(parameter => $"{parameter.Name}={parameter.Value}"));
                var mode = row.Text("mode") is { } name && name != "avgt" ? $" [{name}]" : string.Empty;
                yield return new TableRow($"{row.Text("benchmark")}{(parameters.Length > 0 ? $"({parameters})" : string.Empty)}{mode}", source => Cell(row, source), Nanosecond);
            }
        }
    }

    // JMH writes ns/op or ops/ms in whatever unit the benchmark chose; both are brought to one unit.
    private static string? Cell(JsonElement row, string source)
    {
        if (source == "gc.alloc.rate.norm")
        {
            // Newer versions of JMH dropped the middle dot this metric's name began with.
            return row.Get("secondaryMetrics").Members().FirstOrDefault(metric => metric.Name.TrimStart('·') == source).Value.At("score")?.ToString();
        }

        if (source is not ("time" or "throughput"))
        {
            return row.At(source)?.ToString();
        }

        var units = row.At("primaryMetric.scoreUnit")?.ToString().Split('/') ?? [];
        if (units.Length != 2 || row.At("primaryMetric.score").Number() is not { } score)
        {
            return null;
        }

        return source == "time"
            ? Values.Nanoseconds(units[0]) is { } unit ? (score * unit).ToString() : null
            : Values.Nanoseconds(units[1]) is { } each ? (score * ExactDecimal.From(1_000_000_000)).DivideBy(each, Values.Places).ToString() : null;
    }
}

internal sealed partial class CriterionFormat() : TableFormat("criterion", "Criterion.rs estimates.json")
{
    [GeneratedRegex(@"(?:^|/)criterion/(?<name>.+)/new/estimates\.json$", RegexOptions.CultureInvariant)]
    private static partial Regex Place();

    public override IReadOnlyList<ColumnDefinition> DefaultColumns { get; } = [Duration("meanTime", "mean.point_estimate"), Duration("medianTime", "median.point_estimate")];

    protected override IEnumerable<TableRow> Rows(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        foreach (var file in files)
        {
            // Criterion names the benchmark only in the folder: target/criterion/<name>/new/estimates.json.
            if (Place().Match(file.Path) is not { Success: true } place)
            {
                continue;
            }

            using var document = Input.ParseJson(file);
            var row = document.RootElement.Clone();
            yield return new TableRow(place.Groups["name"].Value, source => row.At(source)?.ToString(), Nanosecond);
        }
    }
}
