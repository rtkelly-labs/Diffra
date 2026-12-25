using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>What a change to one element of a contract means for whoever uses it.</summary>
internal enum Impact
{
    Compatible,
    Review,
    Breaking,
}

/// <summary>
/// Gathers a contract's elements (issue 158). Each states its shape, and what adding, changing or removing it
/// means, so the comparison only has to look: the format's own rules stay in its converter.
/// </summary>
internal sealed class ContractCollector
{
    private readonly SortedDictionary<string, Element> elements = new(StringComparer.Ordinal);

    private sealed record Element(string Kind, string Shape, Impact OnAdd, Impact OnChange, Impact OnRemove);

    public void Add(string kind, string name, string shape, Impact onAdd = Impact.Compatible, Impact onChange = Impact.Breaking, Impact onRemove = Impact.Breaking)
    {
        var key = name;
        for (var number = 2; elements.TryGetValue(key, out var held); number++)
        {
            if (held.Shape == shape)
            {
                return;
            }

            key = $"{name} #{number}";
        }

        elements[key] = new Element(kind, shape, onAdd, onChange, onRemove);
    }

    public void Write(DatasetBuilder output)
    {
        output.Empty("elements");
        output.Empty("byKind");
        foreach (var (name, element) in elements)
        {
            output.Keyed(
                "elements",
                name,
                [("kind", element.Kind), ("shape", element.Shape), ("onAdd", Word(element.OnAdd)), ("onChange", Word(element.OnChange)), ("onRemove", Word(element.OnRemove))],
                (double)element.OnRemove);
        }

        foreach (var kind in elements.Values.GroupBy(element => element.Kind))
        {
            output.Keyed("byKind", kind.Key, ExactDecimal.From(kind.Count()));
        }

        output.Scalar("total", elements.Count);
    }

    private static string Word(Impact impact) => impact switch { Impact.Breaking => "breaking", Impact.Review => "review", _ => "compatible" };
}

/// <summary>A converter for one contract format.</summary>
internal abstract class ContractFormat(string name, string reads) : FormatConverter(name, DatasetCatalog.Contract, reads)
{
    protected sealed override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var contract = new ContractCollector();
        foreach (var file in files)
        {
            Read(file, files.Count > 1 ? file.Path + " " : string.Empty, context, contract);
        }

        contract.Write(output);
    }

    /// <param name="prefix">What an element's name starts with, when several files may use the same names.</param>
    protected abstract void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract);
}
