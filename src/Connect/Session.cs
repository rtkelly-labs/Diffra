using System.Globalization;
using Diffra.Cli;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;
using Diffra.Reports;
using Diffra.RootFile;

namespace Diffra.Connect;

/// <summary>What the commands share: the job's context, the clone, and a client for requests.</summary>
public sealed class Session(Variables variables, HttpClient client, TextWriter output, TextWriter error, string directory)
{
    public Variables Variables { get; } = variables;

    public HttpClient Client { get; } = client;

    public TextWriter Output { get; } = output;

    public TextWriter Error { get; } = error;

    public string Directory { get; } = directory;

    public Git Git { get; } = new(directory);

    /// <summary>The time used in signatures and points. Tests set it.</summary>
    public DateTimeOffset Now { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>A path a person or a workflow gave, from the session's folder.</summary>
    public string Path(string path) => System.IO.Path.GetFullPath(path, Directory);

    /// <summary>The CI host and what it says, with what the workflow states itself put in place of it.</summary>
    internal (CiHost? Host, CiContext Context) Context(Options options)
    {
        var name = options.Get("host");
        var host = HostList.FindCi(name, Variables);
        if (host is null && name is not null)
        {
            throw new UsageException($"There is no CI host '{name}'. They are {string.Join(", ", HostList.Ci.Select(known => known.Name))}.");
        }

        var context = host?.Read(Variables) ?? new CiContext("local");
        var remote = Remote.Parse(Git.TryText("config", "--get", "remote.origin.url"));
        return (host, context with
        {
            Commit = Variables["DIFFRA_COMMIT"] ?? context.Commit ?? Git.TryText("rev-parse", "HEAD"),
            Repository = Variables["DIFFRA_REPOSITORY"] ?? context.Repository ?? remote?.Repository,
            PullRequest = Variables.Whole("DIFFRA_PULL_REQUEST") ?? context.PullRequest,
            DefaultBranch = Variables["DIFFRA_DEFAULT_BRANCH"] ?? context.DefaultBranch ?? Git.TryText("symbolic-ref", "--short", "refs/remotes/origin/HEAD")?["origin/".Length..],
        });
    }

    internal CodeHost CodeHost(Options options, CiHost? host) =>
        HostList.FindCode(options.Get("code-host"), host?.Name, Git.TryText("config", "--get", "remote.origin.url"))
        ?? throw new UsageException($"The code host is not known: give --code-host, one of {string.Join(", ", HostList.Code.Select(known => known.Name))}.");

    /// <summary>
    /// The clone, with the job's own credential for its remote, so that a checkout need not leave one behind. The
    /// empty header first clears any the clone has, because a host refuses a request with two.
    /// </summary>
    public Git RemoteGit(string? codeHost, CiHost? host, string remote)
    {
        var address = Git.TryText("config", "--get", $"remote.{remote}.url");
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https" || HostList.FindCode(codeHost, host?.Name, address)?.GitAuthorization(Variables) is not { } credential)
        {
            return Git;
        }

        var key = $"http.{uri.GetLeftPart(UriPartial.Authority)}/.extraheader";
        return new Git(Directory)
        {
            Environment = new Dictionary<string, string>
            {
                ["GIT_CONFIG_COUNT"] = "2",
                ["GIT_CONFIG_KEY_0"] = key,
                ["GIT_CONFIG_VALUE_0"] = string.Empty,
                ["GIT_CONFIG_KEY_1"] = key,
                ["GIT_CONFIG_VALUE_1"] = "Authorization: " + credential,
            },
        };
    }

    /// <summary>
    /// What to compare a change with. CI often checks out the change merged into its target, and then the merge's
    /// first parent is exactly what was merged into, however far the branch has moved since.
    /// </summary>
    public string? Target(CiContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.PullRequest is null && context.TargetBranch is null)
        {
            return null;
        }

        if (context.Commit is { } commit && Git.TryText("rev-parse", commit + "^2") is not null && (context.Head is null || Git.TryText("rev-parse", commit + "^2") == context.Head))
        {
            return Git.TryText("rev-parse", commit + "^1");
        }

        return context.TargetBranch is { } branch && Git.TryText("rev-parse", "--verify", "--quiet", "refs/remotes/origin/" + branch) is { Length: > 0 } tip ? tip : null;
    }

    internal RootFileDocument? RootFile(Options options)
    {
        var path = Path(options.Get("root-file") ?? Variables["DIFFRA_ROOT_FILE"] ?? RootFileLoader.DefaultFileName);
        return File.Exists(path) ? RootFileLoader.LoadFile(path).Document : null;
    }

    internal string HistoryBranch(Options options) => options.Get("history-branch") ?? Variables["DIFFRA_HISTORY_BRANCH"] ?? RootFile(options)?.Settings.HistoryBranch ?? RootSettings.DefaultHistoryBranch;

    /// <summary>The result in a folder that <c>diffra compare</c> wrote, or in a file.</summary>
    public DiffraResult Result(string path)
    {
        var full = Path(path);
        return ResultJson.Read(File.ReadAllBytes(System.IO.Directory.Exists(full) ? System.IO.Path.Combine(full, "result.json") : full));
    }

    internal ReportOptions Reports(Options options)
    {
        var settings = RootFile(options)?.Settings;
        return new ReportOptions
        {
            Limits = new OutputLimits(
                Math.Max(OutputLimits.MinimumLines, settings?.OutputLines ?? OutputLimits.Default.Lines),
                settings?.OutputFindings ?? OutputLimits.Default.Findings,
                settings?.OutputColumns ?? OutputLimits.Default.Columns,
                Math.Max(OutputLimits.MinimumAgentTokens, settings?.OutputAgentTokens ?? OutputLimits.Default.AgentTokens)),
            Link = options.Get("link") ?? Variables["DIFFRA_REPORT_URL"],
            Download = options.Get("download") ?? Variables["DIFFRA_DOWNLOAD"],
            Waiting = options.All("waiting"),
        };
    }

    internal static string Count(int count, string what) => string.Create(CultureInfo.InvariantCulture, $"{count} {what}{(count == 1 ? string.Empty : "s")}");
}
