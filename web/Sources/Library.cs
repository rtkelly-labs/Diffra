using System.Text.RegularExpressions;

namespace Diffra.Web.Sources;

/// <summary>What the page that is open shows of a project.</summary>
public sealed record Place(ProjectSource Source, string View, string? Commit);

/// <summary>The projects opened since the page was loaded, so that going back does not fetch anything twice.</summary>
public sealed partial class Library(HttpClient client)
{
    private readonly Dictionary<string, ProjectSource> open = new(StringComparer.Ordinal);

    public HttpClient Client { get; } = client;

    /// <summary>
    /// Reads the part of an address after its kind: <c>owner/name</c>, <c>owner/name/{commit}</c> or
    /// <c>owner/name/-/trends</c>. Null when it names no project.
    /// </summary>
    public Place? Find(string kind, string provider, string? path, string? branch = null)
    {
        var parts = (path ?? string.Empty).Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        var (view, commit) = ("overview", (string?)null);
        if (parts.IndexOf("-") is >= 0 and var dash)
        {
            view = parts.Count == dash + 2 ? parts[^1] : string.Empty;
            parts.RemoveRange(dash, parts.Count - dash);
        }
        else if (parts.Count > 0 && Commit().IsMatch(parts[^1]))
        {
            (view, commit) = ("commit", parts[^1]);
            parts.RemoveAt(parts.Count - 1);
        }

        var name = string.Join('/', parts);
        var known = kind switch
        {
            "demo" => parts.Count == 0,
            "h" => provider == "github" && parts.Count == 2 && parts.All(part => Name().IsMatch(part)),
            _ => parts.Count >= 2,
        };
        if (!known || view is not ("overview" or "commit" or "trends"))
        {
            return null;
        }

        branch ??= RootFile.RootSettings.DefaultHistoryBranch;
        var key = $"{kind}/{provider}/{name}@{branch}";
        if (!open.TryGetValue(key, out var source))
        {
            open[key] = source = kind switch
            {
                "demo" => new DemoSource(),
                "h" => new BranchSource(Client, name, branch),
                _ => new ServerSource(Client, provider, name),
            };
        }

        return new Place(source, view, commit);
    }

    [GeneratedRegex("^([0-9a-f]{40}|[0-9a-f]{64})$")]
    private static partial Regex Commit();

    [GeneratedRegex(@"^[\w.-]+$")]
    private static partial Regex Name();
}
