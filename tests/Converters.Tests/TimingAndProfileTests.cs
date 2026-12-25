using System.IO.Compression;
using System.Text;
using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>CI timing and every profile format.</summary>
public static class TimingAndProfileTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("CiTiming")
            .Test("the longest path counts a matrix once, while any leg ran", LongestPath)
            .Test("a run still going is not complete", StillRunning)
            .Test("a circle and another version are rejected", CiRejects);
        suite.Group("Profiles")
            .Test("collapsed sums repeats and keeps spaces in frames", Collapsed)
            .Test("speedscope, sampled and evented", Speedscope)
            .Test("cpuprofile", CpuProfile)
            .Test("pprof, gzipped, with inlined frames", Pprof);
    }

    private static Reading Ci(string text) => Reading.Of(DatasetCatalog.CiTiming, "ci-run", text);

    private static void LongestPath()
    {
        var read = Ci("""
            {"version":1,"attempt":2,"createdAt":"2026-01-01T00:00:00Z","jobs":[
              {"id":"lint","name":"lint","createdAt":"2026-01-01T00:00:00Z","startedAt":"2026-01-01T00:00:05Z","completedAt":"2026-01-01T00:00:15Z","conclusion":"success"},
              {"id":"test","name":"test (a)","createdAt":"2026-01-01T00:00:15Z","startedAt":"2026-01-01T00:00:20Z","completedAt":"2026-01-01T00:01:20Z","conclusion":"success","needs":["lint"]},
              {"id":"test","name":"test (b)","createdAt":"2026-01-01T00:00:15Z","startedAt":"2026-01-01T00:00:30Z","completedAt":"2026-01-01T00:01:30Z","conclusion":"failure","needs":["lint"]},
              {"id":"docs","name":"docs","createdAt":"2026-01-01T00:00:00Z","startedAt":"2026-01-01T00:00:01Z","completedAt":"2026-01-01T00:01:01Z","conclusion":"success"},
              {"id":"off","name":"off","conclusion":"skipped","needs":["docs"]}]}
            """);
        Check.Equal("80000000000", read["pathExecution"]);
        Check.Equal("""["lint","test"]""", read["path"]);
        Check.Equal("90000000000", read["wait"]);
        Check.Equal("26000000000", read["queue"]);
        Check.Equal("60000000000", read["jobs/test (b)#execution"]);
        Check.Equal("""["lint"]""", read["jobs/test (b)#needs"]);
        Check.Equal("skipped", read["jobs/off#conclusion"]);
        Check.Equal("true", read["complete"]);
        Check.Equal("1", read["earlierAttempts"]);
        Check.Contains("attempt 2", read.Result.Notes.Single());
    }

    private static void StillRunning()
    {
        var read = Ci("""{"version":1,"jobs":[{"name":"a","createdAt":"2026-01-01T00:00:00Z","startedAt":"2026-01-01T00:00:01Z"},{"name":"b","createdAt":"2026-01-01T00:00:00Z"}]}""");
        Check.Equal("false", read["complete"]);
        Check.Equal("running", read["jobs/a#status"]);
        Check.Equal("queued", read["jobs/b#status"]);
        Check.Equal("0", read["pathExecution"]);
    }

    private static void CiRejects()
    {
        Check.Contains("in a circle", Ci("""{"version":1,"jobs":[{"name":"a","needs":["b"]},{"name":"b","needs":["a"]}]}""").Problem);
        Check.Contains("version '2'", Ci("""{"version":2,"jobs":[]}""").Problem);
    }

    private static Reading Profile(string converter, string text) => Reading.Of(DatasetCatalog.FlameGraph, converter, text);

    private static void Collapsed()
    {
        var read = Profile("collapsed", "main;a b 3\nmain;a b 2\nmain;c_[k] 1\n\n");
        Check.Equal("5", read["stacks/main;a b"]);
        Check.Equal("6", read["total"]);
        Check.Contains("line 1", Profile("collapsed", "main 1.5").Problem);
        Check.Contains("512", Profile("collapsed", string.Join(';', Enumerable.Repeat("f", 600)) + " 1").Problem);
        Check.Equal(1, Profile("collapsed", string.Join(';', Enumerable.Repeat("frame", 400)) + " 1").Keys("stacks").Count, "a long stack is shortened");
    }

    private static void Speedscope()
    {
        var read = Profile("speedscope", """
            {"shared":{"frames":[{"name":"main"},{"name":"a;b"}]},"profiles":[
              {"type":"sampled","samples":[[0],[0,1],[0,1]],"weights":[1,2,3]},
              {"type":"evented","events":[{"type":"O","frame":0,"at":0},{"type":"O","frame":1,"at":1},{"type":"C","frame":1,"at":1.5},{"type":"C","frame":0,"at":2}]}]}
            """);
        Check.Equal("505", read["stacks/main;a:b"]);
        Check.Equal("1501", read["stacks/main"]);
        Check.Contains("names frame 9", Profile("speedscope", """{"shared":{"frames":[]},"profiles":[{"type":"sampled","samples":[[9]]}]}""").Problem);
    }

    private static void CpuProfile()
    {
        var read = Profile("cpuprofile", """{"nodes":[{"id":1,"callFrame":{"functionName":"(root)"},"children":[2]},{"id":2,"callFrame":{"functionName":""}}],"samples":[2,2,1]}""");
        Check.Equal("2", read["stacks/(root);(anonymous)"]);
        Check.Contains("their own parents", Profile("cpuprofile", """{"nodes":[{"id":1,"callFrame":{"functionName":"a"},"children":[1]}],"samples":[1]}""").Problem);
    }

    private static void Pprof()
    {
        byte[] Field(int number, params byte[] body) => [(byte)((number << 3) | 2), (byte)body.Length, .. body];
        byte[] Number(int number, byte value) => [(byte)(number << 3), value];
        byte[] Text(string value) => Field(6, Encoding.UTF8.GetBytes(value));
        byte[] profile =
        [
            .. Field(1, Number(1, 0)), .. Field(1, Number(1, 0)),
            .. Field(2, [.. Field(1, 2, 1), .. Field(2, 1, 50)]),
            .. Field(4, [.. Number(1, 1), .. Field(4, Number(1, 1))]),
            .. Field(4, [.. Number(1, 2), .. Field(4, Number(1, 3)), .. Field(4, Number(1, 2))]),
            .. Field(5, [.. Number(1, 1), .. Number(2, 1)]), .. Field(5, [.. Number(1, 2), .. Number(2, 2)]), .. Field(5, [.. Number(1, 3), .. Number(2, 3)]),
            .. Text(string.Empty), .. Text("main"), .. Text("caller"), .. Text("inlined"),
        ];
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(profile);
        }

        Reading Read(byte[] bytes, string? sample = null) => new(ConverterRegistry.Find(DatasetCatalog.FlameGraph, "pprof")!.Convert(
            [new InputFile("cpu.pprof", bytes)], new ConverterContext { Options = sample is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["sample"] = sample } }));
        Check.Equal("50", Read(stream.ToArray())["stacks/main;caller;inlined"]);
        Check.Equal("1", Read(profile, "0")["total"]);
        Check.True(Read([1, 2, 3]).Result.Data is null, "other bytes are rejected");
    }
}
