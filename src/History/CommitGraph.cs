using System.Globalization;
using Diffra.Engine;

namespace Diffra.History;

/// <summary>What a commit is compared with: why, and the commits of the window, newest first.</summary>
public sealed record WantedPoint(PointKind Kind, IReadOnlyList<string> Window)
{
    /// <summary>The clone ends before the window does, so older records could not be looked for.</summary>
    public bool Shallow { get; init; }
}

/// <summary>What a record says about its commit.</summary>
public sealed record CommitInfo(IReadOnlyList<string> Parents, string Subject, DateTimeOffset Time);

/// <summary>
/// Finds the comparison point by ancestry alone (docs/adr/0003-comparison-history-and-noise.md, decision 2). No
/// branch name has a meaning here: the caller names the target, or none for a commit on the target itself.
/// </summary>
public sealed class CommitGraph(Git git)
{
    /// <summary>
    /// The point for <paramref name="commit"/>. With a <paramref name="target"/>, that is its tip when the commit
    /// is the change merged into it, and otherwise the commit where the two part. Without one it is the parent.
    /// </summary>
    public WantedPoint Find(string commit, string? target, int commits)
    {
        var parents = Info(commit).Parents;
        PointKind kind;
        string? from;
        if (target is null)
        {
            (kind, from) = (PointKind.Parent, parents.Count == 0 ? null : parents[0]);
        }
        else
        {
            var tip = Resolve(target) ?? throw new GitException($"The target '{target}' is not a commit in this clone. Fetch it first.");
            if (tip == commit)
            {
                (kind, from) = (PointKind.Parent, parents.Count == 0 ? null : parents[0]);
            }
            else if (parents.Count > 1 && parents.Contains(tip))
            {
                (kind, from) = (PointKind.Target, tip);
            }
            else
            {
                (kind, from) = (PointKind.MergeBase, git.TryText("merge-base", tip, commit) is { Length: > 0 } common ? common : null);
            }
        }

        return Window(kind, from, commits);
    }

    /// <summary>The point when the caller names the commit to compare with.</summary>
    public WantedPoint From(string name, int commits) =>
        Window(PointKind.Given, Resolve(name) ?? throw new GitException($"'{name}' is not a commit in this clone."), commits);

    private WantedPoint Window(PointKind kind, string? from, int commits)
    {
        var window = from is null ? [] : Lines(git.Text("rev-list", "--first-parent", "--max-count", commits.ToString(CultureInfo.InvariantCulture), from));
        return new WantedPoint(kind, window) { Shallow = window.Count < commits && git.TryText("rev-parse", "--is-shallow-repository") == "true" };
    }

    /// <summary>The full id of a commit, tag or branch, or null when there is none.</summary>
    public string? Resolve(string name) =>
        name.StartsWith('-') ? null : git.TryText("rev-parse", "--verify", "--quiet", "--end-of-options", name + "^{commit}") is { Length: > 0 } id ? id.Split('\n')[^1] : null;

    /// <summary>The commit's parents, the first line of its message and when it was made.</summary>
    public CommitInfo Info(string commit)
    {
        var parts = git.Text("show", "--no-patch", "--format=%P%x00%s%x00%cI", "--end-of-options", commit).Split('\0');
        return new CommitInfo(
            parts[0].Split(' ', StringSplitOptions.RemoveEmptyEntries),
            parts[1],
            DateTimeOffset.Parse(parts[2], CultureInfo.InvariantCulture));
    }

    internal static List<string> Lines(string text) => [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}
