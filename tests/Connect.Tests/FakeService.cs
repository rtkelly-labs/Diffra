using System.Net;
using System.Text;
using System.Text.Json;
using Diffra.Engine;
using Diffra.Engine.Tests;
using Diffra.History;
using Diffra.Testing;

namespace Diffra.Connect.Tests;

/// <summary>A request the program made.</summary>
public sealed record Asked(string Method, Uri Address, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;

    public override string ToString() => $"{Method} {Address.PathAndQuery}";
}

/// <summary>Answers requests from a table in place of a service, and keeps what it was asked.</summary>
public sealed class FakeService : HttpMessageHandler
{
    private readonly List<(string Request, Queue<(int Status, string Body)> Answers)> table = [];

    public List<Asked> Requests { get; } = [];

    /// <summary>What to answer a request that is not in the table, or null for not found.</summary>
    public Func<Asked, string>? Otherwise { get; set; }

    /// <summary>Answers a request such as <c>GET /repos/o/r</c>. Several answers are given in turn, and the last repeats.</summary>
    public FakeService On(string request, params (int Status, string Body)[] answers)
    {
        table.Add((request, new Queue<(int, string)>(answers)));
        return this;
    }

    public FakeService On(string request, string body) => On(request, (200, body));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        var headers = request.Headers.Concat(request.Content?.Headers.AsEnumerable() ?? []).ToDictionary(header => header.Key, header => string.Join(',', header.Value), StringComparer.OrdinalIgnoreCase);
        var asked = new Asked(request.Method.Method, request.RequestUri!, headers, body);
        Requests.Add(asked);
        var found = table.Find(entry => entry.Request == $"{asked.Method} {asked.Address.AbsolutePath}" || entry.Request == $"{asked.Method} {asked.Address.Host}{asked.Address.AbsolutePath}");
        if (found.Answers is null)
        {
            if (Otherwise is not null)
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Otherwise(asked), Encoding.UTF8, "application/json") };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent($"{{\"message\":\"no answer for {asked}\"}}") };
        }

        var (status, answer) = found.Answers.Count > 1 ? found.Answers.Dequeue() : found.Answers.Peek();
        return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
    }
}

/// <summary>A clone, a fake service and a set of variables to run commands with.</summary>
public sealed class Bench : IDisposable
{
    private readonly TemporaryFolder folder = new("diffra-connect");
    private readonly HttpClient client;

    public Bench()
    {
        client = new HttpClient(Service, disposeHandler: false);
        Git = new Git(Root);
        Git.Text("init", "--quiet", "--initial-branch=main");
        Git.Text("config", "user.email", "test@diffra.invalid");
        Git.Text("config", "user.name", "Test");
        Git.Text("config", "commit.gpgsign", "false");
    }

    public FakeService Service { get; } = new();

    public Dictionary<string, string> Variables { get; } = [];

    public Git Git { get; }

    public string Root => folder.Root;

    public HttpClient Client => client;

    public string Write(string path, string text) => folder.Write(path, text);

    public string Read(string path) => File.ReadAllText(Path.Combine(Root, path));

    public string Commit(string message)
    {
        Git.Text("commit", "--quiet", "--allow-empty", "--message", message);
        return Git.Text("rev-parse", "HEAD");
    }

    /// <summary>Runs a command and returns its exit code, output and errors.</summary>
    public (int Code, string Output, string Error) Run(params string[] arguments)
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        var code = Commands.Run(new Session(new Variables(Variables), client, output, error, Root), arguments).GetAwaiter().GetResult();
        return (code, output.ToString(), error.ToString());
    }

    /// <summary>Writes a result with one finding of the status, or none.</summary>
    public string Result(string? status = "fail")
    {
        var world = new World("  size:\n    type: count\n    from: { value: true }\n    rules: { r: { check: { fail: { above: 5 } }, versus: { warn: { increase: { above: 1 } } } } }", "size: r");
        var value = status switch { "fail" => "9", "warn" => "4", _ => "1" };
        var result = world.Run(World.Record(2, ("size", value)), World.Record(1, ("size", "1"))) with { Run = new RunInfo("github", "7", 1, "https://github.com/o/r/actions/runs/7") };
        return Write("result/result.json", ResultJson.Write(result));
    }

    public void Dispose()
    {
        client.Dispose();
        Service.Dispose();
        folder.Dispose();
    }
}
