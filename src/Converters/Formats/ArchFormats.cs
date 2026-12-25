using System.Security.Cryptography;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// A graph that a tool wrote. The option <c>layers</c> puts its modules in layers, for the formats that cannot say
/// it themselves (docs/datasets.md#layers).
/// </summary>
internal sealed class ArchFormat(string name, string reads) : FormatConverter(name, DatasetCatalog.ArchGraph, reads)
{
    public override ConverterResult Read(string root, string glob, ConverterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Guard(() => ArchGraphConverter.Read(root, Name, glob, context.MaximumKeys, arrange: ArchLayers.Of(context)));
    }

    public override ConverterResult Convert(IReadOnlyList<InputFile> files, ConverterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Guard(() => ArchGraphConverter.Convert(Name, files, context, ArchLayers.Of(context)));
    }

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output) => throw new NotSupportedException();

    private static ConverterResult Guard(Func<ConverterResult> convert)
    {
        try
        {
            return convert();
        }
        catch (ConverterException exception)
        {
            return new ConverterResult([], null, [exception.Message]);
        }
    }
}

/// <summary>
/// The projects of a .NET repository and the references between them, from the project files alone: nothing is
/// built or evaluated. The option <c>layers</c> puts them in layers.
/// </summary>
internal sealed class DotnetProjectsFormat() : FormatConverter("dotnet-projects", DatasetCatalog.ArchGraph, ".NET project files: csproj, fsproj and vbproj")
{
    public override ConverterResult Convert(IReadOnlyList<InputFile> files, ConverterContext context)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(context);
        var sources = files.Select(file => new ConverterSource(file.Path, Name, System.Convert.ToHexStringLower(SHA256.HashData(file.Bytes)))).ToList();
        try
        {
            var notes = new List<string>();
            var graph = Graph(files, notes);
            var result = ArchGraphConverter.Finish(ArchLayers.Of(context) is { } arrange ? arrange(graph) : graph, sources, context.MaximumKeys);
            return result with { Notes = notes };
        }
        catch (Exception exception) when (exception is ConverterException or InvalidDataException or ArgumentException)
        {
            return new ConverterResult(sources, null, [exception.Message]);
        }
    }

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output) => throw new NotSupportedException();

    private static ArchGraphDocument Graph(IReadOnlyList<InputFile> files, List<string> notes)
    {
        // A project is known by its name, so moving its folder is no change. Two of one name go by their paths.
        var ids = files.GroupBy(file => Title(file.Path), StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Select(file => (file.Path, Id: group.Count() == 1 ? group.Key : file.Path)))
            .ToDictionary(pair => pair.Path, pair => pair.Id, StringComparer.OrdinalIgnoreCase);
        var nodes = new List<RawArchNode>();
        var edges = new Dictionary<(string, string), RawArchEdge>();
        var skipped = 0;
        foreach (var file in files)
        {
            var id = ids[file.Path];
            nodes.Add(new RawArchNode(id, Title(file.Path), "assembly", Language(file.Path), Path: file.Path, FileCount: 1));
            var includes = Input.ParseXml(file).Descendants().Where(element => element.Name.LocalName == "ProjectReference").Select(element => (string?)element.Attribute("Include"));
            foreach (var include in includes.OfType<string>().SelectMany(text => text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))
            {
                if (Resolve(file.Path, include) is not { } target || !ids.TryGetValue(target, out var to))
                {
                    skipped++;
                }
                else if (to != id)
                {
                    edges[(id, to)] = new RawArchEdge(id, to, "project-ref", 1, false, [new ArchEdgeEvidence(file.Path, null, id, to, ["Import"], "reference")]);
                }
            }
        }

        if (skipped > 0)
        {
            notes.Add($"{skipped} project reference{(skipped == 1 ? " is" : "s are")} left out: the project is not among the files, or its path is made from a property.");
        }

        return ArchGraphBuilder.Build("dotnet", "dotnet", null, null, new ArchAnalyzer("dotnet-projects", "MSBuild project files", null, "CSharp", "compiler-module"), "assembly", null, nodes, edges.Values);
    }

    private static string Title(string path) => Path.GetFileNameWithoutExtension(path);

    private static string Language(string path) => Path.GetExtension(path) switch
    {
        ".fsproj" => "FSharp",
        ".vbproj" => "VisualBasic",
        _ => "CSharp",
    };

    // The path of a reference from the repository's root, or null when it is outside or not known without a build.
    private static string? Resolve(string from, string include)
    {
        var path = include.Replace('\\', '/').Replace("$(MSBuildThisFileDirectory)", string.Empty, StringComparison.OrdinalIgnoreCase);
        if (path.Contains("$(", StringComparison.Ordinal) || path.StartsWith('/'))
        {
            return null;
        }

        var folders = new List<string>(from.Split('/')[..^1]);
        foreach (var segment in path.Split('/'))
        {
            if (segment is ".." && folders.Count == 0)
            {
                return null;
            }

            if (segment is "..")
            {
                folders.RemoveAt(folders.Count - 1);
            }
            else if (segment is not ("." or ""))
            {
                folders.Add(segment);
            }
        }

        return string.Join('/', folders);
    }
}

/// <summary>The option <c>layers</c>: <c>apps = src/Cli/**, web/**; core = src/Protocol/**</c>, the highest first.</summary>
internal static class ArchLayers
{
    public static Func<ArchGraphDocument, ArchGraphDocument>? Of(ConverterContext context)
    {
        if (!context.Options.TryGetValue("layers", out var text))
        {
            return null;
        }

        var layers = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(layer =>
            layer.Split('=', StringSplitOptions.TrimEntries) is [{ Length: > 0 } name, { Length: > 0 } globs]
                ? (Name: name, Globs: globs.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(glob => glob.Split('/')).ToList())
                : throw new ConverterException($"The option 'layers' is 'name = glob, glob; name = glob', not '{layer}'.")).ToList();
        return layers.Count > 0 && layers.DistinctBy(layer => layer.Name, StringComparer.Ordinal).Count() == layers.Count
            ? graph => ArchGraphBuilder.Build(
                graph.Id,
                graph.Label,
                graph.Repo,
                graph.Commit,
                graph.Analyzer,
                graph.Granularity,
                [.. layers.Select(layer => layer.Name)],
                graph.Nodes.Values.Select(node => new RawArchNode(node.Id, node.Label, node.Kind, node.Language, node.Project, LayerOf(node), node.Slice, node.Path, node.FileCount, node.SymbolCount)),
                graph.Edges.Select(edge => new RawArchEdge(edge.Source, edge.Target, edge.Relation, edge.Weight, edge.TypeOnly, edge.Evidence, edge.EvidenceTruncated)),
                graph.Warnings)
            : throw new ConverterException("The option 'layers' names each layer once, and at least one.");

        string? LayerOf(ArchNode node) => layers.Find(layer => layer.Globs.Exists(glob => PathGlob.IsMatch(glob, (node.Path ?? node.Id).Split('/')))).Name;
    }
}
