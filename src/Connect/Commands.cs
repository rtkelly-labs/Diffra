using System.Globalization;
using System.Text;
using System.Text.Json;
using Diffra.Cli;
using Diffra.Connect.Sinks;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;
using Diffra.Reports;
using Diffra.RootFile;

namespace Diffra.Connect;

/// <summary>A command: how it is used, what it does, and its work.</summary>
internal sealed record Command(string Name, string Usage, string Does, Func<Session, string[], Task<int>> Run);

/// <summary>The commands of <c>diffra-connect</c> (docs/connect.md).</summary>
public static class Commands
{
    internal static IReadOnlyList<Command> All { get; } =
    [
        new("env", "env [--host <name>] [--format dotenv|shell|powershell|github]", "Says what the CI host knows, as the variables diffra reads", Env),
        new("fetch", "fetch [--host <name>] [--history-branch <name>] [--root-file <file>] [--remote <name>]", "Brings the history, the target and enough commits into a shallow clone", Fetch),
        new("run-file", "run-file -o <file> [--host <name>]", "Writes the run's jobs and their times, for the ci-run converter", RunFile),
        new("publish", "publish <record.json>... [--host <name>] [--any-branch] [--history-branch <name>] [--root-file <file>] [--remote <name>]", "Adds records to the history branch and pushes it", Publish),
        new("comment", "comment <result> [--host <name>] [--code-host <name>] [--link <url>] [--download <command>] [--waiting <workflow>]... [--root-file <file>]", "Writes the pull request comment, or brings an earlier one up to date", Comment),
        new("check", "check <result> [--host <name>] [--code-host <name>] [--link <url>] [--fail-on never|fail|warn]", "Adds one line to the commit's checks", Check),
        new("send", "send <result> --to <sink>... [--when always|review|act] [--any-branch] [--strict] [--host <name>] [--link <url>] [--run-file <file>]", "Sends the result to chat, alerts, issue trackers, monitoring, storage or a webhook", Send),
        new("sinks", "sinks", "Lists what send can send to, and the variables each needs", ListSinks),
        new("hosts", "hosts", "Lists the CI hosts and code hosts", Hosts),
    ];

    /// <summary>The names of the commands, which documents and examples are checked against.</summary>
    public static IReadOnlyList<string> Names => [.. All.Select(command => command.Name)];

    /// <summary>Runs one command and turns what goes wrong into a message and an exit code.</summary>
    public static async Task<int> Run(Session session, string[] args)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(args);
        if (args is [] or ["--help" or "-h" or "help", ..])
        {
            await session.Output.WriteLineAsync("Usage: diffra-connect <command> [options]\n").ConfigureAwait(false);
            foreach (var known in All)
            {
                await session.Output.WriteLineAsync($"  {known.Usage}\n      {known.Does}.").ConfigureAwait(false);
            }

            return 0;
        }

