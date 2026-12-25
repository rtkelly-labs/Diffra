using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Diffra.Converters.Formats;
using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>Every table, size and file format.</summary>
public static class TableFormatTests
{
    private const string ParquetFile =
        "UEFSMRUEFRQVGEwVBBUAEgAACiQBAAAAYQEAAABiFQYVChUKXBUEFQAVBBUQFQQVABIcAAAABAEBAwIVBBUgFSRMFQQVABIAABA8AAAAAAAA+D8AAAAAAAAAQBUGFQoVClwVBBUAFQQVEBUEFQASHAAAAAQCAQMC"
        + "FQQVChUOTBUCFQASAAAFEAEAAAB4FQYVEBUQXBUEFQIVBBUQFQYVBBIcAAAABAADBwABAgAVBBUIFQxMFQIVABIAAAQMAAAE0hUGFQoVClwVBBUCFQQVEBUEFQASHAAAAAMBAQIAFQQVChUOTBUCFQASAAAFEAEA"
        + "AABjFQYVChUKXBUCFQAVAhUQFQQVABIcAAAAAgEBAgAVBBUQFRRMFQIVABIAAAgcAAAAAAAACEAVBhUKFQpcFQIVABUCFRAVBBUAEhwAAAACAgECABUEFRQVGEwVBBUAEgAACiQBAAAAeQEAAAB6FQYVDhUOXBUE"
        + "FQAVAhUQFQQVBBIcAAAAAwIEAwEDAhUEFQgVDEwVAhUAEgAABAwAAABkFQYVChUKXBUCFQAVAhUQFQQVABIcAAAAAgEBAgAVBBmMNQAYBnNjaGVtYRUIABUMJQIYBG5hbWUlAEwcAAAANQIYBHRpbWUVAgAVCiUC"
        + "GARtZWFuADUCGAR0YWdzFQIVBkw8AAAANQQYBGxpc3QVAgAVDCUCGAdlbGVtZW50JQBMHAAAABUOFQgVAhgEY29zdCUKFQQVEixcFQQVEgAAABYGGSwZTCYAHBUMGTUABhAZGARuYW1lFQIWBBZqFm4mPCYIKSwV"
        + "BBUAFQIAFQAVEBUCADwWBBkGGSYABAAAACYAHBUKGTUABhAZKAR0aW1lBG1lYW4VAhYEFnYWeia2ASZ2KSwVBBUAFQIAFQAVEBUCADwpBhk2AAAEAAAAJgAcFQwZNQAGEBk4BHRhZ3MEbGlzdAdlbGVtZW50FQIW"
        + "BBZmFmommgIm8AEpLBUEFQAVAgAVABUQFQIAPBYCGSYEABlGAAIAAgAAACYAHBUOGTUABhAZGARjb3N0FQIWBBZeFmImggMm2gIpLBUEFQAVAgAVABUQFQIAPCkGGSYCAgAAABakAxYEJggWtAMAGUwmABwVDBk1"
        + "AAYQGRgEbmFtZRUCFgIWYBZkJuYDJrwDKSwVBBUAFQIAFQAVEBUCADwWAhkGGSYAAgAAACYAHBUKGTUABhAZKAR0aW1lBG1lYW4VAhYCFmYWaibQBCagBCksFQQVABUCABUAFRAVAgA8KQYZNgAAAgAAACYAHBUM"
        + "GTUABhAZOAR0YWdzBGxpc3QHZWxlbWVudBUCFgQWbhZyJr4FJooFKSwVBBUAFQIAFQAVEBUCADwWBBkmAgIZRgAAAAQAAAAmABwVDhk1AAYQGRgEY29zdBUCFgIWXhZiJqQGJvwFKSwVBBUAFQIAFQAVEBUCADwp"
        + "BhkmAAIAAAAWkgMWAia8AxaiAwAoIHBhcnF1ZXQtY3BwLWFycm93IHZlcnNpb24gMjcuMC4wGUwcAAAcAAAcAAAcAAAAzgIAAFBBUjE=";

