using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Diffra.Converters;
using Diffra.Protocol;

namespace Diffra.Protocol.Tests;

/// <summary>
/// End-to-end tests for <c>diffra/arch-graph@1</c> (Diffra#162): JGF v2.1 + SCIP profile,
/// Tarjan SCC condensation, Robert Martin instability, SCIP binary protobuf folding,
/// dependency-cruiser and go-list converters, graph diffs (cycles introduced/broken/resized,
/// upward layers, cross-feature coupling, decoupling), deterministic Sugiyama layout,
/// static-safe HTML/SVG/Markdown/Comment/Agent reports, and CLI <c>arch</c> / <c>record</c> flows.
/// </summary>
public static class ArchGraphTests
{
    public static void RunAll()
    {
        BuildsDeterministicJgfAndComputesSccsAndInstability();
        SameGraphRegardlessOfInputOrder();
        EnforcesMaxKeysPriorityTruncationKeepingTotalsExact();
        FoldsScipBinaryProtobufIntoModuleGraphWithEvidence();
        ConvertsDependencyCruiserJsonPreservingTypeOnly();
        ConvertsGoListStreamSeparatingProductionAndTestImports();
        DiffsArchitectureEvolutionCyclesLayersAndDecoupling();
        ComputesDeterministicLayeredLayoutWithPinnedBands();
        RendersCurrentStateAndDiffOverlayHtmlSvgMarkdownCommentAndAgent();
        RecordsArchGraphViaConverterAndRejectsLinks();
        PreservesEvidenceTruncationAndUnambiguousEdgeIds();
        HandlesDeepAcyclicGraphsWithoutStackOverflow();
        DetectsSliceAndSummaryAndStructuralEdgeChanges();
        FlagsNewlyUpwardModifiedEdgesAndProvidesSvgFallbacks();
        HandlesDepCruiseEdgeCasesScipGrammarAndMixedLayerFolds();
        RejectsIncompatibleCommitsAndAmbiguousTargetsAndSymlinkOverwrite();
        Console.WriteLine("PASS architecture graph protocol, converters, diffs and reports");
    }

    private static void BuildsDeterministicJgfAndComputesSccsAndInstability()
    {
        var graph = BuildSampleGraph(withCycle: true, withUpward: true, withFeatureCross: true);
        Equal(5, graph.Summary.NodeCount);
        Equal(7, graph.Summary.EdgeCount);
        Equal(1, graph.Summary.CycleCount);
        Equal(1, graph.Summary.LayerViolationCount);
        Equal(2, graph.Summary.FeatureCrossEdgeCount);
        Equal(0, graph.Summary.UnassignedNodeCount);

        var cycle = graph.Cycles.Values.Single();
        Equal("cycle:", cycle.Id[..6]);
        Equal(18, cycle.Id.Length);
        // Core.Leaves -> Core.Estate closes a 4-node SCC with Estate, Orca and Processes.
        Equal("Core.Estate,Core.Leaves,Core.Orca,Core.Processes", string.Join(',', cycle.Members));

        // Core.Leaves has fanIn=2 (Estate, Processes), fanOut=1 (upward to Estate) -> I = 1/3 = 0.333333
        Equal("0.333333", graph.Nodes["Core.Leaves"].Instability);

        // Round-trip through canonical JGF v2.1.
        var jgfBytes = ArchGraphJson.SerializeJgf(graph);
        var reparsed = ArchGraphJson.ParseJgf(jgfBytes);
        var jgfAgain = ArchGraphJson.SerializeJgf(reparsed);
        Equal(Encoding.UTF8.GetString(jgfBytes), Encoding.UTF8.GetString(jgfAgain));
    }

    private static void SameGraphRegardlessOfInputOrder()
    {
        var analyzer = new ArchAnalyzer("test", "ArchUnitNET", "0.13.5", "CSharp", "il-symbol");
        string[] layers = ["features", "leaves"];
        RawArchNode[] nodesA =
        [
            new("A", "A", "namespace", "CSharp", Layer: "features", Slice: "A"),
            new("B", "B", "namespace", "CSharp", Layer: "leaves"),
            new("C", "C", "namespace", "CSharp", Layer: "features", Slice: "C"),
        ];
        RawArchEdge[] edgesA =
        [
            new("A", "B", "symbol", 2, false, [new("src/A.cs", 10, "A.T", "B.U", ["ReadAccess"], "reference")]),
            new("C", "B", "symbol", 1, false, [new("src/C.cs", 5, "C.T", "B.U", ["ReadAccess"], "reference")]),
        ];

        var g1 = ArchGraphBuilder.Build("dotnet", "rig", "rtkelly13/rig", null, analyzer, "namespace", layers, nodesA, edgesA);
        var g2 = ArchGraphBuilder.Build("dotnet", "rig", "rtkelly13/rig", null, analyzer, "namespace", layers, nodesA.Reverse(), edgesA.Reverse());
        Equal(Encoding.UTF8.GetString(ArchGraphJson.SerializeJgf(g1)), Encoding.UTF8.GetString(ArchGraphJson.SerializeJgf(g2)));
    }

