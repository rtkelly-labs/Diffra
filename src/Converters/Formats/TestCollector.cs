using Diffra.Protocol;

namespace Diffra.Converters.Formats;

internal enum Outcome
{
    Skipped,
    Success,
    Error,
}

/// <summary>
/// Gathers test results as every test format gives them. A test that ran more than once is kept once, with its
/// worst outcome; the option <c>flaky: success</c> keeps its best, so a retry that passed counts as passed.
/// </summary>
internal sealed class TestCollector(ConverterContext context)
{
    private readonly bool retryPasses = context.Options.TryGetValue("flaky", out var flaky) && (flaky switch
    {
        "success" => true,
        "error" => false,
        _ => throw new ConverterException($"The option 'flaky' is 'error' or 'success', not '{flaky}'."),
    });

    private readonly Dictionary<string, Test> tests = new(StringComparer.Ordinal);

    private sealed record Test(Outcome Outcome, ExactDecimal? Duration, string? Kind, string? Text, int Occurrences);

    /// <summary>The key of a test from its class or suite and its name, which may already hold the class.</summary>
    public static string Name(string? group, string name, string separator = ".") =>
        string.IsNullOrWhiteSpace(group) || name.StartsWith(group + separator, StringComparison.Ordinal) ? name : group + separator + name;

    public void Passed(string name, ExactDecimal? duration) => Add(name, new Test(Outcome.Success, duration, null, null, 1));

    public void Failed(string name, ExactDecimal? duration, string kind, string? message) => Add(name, new Test(Outcome.Error, duration, kind, message, 1));

    public void Skipped(string name, string? reason) => Add(name, new Test(Outcome.Skipped, null, null, reason, 1));

    public void Write(DatasetBuilder output)
    {
        output.Empty("results");
        var total = ExactDecimal.Zero;
        foreach (var (name, test) in tests)
        {
            total += test.Duration ?? ExactDecimal.Zero;
            var tag = test.Outcome switch { Outcome.Success => "success", Outcome.Error => "error", _ => "skipped" };
            var text = string.IsNullOrWhiteSpace(test.Text) ? null : test.Text.Trim();
            output.Keyed(
                "results",
                name,
                [
                    ("tag", tag),
                    ("duration", test.Outcome == Outcome.Skipped ? null : test.Duration),
                    ("kind", test.Kind),
                    ("message", test.Outcome == Outcome.Error ? text : null),
                    ("reason", test.Outcome == Outcome.Skipped ? text : null),
                    ("occurrences", test.Occurrences > 1 ? test.Occurrences : null),
                ],
                (test.Outcome == Outcome.Error ? 1e30 : 0) + (test.Duration?.ToDouble() ?? 0));
        }

        output.Scalar("total", tests.Count);
        output.Scalar("succeeded", tests.Values.Count(test => test.Outcome == Outcome.Success));
        output.Scalar("failed", tests.Values.Count(test => test.Outcome == Outcome.Error));
        output.Scalar("skipped", tests.Values.Count(test => test.Outcome == Outcome.Skipped));
        output.Scalar("duration", total);
    }

    private void Add(string name, Test test)
    {
        if (!tests.TryGetValue(name, out var held))
        {
            tests[name] = test;
            return;
        }

        var kept = Rank(test.Outcome) > Rank(held.Outcome) ? test : held;
        var duration = held.Duration is null && test.Duration is null ? (ExactDecimal?)null : (held.Duration ?? ExactDecimal.Zero) + (test.Duration ?? ExactDecimal.Zero);
        tests[name] = kept with { Duration = duration, Occurrences = held.Occurrences + 1 };
    }

    private int Rank(Outcome outcome) => outcome switch
    {
        Outcome.Skipped => 0,
        Outcome.Success => retryPasses ? 2 : 1,
        _ => retryPasses ? 1 : 2,
    };
}

/// <summary>A converter for one test-result format.</summary>
internal abstract class TestFormat(string name, string reads) : FormatConverter(name, DatasetCatalog.TestResults, reads)
{
    protected sealed override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var tests = new TestCollector(context);
        foreach (var file in files)
        {
            Read(file, context, tests, output);
        }

        tests.Write(output);
    }

    protected abstract void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output);
}
