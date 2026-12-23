using System.Reflection;
using Xunit;

namespace Diffra.Protocol.Tests;

// One fact per hand-rolled suite. All facts share one class, so xUnit runs them
// sequentially, matching the order-dependent behaviour of tests/Protocol.Tests/Program.cs.
// Nothing here may start the Diffra CLI or a C# script: those processes use a protocol library without the mutants, so
// they cost time in every mutant's run and catch none. The CLI runs in this process instead.
public sealed class SuiteFacts
{
    static SuiteFacts() => CliRunner.InProcess = InProcessCli.Run;

    [Fact]
    public void EverySuiteIsMutationTested()
    {
        // The dogfood pipeline is only scripts and CLI processes.
        string[] left = [nameof(DogfoodPipelineTests)];
        var suites = typeof(SuiteFacts).Assembly.GetTypes()
            .Where(type => type.GetMethod("RunAll", BindingFlags.Public | BindingFlags.Static) is not null)
            .Select(type => type.Name)
            .Except(left)
            .Order(StringComparer.Ordinal);
        var facts = typeof(SuiteFacts).GetMethods()
            .Where(method => method.IsDefined(typeof(FactAttribute)) && method.Name != nameof(EverySuiteIsMutationTested))
            .Select(method => method.Name + "Tests")
            .Order(StringComparer.Ordinal);
        Assert.Equal(suites, facts);
    }

    [Fact] public void Identity() => IdentityTests.RunAll();
    [Fact] public void Comparison() => ComparisonTests.RunAll();
    [Fact] public void Reporting() => ReportingTests.RunAll();
    [Fact] public void Attention() => AttentionTests.RunAll();
    [Fact] public void Collect() => CollectTests.RunAll();
    [Fact] public void DiffEval() => DiffEvalTests.RunAll();
    [Fact] public void SampleFixture() => SampleFixtureTests.RunAll();
    [Fact] public void CasAndBundle() => CasAndBundleTests.RunAll();
    [Fact] public void Presentation() => PresentationTests.RunAll();
    [Fact] public void Coverage() => CoverageTests.RunAll();
    [Fact] public void TimeSeriesGraph() => TimeSeriesGraphTests.RunAll();
    [Fact] public void CloudEvents() => CloudEventsTests.RunAll();
    [Fact] public void Graph() => GraphTests.RunAll();
    [Fact] public void RootFile() => RootFileTests.RunAll();
    [Fact] public void RecordEntry() => RecordEntryTests.RunAll();
    [Fact] public void ExternalCommandAdapter() => ExternalCommandAdapterTests.RunShellCommands();
    [Fact] public void PackageReference() => PackageReferenceTests.RunAll();
    [Fact] public void BaselineTrust() => BaselineTrustTests.RunAll();
    [Fact] public void SizeConverter() => SizeConverterTests.RunAll();
    [Fact] public void RecordCommand() => RecordCommandTests.RunAll();
    [Fact] public void MergeCommand() => MergeCommandTests.RunAll();
}