        var command = All.FirstOrDefault(known => known.Name == args[0]);
        try
        {
            return command is null
                ? throw new UsageException($"There is no command '{args[0]}'.")
                : await command.Run(session, args[1..]).ConfigureAwait(false);
        }
        catch (UsageException exception)
        {
            await session.Error.WriteLineAsync($"{exception.Message}\nUsage: diffra-connect {command?.Usage ?? "<command>. --help lists the commands."}").ConfigureAwait(false);
            return 2;
        }
        catch (Exception exception) when (exception is ApiException or GitException or IOException or UnauthorizedAccessException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            await session.Error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 1;
        }
    }

    private static async Task<int> Env(Session session, string[] args)
    {
        var options = Options.Parse(args, ["host", "format"], []);
        var (_, context) = session.Context(options);
        var values = context.ToVariables().ToList();
        if (session.Target(context) is { } target)
        {
            values.Add(new("DIFFRA_TARGET", target));
        }

        if (context.OnDefaultBranch)
        {
            values.Add(new("DIFFRA_STORE", "true"));
        }

        var format = options.Get("format") ?? "dotenv";
        var text = new StringBuilder();
        foreach (var (name, value) in values)
        {
            text.Append(format switch
            {
                "dotenv" or "github" => $"{name}={value}",
                "shell" => $"export {name}='{value.Replace("'", "'\\''", StringComparison.Ordinal)}'",
                "powershell" => $"$env:{name} = '{value.Replace("'", "''", StringComparison.Ordinal)}'",
                _ => throw new UsageException("--format must be dotenv, shell, powershell or github."),
            }).Append('\n');
        }

        if (format == "github")
        {
            var file = session.Variables["GITHUB_ENV"] ?? throw new UsageException("GITHUB_ENV is not set, so this is not a GitHub Actions step.");
            await File.AppendAllTextAsync(file, text.ToString()).ConfigureAwait(false);
        }

        await session.Output.WriteAsync(text.ToString()).ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> Fetch(Session session, string[] args)
    {
        var options = Options.Parse(args, ["host", "history-branch", "root-file", "remote"], []);
        var (host, context) = session.Context(options);
        var remote = options.Get("remote") ?? "origin";
        var branch = session.HistoryBranch(options);
        var git = session.RemoteGit(null, host, remote);
        var found = new GitRemote(git, remote).Fetch(branch);
        await session.Output.WriteLineAsync(found ? $"Fetched the history from {branch}." : $"{remote} has no branch {branch} yet, so there is nothing to compare with.").ConfigureAwait(false);

        var window = session.RootFile(options)?.Settings.HistoryCommits ?? RootSettings.DefaultHistoryCommits;
        if (session.Git.TryText("rev-parse", "--is-shallow-repository") != "true")
        {
            return 0;
        }

        // Enough commits for the window past the point where the change left its target. That point can be far back,
        // so the depth grows until it is found, and the whole history is the last resort.
        var commit = context.Commit ?? "HEAD";
        foreach (var depth in new[] { window + 30, 300, 3000, int.MaxValue })
        {
            var amount = depth == int.MaxValue ? "--unshallow" : "--depth=" + depth.ToString(CultureInfo.InvariantCulture);
            string[] references = context.TargetBranch is { } target ? [commit, $"+refs/heads/{target}:refs/remotes/{remote}/{target}"] : [commit];
            git.Run(["fetch", "--no-tags", "--quiet", amount, remote, .. references]);
            var graph = new CommitGraph(session.Git);
            var point = graph.Find(graph.Resolve(commit)!, session.Target(context), window);
            if (!point.Shallow && (point.Window.Count > 0 || point.Kind == PointKind.Parent))
            {
                break;
            }

            if (session.Git.TryText("rev-parse", "--is-shallow-repository") != "true")
            {
                break;
            }
        }

        await session.Output.WriteLineAsync($"Fetched commits for a window of {window}.").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> RunFile(Session session, string[] args)
    {
        var options = Options.Parse(args, ["host", "out"], []);
        var path = options.Get("out") ?? throw new UsageException("run-file needs -o <file>.");
        var (host, context) = session.Context(options);
        if (host is null || await host.Jobs(context, session.Variables, session.Client).ConfigureAwait(false) is not { } run)
        {
            await session.Error.WriteLineAsync($"{host?.Name ?? "This machine"} has no list of jobs to read, so {path} was not written.").ConfigureAwait(false);
            return 1;
        }

        Write(session.Path(path), JsonSerializer.Serialize(run, Api.Json) + "\n");
        await session.Output.WriteLineAsync($"Wrote {Session.Count(run.Jobs.Count, "job")} to {path}.").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> Publish(Session session, string[] args)
    {
        var options = Options.Parse(args, ["host", "history-branch", "root-file", "remote"], ["any-branch"], rest: 1000);
        if (options.Rest.Count == 0)
        {
            throw new UsageException("publish needs a record.json.");
        }

        var (host, context) = session.Context(options);
        if (!options.Has("any-branch") && !context.OnDefaultBranch)
        {
            await session.Output.WriteLineAsync("Not published: this is not a commit on the default branch. --any-branch publishes it all the same.").ConfigureAwait(false);
            return 0;
        }

        var records = options.Rest.Select(path => CommitRecord.Parse(File.ReadAllBytes(session.Path(path)))).ToList();
        var branch = session.HistoryBranch(options);
        var remote = options.Get("remote") ?? "origin";
        new GitRemote(session.RemoteGit(null, host, remote), remote).Push(branch, records);
        await session.Output.WriteLineAsync($"Published {Session.Count(records.Count, "record")} to {branch}.").ConfigureAwait(false);
        return 0;
    }

    private static async Task<int> Comment(Session session, string[] args)
    {
        var options = Options.Parse(args, ["host", "code-host", "link", "download", "waiting*", "root-file"], [], rest: 1);
        var result = session.Result(options.Rest.FirstOrDefault() ?? throw new UsageException("comment needs a result."));
        var (host, context) = session.Context(options);
        if (context.PullRequest is null)
        {
            await session.Output.WriteLineAsync("No comment: this run is not for a pull request.").ConfigureAwait(false);
            return 0;
        }

        return await Writing(session, async () =>
        {
            var quiet = result.Attention == AttentionLevel.Quiet;
            var address = await session.CodeHost(options, host).Comment(context, session.Variables, session.Client, CommentReport.Any(result, session.Reports(options)), !quiet).ConfigureAwait(false);
            return address is null && quiet ? "No comment: the result is quiet." : $"Commented{(address is null ? "." : $": {address}")}";
        }).ConfigureAwait(false);
    }

    private static async Task<int> Check(Session session, string[] args)
    {
        var options = Options.Parse(args, ["host", "code-host", "link", "fail-on"], [], rest: 1);
        var result = session.Result(options.Rest.FirstOrDefault() ?? throw new UsageException("check needs a result."));
        if (!Enforcement.TryParse(options.Get("fail-on") ?? session.Variables["DIFFRA_FAIL_ON"], out var failOn))
        {
            throw new UsageException("fail-on must be never, fail or warn.");
        }

        var (host, context) = session.Context(options);

        // The check fails only when the adopter chose to enforce (docs/adr/0005-surface-do-not-enforce.md).
        var state = Enforcement.AnyFailsStep(failOn, result.Findings.Select(finding => finding.Status)) ? CheckState.Failure
            : result.Attention == AttentionLevel.Quiet ? CheckState.Success : CheckState.Neutral;
        var title = $"{Attention.Label(result.Attention)}: {TextReport.Headline(result)}";
        return await Writing(session, async () =>
        {
            await session.CodeHost(options, host).Check(context, session.Variables, session.Client, state, title, options.Get("link") ?? context.RunUrl).ConfigureAwait(false);
            return "Added the check.";
        }).ConfigureAwait(false);
    }

    private static async Task<int> Send(Session session, string[] args)
    {
        var options = Options.Parse(args, ["to*", "when", "host", "link", "run-file"], ["any-branch", "strict"], rest: 1);
        var path = options.Rest.FirstOrDefault() ?? throw new UsageException("send needs a result.");
        AttentionLevel? when = options.Get("when") switch
        {
            null => null,
            "always" => AttentionLevel.Quiet,
            "review" => AttentionLevel.Review,
            "act" => AttentionLevel.Act,
            _ => throw new UsageException("--when must be always, review or act."),
        };
        var names = options.All("to");
        var sinks = names.Select(name => Sink.Find(name) ?? throw new UsageException($"There is no sink '{name}'. diffra-connect sinks lists them.")).ToList();
        if (sinks.Count == 0)
        {
            throw new UsageException("send needs --to <sink>.");
        }

        var result = session.Result(path);
        var (host, context) = session.Context(options);
        var message = new SinkMessage(result, context)
        {
            Link = options.Get("link") ?? session.Variables["DIFFRA_REPORT_URL"] ?? context.RunUrl,
            Folder = Directory.Exists(session.Path(path)) ? session.Path(path) : null,
        };
        var failed = false;
        foreach (var sink in sinks)
        {
            if (sink.DefaultBranchOnly && !context.OnDefaultBranch && !options.Has("any-branch"))
            {
                await session.Output.WriteLineAsync($"{sink.Name}: not sent, because this is not a commit on the default branch.").ConfigureAwait(false);
                continue;
            }

            if (result.Attention < (when ?? sink.When))
            {
                await session.Output.WriteLineAsync($"{sink.Name}: not sent, because the result is {Attention.Label(result.Attention).ToLowerInvariant()}.").ConfigureAwait(false);
                continue;
            }

            try
            {
                if (sink.Name == "otlp-traces")
                {
                    message = message with { Jobs = await Jobs(session, options, host, context).ConfigureAwait(false) };
                }

                var address = await sink.Send(new SinkCall(message, session.Variables, session.Client, session.Now)).ConfigureAwait(false);
                await session.Output.WriteLineAsync($"{sink.Name}: sent{(address is null ? "." : ": " + address)}").ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is ApiException or FormatException or JsonException or KeyNotFoundException or InvalidOperationException or IOException)
            {
                // A service that is down says nothing about the change (docs/adr/0008-optional-events-and-telemetry.md#decision).
                failed = true;
                await session.Error.WriteLineAsync($"{sink.Name}: not sent. {(exception is ApiException or FormatException ? exception.Message : "The answer was not what was expected.")}").ConfigureAwait(false);
            }
        }

        return failed && options.Has("strict") ? 1 : 0;
    }

    private static async Task<CiRun?> Jobs(Session session, Options options, CiHost? host, CiContext context) =>
        options.Get("run-file") is { } file ? JsonSerializer.Deserialize<CiRun>(await File.ReadAllBytesAsync(session.Path(file)).ConfigureAwait(false), Api.Json)
        : host is null ? null : await host.Jobs(context, session.Variables, session.Client).ConfigureAwait(false);

    private static async Task<int> ListSinks(Session session, string[] args)
    {
        Options.Parse(args, [], []);
        foreach (var sink in Sink.All)
        {
            await session.Output.WriteLineAsync($"{sink.Name,-20} {sink.Service}\n{string.Empty,-20} {sink.Needs}").ConfigureAwait(false);
        }

        return 0;
    }

    // A change from a fork gets a credential that may only read. That is normal, and the summary page still has the result.
    private static async Task<int> Writing(Session session, Func<Task<string>> write)
    {
        try
        {
            await session.Output.WriteLineAsync(await write().ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (ApiException exception) when (exception.Refused)
        {
            await session.Error.WriteLineAsync($"Not written, because this job's credential may only read: {exception.Message}").ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task<int> Hosts(Session session, string[] args)
    {
        Options.Parse(args, [], []);
        foreach (var host in HostList.Ci)
        {
            await session.Output.WriteLineAsync($"ci    {host.Name,-16} {(host.JobsNeed is { } need ? "job times with " + need : "variables only")}").ConfigureAwait(false);
        }

        foreach (var host in HostList.Code)
        {
            await session.Output.WriteLineAsync($"code  {host.Name,-16} comments and checks with {string.Join(" or ", host.Tokens)}").ConfigureAwait(false);
        }

        return 0;
    }

    internal static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
