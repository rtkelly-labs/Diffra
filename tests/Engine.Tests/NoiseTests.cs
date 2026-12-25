using Diffra.Testing;

namespace Diffra.Engine.Tests;

/// <summary>Judging values that differ from run to run by their own history.</summary>
public static class NoiseTests
{
    private const string Rules = "  t:\n    type: duration\n    from: { value: given }\n    rules:\n      versus: { versus: { fail: { increase: { above: 10% } } } }\n      series: { series: { window: { commits: 20, maxAge: 30d }, minPoints: 5, detect: change-point, suggest: { factor: 2 }, needs-review: { increase: { above: 10% } } } }\n      recent: { series: { window: { commits: 20, maxAge: 4h }, minPoints: 5, needs-review: { increase: { above: 10% } } } }\n      mean: { series: { window: { commits: 5, maxAge: 30d }, minPoints: 5, reference: mean, needs-review: { increase: { above: 25% } } } }\n";

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Noise")
            .Test("too little history shows a value and does not judge it", TooLittle)
            .Test("a value inside the range of its history is quiet, however it compares", Inside)
            .Test("one run outside the range asks for review and never fails", Outside)
            .Test("a duration given in another unit is judged and shown as that long", GivenUnits)
            .Test("the window can be shortened by commits and by age, and use the mean", Windows)
            .Test("a shift that holds on the target branch needs action, and names the commit", Shift)
            .Test("a spike, and a shift on a pull request, do not", NoShift);
    }

    private static CommitRecord Time(int commit, long milliseconds) => World.Record(commit, ("t", (milliseconds * 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    // History is given oldest first, as it is read; the engine takes it newest first.
    private static CommitRecord[] History(params long[] values) => [.. values.Select((value, index) => Time(index + 1, value)).Reverse()];

    private static void TooLittle()
    {
        var result = new World(Rules, "t: series").Run(Time(9, 900), History(100, 101, 99, 100));
        Check.Equal(string.Empty, World.Lines(result));
        Check.Equal(1, result.Datasets[0].Waiting);
        Check.Contains("not judged", result.Datasets[0].Notes.Single());
    }

    private static void Inside()
    {
        Check.Equal(string.Empty, World.Lines(new World(Rules, "t: series").Run(Time(9, 140), History(100, 150, 100, 100, 100))));
        Check.Equal(string.Empty, World.Lines(new World(Rules, "t: versus", "settings: { history: { commits: 9, minPoints: 5 } }\n").Run(Time(9, 140), History(150, 100, 100, 100, 100))));
    }

    private static void Outside()
    {
        var finding = new World(Rules, "t: series").Run(Time(9, 200), History(100, 110, 100, 90, 100)).Findings.Single();
        Check.Equal("needs-review 100 ms → 200 ms (+100%)", $"{finding.Status} {finding.Summary}");
        Check.Contains("last 5 records: 90 ms to 110 ms", finding.Detail!);
        Check.Contains("threshold of 40 ms would be 2 times", finding.Detail!);
        Check.Equal(6, finding.History.Count);
        Check.Equal(World.Commit(9), finding.History[^1].Commit);
        var versus = new World(Rules, "t: versus", "settings: { history: { commits: 9, minPoints: 5 } }\n").Run(Time(9, 200), History(100, 110, 100, 90, 100));
        Check.Equal("needs-review: 100 ms → 200 ms (+100%)", World.Lines(versus));
    }

    private static void GivenUnits()
    {
        const string Root = "  t:\n    type: duration\n    from: { value: given }\n    rules: { r: { series: { window: { commits: 20, maxAge: 30d }, minPoints: 5, needs-review: { increase: { above: 50ms } } } } }\n";
        static CommitRecord Took(int commit, string value) => World.Of(commit, World.Entry(commit, "t", $"\"status\":\"recorded\",\"value\":{{{value}}}"));
        var history = new[] { Took(5, "\"value\":\"0.1\",\"unit\":\"s\""), Time(4, 100), Time(3, 100), Time(2, 100), Took(1, "\"value\":\"100000\",\"unit\":\"us\"") };
        Check.Equal("needs-review: 100 ms → 1.2 s (+1,100%)", World.Lines(new World(Root, "t: r").Run(Took(9, "\"value\":\"1200\",\"unit\":\"ms\""), history)));
        Check.Equal(string.Empty, World.Lines(new World(Root, "t: r").Run(Took(9, "\"value\":\"140\",\"unit\":\"ms\""), history)));
        Check.Equal("needs-review: 100 ms → 1.2 s (+1,100%)", World.Lines(new World(Root.Replace("    from", "    unit: ms\n    from", StringComparison.Ordinal), "t: r").Run(Took(9, "\"value\":\"1200\""), history.Select((_, index) => Took(5 - index, "\"value\":\"100\"")).ToArray())));
    }

    private static void Windows()
    {
        // The slow record is outside the last five commits, and outside the last four hours.
        var values = History(500, 100, 100, 100, 100, 100, 100);
        Check.Equal(string.Empty, World.Lines(new World(Rules, "t: series").Run(Time(8, 200), values)));
        Check.Equal("needs-review: 100 ms → 200 ms (+100%)", World.Lines(new World(Rules, "t: mean").Run(Time(8, 200), values)));
        Check.Equal(1, new World(Rules, "t: recent").Run(Time(8, 200), values).Datasets[0].Waiting);
        Check.Equal(string.Empty, World.Lines(new World(Rules, "t: mean").Run(Time(8, 149), History(100, 100, 100, 100, 200))));
    }

    private static void Shift()
    {
        var world = new World(Rules, "t: series");
        var finding = world.Run(true, Time(12, 150), History(100, 101, 99, 100, 102, 98, 100, 101, 150, 151, 149)).Findings.Single();
        Check.Equal("fail", finding.Status);
        Check.Equal(FindingKind.Shift, finding.Kind);
        Check.Contains("held for 4 recorded commits", finding.Detail!);
        Check.Contains($"since {World.Commit(9)[..7]}", finding.Detail!);
    }

    private static void NoShift()
    {
        var world = new World(Rules, "t: series");
        Check.Equal(string.Empty, World.Lines(world.Run(true, Time(12, 100), History(100, 101, 99, 100, 102, 98, 100, 101, 150, 151, 149))));
        Check.Equal("needs-review", world.Run(true, Time(12, 150), History(100, 101, 99, 100, 102, 98, 100, 101, 100, 100, 100)).Findings.Single().Status);
        Check.True(world.Run(false, Time(12, 170), History(100, 101, 99, 100, 102, 98, 100, 101, 150, 151, 149)).Findings.All(finding => finding.Status != "fail"), "a pull request is not blamed");
    }
}