    private static void EnforcesMaxKeysPriorityTruncationKeepingTotalsExact()
    {
        var graph = BuildSampleGraph(withCycle: true, withUpward: false, withFeatureCross: true);
        // 6 edges total: 2 cyclic (Estate<->Orca), 4 non-cyclic. Budget 2 keeps the 2 cyclic edges.
        var (dataJson, droppedNodes, droppedEdges) = ArchGraphJson.SerializeDatasetData(graph, maxKeys: 2);
        Equal(3, droppedNodes);
        Equal(4, droppedEdges);

        using var doc = JsonDocument.Parse(dataJson);
        var root = doc.RootElement;
        // Exact totals survive truncation.
        Equal("6", root.GetProperty("edgeCount").GetProperty("value").GetString());
        Equal("5", root.GetProperty("nodeCount").GetProperty("value").GetString());
        var keptEdgeKeys = root.GetProperty("edges").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Equal(2, keptEdgeKeys.Length);
        True(keptEdgeKeys.Contains("Core.Estate->Core.Orca"), "cyclic edge should be prioritized");
        True(keptEdgeKeys.Contains("Core.Orca->Core.Estate"), "cyclic return edge should be prioritized");
    }

    private static void FoldsScipBinaryProtobufIntoModuleGraphWithEvidence()
    {
        // Build a genuine SCIP Protobuf wire payload matching scip.proto field numbers:
        // Index { metadata: { tool_info: { name: "scip-python", version: "0.6.0" } }, documents: [docA, docB] }
        var toolInfo = Concat(
            WriteStringField(1, "scip-python"),
            WriteStringField(2, "0.6.0"));
        var metadata = WriteBytesField(2, toolInfo);

        var symA = "scip-python python hearth 1.0 hearth/fitness/SyncRunner#";
        var symB = "scip-python python hearth 1.0 hearth/storage/Store#";

        var singleLineRange = WriteVarintField(1, 41); // 0-based line 41 => 1-based line 42
        var occDefA = Concat(
            WriteStringField(2, symA),
            WriteVarintField(3, ScipProtobufReader.RoleDefinition),
            WriteBytesField(8, singleLineRange));
        var occRefB = Concat(
            WriteStringField(2, symB),
            WriteVarintField(3, ScipProtobufReader.RoleReadAccess),
            WriteBytesField(8, singleLineRange));
        var docA = Concat(
            WriteStringField(1, "src/hearth/fitness/sync.py"),
            WriteBytesField(2, occDefA),
            WriteBytesField(2, occRefB),
            WriteBytesField(3, WriteStringField(1, symA)),
            WriteStringField(4, "Python"));

        var occDefB = Concat(
            WriteStringField(2, symB),
            WriteVarintField(3, ScipProtobufReader.RoleDefinition),
            WriteBytesField(8, WriteVarintField(1, 9)));
        var docB = Concat(
            WriteStringField(1, "src/hearth/storage/store.py"),
            WriteBytesField(2, occDefB),
            WriteBytesField(3, WriteStringField(1, symB)),
            WriteStringField(4, "Python"));

        var scipBytes = Concat(
            WriteBytesField(1, metadata),
            WriteBytesField(2, docA),
            WriteBytesField(2, docB));

        var graph = ArchGraphConverter.ConvertScip(scipBytes, "hearth", ["hearth.fitness", "hearth.storage"]);
        Equal("scip-python", graph.Analyzer.Tool);
        Equal("0.6.0", graph.Analyzer.ToolVersion);
        Equal("scip-symbol", graph.Analyzer.Resolution);
        Equal("Python", graph.Analyzer.Language);
        Equal(2, graph.Summary.NodeCount);
        Equal(1, graph.Summary.EdgeCount);
        var edge = graph.Edges.Single();
        Equal("hearth.fitness->hearth.storage", edge.Id);
        Equal("symbol", edge.Relation);
        Equal(42, edge.Evidence.Single().Line);
        Equal("src/hearth/fitness/sync.py", edge.Evidence.Single().RelativePath);
        Equal(symB, edge.Evidence.Single().TargetSymbol);
    }

    private static void ConvertsDependencyCruiserJsonPreservingTypeOnly()
    {
        const string json = """
            {
              "modules": [
                {
                  "source": "web/OpsArch.tsx",
                  "valid": true,
                  "dependencies": [
                    { "resolved": "web/archModel.ts", "module": "./archModel", "typeOnly": true, "coreModule": false, "couldNotResolve": false },
                    { "resolved": "web/opsApi.ts", "module": "./opsApi", "typeOnly": false, "coreModule": false, "couldNotResolve": false },
                    { "resolved": "node_modules/react/index.js", "module": "react", "typeOnly": false, "coreModule": false, "couldNotResolve": false }
                  ]
                },
                {
                  "source": "web/archModel.ts",
                  "valid": true,
                  "dependencies": []
                },
                {
                  "source": "web/opsApi.ts",
                  "valid": true,
                  "dependencies": []
                }
              ],
              "summary": { "violations": [] }
            }
            """;

        var graph = ArchGraphConverter.ConvertDepCruise(Encoding.UTF8.GetBytes(json));
        Equal("compiler-module", graph.Analyzer.Resolution);
        Equal(3, graph.Summary.NodeCount);
        Equal(2, graph.Summary.EdgeCount);
        var typeEdge = graph.Edges.Single(e => e.Target == "web/archModel.ts");
        Equal("type-only", typeEdge.Relation);
        Equal(true, typeEdge.TypeOnly);
        var runtimeEdge = graph.Edges.Single(e => e.Target == "web/opsApi.ts");
        Equal("import", runtimeEdge.Relation);
        Equal(false, runtimeEdge.TypeOnly);
    }

