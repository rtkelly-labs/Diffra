using System.Globalization;
using System.Text.Json;

namespace Diffra.Connect;

/// <summary>The environment a job runs in. An empty variable counts as not set.</summary>
public sealed class Variables(IReadOnlyDictionary<string, string> values)
{
    /// <summary>Reads a file a variable names. Tests replace it.</summary>
    public Func<string, string?> File { get; init; } = path => System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : null;

    public string? this[string name] => values.TryGetValue(name, out var value) && value.Length > 0 ? value : null;

    /// <summary>The first of several variables that is set.</summary>
    public string? Any(params string[] names) => names.Select(name => this[name]).FirstOrDefault(value => value is not null);

    public int? Whole(string name) => int.TryParse(this[name], NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? number : null;

    public bool Is(string name, string value) => string.Equals(this[name], value, StringComparison.OrdinalIgnoreCase);

    public static Variables Current()
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry pair in Environment.GetEnvironmentVariables())
        {
            values[(string)pair.Key] = (string?)pair.Value ?? string.Empty;
        }

        return new Variables(values);
    }

    /// <summary>The JSON a variable's file holds, or an undefined element.</summary>
    public JsonElement Json(string name)
    {
        try
        {
            return this[name] is { } path && File(path) is { } text ? JsonDocument.Parse(text).RootElement : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }
}

/// <summary>What a CI host says about the job, in words that do not depend on the host.</summary>
public sealed record CiContext(string Host)
{
    /// <summary>The commit that is checked out and measured.</summary>
    public string? Commit { get; init; }

    /// <summary>The pull request's own commit, where a check is shown, when CI tests a merge of it.</summary>
    public string? Head { get; init; }

    /// <summary>The branch a pull request goes to.</summary>
    public string? TargetBranch { get; init; }

    public string? Branch { get; init; }

    public string? DefaultBranch { get; init; }

    public int? PullRequest { get; init; }

    /// <summary>The repository as its host names it, such as <c>owner/name</c>.</summary>
    public string? Repository { get; init; }

    /// <summary>The workflow's file, or what the host has in its place.</summary>
    public string? Workflow { get; init; }

    public string? Job { get; init; }

    public int Attempt { get; init; } = 1;

    public string? Run { get; init; }

    public string? RunUrl { get; init; }

    /// <summary>The change comes from another repository, so the job has no right to write.</summary>
    public bool Fork { get; init; }

    /// <summary>
    /// Whether this commit's record belongs in the history: a commit on the default branch, and not a pull request.
    /// A host that does not name its default branch leaves the choice to the workflow.
    /// </summary>
    public bool OnDefaultBranch => PullRequest is null && Branch is not null && Branch == DefaultBranch;

    /// <summary>The variables <c>diffra</c> reads, for this job.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ToVariables()
    {
        (string Name, string? Value)[] all =
        [
            ("DIFFRA_COMMIT", Commit),
            ("DIFFRA_JOB", Job),
            ("DIFFRA_JOB_ATTEMPT", Attempt.ToString(CultureInfo.InvariantCulture)),
            ("DIFFRA_WORKFLOW", Workflow),
            ("DIFFRA_BRANCH", PullRequest is null ? Branch : null),
            ("DIFFRA_RUN_PROVIDER", Host),
            ("DIFFRA_RUN_ID", Run),
            ("DIFFRA_RUN_ATTEMPT", Run is null ? null : Attempt.ToString(CultureInfo.InvariantCulture)),
            ("DIFFRA_RUN_URL", RunUrl),
        ];

        // A value with a line break could set another variable, so it is never written.
        return [.. all.Where(pair => !string.IsNullOrEmpty(pair.Value) && !pair.Value.Any(char.IsControl)).Select(pair => new KeyValuePair<string, string>(pair.Name, pair.Value!))];
    }
}

/// <summary>One job of a run, as <c>schemas/ci-run-v1.schema.json</c> has it.</summary>
public sealed record CiJob(string Name)
{
    public string? Id { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }

    public DateTimeOffset? StartedAt { get; init; }

    public DateTimeOffset? CompletedAt { get; init; }

    public string? Conclusion { get; init; }

    public IReadOnlyList<string>? Needs { get; init; }
}

/// <summary>A run's jobs, which the <c>ci-run</c> converter reads.</summary>
public sealed record CiRun(int Version, string Provider, IReadOnlyList<CiJob> Jobs)
{
    public string? Run { get; init; }

    public string? Url { get; init; }

    public int? Attempt { get; init; }

    public DateTimeOffset? CreatedAt { get; init; }
}

/// <summary>A CI host: what its variables mean, and how to read a run's jobs from it.</summary>
public abstract class CiHost(string name)
{
    /// <summary>The name used by <c>--host</c> and kept in records.</summary>
    public string Name { get; } = name;

    /// <summary>Whether the job runs on this host.</summary>
    public abstract bool Detects(Variables variables);

    public abstract CiContext Read(Variables variables);

    /// <summary>The run's jobs so far, or null when the host has no way to read them.</summary>
    public virtual Task<CiRun?> Jobs(CiContext context, Variables variables, HttpClient client) => Task.FromResult<CiRun?>(null);

    /// <summary>What reading the jobs needs, for a message when it is missing.</summary>
    public virtual string? JobsNeed => null;
}

/// <summary>How a check is shown on a commit.</summary>
public enum CheckState
{
    Success,

    /// <summary>Worth a look, and never a failure. A host without this state shows success.</summary>
    Neutral,
    Failure,
}

/// <summary>A code host: where a pull request's comment and check are written.</summary>
public abstract class CodeHost(string name)
{
    public string Name { get; } = name;

    /// <summary>The variables that hold a credential, the first that is set being used.</summary>
    public abstract IReadOnlyList<string> Tokens { get; }

    /// <summary>
    /// Writes the one comment: replaces Diffra's earlier comment, or adds one when <paramref name="create"/> is set.
    /// Returns its address when the host gives it, or null when nothing was written.
    /// </summary>
    public abstract Task<string?> Comment(CiContext context, Variables variables, HttpClient client, string body, bool create);

    /// <summary>The Authorization header git sends to this host, or null to use what the clone is set up with.</summary>
    public virtual string? GitAuthorization(Variables variables) => null;

    protected string? BasicFor(Variables variables, string user)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return variables.Any([.. Tokens]) is { } token ? Api.BasicValue(user, token) : null;
    }

    public abstract Task Check(CiContext context, Variables variables, HttpClient client, CheckState state, string title, string? link);

    protected string Token(Variables variables)
    {
        ArgumentNullException.ThrowIfNull(variables);
        return variables.Any([.. Tokens]) ?? throw new ApiException($"{Name} needs a credential in {string.Join(" or ", Tokens)}.");
    }

    protected static int Number(CiContext context) => context?.PullRequest ?? throw new ApiException("This run is not for a pull request.");

    protected static string Need(string? value, string what) => value ?? throw new ApiException($"The CI host does not say {what}.");
}
