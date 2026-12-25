using System.Text.RegularExpressions;
using Diffra.Protocol;

namespace Diffra.RootFile;

public static partial class RootFileLoader
{
    private const int MaximumColumns = 64;

    private static readonly Dictionary<string, MeasureKind> ColumnKinds = new(StringComparer.Ordinal)
    {
        ["count"] = MeasureKind.Count,
        ["integer"] = MeasureKind.Integer,
        ["decimal"] = MeasureKind.Decimal,
        ["bytes"] = MeasureKind.Bytes,
        ["duration"] = MeasureKind.Duration,
        ["ratio"] = MeasureKind.Ratio,
    };

    private static readonly Dictionary<string, BetterDirection> Directions = new(StringComparer.Ordinal)
    {
        ["lower"] = BetterDirection.Lower,
        ["higher"] = BetterDirection.Higher,
        ["none"] = BetterDirection.None,
    };

    [GeneratedRegex("^(?!.*(\\.\\.|//|@\\{|\\.lock$|/$))[A-Za-z0-9][A-Za-z0-9._/-]*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex BranchPattern();

    private static List<RootColumn>? ReadColumns(string name, YamlMapping dataset, string typeName, List<RootFileProblem> problems)
    {
        var node = dataset.Get("columns");
        if (node is null)
        {
            return null;
        }

        if (typeName is not (DatasetCatalog.Table or DatasetCatalog.Benchmark))
        {
            problems.Add(At(node, $"Dataset '{name}' has 'columns', which only a {DatasetCatalog.Table} dataset may have."));
            return null;
        }

        if (node is not YamlMapping { Entries.Count: > 0 and <= MaximumColumns } mapping)
        {
            problems.Add(At(node, $"Dataset '{name}' must declare 1 to {MaximumColumns} columns by name."));
            return null;
        }

        var columns = new List<RootColumn>();
        foreach (var (key, value) in mapping.Entries)
        {
            CheckName(key, problems);
            if (value is not YamlMapping column)
            {
                problems.Add(At(value, $"Column '{key.Value}' must be a mapping, which may be empty: {{}}."));
                continue;
            }

            foreach (var entry in column.Entries.Where(entry => entry.Key.Value is not ("source" or "type" or "unit" or "better")))
            {
                problems.Add(At(entry.Key, $"Column '{key.Value}' has an unknown key '{entry.Key.Value}'."));
            }

            var kind = Choice(column, "type", ColumnKinds, problems);
            var unit = (column.Get("unit") as YamlScalar)?.Value;
            if (unit is not null && kind is MeasureKind.Bytes or MeasureKind.Duration or MeasureKind.Ratio)
            {
                problems.Add(At(column.Get("unit") ?? column, $"Column '{key.Value}' has a type whose unit is fixed, so it takes no 'unit'."));
            }

            columns.Add(new RootColumn(key.Value, (column.Get("source") as YamlScalar)?.Value, kind, unit, Choice(column, "better", Directions, problems)));
        }

        return columns;
    }

    private static T? Choice<T>(YamlMapping mapping, string key, Dictionary<string, T> choices, List<RootFileProblem> problems)
        where T : struct
    {
        if (mapping.Get(key) is not { } node)
        {
            return null;
        }

        if (node is YamlScalar scalar && choices.TryGetValue(scalar.Value, out var value))
        {
            return value;
        }

        problems.Add(At(node, $"'{key}' must be one of {string.Join(", ", choices.Keys)}."));
        return null;
    }

    private static Dictionary<string, string> ReadOptions(string name, YamlMapping dataset, List<RootFileProblem> problems)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        if (dataset.Get("options") is not { } node)
        {
            return options;
        }

        if (node is not YamlMapping mapping)
        {
            problems.Add(At(node, $"Dataset '{name}' has 'options' that is not a mapping."));
            return options;
        }

        foreach (var (key, value) in mapping.Entries)
        {
            if (value is YamlScalar { IsNull: false } text)
            {
                options[key.Value] = text.Value;
            }
            else
            {
                problems.Add(At(value, $"Option '{key.Value}' of dataset '{name}' must be text, a number, or true or false."));
            }
        }

        return options;
    }

    private static string? ReadText(string name, YamlMapping dataset, string key, List<RootFileProblem> problems)
    {
        var node = dataset.Get(key);
        if (node is null or YamlScalar { IsNull: false, Value.Length: > 0 })
        {
            return (node as YamlScalar)?.Value;
        }

        problems.Add(At(node, $"Dataset '{name}' has a '{key}' that is not text."));
        return null;
    }

    // The branch is passed to git, so only a plain branch name is accepted.
    private static string? ReadBranch(YamlMapping? history, List<RootFileProblem> problems)
    {
        var node = history?.Get("branch");
        if (node is null)
        {
            return null;
        }

        if (node is YamlScalar text && BranchPattern().IsMatch(text.Value))
        {
            return text.Value;
        }

        problems.Add(At(node, "Setting 'branch' must be a plain branch name, such as 'diffra-history'."));
        return null;
    }
}