    private static void Parquet()
    {
        // Written with pyarrow 27: a struct, a list, nulls and a decimal, in two row groups with Snappy.
        var file = Convert.FromBase64String(ParquetFile);
        byte[] Rows(byte[] bytes, IReadOnlyList<string> columns)
        {
            using var output = new MemoryStream();
            Diffra.Parquet.ParquetRows.WriteAsync(new MemoryStream(bytes), output, columns).GetAwaiter().GetResult();
            return output.ToArray();
        }

        var context = new ConverterContext
        {
            Parquet = Rows,
            Options = new Dictionary<string, string> { ["key"] = "name" },
            Columns =
            [
                new ColumnDefinition("mean", "time.mean", MeasureKind.Decimal, null, BetterDirection.None),
                new ColumnDefinition("cost", "cost", MeasureKind.Decimal, null, BetterDirection.None),
            ],
        };
        var read = new Reading(ConverterRegistry.Find(DatasetCatalog.Table, "parquet")!.Convert([new InputFile("a.parquet", file)], context));
        Check.Equal("1.5", read["mean/a"]);
        Check.Equal("12.34", read["cost/a"]);
        Check.Equal(null, read["cost/b"], "a null has no value");
        Check.Equal("3", read["mean/c"], "the second row group");
        var other = ConverterRegistry.Find(DatasetCatalog.Table, "parquet")!;
        Check.Contains("not a Parquet file", new Reading(other.Convert([new InputFile("a", [1])], context)).Problem);
        Check.Contains("need the program diffra-parquet", new Reading(other.Convert([new InputFile("a", file)], new ConverterContext { Options = context.Options, Columns = context.Columns })).Problem);
    }

    private static Reading Read(string converter, params string[] texts) => Reading.Of(DatasetCatalog.Table, converter, texts);

    private static Reading With(string converter, string options, IReadOnlyList<ColumnDefinition>? columns, params string[] texts) => Reading.Of(
        DatasetCatalog.Table,
        converter,
        new ConverterContext { Columns = columns, Options = options.Length == 0 ? new Dictionary<string, string>() : options.Split('&').ToDictionary(pair => pair.Split('=')[0], pair => pair.Split('=')[1]) },
        [.. texts.Select((text, index) => ($"{index}", text))]);

