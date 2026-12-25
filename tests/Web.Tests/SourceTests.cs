using System.IO.Compression;
using System.Net;
using System.Text;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;
using Diffra.Testing;
using Diffra.Web.Sources;

namespace Diffra.Web.Tests;

/// <summary>Where the pages get their data: the example, a branch on GitHub, a server, and opened files.</summary>
public static class SourceTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("sources")
            .Test("the example project has something of everything", Example)
            .Test("a history branch on GitHub is compared here", Branch)
            .Test("a server's answers are read", Server)
            .Test("an address names a project, a commit or a page", Addresses)
            .Test("opened files are told apart, and a changed rule changes the answer", Files);
    }

    internal static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Example()
    {
        var source = new DemoSource();
        var result = Wait(source.Result("latest"));
        Check.Equal(AttentionLevel.Act, result.Attention);
        Check.Equal(DemoSource.Commit(24), result.Commit);
        Check.Equal(DemoSource.Commit(23), result.Point.Commit);
        Check.Equal("architecture ci coverage packages profile size startup tests", string.Join(' ', result.Datasets.Select(dataset => dataset.Name).Order(StringComparer.Ordinal)));
        Check.True(result.Datasets.All(dataset => dataset.State == "compared"), "each is compared");
        foreach (var dataset in new[] { "tests", "coverage", "size", "architecture" })
        {
            Check.True(result.Findings.Any(finding => finding.Dataset == dataset), $"there is a finding about {dataset}");
        }

        Check.Equal(AttentionLevel.Quiet, Wait(source.Result(DemoSource.Commit(6))).Attention);
        Check.Equal(AttentionLevel.Act, Wait(source.Commits()).Rows[0].Attention);
        var series = Wait(source.Series());
        Check.Equal(24, series.Single(line => line.Name == "size total").Points.Count);
        Check.Equal(DemoSource.Commit(1), series[0].Points[0].Commit);
    }

    private static void Branch()
    {
        var records = DemoSource.All.Take(3).ToList();
        var files = records.ToDictionary(record => $"/o/r/diffra-history/{RecordStore.PathOf(record.Commit, record.Workflow)}", record => record.ToJson());
        files["/o/r/diffra-history/index.json"] = records.Aggregate(HistoryIndex.Empty, (index, record) => index.With(record)).ToJson();
        files[$"/o/r/{records[0].Commit}/diffra.yml"] = Encoding.UTF8.GetBytes(DemoSource.RootFile);
        using var host = new Host(address => address.Host == "raw.githubusercontent.com" ? files.GetValueOrDefault(address.AbsolutePath) : null);
        using var client = new HttpClient(host);
        var source = new BranchSource(client, "o/r", "diffra-history");

        var result = Wait(source.Result("latest"));
        Check.Equal(records[1].Commit, result.Point.Commit);
        Check.Equal(3, Wait(source.Commits()).Rows.Count);
        Check.Equal($"https://github.com/o/r/commit/{result.Commit}", source.CommitPage(result.Commit));
        var asked = host.Asked.Count;
        Check.True(ReferenceEquals(result, Wait(source.Result(result.Commit))), "it is compared once");
        Check.Equal(asked, host.Asked.Count);

        Check.Contains("has no diffra.yml", Check.Throws<SourceException>(() => Wait(source.Result(records[1].Commit))).Message);
        Check.Contains("no record of this commit", Check.Throws<SourceException>(() => Wait(source.Result(new string('a', 40)))).Message);
        Check.Contains("needs a public repository", Check.Throws<SourceException>(() => Wait(new BranchSource(client, "o/other", "diffra-history").Result("latest"))).Message);
    }

    private static void Server()
    {
        var example = File.ReadAllBytes(Path.Combine(TemporaryFolder.Repository(), "examples/result/result.json"));
        var commit = ResultJson.Read(example).Commit;
        using var host = new Host(address => address.PathAndQuery switch
        {
            "/api/v1/projects" => """{"projects":[{"provider":"github","name":"o/r","public":true,"updated":"2026-01-01T00:00:00Z"}]}"""u8.ToArray(),
            "/api/v1/me" => """{"login":null,"canSignIn":true}"""u8.ToArray(),
            "/api/v1/projects/github/o/r/-/commits" => Encoding.UTF8.GetBytes($$"""{"commits":[{"commit":"{{commit}}","subject":null,"attention":"act","findings":2,"time":"2026-01-01T00:00:00.000Z"}],"next":"n"}"""),
            "/api/v1/projects/github/o/r/-/results/latest" => example,
            "/api/v1/projects/github/o/r/-/series" => """{"series":[{"part":"main","dataset":"size","dimensions":"","field":"total"}]}"""u8.ToArray(),
            "/api/v1/projects/github/o/r/-/series?limit=100&dataset=size" => Encoding.UTF8.GetBytes($$"""{"series":[{"part":"main","dataset":"size","dimensions":"","field":"total","points":[{"commit":"{{commit}}","time":"2026-01-01T00:00:00.000Z","value":"2048"}]}]}"""),
            "/static/api/v1/me" => "<!doctype html>"u8.ToArray(),
            _ => null,
        });
        using var client = new HttpClient(host) { BaseAddress = new Uri("https://d.example.com/") };
        Check.Equal("o/r", Wait(ServerSource.Projects(client))![0].Name);
        Check.True(Wait(ServerSource.User(client)) is { Login: null, CanSignIn: true }, "nobody is signed in yet");
        var source = new ServerSource(client, "github", "o/r");
        var list = Wait(source.Commits());
        Check.Equal(AttentionLevel.Act, list.Rows[0].Attention);
        Check.Equal("n", list.Next);
        Check.Equal(commit, Wait(source.Result("latest")).Commit);
        Check.Equal(MeasureKind.Bytes, Wait(source.Series())[0].Field.Kind);
        Check.Contains("you may not see it", Check.Throws<SourceException>(() => Wait(new ServerSource(client, "github", "o/hidden").Commits())).Message);

        // A static site gives its start page for an address it does not know.
        using var plain = new HttpClient(host, false) { BaseAddress = new Uri("https://d.example.com/static/") };
        Check.True(Wait(ServerSource.User(plain)) is null, "there is no server there");
        host.Status = HttpStatusCode.InternalServerError;
        Check.Contains("500", Check.Throws<SourceException>(() => Wait(source.Commits())).Message);
    }

    private static void Addresses()
    {
        using var client = new HttpClient();
        var library = new Library(client);
        var commit = new string('a', 40);
        Check.Equal(("overview", (string?)null, "p/gitlab/group/sub/app"), Of(library.Find("p", "gitlab", "group/sub/app")));
        Check.Equal(("commit", commit, "p/github/o/r"), Of(library.Find("p", "github", "o/r/" + commit)));
        Check.Equal(("trends", (string?)null, "h/github/o/r"), Of(library.Find("h", "github", "o/r/-/trends")));
        Check.Equal(("overview", (string?)null, "demo"), Of(library.Find("demo", string.Empty, null)));
        foreach (var (kind, path) in new[] { ("p", "o"), ("h", "o/r/more"), ("h", "o/r?x"), ("p", "o/r/-/nothing"), ("p", "o/r/-/trends/x"), ("demo", "x") })
        {
            Check.True(library.Find(kind, "github", path) is null, $"{kind} {path} is no page");
        }

        Check.Equal("h/github/o/r/-/trends?branch=ci%2Fdiffra", library.Find("h", "github", "o/r", "ci/diffra")!.Source.Address("-/trends"));
        Check.Equal("h/github/o/r", library.Find("h", "github", "o/r")!.Source.Address());
        Check.True(ReferenceEquals(library.Find("h", "github", "o/r")!.Source, library.Find("h", "github", "o/r/-/trends")!.Source), "a project is opened once");

        static (string, string?, string) Of(Place? place) => (place!.View, place.Commit, place.Source.Route);
    }

    private static void Files()
    {
        var bench = new Workbench();
        bench.Add("result.json", File.ReadAllBytes(Path.Combine(TemporaryFolder.Repository(), "examples/result/result.json")));
        Check.Equal(AttentionLevel.Review, bench.Compare()!.Attention);

        bench = new Workbench();
        bench.Add("records.ndjson", Encoding.UTF8.GetBytes(string.Join('\n', DemoSource.All.Take(2).Select(record => Encoding.UTF8.GetString(record.ToJson())))));
        Check.True(bench.Compare() is null, "records alone say nothing without rules");
        bench.Add("diffra.yml", Encoding.UTF8.GetBytes(DemoSource.RootFile));
        Check.True(Size(bench) == "fail", "the bundle grew too much");
        bench.RootFile = DemoSource.RootFile.Replace("20KiB", "20MiB", StringComparison.Ordinal);
        Check.True(Size(bench) == "warn", "and does not under a softer rule");
        bench.RootFile = "datasets: [";
        Check.Throws<SourceException>(() => bench.Compare());

        var packed = new MemoryStream();
        using (var archive = new ZipArchive(packed, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, bytes) in new[] { ("a/record.json", DemoSource.All[0].ToJson()), ("report.html", "<p>"u8.ToArray()), ("event.json", "{}"u8.ToArray()) })
            {
                using var stream = archive.CreateEntry(name).Open();
                stream.Write(bytes);
            }
        }

        bench = new Workbench();
        bench.Add("diffra-result.zip", packed.ToArray());
        Check.Equal(1, bench.Commits.Count);
        Check.Equal(0, bench.Problems.Count);
        bench.Add("other.json", "{}"u8.ToArray());
        bench.Add("broken.json", "{"u8.ToArray());
        Check.Equal(2, bench.Problems.Count);

        static string Size(Workbench bench) => bench.Compare()!.Findings.Single(finding => finding is { Dataset: "size", Field: "total" }).Status;
    }

    private sealed class Host(Func<Uri, byte[]?> answer) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked.Add(request.RequestUri!);
            return Task.FromResult(answer(request.RequestUri!) is { } bytes ? new HttpResponseMessage(Status) { Content = new ByteArrayContent(bytes) } : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
