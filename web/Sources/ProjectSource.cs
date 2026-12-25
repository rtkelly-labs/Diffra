using System.Net;
using Diffra.Engine;
using Diffra.Protocol;

namespace Diffra.Web.Sources;

/// <summary>What a page says instead of what was asked for.</summary>
public sealed class SourceException(string message) : Exception(message);

/// <summary>One commit in a list.</summary>
public sealed record CommitRow(string Commit, DateTimeOffset Time, string? Subject)
{
    /// <summary>Its attention level, or null when nobody has compared it yet.</summary>
    public AttentionLevel? Attention { get; init; }

    public int Findings { get; init; }

    public int? PullRequest { get; init; }
}

/// <summary>Some commits, newest first, and where the next ones start.</summary>
public sealed record CommitList(IReadOnlyList<CommitRow> Rows, string? Next = null);

/// <summary>One total of one dataset over commits, oldest first.</summary>
public sealed record SeriesLine(string Project, string Dataset, string Dimensions, FieldDefinition Field, IReadOnlyList<TrendPoint> Points)
{
    public string Name => string.Join(' ', new[] { Dataset, Field.Name == Definitions.CustomField ? null : Field.Name, Dimensions }.Where(text => !string.IsNullOrEmpty(text)));
}

/// <summary>Where a project's results come from. Every page works with any of them.</summary>
public abstract class ProjectSource
{
    /// <summary>The name to show, such as <c>owner/name</c>.</summary>
    public abstract string Name { get; }

    /// <summary>The start of the address of its pages, without a slash at either end.</summary>
    public abstract string Route { get; }

    /// <summary>Where the data is, in a few words.</summary>
    public abstract string Origin { get; }

    /// <summary>What every address of the project ends with.</summary>
    public virtual string Query => string.Empty;

    public string Address(string? page = null) => page is null ? Route + Query : $"{Route}/{page}{Query}";

    /// <summary>A commit's page on its code host, or null when there is none.</summary>
    public virtual string? CommitPage(string commit) => null;

    public abstract Task<CommitList> Commits(string? cursor = null);

    public abstract Task<DiffraResult> Result(string commit);

    /// <summary>A commit's records, or none.</summary>
    public abstract Task<IReadOnlyList<CommitRecord>> Records(string commit);

    public abstract Task<IReadOnlyList<SeriesLine>> Series();

    /// <summary>Gets a file, or null when there is none. Anything else that goes wrong is said in a sentence.</summary>
    protected static async Task<byte[]?> Fetch(HttpClient client, string address)
    {
        ArgumentNullException.ThrowIfNull(client);
        try
        {
            using var answer = await client.GetAsync(new Uri(address, UriKind.RelativeOrAbsolute));
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            return answer.IsSuccessStatusCode ? await answer.Content.ReadAsByteArrayAsync() : throw new SourceException($"The answer was {(int)answer.StatusCode}. Try again in a while.");
        }
        catch (HttpRequestException)
        {
            throw new SourceException("There was no answer. Check the connection and try again.");
        }
    }
}
