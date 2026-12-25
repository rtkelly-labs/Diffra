using Diffra.Protocol;

namespace Diffra.Engine;

/// <summary>How the commit that a result compares with was found.</summary>
public enum PointKind
{
    /// <summary>CI tested the change merged into its target, so the target's tip is what it replaces.</summary>
    Target,

    /// <summary>The commit where the branch left its target.</summary>
    MergeBase,

    /// <summary>The commit before this one, for a commit on the target branch itself.</summary>
    Parent,

    /// <summary>The commit wanted has no record, so the nearest one before it that has is used.</summary>
    Ancestor,

    /// <summary>The caller named the commit.</summary>
    Given,

    /// <summary>No commit in the window has a record, so nothing can be attributed.</summary>
    None,
}

/// <summary>The commit compared with, and how many commits lie between it and the one wanted.</summary>
public sealed record ComparisonPoint(PointKind Kind, string? Commit = null, int Distance = 0, string? Reason = null);

/// <summary>What the history window held.</summary>
/// <param name="Commits">How many commits the window covers.</param>
/// <param name="Recorded">How many of them have a readable record.</param>
/// <param name="Unreadable">How many have one that this version cannot read.</param>
public sealed record WindowInfo(int Commits, int Recorded, int Unreadable = 0);

/// <summary>What a finding came from.</summary>
public enum FindingKind
{
    /// <summary>A value on its own broke a <c>check</c> rule.</summary>
    Check,

    /// <summary>A change broke a <c>versus</c> rule.</summary>
    Change,

    /// <summary>A key appeared.</summary>
    Added,

    /// <summary>A key went away.</summary>
    Removed,

    /// <summary>A contract element changed.</summary>
    Impact,

    /// <summary>A noisy value left the range of its history.</summary>
    Series,

    /// <summary>A noisy value has stayed away from its earlier history for several commits.</summary>
    Shift,

    /// <summary>A dataset changed and the project applies no rules to it.</summary>
    Unjudged,

    /// <summary>A dataset has nothing to compare with.</summary>
    NotCompared,

    /// <summary>A required dataset was not collected.</summary>
    NotCollected,

    /// <summary>A collector failed.</summary>
    CollectionFailed,

    /// <summary>Entries disagree or could not be recorded.</summary>
    Merge,

    /// <summary>The root file or the version of Diffra changed.</summary>
    Inputs,
}

/// <summary>One thing worth saying about a commit.</summary>
/// <param name="Id">The same for the same finding on another commit, so that it can be followed.</param>
/// <param name="Status"><c>fail</c>, <c>needs-review</c>, <c>warn</c>, <c>inconclusive</c> or <c>changed</c>.</param>
/// <param name="Summary">What happened, such as <c>1.2 MiB → 1.5 MiB (+25%)</c>.</param>
public sealed record Finding(string Id, string Status, FindingKind Kind, string Summary)
{
    public string Project { get; init; } = string.Empty;

    public string Dataset { get; init; } = string.Empty;

    /// <summary>The dataset's type, such as <c>diffra/size@1</c>.</summary>
    public string Type { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, string> Dimensions { get; init; } = new Dictionary<string, string>();

    public string? Field { get; init; }

    public string? Key { get; init; }

    public string? Part { get; init; }

    /// <summary>The value before, exactly as recorded.</summary>
    public string? Before { get; init; }

    public string? After { get; init; }

    /// <summary>The change in percent of what it was.</summary>
    public double? Relative { get; init; }

    /// <summary>The rule that applied, in words.</summary>
    public string? Rule { get; init; }

    /// <summary>More that is known, such as a test's message.</summary>
    public string? Detail { get; init; }

    /// <summary>The recorded values in the window, oldest first, ending with this commit's.</summary>
    public IReadOnlyList<HistoryPoint> History { get; init; } = [];

    /// <summary>What to call it: the field and key, with the part that changed.</summary>
    public string Subject => string.Join(' ', new[] { Field == Definitions.CustomField || (Key is not null && Field is "results" or "elements" or "packages" or "files") ? null : Field, Key, Part }.Where(text => !string.IsNullOrEmpty(text)));
}

/// <summary>One recorded value of a measure.</summary>
public sealed record HistoryPoint(string Commit, string Value);

/// <summary>One difference between two records, with no opinion on it.</summary>
/// <param name="Kind"><c>added</c>, <c>removed</c> or <c>changed</c>.</param>
public sealed record Change(string Kind, string Field, string Key, string? Part, string? Before, string? After, string Summary)
{
    public double? Relative { get; init; }
}

/// <summary>A value of a whole dataset, before and after.</summary>
public sealed record Total(string Field, string? Before, string? After, string Summary, bool Changed)
{
    public double? Relative { get; init; }

    /// <summary>Whether the change is for the better, for the worse, or neither.</summary>
    public string Direction { get; init; } = "none";
}

/// <summary>One dataset of the result.</summary>
/// <param name="State"><c>compared</c>, <c>new</c>, <c>skipped</c>, <c>failed</c> or <c>gone</c>.</param>
public sealed record DatasetResult(string Project, string Name, string Type, string State)
{
    public IReadOnlyDictionary<string, string> Dimensions { get; init; } = new Dictionary<string, string>();

    public string? Reason { get; init; }

    /// <summary>The rule set that judged it, or null when none did.</summary>
    public string? Rules { get; init; }

    public int Added { get; init; }

    public int Removed { get; init; }

    public int Changed { get; init; }

    public int Unchanged { get; init; }

    /// <summary>Noisy measures shown and not judged yet, for want of history.</summary>
    public int Waiting { get; init; }

    public IReadOnlyList<Total> Totals { get; init; } = [];

    /// <summary>The first <see cref="Evaluation.MaximumChanges"/> changes.</summary>
    public IReadOnlyList<Change> Changes { get; init; } = [];

    /// <summary>How many keys a budget left out of each field, on either side.</summary>
    public IReadOnlyDictionary<string, int> Truncated { get; init; } = new Dictionary<string, int>();

    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>Everything Diffra has to say about one commit.</summary>
public sealed record DiffraResult(string Commit, ComparisonPoint Point, WindowInfo Window)
{
    public string? Subject { get; init; }

    public string? Branch { get; init; }

    /// <summary>When the commit's values were recorded.</summary>
    public DateTimeOffset Time { get; init; }

    public string? Tool { get; init; }

    public RunInfo? Run { get; init; }

    /// <summary>The workflows whose records the result covers.</summary>
    public IReadOnlyList<string> Workflows { get; init; } = [];

    /// <summary>What this commit changed that is worth saying, most serious first.</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];

    /// <summary>Values that break a rule and did so before this commit too. They do not count against it.</summary>
    public IReadOnlyList<Finding> Existing { get; init; } = [];

    public IReadOnlyList<DatasetResult> Datasets { get; init; } = [];

    public AttentionLevel Attention => Findings.Count == 0 ? AttentionLevel.Quiet : Findings.Max(finding => Protocol.Attention.ForStatus(finding.Status));

    /// <summary>How many datasets were compared.</summary>
    public int Compared => Datasets.Count(dataset => dataset.State == "compared");
}