    private static void ConvertsGoListStreamSeparatingProductionAndTestImports()
    {
        const string stream = """
            {"ImportPath":"github.com/acme/app/cmd","Module":{"Path":"github.com/acme/app"},"Imports":["fmt","github.com/acme/app/internal/domain"],"GoFiles":["main.go"]}
            {"ImportPath":"github.com/acme/app/internal/domain","Module":{"Path":"github.com/acme/app"},"Imports":[],"XTestImports":["github.com/acme/app/internal/testutil"],"GoFiles":["model.go"]}
            {"ImportPath":"github.com/acme/app/internal/testutil","Module":{"Path":"github.com/acme/app"},"Imports":[],"GoFiles":["helpers.go"]}
            """;

        var graph = ArchGraphConverter.ConvertGoList(Encoding.UTF8.GetBytes(stream));
        Equal("compiler-package", graph.Analyzer.Resolution);
        Equal(3, graph.Summary.NodeCount);
        Equal(2, graph.Summary.EdgeCount);
        Equal("import", graph.Edges.Single(e => e.Source.EndsWith("/cmd", StringComparison.Ordinal)).Relation);
        Equal("test-import", graph.Edges.Single(e => e.Target.EndsWith("/testutil", StringComparison.Ordinal)).Relation);
    }

    private static void DiffsArchitectureEvolutionCyclesLayersAndDecoupling()
    {
        var baseline = BuildSampleGraph(withCycle: true, withUpward: false, withFeatureCross: true);
        var candidate = BuildSampleGraph(withCycle: true, withUpward: true, withFeatureCross: true);

        // Adding Core.Leaves -> Core.Estate grows the 2-node cycle into a 4-node cycle.
        var grown = ArchGraphComparator.Compare(baseline, candidate);
        Equal("changed", grown.Status);
        Equal(1, grown.CyclesResized.Count);
        Equal("Core.Leaves,Core.Processes", string.Join(',', grown.CyclesResized[0].AddedMembers));
        True(grown.EdgeDiffs.Any(e => e.Change == "added" && e.EdgeId == "Core.Leaves->Core.Estate"), "upward edge added");

        // Removing the cycle breaks it cleanly.
        var clean = BuildSampleGraph(withCycle: false, withUpward: false, withFeatureCross: false);
        var diff = ArchGraphComparator.Compare(baseline, clean);
        Equal("changed", diff.Status);
        Equal(0, diff.CyclesAdded.Count);
        Equal(1, diff.CyclesRemoved.Count);
        True(diff.EdgeDiffs.Any(e => e.Change == "removed" && e.EdgeId == "Core.Orca->Core.Estate"), "broken cycle edge removed");

        // Verify Delta v1 output passes DocumentIdentity verification and ReportRenderer.
        var deltaBytes = ArchGraphComparator.ToDeltaV1Bytes(
            diff,
            "sha256:" + new string('a', 64),
            "sha256:" + new string('b', 64),
            "sha256:" + new string('c', 64));
        DocumentIdentity.Verify("delta", deltaBytes);
        var genericHtml = ReportRenderer.Render(deltaBytes, null, ReportFormat.Html);
        True(genericHtml.Contains("diffra.arch-graph", StringComparison.Ordinal), "generic report names arch-graph comparator");

        // Unchanged graph produces status=unchanged and empty comment.
        var same = ArchGraphComparator.Compare(baseline, baseline);
        Equal("unchanged", same.Status);
        Equal(string.Empty, ArchGraphReportRenderer.RenderDiffComment(same));
    }

    private static void ComputesDeterministicLayeredLayoutWithPinnedBands()
    {
        var graph = BuildSampleGraph(withCycle: true, withUpward: true, withFeatureCross: true);
        var nodes = graph.Nodes.ToDictionary(kv => kv.Key, kv => (kv.Value.Label, kv.Value.Layer), StringComparer.Ordinal);
        var edges = graph.Edges.Select(e => (e.Id, e.Source, e.Target)).ToList();

        var l1 = ArchGraphLayout.Compute(graph.Layers, nodes, edges);
        var l2 = ArchGraphLayout.Compute(graph.Layers, nodes, edges.AsEnumerable().Reverse().ToList());
        Equal(l1.Bands.Count, l2.Bands.Count);
        Equal(l1.Nodes.Count, l2.Nodes.Count);
        for (var i = 0; i < l1.Nodes.Count; i++)
        {
            Equal(l1.Nodes[i].Id, l2.Nodes[i].Id);
            Equal(l1.Nodes[i].X, l2.Nodes[i].X);
            Equal(l1.Nodes[i].Y, l2.Nodes[i].Y);
        }

        // Pinned bands preserve declared order: composition above features above adapters above leaves.
        var compY = l1.Nodes.Single(n => n.Id == "Cli.Program").Y;
        var featY = l1.Nodes.Single(n => n.Id == "Core.Estate").Y;
        var leafY = l1.Nodes.Single(n => n.Id == "Core.Leaves").Y;
        True(compY < featY && featY < leafY, "pinned bands must sit top-to-bottom in declared layer order");
    }

