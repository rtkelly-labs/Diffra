using System.Text.Json;

namespace Diffra.Protocol.Tests;

/// <summary>
/// Checks record entries: the validator accepts every example in <c>examples/record/</c> and rejects
/// every file in <c>examples/record/invalid/</c>, the entries file appends and reads whole lines,
/// and the merge follows the proposed rules in <c>docs/record.md</c>.
/// </summary>
public static class RecordEntryTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private const string OtherCommit = "89abcdef0123456789abcdef0123456789abcdef";

    public static void RunAll()
    {
        AcceptsTheExamples();
        RejectsTheInvalidExamples();
        ReadsAnEntry();
        ReportsInvalidJson();
        CountsLengthsInCodePoints();
        MatchesTheSchemasPatternEngine();
        ReadsPastBadBytes();
        NamesEntriesFiles();
        AppendsAndReadsEntriesFiles();
        RefusesToAppendAnInvalidEntry();
        AppendsUnlessConflicting();
        ReportsAnEntryForAnotherCommit();
        KeepsOnlyTheLatestAttempt();
        AppliesReplaceWithinAJob();
        KeepsIdenticalEntriesOnceFromTheFirstJob();
        ReportsDifferentValuesWithoutChoosing();
        ReportsRecordedAgainstSkipped();
        ReportsValueAgainstData();
        ReportsValueAgainstDataPastAConflict();
        ReportsDatasetConflictsPastAConflictWithinAJob();
        ReportsEveryStatusAndEveryJob();
        GivesTheSameResultInAnyOrder();
        ReportsWhatWasNotCollected();
        ReportsRequiredDatasetsWhoseCollectionFailed();
        MatchesAPlanOnTheListedDimensions();
        KeepsRejectedEntriesOutOfConflicts();
        ComparesNumbersAtTheEdgeOfTheExponentRange();
        Console.WriteLine("PASS record entries, entries files and the merge");
    }

    private static void AcceptsTheExamples()
    {
        var files = Directory.GetFiles(Path.Combine(FindRepositoryRoot(), "examples", "record"), "*.json");
        Equal(true, files.Length >= 8);
        foreach (var file in files)
        {
            var problems = RecordEntries.Validate(File.ReadAllText(file));
            if (problems.Count != 0)
            {
                throw new InvalidOperationException($"{Path.GetFileName(file)} should be valid, but: {string.Join(" ", problems)}");
            }
        }
    }

    private static void RejectsTheInvalidExamples()
    {
        var files = Directory.GetFiles(Path.Combine(FindRepositoryRoot(), "examples", "record", "invalid"), "*.json");
        Equal(true, files.Length >= 33);
        foreach (var file in files)
        {
            if (RecordEntries.Validate(File.ReadAllText(file)).Count == 0)
            {
                throw new InvalidOperationException($"{Path.GetFileName(file)} should be invalid.");
            }
        }
    }

    private static void ReadsAnEntry()
    {
        var entry = RecordEntries.Parse(File.ReadAllText(Path.Combine(FindRepositoryRoot(), "examples", "record", "from-file.json")));
        Equal("main", entry.Project);
        Equal("tests", entry.Dataset);
        Equal("test (linux)", entry.JobName);
        Equal(1, entry.Attempt);
        Equal("linux", entry.Dimensions["os"]);
        Equal(EntryStatus.Recorded, entry.Status);
        Equal(true, entry.Data.HasValue);
        Equal(false, entry.Json.Contains('\n', StringComparison.Ordinal));

        var keyed = RecordEntries.Parse(Entry("pack", 1, value: "12.5", unit: "ms", key: "Suite.Case"));
        Equal(new EntryValue("12.5", "ms"), keyed.Value);
        Equal("Suite.Case", keyed.Key);
        Throws<JsonException>(() => RecordEntries.Parse("{}"));
    }

    private static void ReportsInvalidJson()
    {
        Equal(1, RecordEntries.Validate("{").Count);
        Equal(1, RecordEntries.Validate("[]").Count);
        var duplicate = Entry("pack", 1, value: "1").Replace("\"status\"", "\"project\":\"main\",\"status\"", StringComparison.Ordinal);
        Equal(1, RecordEntries.Validate(duplicate).Count);
        var unknown = Entry("pack", 1, value: "1").Replace("\"status\"", "\"extra\":1,\"status\"", StringComparison.Ordinal);
        Equal(true, RecordEntries.Validate(unknown).Any(problem => problem.Contains("'extra'", StringComparison.Ordinal)));
    }

    private static void CountsLengthsInCodePoints()
    {
        // 200 emoji are 400 UTF-16 units but 200 code points, which the schema allows.
        var name = string.Concat(Enumerable.Repeat("😀", 200));
        Equal(0, RecordEntries.Validate(Entry(name, 1, value: "1")).Count);
        Equal(1, RecordEntries.Validate(Entry(name + "x", 1, value: "1")).Count);
    }

    // The schema's patterns are ECMA-262, where $ does not match before a final line break and \s
    // includes U+FEFF but not U+0085. CI's schema validator uses Python's engine, which differs on
    // both, so these cases are checked here rather than as files in examples/record/invalid/.
    private static void MatchesTheSchemasPatternEngine()
    {
        Equal(true, RecordEntries.Validate(Entry("build\n", 1, value: "1")).Count > 0);
        Equal(true, RecordEntries.Validate(Entry("pack", 1, value: "12\n")).Count > 0);
        Equal(true, RecordEntries.Validate(Entry("pack", 1, value: "1", key: "\ufeffSuite.Case")).Count > 0);
        Equal(0, RecordEntries.Validate(Entry("pack", 1, value: "1", key: "Suite.Case\u0085")).Count);
        Equal(false, RecordEntries.IsSafeSourcePath("a/b\n"));

        var whole = Entry("pack", 1, value: "1").Replace("\"attempt\":1", "\"attempt\":1.0", StringComparison.Ordinal);
        Equal(0, RecordEntries.Validate(whole).Count);
        Equal(1, RecordEntries.Parse(whole).Attempt);
        var huge = Entry("pack", 1, value: "1").Replace("\"attempt\":1", "\"attempt\":2147483648", StringComparison.Ordinal);
        Equal(1, RecordEntries.Validate(huge).Count);
        var fraction = Entry("pack", 1, value: "1").Replace("\"attempt\":1", "\"attempt\":1.5", StringComparison.Ordinal);
        Equal(1, RecordEntries.Validate(fraction).Count);

        // A whole number is one however it is spelt, and a number that only rounds to one is not.
        foreach (var (token, expected) in new[] { ("1e0", 1), ("10e-1", 1), ("0.2E+1", 2), ("2147483647.0", int.MaxValue), ("1000000000000000000000000000000000000000e-39", 1), ("1e00000000000000000000000", 1) })
        {
            var spelt = Entry("pack", 1, value: "1").Replace("\"attempt\":1", $"\"attempt\":{token}", StringComparison.Ordinal);
            Equal(0, RecordEntries.Validate(spelt).Count);
            Equal(expected, RecordEntries.Parse(spelt).Attempt);
        }

        foreach (var token in new[]
        {
            "1.0000000000000000000000000000000001", "0.9999999999999999999999999999999999", "2147483647.0000000000000000000000000000001",
            "2147483646.99999999999999999999999999999", "0", "-0", "-1", "0.0", "1e10", "1e400", "1e-400", "1e99999999999999999999",
        })
        {
            var rounded = Entry("pack", 1, value: "1").Replace("\"attempt\":1", $"\"attempt\":{token}", StringComparison.Ordinal);
            Equal(1, RecordEntries.Validate(rounded).Count);
        }

        var deep = string.Concat(Enumerable.Repeat("[", 200)) + string.Concat(Enumerable.Repeat("]", 200));
        Equal(0, RecordEntries.Validate(DataEntry("test", deep)).Count);
        var tooDeep = string.Concat(Enumerable.Repeat("[", 300)) + string.Concat(Enumerable.Repeat("]", 300));
        Equal(1, RecordEntries.Validate(DataEntry("test", tooDeep)).Count);

        var loneSurrogate = Entry("lint", 1, status: "skipped").Replace("Not run on this platform.", "\\ud800", StringComparison.Ordinal);
        Equal(1, RecordEntries.Validate(loneSurrogate).Count);
        Equal(1, RecordEntries.Validate(Entry("pack", 1, value: "1").Replace("pack", "pa\ud800ck", StringComparison.Ordinal)).Count);
    }

    private static void ReadsPastBadBytes()
    {
        var path = TempFile();
        try
        {
            File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, 0xFF, (byte)'\n']);
            EntriesFile.Append(path, Entry("pack", 1, value: "1"));
            File.AppendAllText(path, Entry("lint", 1, status: "skipped").Replace("Not run on this platform.", "\\udc00", StringComparison.Ordinal) + "\n");
            EntriesFile.Append(path, Entry("pack", 1, value: "1", dataset: "warnings"));
            var content = EntriesFile.Read(path);
            Equal(2, content.Entries.Count);
            Equal(2, content.Problems.Count);
            Equal(true, content.Problems[0].StartsWith("Line 1:", StringComparison.Ordinal));
            Equal(true, content.Problems[1].StartsWith("Line 3:", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void NamesEntriesFiles()
    {
        var name = EntriesFile.FileName("test (linux)", 2);
        Equal(name, EntriesFile.FileName("test (linux)", 2));
        Equal(true, name.StartsWith("test-linux.2.", StringComparison.Ordinal) && name.EndsWith(".jsonl", StringComparison.Ordinal));
        if (EntriesFile.FileName("a/b", 1) == EntriesFile.FileName("a:b", 1))
        {
            throw new InvalidOperationException("Names that sanitise alike must not collide.");
        }

        Equal(true, EntriesFile.FileName("../..", 1).StartsWith("job.1.", StringComparison.Ordinal));
        Equal(true, EntriesFile.FileName(new string('x', 500), 1).Length < 100);
        Throws<ArgumentOutOfRangeException>(() => EntriesFile.FileName("pack", 0));
    }

    private static void AppendsAndReadsEntriesFiles()
    {
        var path = TempFile();
        try
        {
            EntriesFile.Append(path, Entry("pack", 1, value: "1"));
            File.AppendAllText(path, "not json\n");
            EntriesFile.Append(path, Entry("pack", 1, value: "2", replaces: true));
            var content = EntriesFile.Read(path);
            Equal(2, content.Entries.Count);
            Equal("2", content.Entries[1].Value!.Value);
            Equal(1, content.Problems.Count);
            Equal(true, content.Problems[0].StartsWith("Line 2:", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void RefusesToAppendAnInvalidEntry()
    {
        var path = TempFile();
        try
        {
            EntriesFile.Append(path, Entry("pack", 1, value: "1"));
            var before = File.ReadAllText(path);
            Throws<JsonException>(() => EntriesFile.Append(path, Entry("pack", 1, value: "1.50")));
            Equal(before, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AppendsUnlessConflicting()
    {
        var path = TempFile();
        try
        {
            var asked = new List<string>();
            string Rejection(RecordEntry held)
            {
                asked.Add(held.Value!.Value);
                var rejected = System.Text.Json.Nodes.JsonNode.Parse(Entry("pack", 1, status: "rejected"))!.AsObject();
                rejected["input"] = new System.Text.Json.Nodes.JsonObject { ["value"] = "2" };
                rejected["problems"] = new System.Text.Json.Nodes.JsonArray("Already recorded.");
                return rejected.ToJsonString();
            }

            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "1"), Rejection));
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "1"), Rejection));
            Equal(false, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "2"), Rejection));
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "2", replaces: true), Rejection));
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "2"), Rejection));
            Equal(false, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "1"), Rejection));
            Equal("1,2", string.Join(",", asked));

            // Only the same job, attempt, commit and identity conflict.
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 2, value: "3"), Rejection));
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("test", 1, value: "3"), Rejection));
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "3", dimension: "linux"), Rejection));
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "3", commit: new string('b', 40)), Rejection));
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "3", dataset: "warnings"), Rejection));
            Equal(false, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "3", unit: "KiB"), Rejection));
            Equal("1,2,2", string.Join(",", asked));

            var content = EntriesFile.Read(path);
            Equal(0, content.Problems.Count);
            Equal(
                "recorded,recorded,rejected,recorded,recorded,rejected,recorded,recorded,recorded,recorded,recorded,rejected",
                string.Join(",", content.Entries.Select(entry => entry.Status.ToString().ToLowerInvariant())));

            // A skipped entry is never checked, and an invalid entry leaves the file as it was.
            Equal(true, EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, status: "skipped"), Rejection));
            var before = File.ReadAllText(path);
            Throws<JsonException>(() => EntriesFile.AppendUnlessConflicting(path, Entry("pack", 1, value: "1.50"), Rejection));
            Equal(before, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void ReportsAnEntryForAnotherCommit()
    {
        var result = Merge(
            Entry("pack", 1, value: "1"),
            Entry("test", 1, value: "1", dataset: "warnings", commit: OtherCommit));
        Equal(1, result.Entries.Count);
        Equal("packageSize", result.Entries[0].Dataset);
        Equal(MergeFindingKind.OtherCommit, Single(result.Findings).Kind);
    }

    private static void KeepsOnlyTheLatestAttempt()
    {
        var result = Merge(
            Entry("pack", 1, value: "1"),
            Entry("pack", 1, value: "5", dataset: "warnings"),
            Entry("pack", 10, value: "2"),
            Entry("pack", 2, value: "3"));
        Equal(1, result.Entries.Count);
        Equal("2", result.Entries[0].Value!.Value);
        Equal("pack attempt 1,pack attempt 2", string.Join(",", result.SupersededAttempts));
        Equal(0, result.Findings.Count);
    }

    private static void AppliesReplaceWithinAJob()
    {
        var replaced = Merge(Entry("pack", 1, value: "1"), Entry("pack", 1, value: "2", replaces: true));
        Equal("2", Single(replaced.Entries).Value!.Value);
        Equal(0, replaced.Findings.Count);

        var unreplaced = Merge(Entry("pack", 1, value: "1"), Entry("pack", 1, value: "2"), Entry("other", 1, value: "1"));
        Equal(MergeFindingKind.Conflict, Single(unreplaced.Findings).Kind);
        Equal(0, unreplaced.Entries.Count);
    }

    private static void KeepsIdenticalEntriesOnceFromTheFirstJob()
    {
        var result = Merge(
            Entry("pack-b", 1, value: "1"),
            Entry("pack-a", 1, value: "1"),
            Entry("pack-a", 1, value: "1"),
            Entry("lint-b", 1, dataset: "warnings", status: "skipped"),
            Entry("lint-a", 1, dataset: "warnings", status: "skipped"));
        Equal(2, result.Entries.Count);
        Equal(0, result.Findings.Count);
        Equal("pack-a", result.Entries.Single(entry => entry.Dataset == "packageSize").JobName);
        Equal("lint-a", result.Entries.Single(entry => entry.Dataset == "warnings").JobName);

        var data = Merge(
            DataEntry("test-b", "{\"b\":1,\"a\":[1,2]}"),
            DataEntry("test-a", "{\"a\":[1,2],\"b\":1}"));
        Equal("test-a", Single(data.Entries).JobName);
        Equal(0, data.Findings.Count);
    }

    private static void ReportsDifferentValuesWithoutChoosing()
    {
        var result = Merge(Entry("pack-a", 1, value: "1"), Entry("pack-b", 1, value: "2"), Entry("pack-c", 1, value: "1"));
        Equal(0, result.Entries.Count);
        var finding = Single(result.Findings);
        Equal(MergeFindingKind.Conflict, finding.Kind);
        Equal("main/packageSize has 2 different values across jobs 'pack-a', 'pack-b' and 'pack-c'.", finding.Message);

        var dimensions = Merge(
            Entry("test-linux", 1, value: "1", dimension: "linux"),
            Entry("test-windows", 1, value: "2", dimension: "windows"));
        Equal(2, dimensions.Entries.Count);
        Equal(0, dimensions.Findings.Count);
    }

    private static void ReportsRecordedAgainstSkipped()
    {
        var result = Merge(Entry("pack", 1, value: "1"), Entry("other", 1, status: "failed"));
        Equal(0, result.Entries.Count);
        Equal(MergeFindingKind.StatusConflict, Single(result.Findings).Kind);

        // A skipped entry has no key, so it conflicts with every keyed value of its dataset.
        var keyed = Merge(
            Entry("pack", 1, value: "1", dataset: "tests", key: "Suite.Case"),
            Entry("pack", 1, value: "2", dataset: "tests", key: "Suite.Other"),
            Entry("test", 1, dataset: "tests", status: "skipped"));
        Equal(0, keyed.Entries.Count);
        Equal(MergeFindingKind.StatusConflict, Single(keyed.Findings).Kind);
    }

    private static void ReportsValueAgainstData()
    {
        var result = Merge(
            Entry("pack", 1, value: "1", dataset: "tests", key: "Suite.Case"),
            DataEntry("test", "{\"a\":1}"));
        Equal(0, result.Entries.Count);
        Equal(MergeFindingKind.ValueAndData, Single(result.Findings).Kind);
    }

    private static void ReportsValueAgainstDataPastAConflict()
    {
        var keyless = Merge(Entry("pack", 1, value: "1", dataset: "tests"), DataEntry("test", "{\"a\":1}"));
        Equal(0, keyless.Entries.Count);
        Equal(MergeFindingKind.ValueAndData, Single(keyless.Findings).Kind);

        var skipped = Merge(
            Entry("pack", 1, value: "1", dataset: "tests"),
            DataEntry("test", "{\"a\":1}"),
            Entry("lint", 1, dataset: "tests", status: "skipped"));
        Equal(0, skipped.Entries.Count);
        Equal("StatusConflict,ValueAndData", string.Join(",", skipped.Findings.Select(finding => finding.Kind)));

        var twoFiles = Merge(
            Entry("a", 1, value: "1", dataset: "tests"),
            DataEntry("b", "{\"a\":1}"),
            DataEntry("c", "{\"a\":2}"));
        Equal(0, twoFiles.Entries.Count);
        Equal("Conflict,ValueAndData", string.Join(",", twoFiles.Findings.Select(finding => finding.Kind)));
        Equal(true, twoFiles.Findings[0].Message.Contains("'b' and 'c'", StringComparison.Ordinal));

        var twoValues = Merge(
            DataEntry("a", "{\"a\":1}"),
            Entry("b", 1, value: "1", dataset: "tests"),
            Entry("c", 1, value: "2", dataset: "tests"));
        Equal(0, twoValues.Entries.Count);
        Equal("Conflict,ValueAndData", string.Join(",", twoValues.Findings.Select(finding => finding.Kind)));

        var conflicted = Merge(
            Entry("pack-a", 1, value: "1", dataset: "tests", key: "Suite.Case"),
            Entry("pack-b", 1, value: "2", dataset: "tests", key: "Suite.Case"),
            DataEntry("test-c", "{\"a\":1}"));
        Equal(0, conflicted.Entries.Count);
        Equal("Conflict,ValueAndData", string.Join(",", conflicted.Findings.Select(finding => finding.Kind)));
    }

    private static void ReportsDatasetConflictsPastAConflictWithinAJob()
    {
        // Two differing lines in one job (a hand-edited file) must not hide the dataset's other conflicts.
        string[] lines =
        [
            Entry("a", 1, value: "1", dataset: "tests"),
            Entry("a", 1, dataset: "tests", status: "failed"),
            Entry("b", 1, value: "2", dataset: "tests", key: "K"),
        ];
        foreach (var order in new[] { lines, lines.Reverse().ToArray() })
        {
            var result = Merge(order);
            Equal(0, result.Entries.Count);
            Equal("Conflict,StatusConflict", string.Join(",", result.Findings.Select(finding => finding.Kind)));
        }

        var valueAndData = Merge(
            Entry("a", 1, value: "1", dataset: "tests"),
            DataEntry("a", "{\"a\":1}"),
            Entry("b", 1, value: "2", dataset: "tests", key: "K"));
        Equal(0, valueAndData.Entries.Count);
        Equal(true, valueAndData.Findings.Any(finding => finding.Kind == MergeFindingKind.ValueAndData));

        // A conflict within job 'a' still lets the disagreement between 'b' and 'c' be reported.
        var across = Merge(
            Entry("a", 1, value: "1", dataset: "tests", key: "K"),
            Entry("a", 1, value: "2", dataset: "tests", key: "K"),
            Entry("b", 1, value: "3", dataset: "tests", key: "K"),
            Entry("c", 1, value: "4", dataset: "tests", key: "K"));
        Equal(0, across.Entries.Count);
        Equal("Conflict,Conflict", string.Join(",", across.Findings.Select(finding => finding.Kind)));
    }

    private static void ReportsEveryStatusAndEveryJob()
    {
        var skippedAndFailed = Merge(Entry("a", 1, status: "skipped"), Entry("b", 1, status: "failed"));
        Equal(0, skippedAndFailed.Entries.Count);
        Equal(MergeFindingKind.StatusConflict, Single(skippedAndFailed.Findings).Kind);

        var sameJob = Merge(Entry("a", 1, value: "1", dataset: "tests", key: "K"), Entry("a", 1, dataset: "tests", status: "skipped"));
        Equal(0, sameJob.Entries.Count);
        Equal(MergeFindingKind.StatusConflict, Single(sameJob.Findings).Kind);

        var three = Merge(Entry("a", 1, value: "1"), Entry("b", 1, status: "skipped"), Entry("c", 1, status: "failed"), Entry("d", 1, status: "failed"));
        Equal("main/packageSize is recorded in job 'a'; skipped in job 'b'; failed in jobs 'c' and 'd'.", Single(three.Findings).Message);

        var values = Merge(Entry("a", 1, value: "1"), Entry("b", 1, value: "2"), Entry("c", 1, value: "3"), Entry("d", 1, value: "1"));
        Equal("main/packageSize has 3 different values across jobs 'a', 'b', 'c' and 'd'.", Single(values.Findings).Message);

        // Different statuses under different dimension values are not a conflict.
        var dimensions = Merge(Entry("a", 1, value: "1", dimension: "linux"), Entry("b", 1, status: "skipped", dimension: "windows"));
        Equal(2, dimensions.Entries.Count);
        Equal(0, dimensions.Findings.Count);
    }

    private static void GivesTheSameResultInAnyOrder()
    {
        string[] lines =
        [
            Entry("a", 1, value: "1", dataset: "tests"),
            Entry("a", 1, dataset: "tests", status: "failed"),
            Entry("b", 1, value: "2", dataset: "tests", key: "K"),
            Entry("c", 1, value: "5"),
            Entry("d", 1, value: "5"),
            Entry("d", 2, value: "6"),
            Entry("e", 1, status: "skipped", dimension: "linux"),
            DataEntry("f", "{\"a\":1}"),
        ];
        var expected = Describe(Merge(lines));
        var random = new Random(7);
        for (var round = 0; round < 20; round++)
        {
            Equal(expected, Describe(Merge([.. lines.OrderBy(_ => random.Next())])));
        }

        static string Describe(MergeResult result) =>
            string.Join("|", result.Entries.Select(entry => entry.Json))
            + "#" + string.Join("|", result.Findings.Select(finding => finding.Message))
            + "#" + string.Join("|", result.SupersededAttempts);
    }

    private static void ReportsWhatWasNotCollected()
    {
        var linux = new Dictionary<string, string>(StringComparer.Ordinal) { ["os"] = "linux" };
        var windows = new Dictionary<string, string>(StringComparer.Ordinal) { ["os"] = "windows" };
        var none = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = EntryMerge.Merge(
            Commit,
            [
                RecordEntries.Parse(Entry("test-linux", 1, value: "1", dimension: "linux")),
                RecordEntries.Parse(Entry("lint", 1, dataset: "warnings", status: "skipped")),
                RecordEntries.Parse(Rejected("size", "coverage")),
            ],
            [
                new ExpectedEntry("main", "packageSize", linux),
                new ExpectedEntry("main", "packageSize", windows),
                new ExpectedEntry("main", "warnings", none),
                new ExpectedEntry("main", "coverage", none),
            ]);
        var missing = result.Findings.Where(finding => finding.Kind == MergeFindingKind.NotCollected).Select(finding => finding.Message).ToList();
        Equal(2, missing.Count);
        Equal("main/coverage was not collected.", missing[0]);
        Equal("main/packageSize (os=windows) was not collected.", missing[1]);
    }

    // A planned value with any failed entry is a failed collection, not a missing one, whatever
    // other jobs or entries say and in any order; skipped is collected.
    private static void ReportsRequiredDatasetsWhoseCollectionFailed()
    {
        var linux = new Dictionary<string, string>(StringComparer.Ordinal) { ["os"] = "linux" };
        var windows = new Dictionary<string, string>(StringComparer.Ordinal) { ["os"] = "windows" };
        var none = System.Collections.ObjectModel.ReadOnlyDictionary<string, string>.Empty;
        var result = EntryMerge.Merge(
            Commit,
            [
                RecordEntries.Parse(Entry("test-linux", 1, status: "failed", dimension: "linux")),
                RecordEntries.Parse(Entry("test-windows", 1, value: "1", dimension: "windows")),
                RecordEntries.Parse(Entry("other-windows", 1, status: "failed", dimension: "windows")),
                RecordEntries.Parse(Entry("lint", 1, dataset: "warnings", status: "skipped")),
                RecordEntries.Parse(Entry("cover", 1, dataset: "coverage", status: "failed")),
            ],
            [
                new ExpectedEntry("main", "packageSize", linux),
                new ExpectedEntry("main", "packageSize", windows),
                new ExpectedEntry("main", "warnings", none),
                new ExpectedEntry("main", "coverage", none),
            ]);
        var failed = result.Findings.Where(finding => finding.Kind == MergeFindingKind.CollectionFailed).Select(finding => finding.Message).ToList();
        Equal(3, failed.Count);
        Equal("main/coverage was recorded as failed in job 'cover'.", failed[0]);
        Equal("main/packageSize (os=linux) was recorded as failed in job 'test-linux'.", failed[1]);
        Equal("main/packageSize (os=windows) was recorded as failed in job 'other-windows'.", failed[2]);
        Equal(false, result.Findings.Any(finding => finding.Kind == MergeFindingKind.NotCollected));
        Equal(true, result.Findings.Any(finding => finding.Kind == MergeFindingKind.StatusConflict));

        // Within one job, failed then recorded and recorded then failed give the same findings.
        ExpectedEntry[] plan = [new("main", "warnings", none)];
        var failedFirst = EntryMerge.Merge(Commit, [RecordEntries.Parse(Entry("a", 1, dataset: "warnings", status: "failed")), RecordEntries.Parse(Entry("a", 1, dataset: "warnings", value: "3"))], plan);
        var failedLast = EntryMerge.Merge(Commit, [RecordEntries.Parse(Entry("a", 1, dataset: "warnings", value: "3")), RecordEntries.Parse(Entry("a", 1, dataset: "warnings", status: "failed"))], plan);
        Equal(string.Join("|", failedFirst.Findings.Select(finding => finding.Kind)), string.Join("|", failedLast.Findings.Select(finding => finding.Kind)));
        Equal(true, failedFirst.Findings.Any(finding => finding.Kind == MergeFindingKind.CollectionFailed));

        // Failed in one job and skipped in another still broke; a later attempt that recorded it does not.
        var withSkip = EntryMerge.Merge(Commit, [RecordEntries.Parse(Entry("a", 1, dataset: "warnings", status: "failed")), RecordEntries.Parse(Entry("b", 1, dataset: "warnings", status: "skipped"))], plan);
        Equal(true, withSkip.Findings.Any(finding => finding.Kind == MergeFindingKind.CollectionFailed));
        var retried = EntryMerge.Merge(Commit, [RecordEntries.Parse(Entry("a", 1, dataset: "warnings", status: "failed")), RecordEntries.Parse(Entry("a", 2, dataset: "warnings", value: "3"))], plan);
        Equal(false, retried.Findings.Any(finding => finding.Kind == MergeFindingKind.CollectionFailed));
    }

    // A dataset stratified by an observed dimension is planned by its listed dimensions only.
    private static void MatchesAPlanOnTheListedDimensions()
    {
        var observed = RecordEntries.Parse(Entry("test-linux", 1, value: "1").Replace(
            "\"dataset\":\"packageSize\",",
            "\"dataset\":\"packageSize\",\"dimensions\":{\"os\":\"linux\",\"runner\":\"r1\"},",
            StringComparison.Ordinal));
        Equal("r1", observed.Dimensions["runner"]);
        var result = EntryMerge.Merge(
            Commit,
            [observed],
            [
                new ExpectedEntry("main", "packageSize", new Dictionary<string, string>(StringComparer.Ordinal) { ["os"] = "linux" }),
                new ExpectedEntry("main", "packageSize", new Dictionary<string, string>(StringComparer.Ordinal)),
                new ExpectedEntry("main", "packageSize", new Dictionary<string, string>(StringComparer.Ordinal) { ["os"] = "windows" }),
                new ExpectedEntry("main", "packageSize", new Dictionary<string, string>(StringComparer.Ordinal) { ["runner"] = "r2" }),
                new ExpectedEntry("other", "packageSize", new Dictionary<string, string>(StringComparer.Ordinal)),
            ]);
        Equal(
            "main/packageSize (os=windows) was not collected.|main/packageSize (runner=r2) was not collected.|other/packageSize was not collected.",
            string.Join("|", result.Findings.Select(finding => finding.Message)));
    }

    private static void KeepsRejectedEntriesOutOfConflicts()
    {
        var result = Merge(
            Entry("pack", 1, value: "1"),
            Rejected("pack-b", "packageSize"),
            Rejected("pack-b", "packageSize"));
        Equal(2, result.Entries.Count);
        Equal(EntryStatus.Recorded, result.Entries[0].Status);
        Equal(EntryStatus.Rejected, result.Entries[1].Status);

        // The rejection is reported once, and no conflict is.
        Equal(MergeFindingKind.Rejected, Single(result.Findings).Kind);
    }

    private static MergeResult Merge(params string[] entries) =>
        EntryMerge.Merge(Commit, entries.Select(RecordEntries.Parse), []);

    private static string Entry(
        string job,
        int attempt,
        string? value = null,
        string? unit = null,
        string dataset = "packageSize",
        string status = "recorded",
        string? key = null,
        string? dimension = null,
        bool replaces = false,
        string commit = Commit)
    {
        var fields = new Dictionary<string, object>
        {
            ["schema"] = RecordEntries.SchemaId,
            ["project"] = "main",
            ["dataset"] = dataset,
            ["commit"] = commit,
            ["job"] = new Dictionary<string, object> { ["name"] = job, ["attempt"] = attempt },
        };
        if (dimension is not null)
        {
            fields["dimensions"] = new Dictionary<string, string> { ["os"] = dimension };
        }

        if (key is not null)
        {
            fields["key"] = key;
        }

        fields["status"] = status;
        if (replaces)
        {
            fields["replaces"] = true;
        }

        if (value is not null)
        {
            var scalar = new Dictionary<string, string> { ["value"] = value };
            if (unit is not null)
            {
                scalar["unit"] = unit;
            }

            fields["value"] = scalar;
        }

        if (status is "skipped" or "failed")
        {
            fields["reason"] = "Not run on this platform.";
        }

        return JsonSerializer.Serialize(fields);
    }

    // The runtime's comparison wraps an exponent round at the edge of an int and then finds
    // 1e2147483647 equal to 0.1e-2147483648. Data that near the edge, or past it, is identical only
    // as written; everywhere else numbers are compared by value. Found by review of the property
    // tests in tests/Protocol.Properties.
    private static void ComparesNumbersAtTheEdgeOfTheExponentRange()
    {
        (string First, string Second)[] different =
        [
            ("[1e2147483647]", "[0.1e-2147483648]"),
            ("[10e2147483647]", "[1e-2147483648]"),
            ("[1,{\"a\":0.01e-2147483647}]", "[1,{\"a\":1e2147483647}]"),
            ("[1e2147483647]", "[1e-2147483647]"),
            ("[1e99999999999]", "[1e99999999998]"),
        ];
        foreach (var (first, second) in different)
        {
            Equal(false, Identical(first, second));
            Equal(false, Identical(second, first));

            // Across jobs and within one job: reported, and no value chosen.
            var across = Merge(DataEntry("a", first), DataEntry("b", second));
            Equal(1, across.Findings.Count(finding => finding.Kind == MergeFindingKind.Conflict));
            Equal(0, across.Entries.Count);
            var within = Merge(DataEntry("a", first), DataEntry("a", second));
            Equal(1, within.Findings.Count(finding => finding.Kind == MergeFindingKind.Conflict));
            Equal(0, within.Entries.Count);
        }

        (string First, string Second)[] same =
        [
            ("[1e2147483647]", "[1e2147483647]"),
            ("{\"a\":1e99999999999,\"b\":2}", "{\"a\":1e99999999999,\"b\":2}"),
            ("[1e2147480000]", "[10.0E+2147479999]"),
            ("[1e-2147480000]", "[0.1e-2147479999]"),
            ("{\"a\":1e400,\"b\":2}", "{\"b\":2.0,\"a\":10e399}"),
        ];
        foreach (var (first, second) in same)
        {
            Equal(true, Identical(first, second));
            Equal(true, Identical(second, first));
            Equal(0, Merge(DataEntry("a", first), DataEntry("b", second), DataEntry("b", first)).Findings.Count);
        }

        // A repeated source that holds such a number is reported as a repeat, with the entry's other
        // problems, where it used to hide them all behind a message about text that is not Unicode.
        const string odd = "{\"path\":\"b\",\"format\":\"junit\",\"size\":1e99999999999}";
        var repeated = RecordEntries.Validate(DataEntry("a", "[1]").Replace("\"sources\":[", $"\"sources\":[{odd},{odd},", StringComparison.Ordinal));
        Equal(true, repeated.Contains("'sources[1]' repeats an earlier source."));
        Equal(false, repeated.Contains("The entry holds text that is not valid Unicode."));

        static bool Identical(string first, string second) =>
            RecordEntries.AreIdentical(RecordEntries.Parse(DataEntry("a", first)), RecordEntries.Parse(DataEntry("a", second)));
    }

    private static string DataEntry(string job, string data) =>
        $$"""{"schema":"{{RecordEntries.SchemaId}}","project":"main","dataset":"tests","commit":"{{Commit}}","job":{"name":"{{job}}","attempt":1},"status":"recorded","sources":[{"path":"artifacts/unit.junit.xml","format":"junit","sha256":"{{new string('a', 64)}}"}],"data":{{data}}}""";

    private static string Rejected(string job, string dataset) =>
        $$"""{"schema":"{{RecordEntries.SchemaId}}","project":"main","dataset":"{{dataset}}","commit":"{{Commit}}","job":{"name":"{{job}}","attempt":1},"status":"rejected","input":{"value":"12,5"},"problems":["'12,5' is not a number."]}""";

    private static string TempFile()
    {
        var directory = Path.Combine(FindRepositoryRoot(), "temp");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"entries-{Guid.NewGuid():N}.jsonl");
    }

    private static T Single<T>(IReadOnlyList<T> items)
    {
        if (items.Count != 1)
        {
            throw new InvalidOperationException($"Expected one item, got {items.Count}: {string.Join("; ", items)}");
        }

        return items[0];
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
        }
    }

    private static void Throws<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Diffra.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Could not find the repository root.");
    }
}
