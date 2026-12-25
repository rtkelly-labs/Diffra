using System.Text.Json;
using Diffra.Converters;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Cli;

/// <summary><c>diffra check</c>: says whether the root file, its rules and its converters fit together.</summary>
internal static class CheckCommand
{
    internal const string Usage = "Usage: check [--root-file <file>] [--json]";

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["root-file"], ["json"]);
        var (root, _, path, _) = Common.RootFile(options);
        var problems = new List<string>();
        var datasets = root.Datasets.Values.OrderBy(dataset => dataset.Name, StringComparer.Ordinal).Select(dataset =>
        {
            var converters = DatasetCatalog.Find(dataset.TypeName) is null ? [ConverterRegistry.Payload] : ConverterRegistry.For(dataset.TypeName);
            var found = converters.Where(converter => dataset.From.ContainsKey(converter.Name)).ToList();
            if (found.Count == 1)
            {
                RecordCommand.Columns(dataset, found[0], problems);
            }
            else if (!dataset.From.ContainsKey("value"))
            {
                problems.Add($"Dataset '{dataset.Name}' must read from exactly one converter for {dataset.TypeName}: {string.Join(", ", converters.Select(converter => converter.Name))}.");
            }

            var rules = root.Projects.Values.Where(project => project.Datasets.ContainsKey(dataset.Name)).ToDictionary(project => project.Name, project => project.Datasets[dataset.Name]);
            if (rules.Count == 0)
            {
                problems.Add($"No project selects dataset '{dataset.Name}', so it is never recorded.");
            }

            return new CheckedDataset(dataset.Name, dataset.TypeName, string.Join(", ", dataset.From.Select(pair => $"{pair.Key}: {pair.Value}")), rules);
        }).ToList();

        if (options.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize(new CheckedFile(path, datasets, problems), Common.Json.CheckedFile));
        }
        else
        {
            foreach (var dataset in datasets)
            {
                var rules = string.Join(", ", dataset.Rules.Select(pair => $"{pair.Key}: {pair.Value ?? "shown, not judged"}"));
                Console.WriteLine($"{dataset.Name}  {dataset.Type}  {dataset.From}  [{rules}]");
            }

            Console.WriteLine(problems.Count == 0 ? $"{path} is valid: {TextReport.Count(datasets.Count, "dataset")}." : $"{path} has {TextReport.Count(problems.Count, "problem")}:");
            foreach (var problem in problems)
            {
                Console.WriteLine("  " + problem);
            }
        }

        return problems.Count == 0 ? 0 : 2;
    });
}