    private static void RendersCurrentStateAndDiffOverlayHtmlSvgMarkdownCommentAndAgent()
    {
        var baseline = BuildSampleGraph(withCycle: false, withUpward: false, withFeatureCross: false);
        var candidate = BuildSampleGraph(withCycle: true, withUpward: true, withFeatureCross: true);
        var diff = ArchGraphComparator.Compare(baseline, candidate);

        var html = ArchGraphReportRenderer.RenderDiffHtml(diff);
        True(html.Contains("System + Diff overlay", StringComparison.Ordinal), "HTML has diff overlay tab");
        True(html.Contains("Current system state", StringComparison.Ordinal), "HTML has current system state tab");
        True(html.Contains("<svg ", StringComparison.Ordinal), "HTML embeds static-safe SVG");
        True(!html.Contains("<script", StringComparison.OrdinalIgnoreCase), "HTML contains zero client script");
        True(html.Contains("--ds-delta-added", StringComparison.Ordinal), "HTML uses design-system delta tokens");

        var currentHtml = ArchGraphReportRenderer.RenderCurrentHtml(candidate);
        True(currentHtml.Contains("Architecture state:", StringComparison.Ordinal), "current state HTML renders");

        var md = ArchGraphReportRenderer.RenderDiffMarkdown(diff);
        True(md.Contains("## Cycles", StringComparison.Ordinal) && md.Contains("## Edges", StringComparison.Ordinal), "Markdown lists cycles and edges");

        var comment = ArchGraphReportRenderer.RenderDiffComment(diff);
        True(comment.Contains("### Needs action", StringComparison.Ordinal), "PR comment escalates new cycle/upward violation to Needs action");

        var agent = ArchGraphReportRenderer.RenderDiffAgent(diff);
        True(agent.Contains("attention: act", StringComparison.Ordinal), "Agent markdown reports attention: act");
        True(agent.Contains("cycle-added", StringComparison.Ordinal), "Agent markdown names added cycle");
    }

    private static void RecordsArchGraphViaConverterAndRejectsLinks()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "diffra-arch-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var graph = BuildSampleGraph(withCycle: false, withUpward: false, withFeatureCross: false);
            var artifact = Path.Combine(tempDir, "arch.json");
            File.WriteAllBytes(artifact, ArchGraphJson.SerializeJgf(graph));

            var result = ArchGraphConverter.Read(tempDir, ArchGraphConverter.FormatJgfArch, "arch.json", maximumKeys: 100);
            Equal(0, result.Problems.Count);
            True(result.Data is not null && result.Data.Contains("\"nodeCount\":{\"value\":\"5\"}", StringComparison.Ordinal), "dataset data holds canonical nodeCount");
            Equal(1, result.Sources.Count);
            Equal("jgf-arch", result.Sources[0].Format);

            // Empty glob match rejects cleanly.
            var missing = ArchGraphConverter.Read(tempDir, ArchGraphConverter.FormatJgfArch, "missing/*.json", maximumKeys: null);
            True(missing.Problems.Count == 1 && missing.Data is null, "missing glob rejects entry");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void PreservesEvidenceTruncationAndUnambiguousEdgeIds()
    {
        // Unambiguous EdgeId encoding prevents ("A->B","C") and ("A","B->C") from colliding.
        var id1 = ArchGraphBuilder.EdgeId("A->B", "C");
        var id2 = ArchGraphBuilder.EdgeId("A", "B->C");
        True(id1 != id2, "distinct endpoint pairs must produce distinct EdgeIds");
        Equal("Core.A->Core.B", ArchGraphBuilder.EdgeId("Core.A", "Core.B"));

        var analyzer = new ArchAnalyzer("test", "test", null, "CSharp", "il-symbol");
        var manyEvidence = Enumerable.Range(1, 25)
            .Select(i => new ArchEdgeEvidence("src/A.cs", i, $"A.S{i}", "B.T", ["ReadAccess"], "reference"))
            .ToArray();
        RawArchEdge[] edges =
        [
            new("A->B", "C", "symbol", 1, false, []),
            new("A", "B->C", "symbol", 2, false, []),
            new("X", "Y", "symbol", 25, false, manyEvidence),
        ];

        var graph = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", null, [], edges);
        Equal(3, graph.Summary.EdgeCount);
        var xy = graph.Edges.Single(e => e.Source == "X" && e.Target == "Y");
        Equal(20, xy.Evidence.Count);
        Equal(true, xy.EvidenceTruncated);

        // Round-trip through JGF retains evidenceTruncated=true.
        var jgf1 = ArchGraphJson.SerializeJgf(graph);
        var reparsed = ArchGraphJson.ParseJgf(jgf1);
        Equal(true, reparsed.Edges.Single(e => e.Source == "X").EvidenceTruncated);
        Equal(Encoding.UTF8.GetString(jgf1), Encoding.UTF8.GetString(ArchGraphJson.SerializeJgf(reparsed)));
    }

