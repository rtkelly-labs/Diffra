using Diffra.Converters;
using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>.NET project files, and layers for the graphs that cannot name their own.</summary>
public static class ArchFormatTests
{
    private const string Layers = "apps = src/Cli/**; core = src/Core/**, src/Text/**";

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("arch")
            .Test("project files make a graph", Projects)
            .Test("a reference that cannot be followed is said, not guessed", Unresolved)
            .Test("two projects of one name are told apart", SameName)
            .Test("layers show a reference that goes up", LayersFromOption)
            .Test("layers apply to the other formats", LayersElsewhere)
            .Test("a wrong layers option is explained", WrongLayers);
    }

    private static (string, string) Project(string path, params string[] references) =>
        (path, $"<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup>{string.Concat(references.Select(reference => $"<ProjectReference Include=\"{reference}\" />"))}</ItemGroup></Project>");

    private static Reading Read(string? layers, params (string, string)[] files) =>
        Reading.Of(DatasetCatalog.ArchGraph, "dotnet-projects", new ConverterContext { Options = layers is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["layers"] = layers } }, files);

    private static void Projects()
    {
        var graph = Read(null, Project("src/Cli/Cli.csproj", @"..\Core\Core.fsproj;../Text/Text.vbproj"), Project("src/Core/Core.fsproj", "$(MSBuildThisFileDirectory)../Text/Text.vbproj"), Project("src/Text/Text.vbproj"));
        Check.Equal("Cli,Core,Text", string.Join(',', graph.Keys("nodes")));
        Check.Equal("Cli->Core,Cli->Text,Core->Text", string.Join(',', graph.Keys("edges")));
        Check.Equal("src/Core/Core.fsproj", graph["nodes/Core#path"]);
        Check.Equal("0", graph["cycleCount"]);
        Check.Equal(3, graph.Result.Sources.Count);
        Check.Equal("1", Read(null, Project("a/A.csproj", "../b/B.csproj"), Project("b/B.csproj", "../a/A.csproj"))["cycleCount"]);
        Check.Contains("not valid XML", Read(null, ("a/A.csproj", "<Project>")).Problem);
    }

    private static void Unresolved()
    {
        var graph = Read(null, Project("A.csproj", "../outside/B.csproj", "$(Shared)/C.csproj", "/D.csproj", "gone/E.csproj"), Project("F.csproj", "A.csproj"));
        Check.Equal("F->A", string.Join(',', graph.Keys("edges")));
        Check.Contains("4 project references are left out", graph.Result.Notes.Single());
    }

    private static void SameName()
    {
        var graph = Read(null, Project("a/App.csproj", "../b/App.csproj"), Project("b/App.csproj"));
        Check.Equal("a/App.csproj->b/App.csproj", string.Join(',', graph.Keys("edges")));
    }

    private static void LayersFromOption()
    {
        var graph = Read(Layers, Project("src/Cli/Cli.csproj", "../Core/Core.csproj"), Project("src/Core/Core.csproj", "../Text/Text.csproj"), Project("src/Text/Text.csproj", "../Cli/Cli.csproj"), Project("other/Other.csproj"));
        Check.Equal("down", graph["edges/Cli->Core#layerRelation"]);
        Check.Equal("same", graph["edges/Core->Text#layerRelation"]);
        Check.Equal("up", graph["edges/Text->Cli#layerRelation"]);
        Check.Equal("1", graph["layerViolationCount"]);
        Check.Equal("1", graph["unassignedNodeCount"]);
    }

    private static void LayersElsewhere()
    {
        const string cruise = """{ "modules": [ { "source": "src/ui/a.ts", "dependencies": [] }, { "source": "src/data/b.ts", "dependencies": [ { "resolved": "src/ui/a.ts", "module": "../ui/a" } ] } ] }""";
        var context = new ConverterContext { Options = new Dictionary<string, string> { ["layers"] = "ui = src/ui/**; data = src/data/**" } };
        Check.Equal("1", Reading.Of(DatasetCatalog.ArchGraph, "depcruise", context, ("graph.json", cruise))["layerViolationCount"]);

        var folder = Directory.CreateTempSubdirectory("diffra-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "graph.json"), cruise);
            var read = ConverterRegistry.Find(DatasetCatalog.ArchGraph, "depcruise")!.Read(folder.FullName, "graph.json", context);
            Check.Equal("1", new Reading(read)["layerViolationCount"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static void WrongLayers()
    {
        var project = Project("A.csproj");
        Check.Contains("'name = glob, glob; name = glob', not 'apps'", Read("apps", project).Problem);
        Check.Contains("names each layer once", Read("a = x; a = y", project).Problem);
        Check.Contains("names each layer once", Read(string.Empty, project).Problem);
        Check.Contains("'name = glob", Reading.Of(DatasetCatalog.ArchGraph, "depcruise", new ConverterContext { Options = new Dictionary<string, string> { ["layers"] = "x" } }, ("g.json", "{}")).Problem);
    }
}
