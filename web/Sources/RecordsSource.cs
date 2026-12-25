using Diffra.Engine;
using Diffra.History;
using Diffra.RootFile;

namespace Diffra.Web.Sources;

/// <summary>
/// A project of which only the records are kept. The comparison runs here, in the browser, with the engine that
/// the CLI has.
/// </summary>
public abstract class RecordsSource : ProjectSource
{
    /// <summary>How many commits the lists of trends go back.</summary>
    private const int TrendCommits = 40;

    private const int PageSize = 50;

    private readonly Dictionary<string, Task<IReadOnlyList<CommitRecord>>> records = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DiffraResult> results = new(StringComparer.Ordinal);
    private Task<HistoryIndex>? index;

    protected abstract Task<HistoryIndex> ReadIndex();

    protected abstract Task<CommitRecord?> ReadRecord(string commit, string workflow);

    /// <summary>The root file as it was at a commit.</summary>
    protected abstract Task<string> ReadRootFile(string commit);

    public override async Task<CommitList> Commits(string? cursor = null)
    {
        var skip = int.TryParse(cursor, out var given) && given > 0 ? given : 0;
        var all = (await Index()).Commits;
        return new CommitList(
            [.. all.Skip(skip).Take(PageSize).Select(entry => results.TryGetValue(entry.Commit, out var known)
                ? new CommitRow(entry.Commit, entry.Time, entry.Subject) { Attention = known.Attention, Findings = known.Findings.Count }
                : new CommitRow(entry.Commit, entry.Time, entry.Subject))],
            all.Count > skip + PageSize ? $"{skip + PageSize}" : null);
    }

    public override Task<IReadOnlyList<CommitRecord>> Records(string commit)
    {
        if (!records.TryGetValue(commit, out var found) || found.IsFaulted)
        {
            records[commit] = found = Read(commit);
        }

        return found;
    }

    public override async Task<DiffraResult> Result(string commit)
    {
        var entry = commit == "latest" ? (await Index()).Commits is [var newest, ..] ? newest : null : await Find(commit);
        if (entry is null)
        {
            throw new SourceException("There is no record of this commit.");
        }

        if (results.TryGetValue(entry.Commit, out var known))
        {
            return known;
        }

        var (root, rules) = Load(await ReadRootFile(entry.Commit));
        var ancestors = await Ancestors(entry, root.Settings.HistoryCommits ?? RootSettings.DefaultHistoryCommits);
        var window = await Task.WhenAll(ancestors.Select(async ancestor => new WindowCommit(ancestor, await Records(ancestor))));
        var result = Evaluation.Run(new EvaluationInput(root, rules, await Records(entry.Commit), window, PointKind.Parent) { OnTarget = true });
        return results[entry.Commit] = result;
    }

    public override async Task<IReadOnlyList<SeriesLine>> Series()
    {
        var commits = (await Index()).Commits;
        if (commits.Count == 0)
        {
            return [];
        }

        var (root, _) = Load(await ReadRootFile(commits[0].Commit));
        IReadOnlyList<string> line = [commits[0].Commit, .. await Ancestors(commits[0], TrendCommits - 1)];
        var window = await Task.WhenAll(line.Select(async commit => new WindowCommit(commit, await Records(commit))));
        return
        [
            .. Trends.Read(window, root, new TrendQuery()).Where(trend => trend.Part is null).Select(trend => new SeriesLine(
                trend.Project,
                trend.Dataset,
                Shapes.Dimensions(trend.Dimensions),
                Definitions.Field(Definitions.Fields(root.Datasets[trend.Dataset]), trend.Field, false),
                trend.Points)),
        ];
    }

    /// <summary>Reads a root file with its rules, or says what is wrong with it.</summary>
    public static (RootFileDocument Root, RuleBook Rules) Load(string text)
    {
        var loaded = RootFileLoader.Load(text);
        if (loaded.Document is not { } root)
        {
            throw new SourceException("The root file is not valid: " + string.Join(" ", loaded.Problems));
        }

        var rules = RuleReader.Read(root, text);
        return rules.Problems.Count == 0 ? (root, rules) : throw new SourceException("The rules are not valid: " + string.Join(" ", rules.Problems));
    }

    private Task<HistoryIndex> Index() => index is null || index.IsFaulted ? index = ReadIndex() : index;

    private async Task<IndexEntry?> Find(string commit) => (await Index()).Commits.FirstOrDefault(entry => entry.Commit == commit);

    // By first parents, as the CLI does in a clone. A commit with no record ends the line here, because only the
    // records say who the parents are.
    private async Task<List<string>> Ancestors(IndexEntry entry, int count)
    {
        var known = (await Index()).Commits.ToDictionary(found => found.Commit, StringComparer.Ordinal);
        var line = new List<string>();
        for (var next = First(entry); next is not null && line.Count < count; next = First(known.GetValueOrDefault(next)))
        {
            line.Add(next);
        }

        return line;
    }

    private static string? First(IndexEntry? entry) => entry is { Parents: [var parent, ..] } ? parent : null;

    private async Task<IReadOnlyList<CommitRecord>> Read(string commit)
    {
        var entry = await Find(commit);
        var found = await Task.WhenAll((entry?.Workflows ?? []).Select(workflow => ReadRecord(commit, workflow)));
        return [.. found.OfType<CommitRecord>()];
    }
}