    private static ColumnDefinition Column(string name, string? source, MeasureKind kind) => new(name, source, kind, null, BetterDirection.Lower);

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Tables")
            .Test("parquet reads named columns, nested ones and nulls", Parquet)
            .Test("benchmarkdotnet keeps fractions of a nanosecond and tells jobs apart", BenchmarkDotNet)
            .Test("hyperfine", Hyperfine)
            .Test("google-benchmark takes the median of repetitions", GoogleBenchmark)
            .Test("pytest-benchmark", PytestBenchmark)
            .Test("vitest-bench", VitestBench)
            .Test("go-bench takes the median of repeated runs", GoBench)
            .Test("jmh brings every unit to one", Jmh)
            .Test("criterion takes its name from the folder", Criterion)
            .Test("k6", K6)
            .Test("lighthouse", Lighthouse)
            .Test("openmetrics names columns, orders labels and skips NaN", OpenMetrics)
            .Test("openmetrics rejects what is not a sample", OpenMetricsRejects)
            .Test("csv reads quotes, keys and declared columns", Csv)
            .Test("csv rejects what it cannot place", CsvRejects)
            .Test("json-table reads arrays, JSON Lines and nested rows", JsonTable)
            .Test("duplicates are rejected or combined as asked", Duplicates);
        suite.Group("Lines")
            .Test("each line is code, comment or blank", LineKinds)
            .Test("areas, exclusions and languages", LineAreas)
            .Test("a tree gives one source", LineTree);
        suite.Group("Files")
            .Test("size measures compressed and drops content hashes", CompressedSize)
            .Test("archive lists members of zip and tar.gz", Archives)
            .Test("archive rejects a member that escapes", ArchiveEscapes)
            .Test("files records hash, size and media type", FilesByHash);
    }

    private static void BenchmarkDotNet()
    {
        const string one = """{"Benchmarks":[{"DisplayInfo":"T.M: Job-A(Runtime=.NET 10.0) [N=1]","FullName":"N.T.M(N: 1)","Statistics":{"Mean":12.3456789012345,"Median":12},"Memory":{"Gen0Collections":2,"Gen1Collections":0,"TotalOperations":4096,"BytesAllocatedPerOperation":24}},{"FullName":"N.T.F","Statistics":null}]}""";
        var read = Read("benchmarkdotnet", one);
        Check.Equal("12.345678901", read["meanTime/N.T.M(N: 1)"]);
        Check.Equal("24", read["allocatedBytes/N.T.M(N: 1)"]);
        Check.Equal("0.48828125", read["gen0PerKOps/N.T.M(N: 1)"]);
        Check.Equal(null, read["gen2PerKOps/N.T.M(N: 1)"]);
        Check.Contains("1 benchmarks have no statistics", read.Result.Notes.Single());
        var two = Read("benchmarkdotnet", one, one.Replace(".NET 10.0", ".NET 9.0", StringComparison.Ordinal));
        Check.Equal("N.T.M(N: 1) [Runtime=.NET 10.0]|N.T.M(N: 1) [Runtime=.NET 9.0]", string.Join('|', two.Keys("meanTime")));
        Check.Equal("12", With("benchmarkdotnet", string.Empty, [Column("median", "Statistics.Median", MeasureKind.Duration)], one)["median/N.T.M(N: 1)"]);
    }

    private static void Hyperfine() => Check.Equal("1500000", Read("hyperfine", """{"results":[{"command":"ls","mean":0.0015,"user":0.001,"system":0.0005}]}""")["meanTime/ls"]);

    private static void GoogleBenchmark()
    {
        var read = Read("google-benchmark", """
            {"context":{},"benchmarks":[{"name":"BM_A/8","run_name":"BM_A/8","run_type":"iteration","real_time":2.5,"cpu_time":2,"time_unit":"us","items_per_second":1e6},
            {"name":"BM_B","run_name":"BM_B","run_type":"iteration","real_time":1,"cpu_time":1,"time_unit":"ns"},{"name":"BM_B_median","run_name":"BM_B","run_type":"aggregate","aggregate_name":"median","real_time":9,"cpu_time":9,"time_unit":"ns"}]}
            """);
        Check.Equal("2500", read["realTime/BM_A/8"]);
        Check.Equal("1000000", read["itemsPerSecond/BM_A/8"]);
        Check.Equal("9", read["realTime/BM_B"]);
    }

    private static void PytestBenchmark() => Check.Equal("2000", Read("pytest-benchmark", """{"benchmarks":[{"fullname":"t.py::a","stats":{"mean":3e-6,"median":2e-6}}]}""")["medianTime/t.py::a"]);

    private static void VitestBench() => Check.Equal("1500000", Read("vitest-bench", """{"files":[{"filepath":"/x","groups":[{"fullName":"a.bench.ts > sort","benchmarks":[{"name":"quick","mean":1.5,"hz":666.6,"p99":2}]}]}]}""")["meanTime/a.bench.ts > sort > quick"]);

    private static void GoBench()
    {
        var read = Read("go-bench", "goos: linux\npkg: m/a\nBenchmarkX-8   \t 1000\t  30 ns/op\t  16 B/op\t 1 allocs/op\nBenchmarkX-8 1000 10 ns/op 16 B/op 1 allocs/op\nBenchmarkX-8 1000 20.5 ns/op 16 B/op 1 allocs/op\nPASS\nok  m/a 1s\n");
        Check.Equal("20.5", read["time/m/a.BenchmarkX"]);
        Check.Equal("16", read["allocatedBytes/m/a.BenchmarkX"]);
    }

    private static void Jmh()
    {
        var read = Read("jmh", """[{"benchmark":"a.B.c","mode":"avgt","params":{"n":"10"},"primaryMetric":{"score":1.5,"scoreUnit":"us/op"},"secondaryMetrics":{"·gc.alloc.rate.norm":{"score":48.0}}},{"benchmark":"a.B.d","mode":"thrpt","primaryMetric":{"score":2,"scoreUnit":"ops/ms"}}]""");
        Check.Equal("1500", read["time/a.B.c(n=10)"]);
        Check.Equal("48", read["allocatedBytes/a.B.c(n=10)"]);
        Check.Equal("2000", read["throughput/a.B.d [thrpt]"]);
    }

    private static void Criterion()
    {
        const string text = """{"mean":{"point_estimate":10.5},"median":{"point_estimate":10}}""";
        var read = Reading.Of(DatasetCatalog.Table, "criterion", new ConverterContext(), ("target/criterion/sort/1000/new/estimates.json", text), ("target/criterion/sort/1000/base/estimates.json", text));
        Check.Equal("10.5", read["meanTime/sort/1000"]);
    }

    private static void K6()
    {
        var read = Read("k6", """{"metrics":{"http_req_duration":{"avg":1,"med":2.5,"p(95)":9},"iterations":{"count":10,"rate":2},"checks":{"value":0.5,"passes":1,"fails":1}}}""");
        Check.Equal("9000000", read["p95Time/http_req_duration"]);
        Check.Equal("10", read["count/iterations"]);
        Check.Equal("0.5", read["passRate/checks"]);
        var typed = Read("k6", """{"metrics":{"data":{"type":"trend","contains":"data","values":{"med":5}},"checks":{"type":"rate","contains":"default","values":{"rate":1,"passes":3,"fails":0}}}}""");
        Check.Equal(0, typed.Keys("medianTime").Count, "a trend of sizes is not a time");
        Check.Equal("1", typed["passRate/checks"]);
    }

    private static void Lighthouse()
    {
        string Page(string host, double paint) => $$$$"""{"requestedUrl":"https://{{{{host}}}}/a?b=1","categories":{"performance":{"score":0.9}},"audits":{"largest-contentful-paint":{"numericValue":{{{{paint}}}} }}}""";
        var read = Read("lighthouse", Page("one.example", 1000), Page("two.example", 3000), Page("one.example", 1200.5));
        Check.Equal("1200500000", read["largestContentfulPaint//a?b=1"]);
        Check.Equal("0.9", read["performance//a?b=1"]);
    }

    private static void OpenMetrics()
    {
        var read = Read("openmetrics", """
            # HELP http_requests Requests.
            # TYPE http_requests counter
            # UNIT heap_bytes bytes
            # TYPE heap_bytes gauge
            http_requests_total{method="get",code="200"} 12 1520879607.789
            http_requests_total{code="500",method="a,\"b"} 1.5e1
            http_requests_created{code="200"} 1
            heap_bytes 100
            heap_bytes{x="1"} NaN
            # TYPE lat histogram
            lat_bucket{le="1"} 3
            lat_sum 4.5
            # EOF
            """);
        Check.Equal("12", read["""httpRequests/code="200",method="get" """.TrimEnd()]);
        Check.Equal("15", read["""httpRequests/code="500",method="a,\"b" """.TrimEnd()]);
        Check.Equal("100", read["heapBytes/{}"]);
        Check.Contains("1 samples are NaN", read.Result.Notes.Single());
        Check.Equal(0, read.Keys("lat").Count + read.Keys("latSum").Count + read.Keys("httpRequestsCreated").Count);
        Check.Equal("4500000000", With("openmetrics", string.Empty, [Column("latency", "lat_sum", MeasureKind.Duration)], "# TYPE lat histogram\nlat_sum 4.5\n")["latency/{}"]);
    }

    private static void OpenMetricsRejects()
    {
        foreach (var (text, problem) in new[]
        {
            ("a{b=\"c} 1", "not a sample"), ("a one", "not a sample"), ("1a 1", "not a sample"), ("a 1\na 2", "a second time"),
            ("# EOF\na 1", "follows '# EOF'"), ("a_b 1\naB 2", "Two metric families"),
        })
        {
            Check.Contains(problem, Read("openmetrics", text).Problem);
        }
    }

    private static void Csv()
    {
        ColumnDefinition[] columns = [Column("time", "Time", MeasureKind.Duration), Column("n", "N", MeasureKind.Count)];
        var read = With("csv", "key=Name&durationUnit=ms", columns, "\uFEFFName,Time,N\r\n\"a, \"\"b\"\"\",1.5,3\r\nc,-,4");
        Check.Equal("1500000", read["time/a, \"b\""]);
        Check.Equal("4", read["n/c"]);
        Check.Contains("'time' has 1 cells", read.Result.Notes.Single());
        Check.Equal("1", With("csv", "key=a,b&delimiter=tab", [Column("n", null, MeasureKind.Count)], "a\tb\tn\nx\ty\t1\n")["n/a=x, b=y"]);
    }

    private static void CsvRejects()
    {
        ColumnDefinition[] columns = [Column("n", "n", MeasureKind.Count)];
        Check.Contains("option 'key'", With("csv", string.Empty, columns, "a\n1").Problem);
        Check.Contains("no columns of its own", With("csv", "key=a", null, "a\n1").Problem);
        Check.Contains("no key column 'z'", With("csv", "key=z", columns, "a\n1").Problem);
        Check.Contains("record 2 has 1 fields", With("csv", "key=a", columns, "a,n\n1").Problem);
        Check.Contains("inside a quoted field", With("csv", "key=a", columns, "a,n\n\"1").Problem);
        Check.Contains("a column twice", With("csv", "key=a", columns, "a,a\n1,1").Problem);
    }

    private static void JsonTable()
    {
        ColumnDefinition[] columns = [Column("ms", "stats.p50", MeasureKind.Decimal)];
        Check.Equal("5", With("json-table", "key=id", columns, """[{"id":"a","stats":{"p50":5}}]""")["ms/a"]);
        Check.Equal("6", With("json-table", "key=id", columns, "{\"id\":\"a\",\"stats\":{\"p50\":5}}\n{\"id\":\"b\",\"stats\":{\"p50\":6}}\n")["ms/b"]);
        Check.Equal("5", With("json-table", "key=id&rows=data.items", columns, """{"data":{"items":[{"id":"a","stats":{"p50":"5"}}]}}""")["ms/a"]);
        Check.Contains("has no 'nope'", With("json-table", "key=id&rows=nope", columns, "{}").Problem);
    }

    private static void Duplicates()
    {
        ColumnDefinition[] columns = [Column("n", "n", MeasureKind.Decimal)];
        const string text = "k,n\na,1\na,2\na,6\n";
        Check.Contains("The case 'a' occurs 3 times", With("csv", "key=k", columns, text).Problem);
        foreach (var (how, expected) in new[] { ("median", "2"), ("mean", "3"), ("min", "1"), ("max", "6"), ("sum", "9") })
        {
            Check.Equal(expected, With("csv", $"key=k&duplicates={how}", columns, text)["n/a"], how);
        }

        Check.Contains("not 'most'", With("csv", "key=k&duplicates=most", columns, text).Problem);
    }

    private static void LineKinds()
    {
        void Counts(string path, string text, long code, long comments, long blanks) =>
            Check.Equal(new LineCount(code, comments, blanks), LineCounter.Count(Encoding.UTF8.GetBytes(text), LineCounter.LanguageOf(path)!), text);

        Counts("a.cs", "int x; // why\n/* a\n\nb */\n\nvar s = @\"// no\n\";\nvar r = \"\"\"\n// no\n\"\"\";\n", 6, 3, 1);
        Counts("a.cs", "/* a */ int y;\nchar c = '\"'; // x\n// y\n", 2, 1, 0);
        Counts("a.py", "\"\"\"Doc.\n\nMore.\"\"\"\nx = \"\"\"\n# text\n\"\"\"\n# note\n", 3, 4, 0);
        Counts("a.ts", "const r = /[/*]/;\nconst t = `\n// text\n`;\nx = a / b; // y\n", 5, 0, 0);
        Counts("a.md", "# T\n\n<!-- c -->\n", 2, 0, 1);
        Counts("a.yml", "a: 1 # b\n# c\n", 1, 1, 0);
        Counts("a.html", "<!-- a\n\n--><p>\n", 1, 2, 0);
        Counts("a.cs", string.Empty, 0, 0, 0);
        Check.Equal(null, LineCounter.LanguageOf("a.unknown"));
        Check.Equal("Dockerfile", LineCounter.LanguageOf("x/Dockerfile")!.Name);
    }

    private static void LineAreas()
    {
        (string, string)[] files = [("src/A/B/x.cs", "a\n"), ("src/A/y.cs", "a\nb\n"), ("src/A/z.py", "a\n"), ("src/obj/q.cs", "a\n"), ("src/n.bin", "?")];
        Reading Of(params (string, string)[] options) => Reading.Of(DatasetCatalog.Table, "lines", new ConverterContext { Options = options.ToDictionary(pair => pair.Item1, pair => pair.Item2) }, files);
        var read = Of(("under", "src"), ("depth", "2"), ("exclude", "**/obj/**, **/*.txt"));
        Check.Equal("A/B:C#|A:C#|A:Python", string.Join('|', read.Keys("code")));
        Check.Equal("2", read["code/A:C#"]);
        Check.Contains("1 files are in no language", read.Result.Notes.Single());
        Check.Equal("A=4 obj=1", string.Join(' ', Of(("under", "src"), ("byLanguage", "false")).Keys("code").Where(key => key != ".").Select(key => $"{key}={Of(("under", "src"), ("byLanguage", "false"))["code/" + key]}")));
    }

    private static void LineTree()
    {
        using var folder = new TemporaryFolder("lines");
        folder.Write("src/a/x.cs", "a\n");
        folder.Write("src/b/y.cs", "// a\n");
        var read = new Reading(ConverterRegistry.Find(DatasetCatalog.Table, "lines")!.Read(folder.Root, "src/**", new ConverterContext { Options = new Dictionary<string, string> { ["under"] = "src" } }));
        Check.Equal("1", read["comments/b:C#"]);
        var source = read.Result.Sources.Single();
        Check.Equal("src", source.Path);
        Check.Equal("1", source.FormatVersion);
        folder.Write("src/b/y.cs", "// b\n");
        Check.True(ConverterRegistry.Find(DatasetCatalog.Table, "lines")!.Read(folder.Root, "src/**", new ConverterContext()).Sources[0].Sha256 != source.Sha256, "the digest covers what the files hold");

        // What is excluded is not even looked at, so a link in it is no reason to reject the rest.
        folder.Write("src/node_modules/z.js", "z\n");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(Path.Combine(folder.Root, "src/node_modules/link.js"), "z.js");
        }

        var rest = new Reading(ConverterRegistry.Find(DatasetCatalog.Table, "lines")!.Read(folder.Root, "**/*", new ConverterContext { Options = new Dictionary<string, string> { ["exclude"] = "**/node_modules/**, **/y.cs", ["depth"] = "2" } }));
        Check.Equal("src/a:C#", string.Join('|', rest.Keys("code")));
        Check.Contains("braces stand for themselves", new Reading(ConverterRegistry.Find(DatasetCatalog.Table, "lines")!.Read(folder.Root, "{src}/*", new ConverterContext())).Problem);
    }

    private static Reading Files(string type, string converter, string options, params (string, byte[])[] files) => new(ConverterRegistry.Find(type, converter)!.Convert(
        [.. files.Select(file => new InputFile(file.Item1, file.Item2))],
        new ConverterContext { Options = options.Length == 0 ? new Dictionary<string, string>() : options.Split('&').ToDictionary(pair => pair.Split('=')[0], pair => pair[(pair.IndexOf('=', StringComparison.Ordinal) + 1)..]) }));

    private static void CompressedSize()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('a', 10_000));
        var read = Files(DatasetCatalog.Size, "files", "compress=brotli&ignore=-[A-Za-z0-9]{8}(?=\\.)", ("dist/index-AbCd1234.js", bytes), ("dist/index-ZzCd1234.js", bytes));
        Check.Equal("dist/index.js|dist/index.js#2", string.Join('|', read.Keys("files")));
        Check.True(long.Parse(read["total"]!, System.Globalization.CultureInfo.InvariantCulture) < 200, "it is measured compressed");
        Check.Contains("not 'zip'", Files(DatasetCatalog.Size, "files", "compress=zip", ("a", bytes)).Problem);
        Check.Contains("not a pattern", Files(DatasetCatalog.Size, "files", "ignore=(", ("a", bytes)).Problem);
    }

    private static byte[] Zip(params string[] names)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in names)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write("12345"u8);
            }
        }

        return stream.ToArray();
    }

    private static void Archives()
    {
        var zip = Files(DatasetCatalog.Size, "archive", string.Empty, ("a.nupkg", Zip("lib/a.dll", "a.nuspec")));
        Check.Equal("5", zip["files/lib/a.dll"]);
        Check.Equal("10", zip["total"]);

        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gzip))
        {
            using var data = new MemoryStream([1, 2, 3]);
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "./package/index.js") { DataStream = data });
        }

        var both = Files(DatasetCatalog.Size, "archive", string.Empty, ("a.zip", Zip("x")), ("b.tgz", stream.ToArray()));
        Check.Equal("a.zip!/x|b.tgz!/package/index.js", string.Join('|', both.Keys("files")));
        Check.Equal("3", both["files/b.tgz!/package/index.js"]);
        Check.Contains("not a ZIP", Files(DatasetCatalog.Size, "archive", string.Empty, ("a", [1, 2])).Problem);
    }

    private static void ArchiveEscapes()
    {
        foreach (var name in new[] { "../a", "a/../../b", "/etc/passwd" })
        {
            Check.Contains("leaves the archive", Files(DatasetCatalog.Size, "archive", string.Empty, ("a.zip", Zip(name))).Problem);
        }
    }

    private static void FilesByHash()
    {
        var read = Files(DatasetCatalog.Files, "files", string.Empty, ("a.png", "x"u8.ToArray()), ("b", []));
        Check.Equal("image/png", read["files/a.png#mediaType"]);
        Check.Equal("2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881", read["files/a.png#sha256"]);
        Check.Equal("0", read["files/b#bytes"]);
    }
}
