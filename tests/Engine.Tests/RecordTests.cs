using System.Text;
using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Engine.Tests;

/// <summary>The form a commit's record is kept in, and how values are written for people.</summary>
public static class RecordTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Records")
            .Test("a record reads back as it was written", RoundTrip)
            .Test("a record in a form this version does not know is refused", Refused)
            .Test("a result reads back as it was written", Result)
            .Test("the published examples are read", Examples)
            .Test("values are written in units people read", Values);
    }

    private static void RoundTrip()
    {
        var record = World.Record(2, ("size", World.Keyed("files", "ü/a.dll=1"))) with
        {
            Workflow = "ci.yml",
            Parents = [World.Commit(1)],
            Subject = "feat: add \"it\"",
            Branch = "main",
            RootFile = "abc",
            Tool = "1.0.0",
            Run = new RunInfo("github", "12", 2, "https://example.com/12"),
            Findings = [new MergeFinding(MergeFindingKind.NotCollected, "nothing")],
        };
        var bytes = record.ToJson();
        var read = CommitRecord.Parse(bytes);
        Check.Equal(Encoding.UTF8.GetString(bytes), Encoding.UTF8.GetString(read.ToJson()));
        Check.Equal(record.Run, read.Run);
        Check.Equal(MergeFindingKind.NotCollected, read.Findings.Single().Kind);
        Check.Equal(record.Time, read.Time);
    }

    private static void Refused()
    {
        string Problem(string json) => Check.Throws<InvalidDataException>(() => CommitRecord.Parse(Encoding.UTF8.GetBytes(json))).Message;
        var text = Encoding.UTF8.GetString(World.Record(2, ("n", "1")).ToJson());
        Check.Contains("record-v9", Problem(text.Replace("/record-v1", "/record-v9", StringComparison.Ordinal)));
        Check.Contains("another commit", Problem(text.Replace($"\"commit\":\"{World.Commit(2)}\",\"workflow\"", $"\"commit\":\"{World.Commit(3)}\",\"workflow\"", StringComparison.Ordinal)));
        Check.Contains("not valid", Problem("{"));
        Check.Contains("no valid commit", Problem(text.Replace("2026-01-01T02:00:00Z", "soon", StringComparison.Ordinal)));
    }

    private static void Result()
    {
        var world = new World("  size:\n    type: diffra/size@1\n    from: { files: 'x' }\n", "size: recommended");
        var data = World.Keyed("files", "a=90000", "b=1");
        var result = world.Run(
            World.Record(2, ("size", data)) with { Run = new RunInfo("github", "1", 1, null), Subject = "a <b>" },
            World.Record(1, ("size", World.Keyed("files", "a=100"))));
        var json = ResultJson.Write(result);
        Check.Contains("\"kind\": \"merge-base\"", json);
        Check.Contains("\"attention\": \"review\"", json);
        Check.Contains("a <b>", json);
        Check.Equal(json, ResultJson.Write(ResultJson.Read(Encoding.UTF8.GetBytes(json))));
        Check.Contains("does not read", Check.Throws<InvalidDataException>(() => ResultJson.Read("{}"u8)).Message);
        if (Environment.GetEnvironmentVariable("DIFFRA_TEST_OUTPUT") is { Length: > 0 } folder)
        {
            // The workflow checks these against the published schemas.
            File.WriteAllText(Path.Combine(folder, "result.json"), json);
            File.WriteAllBytes(Path.Combine(folder, "record.json"), World.Record(2, ("size", data)).ToJson());
        }
    }

    private static void Examples()
    {
        var folder = Path.Combine(TemporaryFolder.Repository(), "examples", "result");
        var record = CommitRecord.Parse(File.ReadAllBytes(Path.Combine(folder, "record.json")));
        var result = ResultJson.Read(File.ReadAllBytes(Path.Combine(folder, "result.json")));
        Check.Equal(record.Commit, result.Commit);
        Check.Equal(1, result.Findings.Count);
    }

    private static void Values()
    {
        string Text(MeasureKind kind, string value) => Show.Number(ExactDecimal.Parse(value), new FieldDefinition("f", kind));
        Check.Equal("0 B", Text(MeasureKind.Bytes, "0"));
        Check.Equal("1.5 KiB", Text(MeasureKind.Bytes, "1536"));
        Check.Equal("590 KiB", Text(MeasureKind.Bytes, "604160"));
        Check.Equal("1.23 ms", Text(MeasureKind.Duration, "1234567"));
        Check.Equal("2.5 min", Text(MeasureKind.Duration, "150000000000"));
        Check.Equal("81.4%", Text(MeasureKind.Ratio, "0.8142"));
        Check.Equal("1,234,567", Text(MeasureKind.Count, "1234567"));
        Check.Equal("0.00123", Text(MeasureKind.Decimal, "0.0012345"));
    }
}
