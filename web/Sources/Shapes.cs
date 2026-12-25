using Diffra.Engine;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Web.Sources;

/// <summary>What a dataset's fields are, worked out from a result when there is no root file to ask.</summary>
public static class Shapes
{
    private static readonly RootSettings NoSettings = new(null, null, null, null, null, null, null, null);

    /// <summary>A root file that declares nothing, with which a view keeps every value as it was recorded.</summary>
    public static RootFileDocument Empty { get; } = new(NoSettings, new Dictionary<string, RootDimension>(), new Dictionary<string, RootDataset>(), new Dictionary<string, RootProject>());

    public static RootFileDocument RootOf(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var datasets = result.Datasets.DistinctBy(dataset => dataset.Name).ToDictionary(
            dataset => dataset.Name,
            dataset => new RootDataset(dataset.Name, dataset.Type, false, [], null, new Dictionary<string, string>(), false, []),
            StringComparer.Ordinal);
        return Empty with { Datasets = datasets };
    }

    public static FieldDefinition Field(RootFileDocument root, string dataset, string field)
    {
        ArgumentNullException.ThrowIfNull(root);
        return Definitions.Field(root.Datasets.TryGetValue(dataset, out var declared) ? Definitions.Fields(declared) : [], field, false);
    }

    public static string Dimensions(IReadOnlyDictionary<string, string> dimensions) => string.Join(' ', dimensions.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}"));

    /// <summary>Which picture suits a dataset of this type best.</summary>
    public static string Title(string type) => DatasetCatalog.Find(type)?.Title ?? type;
}
