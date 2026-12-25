using Diffra.Converters.Formats;
using Diffra.Protocol;

namespace Diffra.Converters;

/// <summary>
/// Every built-in converter, by dataset type and name. A dataset names its converter in the root file;
/// nothing here guesses one from a file's name or content.
/// </summary>
public static class ConverterRegistry
{
    public static IReadOnlyList<FormatConverter> All { get; } =
    [
        new SizeFormat(),
        new ArchiveFormat(),
        new FilesFormat(),
        new CoberturaFormat(),
        new OpenCoverFormat(),
        new LcovFormat(),
        new JacocoFormat(),
        new CloverFormat(),
        new GoCoverFormat(),
        new CoveragePyFormat(),
        new IstanbulFormat(),
        new BenchmarkDotNetFormat(),
        new HyperfineFormat(),
        new GoogleBenchmarkFormat(),
        new PytestBenchmarkFormat(),
        new VitestBenchFormat(),
        new GoBenchFormat(),
        new JmhFormat(),
        new CriterionFormat(),
        new K6Format(),
        new LighthouseFormat(),
        new OpenMetricsFormat(),
        new CsvFormat(),
        new JsonTableFormat(),
        new LinesFormat(),
        new SarifFormat(),
        new CheckstyleFormat(),
        new EslintFormat(),
        new CodeClimateFormat(),
        new MypyFormat(),
        new PylintFormat(),
        new RuffFormat(),
        new ShellcheckFormat(),
        new CargoFormat(),
        new TypeScriptFormat(),
        new MSBuildFormat(),
        new GccFormat(),
        new TrivyFormat(),
        new OsvFormat(),
        new NpmAuditFormat(),
        new StrykerFormat(),
        new JUnitFormat(),
        new TrxFormat(),
        new NUnitFormat(),
        new XUnitFormat(),
        new CtrfFormat(),
        new TapFormat(),
        new GoTestFormat(),
        new JestFormat(),
        new PlaywrightFormat(),
        new ArchFormat(ArchGraphConverter.FormatJgfArch, "Architecture graphs in the JGF v2.1 profile"),
        new ArchFormat(ArchGraphConverter.FormatScip, "SCIP indexes"),
        new ArchFormat(ArchGraphConverter.FormatDepCruise, "dependency-cruiser JSON"),
        new ArchFormat(ArchGraphConverter.FormatGoList, "go list -json output"),
    ];

    /// <summary>The converter for datasets of a custom type.</summary>
    public static FormatConverter Payload { get; } = new PayloadConverter();

    /// <summary>The converters that fill a dataset type, in name order.</summary>
    public static IReadOnlyList<FormatConverter> For(string datasetType) =>
        [.. All.Where(converter => converter.DatasetType == (datasetType == DatasetCatalog.Benchmark ? DatasetCatalog.Table : datasetType)).OrderBy(converter => converter.Name, StringComparer.Ordinal)];

    public static FormatConverter? Find(string datasetType, string name) => For(datasetType).FirstOrDefault(converter => converter.Name == name);

    /// <summary>The columns of a table: those declared, completed from the converter's defaults, or the defaults.</summary>
    public static IReadOnlyList<ColumnDefinition> Columns(FormatConverter converter, IReadOnlyList<ColumnDefinition>? declared)
    {
        ArgumentNullException.ThrowIfNull(converter);
        return declared ?? converter.DefaultColumns;
    }

    private sealed class SarifFormat() : FormatConverter(SarifConverter.Name, DatasetCatalog.Findings, "SARIF 2.1.0: CodeQL, Roslyn, Ruff, Biome, Semgrep, Trivy and others")
    {
        public override ConverterResult Read(string root, string glob, ConverterContext context) => SarifConverter.Read(root, glob, context.MaximumKeys, context.MaximumTextLength);

        public override ConverterResult Convert(IReadOnlyList<InputFile> files, ConverterContext context) => SarifConverter.Convert(files, context);

        protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output) => throw new NotSupportedException();
    }

    private sealed class ArchFormat(string name, string reads) : FormatConverter(name, DatasetCatalog.ArchGraph, reads)
    {
        public override ConverterResult Read(string root, string glob, ConverterContext context) => ArchGraphConverter.Read(root, Name, glob, context.MaximumKeys);

        public override ConverterResult Convert(IReadOnlyList<InputFile> files, ConverterContext context) => ArchGraphConverter.Convert(Name, files, context);

        protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output) => throw new NotSupportedException();
    }
}
