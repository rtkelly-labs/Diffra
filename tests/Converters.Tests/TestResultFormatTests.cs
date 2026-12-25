using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>Every test-result format, from documents shaped as its runner writes them.</summary>
public static class TestResultFormatTests
{
    private static Reading Read(string converter, params string[] texts) => Reading.Of(DatasetCatalog.TestResults, converter, texts);

    private static Reading ReadRetrying(string converter, string text) => Reading.Of(
        DatasetCatalog.TestResults,
        converter,
        new ConverterContext { Options = new Dictionary<string, string> { ["flaky"] = "success" } },
        ("a", text));

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("TestResults")
            .Test("junit reads outcomes, nesting and thousands separators", JUnit)
            .Test("junit keeps a repeated test once, with its worst outcome", JUnitRepeats)
            .Test("junit ignores a DOCTYPE and rejects other XML", JUnitRejects)
            .Test("trx reads outcomes, rows and classes", Trx)
            .Test("nunit", NUnit)
            .Test("xunit", XUnit)
            .Test("ctrf", Ctrf)
            .Test("tap reads directives, subtests and diagnostics", Tap)
            .Test("go-test reads failures, panics and build failures", GoTest)
            .Test("jest and vitest", Jest)
            .Test("playwright reads projects, retries and expected failures", Playwright)
            .Test("a budget keeps failures first and counts exact", Budget);
    }

    private static void Counts(Reading read, int succeeded, int failed, int skipped) =>
        Check.Equal($"{succeeded + failed + skipped}/{succeeded}/{failed}/{skipped}", $"{read["total"]}/{read["succeeded"]}/{read["failed"]}/{read["skipped"]}");

    private static void JUnit()
    {
        var read = Read("junit", """
            <?xml version="1.0"?>
            <testsuites><testsuite name="outer">
              <testsuite name="inner"><testcase name="nested" time="0.5"/></testsuite>
              <testcase classname="a.B" name="ok" time="1,234.5"/>
              <testcase classname="a.B" name="wrong" time="0.001"><failure message="expected 1" type="AssertionError">trace</failure></testcase>
              <testcase classname="a.B" name="broke"><error type="java.util.concurrent.TimeoutException">slow</error></testcase>
              <testcase classname="a.B" name="later"><skipped message="not now"/></testcase>
              <testcase name="off" status="notrun"/>
            </testsuite></testsuites>
            """);
        Counts(read, 2, 2, 2);
        Check.Equal("500000000", read["results/inner.nested#duration"]);
        Check.Equal("1234500000000", read["results/a.B.ok#duration"]);
        Check.Equal("assertion", read["results/a.B.wrong#kind"]);
        Check.Equal("expected 1", read["results/a.B.wrong#message"]);
        Check.Equal("timeout", read["results/a.B.broke#kind"]);
        Check.Equal("slow", read["results/a.B.broke#message"]);
        Check.Equal(null, read["results/a.B.broke#duration"]);
        Check.Equal("not now", read["results/a.B.later#reason"]);
        Check.Equal("skipped", read["results/outer.off#tag"]);
    }

    private static void JUnitRepeats()
    {
        const string text = """<testsuite name="s"><testcase name="t" time="1"><failure/></testcase><testcase name="t" time="2"/></testsuite>""";
        var read = Read("junit", text);
        Counts(read, 0, 1, 0);
        Check.Equal("error", read["results/s.t#tag"]);
        Check.Equal("2", read["results/s.t#occurrences"]);
        Check.Equal("3000000000", read["results/s.t#duration"]);
        Check.Equal("success", ReadRetrying("junit", text)["results/s.t#tag"]);

        var bad = Reading.Of(DatasetCatalog.TestResults, "junit", new ConverterContext { Options = new Dictionary<string, string> { ["flaky"] = "maybe" } }, ("a", text));
        Check.Equal("The option 'flaky' is 'error' or 'success', not 'maybe'.", bad.Problem);
    }

    private static void JUnitRejects()
    {
        Check.Equal("1", Read("junit", """<!DOCTYPE x SYSTEM "http://example.invalid/x.dtd"><testsuite name="s"><testcase name="t"/></testsuite>""")["total"]);
        Check.Equal("0", Read("junit", "<testsuites/>")["total"]);
        Check.Contains("its root is 'html'", Read("junit", "<html/>").Problem);
        Check.Contains("is not valid XML", Read("junit", "<testsuite>").Problem);
        Check.Contains("nests more than 256", Read("junit", string.Concat(Enumerable.Repeat("<testsuite>", 300)) + string.Concat(Enumerable.Repeat("</testsuite>", 300))).Problem);
    }

    private static void Trx()
    {
        var read = Read("trx", """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testId="1" testName="N.C.Ok" outcome="Passed" duration="00:00:01.5000000"/>
                <UnitTestResult testId="2" testName="Bad" outcome="Failed" duration="00:00:00.0010000"><Output><ErrorInfo><Message>no</Message></ErrorInfo></Output></UnitTestResult>
                <UnitTestResult testId="3" testName="Rows" outcome="Failed"><InnerResults>
                  <UnitTestResult testId="3" testName="Rows (1)" outcome="Passed"/><UnitTestResult testId="3" testName="Rows (2)" outcome="Timeout"/>
                </InnerResults></UnitTestResult>
                <UnitTestResult testId="1" testName="N.C.Later" outcome="NotExecuted"/>
              </Results>
              <TestDefinitions>
                <UnitTest id="1"><TestMethod className="N.C"/></UnitTest>
                <UnitTest id="2"><TestMethod className="N.D, Assembly, Version=1.0.0.0"/></UnitTest>
                <UnitTest id="3"><TestMethod className="N.E"/></UnitTest>
              </TestDefinitions>
            </TestRun>
            """);
        Counts(read, 2, 2, 1);
        Check.Equal("1500000000", read["results/N.C.Ok#duration"]);
        Check.Equal("no", read["results/N.D.Bad#message"]);
        Check.Equal("timeout", read["results/N.E.Rows (2)#kind"]);
        Check.Equal("NotExecuted", read["results/N.C.Later#reason"]);
        Check.Equal("2010", read.Result.Sources[0].FormatVersion);
        Check.Contains("2010 namespace", Read("trx", "<TestRun/>").Problem);
    }

    private static void NUnit()
    {
        var read = Read("nunit", """
            <test-run id="2"><test-suite><test-case fullname="N.A" result="Passed" duration="0.25"/>
            <test-case fullname="N.B" result="Failed" label="Error"><failure><message>boom</message></failure></test-case>
            <test-case fullname="N.C" result="Failed"><failure><message>off</message></failure></test-case>
            <test-case fullname="N.D" result="Skipped"><reason><message>later</message></reason></test-case></test-suite></test-run>
            """);
        Counts(read, 1, 2, 1);
        Check.Equal("exception", read["results/N.B#kind"]);
        Check.Equal("assertion", read["results/N.C#kind"]);
        Check.Equal("later", read["results/N.D#reason"]);
    }

    private static void XUnit()
    {
        var read = Read("xunit", """
            <assemblies><assembly><collection>
              <test name="N.C.A(x: 1)" type="N.C" result="Pass" time="0.002"/>
              <test name="nice name" type="N.C" result="Fail"><failure exception-type="Xunit.Sdk.EqualException"><message>differs</message></failure></test>
              <test name="N.C.T" type="N.C" result="Skip"><reason>why</reason></test>
            </collection></assembly></assemblies>
            """);
        Counts(read, 1, 1, 1);
        Check.Equal("2000000", read["results/N.C.A(x: 1)#duration"]);
        Check.Equal("assertion", read["results/N.C.nice name#kind"]);
        Check.Equal("why", read["results/N.C.T#reason"]);
    }

    private static void Ctrf()
    {
        var read = Read("ctrf", """{"results":{"tool":{"name":"x"},"tests":[{"name":"a","suite":"S","status":"passed","duration":12},{"name":"b","suite":["S","T"],"status":"failed","duration":1,"message":"m"},{"name":"c","status":"pending","duration":0}]}}""");
        Counts(read, 1, 1, 1);
        Check.Equal("12000000", read["results/S > a#duration"]);
        Check.Equal("m", read["results/S > T > b#message"]);
        Check.Contains("not CTRF", Read("ctrf", "{}").Problem);
    }

    private static void Tap()
    {
        var read = Read("tap", """
            TAP version 13
            # Subtest: math
                # Subtest: adds
                ok 1 - adds
                  ---
                  duration_ms: 1.5
                  ...
                # Subtest: divides
                not ok 2 - divides
                  ---
                  duration_ms: 2
                  failureType: 'testTimeoutFailure'
                  error: 'by zero'
                  ...
                1..2
            not ok 1 - math
              ---
              duration_ms: 9
              ...
            ok 2 - later # SKIP no network
            not ok 3 - someday # TODO write it
            ok
            1..5
            """);
        Counts(read, 2, 1, 2);
        Check.Equal("1500000", read["results/math > adds#duration"]);
        Check.Equal("timeout", read["results/math > divides#kind"]);
        Check.Equal("by zero", read["results/math > divides#message"]);
        Check.Equal(null, read["results/math"]);
        Check.Equal("no network", read["results/later#reason"]);
        Check.Equal("write it", read["results/someday#reason"]);
        Check.Equal("success", read["results/test 4#tag"]);
        Check.Contains("planned 5 tests and reported 4", read.Result.Notes.Single());
        Check.Equal("1", Read("tap", "Bail out! no disk")["failed"]);
        Check.Equal("a # b", Read("tap", "ok 1 - a # b").Keys("results").Single());
    }

    private static void GoTest()
    {
        var read = Read("go-test", """
            {"Action":"run","Package":"m/a","Test":"TestOk"}
            {"Action":"pass","Package":"m/a","Test":"TestOk","Elapsed":0.25}
            {"Action":"output","Package":"m/a","Test":"TestBad","Output":"    a_test.go:3: no\n"}
            {"Action":"fail","Package":"m/a","Test":"TestBad","Elapsed":0.01}
            {"Action":"fail","Package":"m/a","Elapsed":0.3}
            {"Action":"run","Package":"m/b","Test":"TestHang"}
            {"Action":"output","Package":"m/b","Output":"panic: test timed out after 1s\n"}
            {"Action":"fail","Package":"m/b","Elapsed":1}
            {"ImportPath":"m/c","Action":"build-output","Output":"syntax error"}
            {"Action":"output","Package":"m/c","Output":"FAIL\tm/c [build failed]\n"}
            {"Action":"fail","Package":"m/c","Elapsed":0}
            {"Action":"output","Package":"m/d","Test":"TestSkip","Output":"no db"}
            {"Action":"skip","Package":"m/d","Test":"TestSkip","Elapsed":0}
            {"Action":"skip","Package":"m/e"}
            """);
        Counts(read, 1, 3, 1);
        Check.Equal("a_test.go:3: no", read["results/m/a.TestBad#message"]);
        Check.Equal("timeout", read["results/m/b.TestHang#kind"]);
        Check.Contains("build failed", read["results/m/c#message"]!);
        Check.Contains("line 2 is not JSON", Read("go-test", "{}\nok m/a 0.1s").Problem);
    }

    private static void Jest()
    {
        var read = Read("jest", """
            {"numTotalTests":3,"testResults":[
              {"name":"/repo/src/a.test.ts","status":"failed","assertionResults":[
                {"ancestorTitles":["","sum"],"title":"adds","fullName":"sum adds","status":"passed","duration":3.5},
                {"ancestorTitles":[],"title":"bad","status":"failed","failureMessages":["\u001b[31mError\u001b[39m: no"]},
                {"ancestorTitles":[],"title":"wip","status":"todo"}]},
              {"name":"/repo/src/b.test.ts","status":"failed","message":"SyntaxError","assertionResults":[]}]}
            """);
        Counts(read, 1, 2, 1);
        Check.Equal("3500000", read["results/src/a.test.ts > sum > adds#duration"]);
        Check.Equal("Error: no", read["results/src/a.test.ts > bad#message"]);
        Check.Equal("SyntaxError", read["results/src/b.test.ts#message"]);
    }

    private static void Playwright()
    {
        const string text = """
            {"suites":[{"title":"login.spec.ts","file":"login.spec.ts","specs":[
              {"title":"signs in","tests":[{"projectName":"chromium","status":"flaky","expectedStatus":"passed","results":[{"status":"timedOut","duration":30},{"status":"passed","duration":10}]}]}],
              "suites":[{"title":"errors","specs":[
                {"title":"known bug","tests":[{"projectName":"","status":"expected","expectedStatus":"failed","results":[{"status":"failed","duration":5}]}]},
                {"title":"off","tests":[{"status":"skipped","results":[]}]}]}]}]}
            """;
        var read = Read("playwright", text);
        Counts(read, 1, 1, 1);
        Check.Equal("timeout", read["results/login.spec.ts > signs in [chromium]#kind"]);
        Check.Equal("success", read["results/login.spec.ts > errors > known bug#tag"]);
        Counts(ReadRetrying("playwright", text), 2, 0, 1);
    }

    private static void Budget()
    {
        var read = Reading.Of(DatasetCatalog.TestResults, "junit", new ConverterContext { MaximumKeys = 2, MaximumTextLength = 5 }, ("a", """
            <testsuite name="s"><testcase name="a" time="9"/><testcase name="b" time="1"/><testcase name="c"><failure message="0123456789"/></testcase></testsuite>
            """));
        Counts(read, 2, 1, 0);
        Check.Equal("s.a,s.c", string.Join(',', read.Keys("results")));
        Check.Equal("0123…", read["results/s.c#message"]);
        Check.Equal(1, read.Result.Truncated["results"]);
    }
}
