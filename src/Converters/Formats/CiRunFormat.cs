using System.Globalization;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// The provider-neutral run file (schemas/ci-run-v1.schema.json): one run's jobs, their times and what each
/// waits for. A provider writes it, since the core never calls a CI host.
/// </summary>
internal sealed class CiRunFormat() : FormatConverter("ci-run", DatasetCatalog.CiTiming, "Diffra's CI run file, which diffra-connect writes for each CI host")
{
    private const int MaximumJobs = 1000;

    private sealed record Job(string Id, string Name, DateTimeOffset? Created, DateTimeOffset? Started, DateTimeOffset? Finished, string? Conclusion, IReadOnlyList<string> Needs);

    protected override string? VersionOf(InputFile file)
    {
        using var document = Input.ParseJson(file);
        return document.RootElement.Text("version");
    }

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        if (files.Count != 1)
        {
            throw new ConverterException("A CI timing dataset reads one run file.");
        }

        using var document = Input.ParseJson(files[0]);
        var run = document.RootElement;
        if (run.Text("version") != "1")
        {
            throw new ConverterException($"'{files[0].Path}' is run file version '{run.Text("version")}'; version 1 is read.");
        }

        var jobs = run.Items("jobs").Select(Read).ToList();
        if (jobs.Count > MaximumJobs)
        {
            throw new ConverterException($"The run has {jobs.Count} jobs; at most {MaximumJobs} are read.");
        }

        var (path, execution) = LongestPath(jobs);
        var onPath = path.ToHashSet(StringComparer.Ordinal);
        output.Empty("jobs");
        foreach (var group in jobs.GroupBy(job => job.Name, StringComparer.Ordinal))
        {
            // Two jobs of one name are kept once, as the longer.
            var job = group.OrderByDescending(item => Between(item.Started, item.Finished)?.ToDouble() ?? 0).First();
            var ran = Between(job.Started, job.Finished);
            output.Keyed(
                "jobs",
                job.Name,
                [
                    ("queue", Between(job.Created, job.Started)),
                    ("execution", ran),
                    ("status", job.Finished is not null || job.Conclusion is not null ? "completed" : job.Started is not null ? "running" : "queued"),
                    ("conclusion", job.Conclusion),
                    ("needs", job.Needs.Count == 0 ? null : job.Needs),
                    ("occurrences", group.Count() > 1 ? group.Count() : null),
                ],
                (onPath.Contains(job.Id) ? 1e18 : 0) + (ran?.ToDouble() ?? 0));
        }

        var created = Time(run, "createdAt") ?? jobs.Select(job => job.Created).Min();
        output.Scalar("wait", Between(created, jobs.Select(job => job.Finished).Max()) ?? ExactDecimal.Zero);
        output.Scalar("queue", jobs.Select(job => Between(job.Created, job.Started) ?? ExactDecimal.Zero).Aggregate(ExactDecimal.Zero, (sum, value) => sum + value));
        output.Scalar("pathExecution", execution);
        output.Scalar("path", path);
        var attempt = Math.Max(1, run.Whole("attempt"));
        output.Scalar("attempt", attempt);
        output.Scalar("earlierAttempts", attempt - 1);
        output.Scalar("complete", jobs.TrueForAll(job => job.Finished is not null || job.Conclusion is not null) ? "true" : "false");
        if (attempt > 1)
        {
            output.Note($"This is attempt {attempt.ToString(CultureInfo.InvariantCulture)} of the run; earlier attempts are not measured.");
        }
    }

    private static Job Read(JsonElement job)
    {
        var name = job.Text("name") ?? throw new ConverterException("A job in the run file has no name.");
        return new Job(job.Text("id") ?? name, name, Time(job, "createdAt"), Time(job, "startedAt"), Time(job, "completedAt"), job.Text("conclusion"), [.. job.Items("needs").Select(need => need.ToString()).Order(StringComparer.Ordinal)]);
    }

    private static DateTimeOffset? Time(JsonElement element, string name) =>
        element.Text(name) is { Length: > 0 } text
            ? DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time : throw new ConverterException($"'{text}' is not a time.")
            : null;

    // Clocks differ between machines, so a job may seem to finish before it started; that is no time at all.
    private static ExactDecimal? Between(DateTimeOffset? from, DateTimeOffset? to) =>
        from is { } start && to is { } end ? ExactDecimal.From(Math.Max(0, (end - start).Ticks)) * ExactDecimal.From(100) : null;

    /// <summary>
    /// The chain of jobs whose execution adds up to most. Every leg of a matrix shares an id and counts once,
    /// as the time during which at least one of them ran.
    /// </summary>
    private static (List<string> Path, ExactDecimal Execution) LongestPath(List<Job> jobs)
    {
        var steps = jobs.GroupBy(job => job.Id, StringComparer.Ordinal).ToDictionary(
            group => group.Key,
            group => (Ran: Ran(group), Needs: group.SelectMany(job => job.Needs).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()),
            StringComparer.Ordinal);
        var best = new Dictionary<string, (ExactDecimal Total, string? Previous)>(StringComparer.Ordinal);
        var open = new HashSet<string>(StringComparer.Ordinal);

        (ExactDecimal Total, string? Previous) Visit(string id)
        {
            if (best.TryGetValue(id, out var known))
            {
                return known;
            }

            if (!open.Add(id))
            {
                throw new ConverterException($"The jobs wait for each other in a circle, through '{id}'.");
            }

            var before = ExactDecimal.Zero;
            string? previous = null;
            foreach (var need in steps[id].Needs.Where(steps.ContainsKey))
            {
                var total = Visit(need).Total;
                if (previous is null || total > before)
                {
                    (before, previous) = (total, need);
                }
            }

            open.Remove(id);
            return best[id] = (before + steps[id].Ran, previous);
        }

        string? last = null;
        foreach (var id in steps.Keys.Order(StringComparer.Ordinal))
        {
            if (last is null || Visit(id).Total > Visit(last).Total)
            {
                last = id;
                Visit(id);
            }
        }

        var path = new List<string>();
        for (var at = last; at is not null; at = best[at].Previous)
        {
            path.Insert(0, at);
        }

        return (path, last is null ? ExactDecimal.Zero : best[last].Total);
    }

    private static ExactDecimal Ran(IEnumerable<Job> legs)
    {
        long total = 0;
        DateTimeOffset? from = null, to = null;
        foreach (var leg in legs.Where(leg => leg.Started is not null && leg.Finished is not null).OrderBy(leg => leg.Started))
        {
            if (to is null || leg.Started > to)
            {
                total += to is null ? 0 : (to.Value - from!.Value).Ticks;
                (from, to) = (leg.Started, leg.Finished);
            }
            else if (leg.Finished > to)
            {
                to = leg.Finished;
            }
        }

        total += to is null ? 0 : Math.Max(0, (to.Value - from!.Value).Ticks);
        return ExactDecimal.From(total) * ExactDecimal.From(100);
    }
}
