using Diffra.Converters;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Engine;

/// <summary>What each field of a dataset holds, from its type, its converter and the columns it declares.</summary>
public static class Definitions
{
    /// <summary>The field a custom dataset's value is recorded under.</summary>
    public const string CustomField = "value";

    /// <summary>The name of the field that <see cref="RecordView"/> derives from a flame graph's stacks.</summary>
    public const string Frames = "frames";

    private static readonly FieldDefinition FrameField = new(Frames, MeasureKind.Record, Keyed: true, Noisy: true, Parts:
    [
        new("total", MeasureKind.Ratio, Better: BetterDirection.Lower, Noisy: true),
        new("self", MeasureKind.Ratio, Better: BetterDirection.Lower, Noisy: true),
    ]);

    /// <summary>The declared fields of a dataset. A table read with no declared column has its converter's.</summary>
    public static IReadOnlyList<FieldDefinition> Fields(RootDataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        if (DatasetCatalog.Find(dataset.TypeName) is not { } type)
        {
            return [Custom(dataset)];
        }

        if (type.Name == DatasetCatalog.FlameGraph)
        {
            return [.. type.Fields, FrameField];
        }

        if (type.Name != DatasetCatalog.Table)
        {
            return type.Fields;
        }

        var defaults = ConverterRegistry.For(DatasetCatalog.Table).FirstOrDefault(converter => dataset.From.ContainsKey(converter.Name))?.DefaultColumns ?? [];
        if (dataset.Columns is null)
        {
            return [.. defaults.Select(column => column.Field)];
        }

        return
        [
            .. dataset.Columns.Select(column =>
            {
                var known = defaults.FirstOrDefault(candidate => candidate.Name == column.Name);
                return new ColumnDefinition(
                    column.Name,
                    null,
                    column.Kind ?? known?.Kind ?? MeasureKind.Decimal,
                    column.Unit ?? known?.Unit,
                    column.Better ?? known?.Better ?? BetterDirection.None).Field;
            }),
        ];
    }

    /// <summary>
    /// The definition of a field, or for one nobody declared, such as a metric's own name, a number with no
    /// better direction.
    /// </summary>
    public static FieldDefinition Field(IReadOnlyList<FieldDefinition> fields, string name, bool keyed)
    {
        ArgumentNullException.ThrowIfNull(fields);
        return fields.FirstOrDefault(field => field.Name == name) ?? new FieldDefinition(name, MeasureKind.Decimal, keyed);
    }

    private static FieldDefinition Custom(RootDataset dataset)
    {
        var kind = dataset.TypeName switch
        {
            "count" => MeasureKind.Count,
            "integer" => MeasureKind.Integer,
            "decimal" => MeasureKind.Decimal,
            "bytes" => MeasureKind.Bytes,
            "duration" => MeasureKind.Duration,
            "ratio" => MeasureKind.Ratio,
            "datetime" => MeasureKind.Datetime,
            "enum" => MeasureKind.Enum,
            "digest" => MeasureKind.Digest,
            "text" => MeasureKind.Text,
            _ => MeasureKind.Variant,
        };

        // A sample of measurements differs from run to run, as a duration does.
        var noisy = kind == MeasureKind.Duration || dataset.CollectionKind == "distribution";
        return new FieldDefinition(CustomField, kind, dataset.CollectionKind is "map" or "set", dataset.Unit, Noisy: noisy);
    }
}
