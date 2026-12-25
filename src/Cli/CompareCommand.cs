using System.Security.Cryptography;
using System.Text;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;
using Diffra.Reports;
using Diffra.RootFile;

namespace Diffra.Cli;

/// <summary>
/// <c>diffra compare</c>: the final step of a workflow. It merges the jobs' entries into the commit's record, finds
/// the commit to compare with, judges what changed and writes the result. It decides nothing about the build unless
/// <c>fail-on</c> is set.
/// </summary>
internal static class CompareCommand
{
    internal const string Usage = "Usage: compare [--commit <id>] [--target <commit-or-branch> | --base <commit>] [--workflow <file>] [--with <record.json>]... [--entries <dir>]... [--run-dir <dir>] [--root-file <file>] [--history-dir <dir> | --history-branch <name>] [--branch <name>] [--store] [-o <dir>] [--link <url>] [--download <command>] [--fail-on never|fail|warn] [--json]";

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["commit", "target", "base", "workflow", "with*", "entries*", "run-dir", "root-file", "history-dir", "history-branch", "branch", "out", "fail-on", "link", "download"], ["store", "json"]);
        var failOn = Common.FailOn(options);
        var (root, rules, _, text) = Common.RootFile(options);
        var graph = new CommitGraph(Common.Repository());
        var given = options.Get("commit", "DIFFRA_COMMIT") ?? "HEAD";
        var commit = graph.Resolve(given) ?? throw new UsageException($"'{given}' is not a commit in this clone.");
        if (!RecordCommand.TryRunDirectory(options.Given, out var runDirectory, out var failure))
        {
            throw new UsageException(failure);
        }

        var target = options.Get("target", "DIFFRA_TARGET");
        var commits = root.Settings.HistoryCommits ?? RootSettings.DefaultHistoryCommits;
        var wanted = options.Get("base") is not { } from
            ? graph.Find(commit, target, commits)
            : target is null || options.Get("target") is null
                ? graph.From(from, commits)
                : throw new UsageException("Give --target or --base, not both.");
        var store = Common.Store(options, root);
        var record = Record(options, root, text, commit, graph.Info(commit), runDirectory);

        // Another workflow's record of the same commit belongs in the same result.
        var earlier = store.Window([commit]).Window[0].Records;
        var others = options.All("with").Select(path => CommitRecord.Parse(File.ReadAllBytes(path))).Concat(earlier);
        var records = (record is null ? others : others.Prepend(record)).Where(item => item.Commit == commit).DistinctBy(item => item.Workflow).ToList();
        if (records.Count == 0)
        {
            throw new InvalidDataException($"Nothing was recorded for {commit[..12]}: no entries file was found, and the history has no record of it.");
        }

        var (window, unreadable) = store.Window(wanted.Window);
        var result = Evaluation.Run(new EvaluationInput(root, rules, records, window, wanted.Kind) { OnTarget = wanted.Kind == PointKind.Parent, Unreadable = unreadable });
        var output = Path.GetFullPath(options.Get("out") ?? Path.Combine(runDirectory, "result"));
        if (record is not null)
        {
            Common.Write(Path.Combine(output, "record.json"), Encoding.UTF8.GetString(record.ToJson()));
        }

        var reports = Common.Reports(options, root);
        foreach (var format in ReportFormats.All.Where(format => !format.OnRequest))
        {
            Common.Write(Path.Combine(output, format.File), format.Write(result, reports));
        }

        if (options.Has("store") && record is not null)
        {
            store.Add(record);
        }

        Console.OutputEncoding = new UTF8Encoding(false);
        Console.WriteLine(options.Has("json") ? ResultJson.Write(result) : TextReport.Write(result));
        if (wanted.Shallow)
        {
            Console.Error.WriteLine($"This clone is shallow and ends before the {commits} commits of the window. Fetch more history to compare with older records.");
        }

        if (!Enforcement.AnyFailsStep(failOn, result.Findings.Select(finding => finding.Status)))
        {
            return 0;
        }

        Console.Error.WriteLine($"compare fails the step: fail-on is {Enforcement.Token(failOn)}.");
        return 3;
    });

    // The record this workflow's entries make, or null when no job recorded anything.
    private static CommitRecord? Record(Options options, RootFileDocument root, string text, string commit, CommitInfo info, string runDirectory)
    {
        var folders = options.All("entries").Select(Path.GetFullPath).ToList();
        if (folders.Find(folder => !Directory.Exists(folder)) is { } missing)
        {
            throw new UsageException($"The entries folder '{missing}' does not exist.");
        }

        var workflow = options.Get("workflow", "DIFFRA_WORKFLOW");
        var (merged, files, problems) = MergeCommand.Gather(root, commit, folders.Count == 0 ? [Path.Combine(runDirectory, "entries")] : folders, workflow);
        foreach (var (path, message) in problems)
        {
            Console.Error.WriteLine(path.Length == 0 ? message : $"{path}: {message}");
        }

        if (files == 0)
        {
            return null;
        }

        static string? Variable(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
        var run = new RunInfo(Variable("DIFFRA_RUN_PROVIDER"), Variable("DIFFRA_RUN_ID"), int.TryParse(Variable("DIFFRA_RUN_ATTEMPT"), out var attempt) ? attempt : null, Variable("DIFFRA_RUN_URL"));
        return new CommitRecord(commit, info.Time, merged.Entries)
        {
            Workflow = workflow ?? CommitRecord.DefaultWorkflow,
            Parents = info.Parents,
            Subject = info.Subject,
            Branch = options.Get("branch", "DIFFRA_BRANCH"),
            RootFile = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))),
            Tool = Common.ToolVersion,
            Run = run == new RunInfo() ? null : run,
            Findings = merged.Findings,
        };
    }
}
