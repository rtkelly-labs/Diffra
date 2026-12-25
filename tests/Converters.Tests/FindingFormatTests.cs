using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>Every findings format, from documents shaped as its tool writes them.</summary>
public static class FindingFormatTests
{
    private static Reading Read(string converter, params string[] texts) => Reading.Of(DatasetCatalog.Findings, converter, texts);

    /// <summary>Each finding as <c>rule level path:line message</c>, in key order.</summary>
    private static string Lines(Reading read) => string.Join('\n', read.Keys("results").Select(key =>
        $"{read[$"results/{key}#tool"]} {read[$"results/{key}#rule"]} {read[$"results/{key}#level"]} {read[$"results/{key}#path"]}:{read[$"results/{key}#line"]} {read[$"results/{key}#message"]}").Order(StringComparer.Ordinal));

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Findings")
            .Test("a finding keeps its key when it moves or a number in it changes", MovesKeepTheKey)
            .Test("the same finding from SARIF and from JSON has the same key", KeysMatchSarif)
            .Test("checkstyle", Checkstyle)
            .Test("eslint", Eslint)
            .Test("codeclimate", CodeClimate)
            .Test("mypy", Mypy)
            .Test("pylint, both shapes", Pylint)
            .Test("ruff", Ruff)
            .Test("shellcheck, both shapes", Shellcheck)
            .Test("cargo", Cargo)
            .Test("typescript, plain and pretty", TypeScript)
            .Test("msbuild counts a repeated message once", MSBuild)
            .Test("gcc", Gcc)
            .Test("trivy never keeps a secret", Trivy)
            .Test("osv", Osv)
            .Test("npm-audit", NpmAudit)
            .Test("stryker", Stryker)
            .Test("a budget keeps the most severe", Budget);
    }

    private static void MovesKeepTheKey()
    {
        string Text(int line, int count) => $$"""[{"location":{"row":{{line}} },"code":"E501","message":"Line too long ({{count}} > 88)","filename":"/repo/a.py"}]""";
        Check.Equal(Read("ruff", Text(3, 90)).Keys("results").Single(), Read("ruff", Text(30, 120)).Keys("results").Single());
        var twice = Read("ruff", Text(9, 90), Text(3, 91));
        Check.Equal("2", twice[$"results/{twice.Keys("results").Single()}#occurrences"]);
        Check.Equal("3", twice[$"results/{twice.Keys("results").Single()}#line"]);
        Check.Equal("2", twice["total"]);
        Check.Equal("2", twice["byRule/ruff/E501"]);
    }

    private static void KeysMatchSarif()
    {
        var sarif = Read("sarif", """{"version":"2.1.0","runs":[{"tool":{"driver":{"name":"ruff"}},"results":[{"ruleId":"F401","level":"error","message":{"text":"`os` imported but unused"},"locations":[{"physicalLocation":{"artifactLocation":{"uri":"a.py"},"region":{"startLine":1}}}]}]}]}""");
        var json = Read("ruff", """[{"code":"F401","message":"`os` imported but unused","filename":"/repo/a.py","location":{"row":1}}]""");
        Check.Equal(sarif.Result.Data, json.Result.Data);
    }

    private static void Checkstyle()
    {
        var read = Read("checkstyle", """<checkstyle version="8"><file name="/repo/src/A.java"><error line="4" severity="error" message="Bad" source="x.YCheck"/><error severity="ignore" message="m"/></file></checkstyle>""");
        Check.Equal("checkstyle unnamed none src/A.java: m\ncheckstyle x.YCheck error src/A.java:4 Bad", Lines(read));
        var named = Reading.Of(DatasetCatalog.Findings, "checkstyle", new ConverterContext { Options = new Dictionary<string, string> { ["tool"] = "phpstan" } }, ("a", """<checkstyle><file name="a.php"><error line="1" message="m" source="r"/></file></checkstyle>"""));
        Check.Equal("phpstan r error a.php:1 m", Lines(named));
        Check.Contains("not Checkstyle", Read("checkstyle", "<a/>").Problem);
    }

    private static void Eslint()
    {
        var read = Read("eslint", """[{"filePath":"/repo/a.js","messages":[{"ruleId":"no-undef","severity":2,"message":"'x' is not defined.","line":2},{"ruleId":null,"severity":1,"message":"Parsing","line":1}]},{"filePath":"/repo/b.js","messages":[]}]""");
        Check.Equal("eslint no-undef error a.js:2 'x' is not defined.\neslint parse warning a.js:1 Parsing", Lines(read));
        Check.Contains("not ESLint JSON", Read("eslint", "{}").Problem);
        Check.Equal("0", Read("eslint", "[]")["total"]);
    }

    private static void CodeClimate()
    {
        var read = Read("codeclimate", """[{"description":"Unused","check_name":"unused","fingerprint":"abc","severity":"major","location":{"path":"a.rb","lines":{"begin":4}}},{"type":"issue","description":"Deep","engine_name":"rubocop","severity":"info","location":{"path":"b.rb","positions":{"begin":{"line":9}}}}]""");
        Check.Equal("codeclimate unused error a.rb:4 Unused\nrubocop unnamed note b.rb:9 Deep", Lines(read));
        Check.True(read.Keys("results").Contains("codeclimate/unused/a.rb/abc"), "the tool's fingerprint is used");
    }

    private static void Mypy() => Check.Equal(
        "mypy arg-type error a.py:3 Argument 1\nmypy misc note a.py:4 See",
        Lines(Read("mypy", "{\"file\":\"a.py\",\"line\":3,\"column\":1,\"message\":\"Argument 1\",\"hint\":null,\"code\":\"arg-type\",\"severity\":\"error\"}\n{\"file\":\"a.py\",\"line\":4,\"message\":\"See\",\"code\":null,\"severity\":\"note\"}\n")));

    private static void Pylint()
    {
        const string expected = "pylint unused-import warning a.py:1 Unused";
        Check.Equal(expected, Lines(Read("pylint", """[{"type":"warning","path":"a.py","line":1,"symbol":"unused-import","message":"Unused","message-id":"W0611"}]""")));
        Check.Equal(expected, Lines(Read("pylint", """{"messages":[{"type":"warning","path":"a.py","line":1,"symbol":"unused-import","message":"Unused","messageId":"W0611"}],"statistics":{}}""")));
    }

    private static void Ruff() => Check.Equal("ruff syntax-error error a.py:2 Expected", Lines(Read("ruff", """[{"code":null,"message":"Expected","filename":"/home/runner/work/x/x/a.py","location":{"row":2}}]""")));

    private static void Shellcheck()
    {
        const string comment = """{"file":"a.sh","line":2,"level":"style","code":2086,"message":"Quote"}""";
        Check.Equal("shellcheck SC2086 note a.sh:2 Quote", Lines(Read("shellcheck", $"[{comment}]")));
        Check.Equal("shellcheck SC2086 note a.sh:2 Quote", Lines(Read("shellcheck", $$"""{"comments":[{{comment}}]}""")));
    }

    private static void Cargo()
    {
        const string line = """{"reason":"compiler-message","message":{"rendered":"r","code":{"code":"clippy::needless_return"},"level":"warning","message":"unneeded","spans":[{"file_name":"src/lib.rs","line_start":7,"is_primary":true}]}}""";
        Check.Equal("cargo clippy::needless_return warning src/lib.rs:7 unneeded", Lines(Read("cargo", $"{{\"reason\":\"compiler-artifact\"}}\n{line}\n{line}\n")));
        Check.Equal("1", Read("cargo", $"{line}\n{line}")["total"]);
    }

    private static void TypeScript() => Check.Equal(
        "tsc TS2322 error src/a.ts:3 Type 'x'.\ntsc TS2345 error src/b.ts:4 Argument\ntsc TS5023 error <none>: Unknown",
        Lines(Read("typescript", "src/a.ts(3,5): error TS2322: Type 'x'.\n  continued\n\u001b[96msrc/b.ts\u001b[0m:\u001b[93m4\u001b[0m:\u001b[93m1\u001b[0m - \u001b[91merror\u001b[0m\u001b[90m TS2345: \u001b[0mArgument\nerror TS5023: Unknown\nFound 3 errors.")));

    private static void MSBuild()
    {
        var read = Read("msbuild", """
              Determining projects to restore...
            /repo/src/A.cs(3,9): warning CS0168: The variable 'e' is declared [/repo/src/A.csproj]
            /repo/src/A.cs(3,9): warning CS0168: The variable 'e' is declared [/repo/src/A.csproj::TargetFramework=net10.0]
              1>/repo/src/B.cs(1,1): error CA1000: Do not [/repo/src/A.csproj]
            MSBUILD : error MSB1009: Project file does not exist.
            Build FAILED.
                1 Warning(s)
            """);
        Check.Equal("msbuild CA1000 error src/B.cs:1 Do not\nmsbuild CS0168 warning src/A.cs:3 The variable 'e' is declared\nmsbuild MSB1009 error MSBUILD: Project file does not exist.", Lines(read));
        Check.Equal("3", read["total"]);
    }

    private static void Gcc() => Check.Equal(
        "gcc unnamed error a.c:9 expected ';'\ngcc unused-variable warning src/a.c:3 unused variable 'x'",
        Lines(Read("gcc", "src/a.c: In function 'f':\nsrc/a.c:3:7: warning: unused variable 'x' [-Wunused-variable]\na.c:9: error: expected ';'\n")));

    private static void Trivy()
    {
        var read = Read("trivy", """
            {"SchemaVersion":2,"Results":[{"Target":"package-lock.json","Vulnerabilities":[{"VulnerabilityID":"CVE-1","PkgName":"p","InstalledVersion":"1.0","FixedVersion":"1.1","Severity":"CRITICAL","Title":"T"}]},
             {"Target":"Dockerfile","Misconfigurations":[{"ID":"DS002","Status":"FAIL","Severity":"HIGH","Title":"root","CauseMetadata":{"StartLine":3}},{"ID":"DS001","Status":"PASS"}]},
             {"Target":"a.env","Secrets":[{"RuleID":"aws","Severity":"CRITICAL","Title":"AWS key","StartLine":1,"Match":"AKIA-SECRET"}]},{"Target":"empty"}]}
            """);
        Check.Equal("trivy CVE-1 error package-lock.json: p 1.0: T, fixed in 1.1\ntrivy DS002 error Dockerfile:3 root\ntrivy aws error a.env:1 AWS key", Lines(read));
        Check.Absent("AKIA", read.Result.Data!);
        Check.True(read.Keys("results").Contains("trivy/CVE-1/package-lock.json/p"), "keyed by package");
    }

    private static void Osv() => Check.Equal(
        "osv-scanner GHSA-1 error go.mod: p 1.0: Bad\nosv-scanner GHSA-2 warning go.mod: p 1.0: Meh",
        Lines(Read("osv", """{"results":[{"source":{"path":"/repo/go.mod","type":"lockfile"},"packages":[{"package":{"name":"p","version":"1.0","ecosystem":"Go"},"vulnerabilities":[{"id":"GHSA-1","summary":"Bad"},{"id":"GHSA-2","summary":"Meh","database_specific":{"severity":"MODERATE"}}],"groups":[{"ids":["GHSA-1"],"max_severity":"9.8"}]}]}]}""")));

    private static void NpmAudit()
    {
        var read = Read("npm-audit", """{"auditReportVersion":2,"vulnerabilities":{"a":{"severity":"high","via":["b"]},"b":{"severity":"high","via":[{"source":1,"name":"b","title":"Bad","url":"https://github.com/advisories/GHSA-x","severity":"moderate","range":"<2"}]}}}""");
        Check.Equal("npm-audit GHSA-x warning package-lock.json: b <2: Bad", Lines(read));
        Check.Contains("npm 7", Read("npm-audit", """{"advisories":{}}""").Problem);
    }

    private static void Stryker() => Check.Equal(
        "stryker Equality warning src/A.cs:5 Survived: a >= b\nstryker String note src/A.cs:7 Not covered: \"\"",
        Lines(Read("stryker", """{"schemaVersion":"1","projectRoot":"/repo","files":{"src/A.cs":{"mutants":[{"id":"1","mutatorName":"Equality","replacement":"a >= b","status":"Survived","location":{"start":{"line":5}}},{"id":"2","mutatorName":"String","replacement":"\"\"","status":"NoCoverage","location":{"start":{"line":7}}},{"id":"3","mutatorName":"Block","status":"Killed"}]}}}""")));

    private static void Budget()
    {
        var read = Reading.Of(DatasetCatalog.Findings, "pylint", new ConverterContext { MaximumKeys = 1 }, ("a", """[{"type":"convention","path":"a.py","line":1,"symbol":"a","message":"x"},{"type":"error","path":"z.py","line":1,"symbol":"z","message":"y"}]"""));
        Check.Equal("pylint z error z.py:1 y", Lines(read));
        Check.Equal("2", read["total"]);
        Check.Equal(1, read.Result.Truncated["results"]);
    }
}
