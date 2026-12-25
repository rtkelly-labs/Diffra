using System.Text;
using Diffra.Engine;
using Diffra.History;
using Diffra.RootFile;

namespace Diffra.Web.Sources;

/// <summary>A public repository's history branch on GitHub, read straight from there (docs/history.md#stores).</summary>
public sealed class BranchSource(HttpClient client, string repository, string branch) : RecordsSource
{
    private const string Host = "https://raw.githubusercontent.com";

    public override string Name => repository;

    public override string Route => $"h/github/{repository}";

    public override string Query => branch == RootFile.RootSettings.DefaultHistoryBranch ? string.Empty : "?branch=" + Uri.EscapeDataString(branch);

    public override string Origin => $"the branch {branch} on GitHub";

    public override string CommitPage(string commit) => $"https://github.com/{repository}/commit/{commit}";

    protected override async Task<HistoryIndex> ReadIndex() =>
        await Fetch(client, $"{Host}/{repository}/{branch}/{RecordStore.IndexPath}") is { } bytes
            ? HistoryIndex.Parse(bytes)
            : throw new SourceException($"GitHub shows no history of {repository}. It needs a public repository with the branch {branch}. A private one needs a server.");

    protected override async Task<CommitRecord?> ReadRecord(string commit, string workflow)
    {
        try
        {
            return await Fetch(client, $"{Host}/{repository}/{branch}/{RecordStore.PathOf(commit, workflow)}") is { } bytes ? CommitRecord.Parse(bytes) : null;
        }
        catch (InvalidDataException)
        {
            // Written by a newer version, or damaged. The rest is still worth showing.
            return null;
        }
    }

    protected override async Task<string> ReadRootFile(string commit) =>
        await Fetch(client, $"{Host}/{repository}/{commit}/{RootFileLoader.DefaultFileName}") is { } bytes
            ? Encoding.UTF8.GetString(bytes)
            : throw new SourceException($"The commit {commit[..7]} has no {RootFileLoader.DefaultFileName}, so its rules are not known.");
}
