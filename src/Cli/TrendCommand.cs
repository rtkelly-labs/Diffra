using System.Globalization;
using System.Text;
using System.Text.Json;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;

namespace Diffra.Cli;

/// <summary><c>diffra trend</c>: how a value moved over the recorded commits, as text, JSON or CSV.</summary>
internal static class TrendCommand
{
    internal const string Usage = "Usage: trend [<dataset>] [--project <name>] [--field <name>] [--key <key>] [--part <name>] [--commits <n>] [--from <commit>] [--history-dir <dir> | --history-branch <name>] [--root-file <file>] [--format text|json|csv]";

    private const string Bars = "▁▂▃▄▅▆▇█";

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["project", "field", "key", "part", "commits", "from", "history-dir", "history-branch", "root-file", "format"], [], rest: 1);
        var (root, _, _, _) = Common.RootFile(options);
        var dataset = options.Rest.FirstOrDefault();
        if (dataset is not null && !root.Datasets.ContainsKey(dataset))
        {
            throw new UsageException($"The root file has no dataset '{dataset}'. It has {string.Join(", ", root.Datasets.Keys.Order(StringComparer.Ordinal))}.");
        }

        var store = Common.Store(options, root);
        var count = options.Whole("commits", root.Settings.HistoryCommits ?? RootFile.RootSettings.DefaultHistoryCommits);

        // From a commit, the ones before it by ancestry; otherwise the newest recorded, whatever branch they were on.
        var commits = options.Get("from") is { } from
            ? new CommitGraph(Common.Repository()).From(from, count).Window
            : [.. store.Index().Commits.Take(count).Select(entry => entry.Commit)];
        var (window, unreadable) = store.Window(commits);
        var trends = Trends.Read(window, root, new TrendQuery(options.Get("project"), dataset, options.Get("field"), options.Get("key"), options.Get("part")));
        Console.OutputEncoding = new UTF8Encoding(false);
        switch (options.Get("format") ?? "text")
        {
            case "json":
                Console.WriteLine(JsonSerializer.Serialize(trends, Common.Json.IReadOnlyListTrend));
                break;
            case "csv":
                Console.Write(Csv(trends));
                break;
            case "text":
                foreach (var trend in trends)
                {
                    Console.WriteLine(Line(trend));
                }

                break;
            default:
                throw new UsageException("--format must be text, json or csv.");
        }

        if (unreadable > 0)
        {
            Console.Error.WriteLine($"{TextReport.Count(unreadable, "record")} could not be read and {(unreadable == 1 ? "was" : "were")} left out.");
        }

        if (trends.Count == 0)
        {
            Console.Error.WriteLine($"No recorded number matches in {store.Description}. A field with a value for each key, such as a table's column, needs --key.");
        }

        return 0;
    });

    private static string Line(Trend trend)
    {
        var values = trend.Points.Select(point => double.Parse(point.Value, CultureInfo.InvariantCulture)).ToList();
        var (low, high) = (values.Min(), values.Max());
        var bars = string.Concat(values.TakeLast(40).Select(value => Bars[high > low ? (int)Math.Round((value - low) / (high - low) * (Bars.Length - 1)) : 0]));
        var field = new FieldDefinition(trend.Field, trend.Kind, Unit: trend.Unit, Better: trend.Better);
        var dimensions = trend.Dimensions.Count == 0 ? string.Empty : $" [{string.Join(", ", trend.Dimensions.Select(pair => $"{pair.Key}={pair.Value}"))}]";
        return $"{trend.Dataset}{dimensions} {trend.Name}".TrimEnd() + $"  {bars}  {Show.Value(Measure.Of(trend.Points[0].Value), field)} → {Show.Value(Measure.Of(trend.Points[^1].Value), field)}  ({TextReport.Count(values.Count, "commit")})";
    }

    private static string Csv(IReadOnlyList<Trend> trends)
    {
        var text = new StringBuilder("project,dataset,dimensions,field,key,part,unit,commit,time,value\n");
        foreach (var trend in trends)
        {
            foreach (var point in trend.Points)
            {
                string?[] cells = [trend.Project, trend.Dataset, string.Join(';', trend.Dimensions.Select(pair => $"{pair.Key}={pair.Value}")), trend.Field, trend.Key, trend.Part, trend.Unit, point.Commit, point.Time.ToString("O", CultureInfo.InvariantCulture), point.Value];
                text.AppendJoin(',', cells.Select(Cell)).Append('\n');
            }
        }

        return text.ToString();
    }

    // Quoted when needed, and never starting as a formula would when the file is opened in a spreadsheet.
    private static string Cell(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length > 0 && "=+@\t\r".Contains(text[0], StringComparison.Ordinal))
        {
            text = "'" + text;
        }

        return text.AsSpan().ContainsAny(",\"\n\r") ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
    }
}