    private static void HandlesDeepAcyclicGraphsWithoutStackOverflow()
    {
        const int depth = 2500;
        var analyzer = new ArchAnalyzer("test", "test", null, "Go", "compiler-package");
        var edges = Enumerable.Range(0, depth - 1)
            .Select(i => new RawArchEdge($"N{i:D4}", $"N{i + 1:D4}", "import", 1, false, []))
            .ToArray();

        var graph = ArchGraphBuilder.Build("deep", "deep", null, null, analyzer, "package", null, [], edges);
        Equal(depth, graph.Summary.NodeCount);
        Equal(depth - 1, graph.Summary.EdgeCount);
        Equal(0, graph.Summary.CycleCount);

        var nodes = graph.Nodes.ToDictionary(kv => kv.Key, kv => (kv.Value.Label, kv.Value.Layer), StringComparer.Ordinal);
        var layoutEdges = graph.Edges.Select(e => (e.Id, e.Source, e.Target)).ToList();
        var layout = ArchGraphLayout.Compute([], nodes, layoutEdges);
        Equal(depth, layout.Bands.Count);
        Equal(depth, layout.Nodes.Count);
    }

    private static void DetectsSliceAndSummaryAndStructuralEdgeChanges()
    {
        var analyzer = new ArchAnalyzer("test", "test", null, "CSharp", "il-symbol");
        string[] layers = ["features", "leaves"];

        // 1. Existing edge becomes cross-feature when one node changes slice.
        var baseSlice = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", layers,
            [
                new("Feat.A", "A", "namespace", "CSharp", Layer: "features", Slice: "S1"),
                new("Feat.B", "B", "namespace", "CSharp", Layer: "features", Slice: "S1"),
            ],
            [new("Feat.A", "Feat.B", "symbol", 1, false, [])]);
        var candSlice = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", layers,
            [
                new("Feat.A", "A", "namespace", "CSharp", Layer: "features", Slice: "S1"),
                new("Feat.B", "B", "namespace", "CSharp", Layer: "features", Slice: "S2"),
            ],
            [new("Feat.A", "Feat.B", "symbol", 1, false, [])]);

        var sliceDiff = ArchGraphComparator.Compare(baseSlice, candSlice);
        Equal("changed", sliceDiff.Status);
        Equal(1, sliceDiff.EdgeDiffs.Count);
        Equal("modified", sliceDiff.EdgeDiffs[0].Change);
        Equal("feature-cross", sliceDiff.EdgeDiffs[0].Classification);

        // 2. Summary-only change (declaring a layer makes unassignedNodeCount go 0 -> 1).
        var noLayers = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", null,
            [new("Loose", "Loose", "namespace", "CSharp")], []);
        var withLayers = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", ["domain"],
            [new("Loose", "Loose", "namespace", "CSharp")], []);
        var summaryOnlyDiff = ArchGraphComparator.Compare(noLayers, withLayers);
        Equal("changed", summaryOnlyDiff.Status);
        var summaryDelta = ArchGraphComparator.ToDeltaV1Bytes(
            summaryOnlyDiff,
            "sha256:" + new string('a', 64),
            "sha256:" + new string('b', 64),
            "sha256:" + new string('c', 64));
        DocumentIdentity.Verify("delta", summaryDelta);

        // 3. Structural relation change at identical weight appears in Delta JSON.
        var impBase = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", null,
            [], [new("A", "B", "import", 1, false, [])]);
        var projCand = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", null,
            [], [new("A", "B", "project-ref", 1, false, [])]);
        var relDiff = ArchGraphComparator.Compare(impBase, projCand);
        var relDeltaText = Encoding.UTF8.GetString(ArchGraphComparator.ToDeltaV1Bytes(
            relDiff,
            "sha256:" + new string('a', 64),
            "sha256:" + new string('b', 64),
            "sha256:" + new string('c', 64)));
        True(relDeltaText.Contains("\"relationBefore\":\"import\"", StringComparison.Ordinal), "delta includes relationBefore");
        True(relDeltaText.Contains("\"relationAfter\":\"project-ref\"", StringComparison.Ordinal), "delta includes relationAfter");
    }

    private static void FlagsNewlyUpwardModifiedEdgesAndProvidesSvgFallbacks()
    {
        var analyzer = new ArchAnalyzer("test", "test", null, "CSharp", "il-symbol");
        var baseGraph = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", ["app", "core"],
            [
                new("A", "A", "namespace", "CSharp", Layer: "app"),
                new("B", "B", "namespace", "CSharp", Layer: "core"),
            ],
            [new("A", "B", "symbol", 1, false, [])]);
        var candGraph = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", ["core", "app"],
            [
                new("A", "A", "namespace", "CSharp", Layer: "app"),
                new("B", "B", "namespace", "CSharp", Layer: "core"),
            ],
            [new("A", "B", "symbol", 1, false, [])]);

        var diff = ArchGraphComparator.Compare(baseGraph, candGraph);
        var html = ArchGraphReportRenderer.RenderDiffHtml(diff);
        True(html.Contains("verdict-danger", StringComparison.Ordinal), "newly upward modified edge triggers danger headline");
        True(ArchGraphReportRenderer.RenderDiffComment(diff).Contains("### Needs action", StringComparison.Ordinal), "newly upward modified edge escalates comment");
        True(ArchGraphReportRenderer.RenderDiffAgent(diff).Contains("attention: act", StringComparison.Ordinal), "newly upward modified edge escalates agent");

        // Standalone SVGs must include fallback colors on every var(--ds-...) reference.
        foreach (var svg in new[] { ArchGraphReportRenderer.RenderCurrentSvg(candGraph), ArchGraphReportRenderer.RenderDiffOverlaySvg(diff) })
        {
            var idx = 0;
            while ((idx = svg.IndexOf("var(--ds-", idx, StringComparison.Ordinal)) >= 0)
            {
                var close = svg.IndexOf(')', idx);
                True(close > idx && svg[idx..close].Contains(',', StringComparison.Ordinal), $"SVG CSS variable lacks fallback: {svg[idx..Math.Min(svg.Length, idx + 40)]}");
                idx = close + 1;
            }
        }
    }

    private static void HandlesDepCruiseEdgeCasesScipGrammarAndMixedLayerFolds()
    {
        // 1. depcruise: same-stem files, hidden dirs, ./ prefix, and ../ external traversal rejection.
        const string depJson = """
            {
              "modules": [
                {
                  "source": "./src/a.ts",
                  "dependencies": [
                    { "resolved": "./src/a.js", "module": "./a.js" },
                    { "resolved": "../outside/leak.ts", "module": "../../outside/leak" },
                    { "resolved": ".storybook/config.ts", "module": "../.storybook/config" }
                  ]
                },
                { "source": "src/a.js", "dependencies": [] },
                { "source": ".storybook/config.ts", "dependencies": [] },
                { "source": "../outside/leak.ts", "dependencies": [] }
              ]
            }
            """;
        var depGraph = ArchGraphConverter.ConvertDepCruise(Encoding.UTF8.GetBytes(depJson));
        Equal(3, depGraph.Summary.NodeCount);
        True(depGraph.Nodes.ContainsKey("src/a.ts"), "keeps .ts extension in ID");
        True(depGraph.Nodes.ContainsKey("src/a.js"), "keeps .js extension in ID");
        True(depGraph.Nodes.ContainsKey(".storybook/config.ts"), "preserves leading dot in hidden directory");
        True(!depGraph.Nodes.ContainsKey("outside/leak.ts"), "does not rewrite ../outside to local path");
        True(depGraph.Edges.Any(e => e.Source == "src/a.ts" && e.Target == "src/a.js"), "preserves edge between same-stem files");

        // 2. SCIP grammar: double-space package name and backtick-quoted slash.
        var toolInfo = WriteStringField(1, "scip-ts");
        var metadata = WriteBytesField(2, toolInfo);
        var sym1 = "scip-ts npm My  Package 1.0 `pkg/sub`/ns/Foo#";
        var sym2 = "scip-ts npm My  Package 1.0 other/`a/b`#";
        var doc1 = Concat(
            WriteStringField(1, "src/foo.ts"),
            WriteBytesField(2, Concat(WriteStringField(2, sym1), WriteVarintField(3, ScipProtobufReader.RoleDefinition))),
            WriteBytesField(2, Concat(WriteStringField(2, sym2), WriteVarintField(3, ScipProtobufReader.RoleReadAccess))),
            WriteBytesField(3, WriteStringField(1, sym1)),
            WriteStringField(4, "TypeScript"));
        var doc2 = Concat(
            WriteStringField(1, "src/bar.ts"),
            WriteBytesField(2, Concat(WriteStringField(2, sym2), WriteVarintField(3, ScipProtobufReader.RoleDefinition))),
            WriteBytesField(3, WriteStringField(1, sym2)),
            WriteStringField(4, "TypeScript"));
        var scipGraph = ArchGraphConverter.ConvertScip(Concat(WriteBytesField(1, metadata), WriteBytesField(2, doc1), WriteBytesField(2, doc2)));
        True(scipGraph.Nodes.ContainsKey("pkg/sub.ns"), "preserves slash inside backtick namespace and parses escaped package space");
        True(scipGraph.Nodes.ContainsKey("other"), "does not split slash inside backtick-quoted type descriptor");

        // 3. ProjectDepth: mixed layers fold to unassigned (null), uniform layers keep layer.
        var analyzer = new ArchAnalyzer("test", "test", null, "CSharp", "il-symbol");
        var fine = ArchGraphBuilder.Build("t", "t", null, null, analyzer, "namespace", ["app", "data"],
            [
                new("Core.Api", "Api", "namespace", "CSharp", Layer: "app"),
                new("Core.Store", "Store", "namespace", "CSharp", Layer: "data"),
                new("Shared.One", "One", "namespace", "CSharp", Layer: "data"),
                new("Shared.Two", "Two", "namespace", "CSharp", Layer: "data"),
            ],
            []);
        var coarse = ArchGraphConverter.ProjectDepth(fine, depth: 1);
        True(coarse.Nodes["Core"].Layer is null, "mixed-layer fold must become unassigned");
        Equal("data", coarse.Nodes["Shared"].Layer);
    }

    private static void RejectsIncompatibleCommitsAndAmbiguousTargetsAndSymlinkOverwrite()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "diffra-arch-cli-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var analyzer = new ArchAnalyzer("test", "test", null, "CSharp", "il-symbol");
            var g1 = ArchGraphBuilder.Build("api", "api", null, new string('a', 40), analyzer, "namespace", null,
                [new("A", "A", "namespace", "CSharp")], []);
            var g2 = ArchGraphBuilder.Build("worker", "worker", null, new string('b', 40), analyzer, "namespace", null,
                [new("W", "W", "namespace", "CSharp")], []);

            // 1. Merging JGF shards with different commits is rejected.
            File.WriteAllBytes(Path.Combine(tempDir, "s1.json"), ArchGraphJson.SerializeJgf(g1));
            File.WriteAllBytes(Path.Combine(tempDir, "s2.json"), ArchGraphJson.SerializeJgf(g2));
            var merged = ArchGraphConverter.Read(tempDir, ArchGraphConverter.FormatJgfArch, "s*.json", maximumKeys: null);
            True(merged.Data is null && merged.Problems.Any(p => p.Contains("different commits", StringComparison.OrdinalIgnoreCase)),
                "different-commit shards must be rejected");

            // 2. CLI arch diff rejects mismatched / ambiguous bundle targets unless --target resolves them.
            var g2SameCommit = ArchGraphBuilder.Build("worker", "worker", null, new string('a', 40), analyzer, "namespace", null,
                [new("W", "W", "namespace", "CSharp")], []);
            var bundleA = Path.Combine(tempDir, "bundle-a.json");
            var bundleB = Path.Combine(tempDir, "bundle-b.json");
            File.WriteAllBytes(bundleA, ArchGraphJson.SerializeJgfBundle([g1, g2SameCommit]));
            File.WriteAllBytes(bundleB, ArchGraphJson.SerializeJgfBundle([g1, g2SameCommit]));

            var cliDll = FindCliDll();
            var (ambigExit, _, ambigErr) = RunCli(cliDll, "arch", "diff", "--baseline", bundleA, "--candidate", bundleB, "--format", "markdown");
            Equal(2, ambigExit);
            True(ambigErr.Contains("--target", StringComparison.Ordinal), "ambiguous bundle diff asks for --target");

            var (targetedExit, targetedOut, _) = RunCli(cliDll, "arch", "diff", "--baseline", bundleA, "--candidate", bundleB, "--target", "worker", "--format", "markdown");
            Equal(0, targetedExit);
            True(targetedOut.Contains("worker", StringComparison.Ordinal), "explicit --target succeeds");

            var (mismatchExit, _, _) = RunCli(cliDll, "arch", "diff", "--baseline", Path.Combine(tempDir, "s1.json"), "--candidate", Path.Combine(tempDir, "s2.json"), "--format", "markdown");
            Equal(2, mismatchExit);

            // 3. Symlink directory alias cannot overwrite input file.
            var inputsDir = Path.Combine(tempDir, "inputs");
            var linksDir = Path.Combine(tempDir, "links");
            Directory.CreateDirectory(inputsDir);
            var inputGraph = Path.Combine(inputsDir, "graph.json");
            File.WriteAllBytes(inputGraph, ArchGraphJson.SerializeJgf(g1));
            var symlinkCreated = false;
            try
            {
                Directory.CreateSymbolicLink(linksDir, inputsDir);
                symlinkCreated = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Skip symlink assertion on environments without symlink privileges.
            }

            if (symlinkCreated)
            {
                var aliasedOut = Path.Combine(linksDir, "graph.json");
                var (aliasExit, _, aliasErr) = RunCli(cliDll, "arch", "convert", "--format", "jgf-arch", "--input", inputGraph, "-o", aliasedOut);
                Equal(2, aliasExit);
                True(aliasErr.Contains("overwrite", StringComparison.OrdinalIgnoreCase), "symlink-aliased output refuses to overwrite input");
            }

            // 4. diffra record rejects ambiguous multi-converter from: config for diffra/arch-graph@1.
            var repoDir = Path.Combine(tempDir, "repo");
            Directory.CreateDirectory(Path.Combine(repoDir, ".git"));
            File.WriteAllBytes(Path.Combine(repoDir, "arch.json"), ArchGraphJson.SerializeJgf(g1));
            var rootFile = Path.Combine(repoDir, "diffra.yaml");
            File.WriteAllText(rootFile, """
                schema: https://diffra.net/schemas/root-file-v1.schema.json
                datasets:
                  arch:
                    type: diffra/arch-graph@1
                    from:
                      scip: index.scip
                      jgf-arch: arch.json
                projects:
                  app:
                    datasets: { arch: null }
                """);
            var runDir = Path.Combine(repoDir, "run");
            var (recExit, recOut, _) = RunCliInDir(cliDll, repoDir,
                "record", "--name", "arch", "--from", "arch.json",
                "--project", "app", "--commit", new string('a', 40), "--job", "ci",
                "--root-file", rootFile, "--run-dir", runDir, "--json");
            Equal(0, recExit);
            True(recOut.Contains("\"status\":\"rejected\"", StringComparison.Ordinal), "ambiguous converter config records rejected entry");
            True(recOut.Contains("multiple architecture converters", StringComparison.OrdinalIgnoreCase), "rejection explains multiple converters");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string FindCliDll()
    {
        var baseDir = AppContext.BaseDirectory;
        var config = baseDir.Contains("Release", StringComparison.OrdinalIgnoreCase) ? "Release" : "Debug";
        var dir = new DirectoryInfo(baseDir);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Diffra.slnx")))
        {
            dir = dir.Parent;
        }

        var root = dir?.FullName ?? throw new InvalidOperationException("Could not locate Diffra.slnx.");
        return Path.Combine(root, "src", "Cli", "bin", config, "net10.0", "Diffra.Cli.dll");
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(string cliDll, params string[] args) =>
        RunCliInDir(cliDll, Directory.GetCurrentDirectory(), args);

    private static (int ExitCode, string StdOut, string StdErr) RunCliInDir(string cliDll, string workingDir, params string[] args)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(cliDll);
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start CLI process.");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static ArchGraphDocument BuildSampleGraph(bool withCycle, bool withUpward, bool withFeatureCross)
    {
        var analyzer = new ArchAnalyzer("dotnet-archunit", "TngTech.ArchUnitNET", "0.13.5", "CSharp", "il-symbol");
        string[] layers = ["composition", "features", "adapters", "leaves"];
        RawArchNode[] nodes =
        [
            new("Cli.Program", "Program", "namespace", "CSharp", "Rig.Cli", "composition", null, "src/Rig.Cli", 1, 2),
            new("Core.Estate", "Estate", "namespace", "CSharp", "Rig.Core", "features", "Estate", "src/Rig.Core/Estate", 12, 24),
            new("Core.Orca", "Orca", "namespace", "CSharp", "Rig.Core", "features", "Orca", "src/Rig.Core/Orca", 8, 16),
            new("Core.Processes", "Processes", "namespace", "CSharp", "Rig.Core", "adapters", null, "src/Rig.Core/Processes", 6, 10),
            new("Core.Leaves", "Text", "namespace", "CSharp", "Rig.Core", "leaves", null, "src/Rig.Core/Text", 4, 8),
        ];

        var edges = new List<RawArchEdge>
        {
            new("Cli.Program", "Core.Estate", "symbol", 3, false, [new("src/Rig.Cli/Program.cs", 18, "Cli.Program", "Core.Estate.Sync", ["ReadAccess"], "reference")]),
            new("Core.Estate", "Core.Processes", "symbol", 4, false, [new("src/Rig.Core/Estate/Sync.cs", 22, "Core.Estate.Sync", "Core.Processes.IProc", ["ReadAccess"], "reference")]),
            new("Core.Estate", "Core.Leaves", "symbol", 5, false, [new("src/Rig.Core/Estate/Sync.cs", 42, "Core.Estate.Sync", "Core.Leaves.Slug", ["ReadAccess"], "reference")]),
            new("Core.Processes", "Core.Leaves", "symbol", 2, false, [new("src/Rig.Core/Processes/Git.cs", 11, "Core.Processes.Git", "Core.Leaves.Slug", ["ReadAccess"], "reference")]),
        };

        if (withFeatureCross || withCycle)
        {
            edges.Add(new("Core.Estate", "Core.Orca", "symbol", 2, false, [new("src/Rig.Core/Estate/Sync.cs", 50, "Core.Estate.Sync", "Core.Orca.Worktree", ["ReadAccess"], "reference")]));
        }

        if (withCycle)
        {
            edges.Add(new("Core.Orca", "Core.Estate", "symbol", 1, false, [new("src/Rig.Core/Orca/Worktree.cs", 19, "Core.Orca.Worktree", "Core.Estate.Repo", ["ReadAccess"], "reference")]));
        }

        if (withUpward)
        {
            edges.Add(new("Core.Leaves", "Core.Estate", "symbol", 1, false, [new("src/Rig.Core/Text/Slug.cs", 30, "Core.Leaves.Slug", "Core.Estate.Sync", ["ReadAccess"], "reference")]));
        }

        return ArchGraphBuilder.Build("dotnet", "rtkelly13/rig (dotnet)", "rtkelly13/rig", new string('a', 40), analyzer, "namespace", layers, nodes, edges);
    }

    private static byte[] WriteVarintField(int field, int value)
    {
        using var ms = new MemoryStream();
        WriteVarint(ms, (ulong)((field << 3) | 0));
        WriteVarint(ms, (ulong)value);
        return ms.ToArray();
    }

    private static byte[] WriteStringField(int field, string text) => WriteBytesField(field, Encoding.UTF8.GetBytes(text));

    private static byte[] WriteBytesField(int field, byte[] payload)
    {
        using var ms = new MemoryStream();
        WriteVarint(ms, (ulong)((field << 3) | 2));
        WriteVarint(ms, (ulong)payload.Length);
        ms.Write(payload, 0, payload.Length);
        return ms.ToArray();
    }

    private static void WriteVarint(Stream stream, ulong value)
    {
        while (value >= 0x80)
        {
            stream.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }

        stream.WriteByte((byte)value);
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        var total = arrays.Sum(a => a.Length);
        var buffer = new byte[total];
        var offset = 0;
        foreach (var arr in arrays)
        {
            Buffer.BlockCopy(arr, 0, buffer, offset, arr.Length);
            offset += arr.Length;
        }

        return buffer;
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected <{expected}> but got <{actual}>.");
        }
    }

    private static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
