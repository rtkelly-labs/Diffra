using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diffra.Converters;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Cli;

/// <summary><c>diffra convert</c> and <c>diffra converters</c>: try a converter on files, with no root file.</summary>
internal static class ConvertCommand
{
    internal const string Usage = "Usage: convert <converter> <path-or-glob> [--type <dataset-type>] [--option <name>=<value>]... [-o <file>]";
    internal const string ListUsage = "Usage: converters [--type <dataset-type>] [--json]";

    public static int List(string[] args) => Common.Run(args, ListUsage, () =>
    {
        var options = Options.Parse(args, ["type"], ["json"]);
        var type = options.Get("type");
        var found = ConverterRegistry.All.Where(converter => type is null || converter.DatasetType == type).ToList();
        if (found.Count == 0)
        {
            throw new UsageException($"No converter reads '{type}'. The types are {string.Join(", ", ConverterRegistry.All.Select(converter => converter.DatasetType).Distinct().Order(StringComparer.Ordinal))}.");
        }

        if (options.Has("json"))
        {
            Console.WriteLine(JsonSerializer.Serialize([.. found.Select(converter => new ListedConverter(converter.Name, converter.DatasetType, converter.Reads))], Common.Json.IReadOnlyListListedConverter));
            return 0;
        }

        foreach (var group in found.GroupBy(converter => converter.DatasetType).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            Console.WriteLine(group.Key);
            foreach (var converter in group.OrderBy(converter => converter.Name, StringComparer.Ordinal))
            {
                Console.WriteLine($"  {converter.Name,-22} {converter.Reads}");
            }
        }

        return 0;
    });

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["type", "option*", "out"], [], rest: 2);
        if (options.Rest.Count != 2)
        {
            throw new UsageException("convert needs a converter and a path.");
        }

        var name = options.Rest[0];
        var type = options.Get("type");
        var found = ConverterRegistry.All.Where(converter => converter.Name == name && (type is null || converter.DatasetType == type)).ToList();
        var converter = found.Count switch
        {
            1 => found[0],
            0 => throw new UsageException($"There is no converter '{name}'{(type is null ? string.Empty : $" for {type}")}. 'diffra converters' lists them."),
            _ => throw new UsageException($"'{name}' reads several types; choose one with --type: {string.Join(", ", found.Select(candidate => candidate.DatasetType))}."),
        };

        var given = options.All("option").Select(option => option.Split('=', 2)).ToList();
        if (given.Exists(option => option.Length != 2))
        {
            throw new UsageException("--option needs <name>=<value>.");
        }

        var root = RecordCommand.FindRepositoryRoot(Directory.GetCurrentDirectory()) ?? Directory.GetCurrentDirectory();
        var result = converter.Read(root, options.Rest[1], new ConverterContext
        {
            Root = root,
            Dataset = name,
            Options = given.ToDictionary(option => option[0], option => option[1], StringComparer.Ordinal),
            Yaml = YamlJson.Convert,
            Parquet = ParquetProgram.Rows,
        });
        foreach (var line in result.Notes.Concat(result.Problems))
        {
            Console.Error.WriteLine(line);
        }

        if (result.Data is not { } data || result.Problems.Count > 0)
        {
            return 1;
        }

        var json = JsonSerializer.Serialize(new ConvertedFile(converter.DatasetType, result.Sources, result.Truncated, JsonNode.Parse(data)), Common.Json.ConvertedFile);
        if (options.Get("out") is { } path)
        {
            Common.Write(path, json + "\n");
        }
        else
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Console.WriteLine(json);
        }

        return 0;
    });
}
