using Diffra.Protocol;
using Diffra.Testing;

namespace Diffra.Converters.Tests;

/// <summary>Every coverage format, and how several reports are combined.</summary>
public static class CoverageFormatTests
{
    private static Reading Read(string converter, params string[] texts) => Reading.Of(DatasetCatalog.Coverage, converter, texts);

    private static void Totals(Reading read, string lines, string? branches, string files)
    {
        Check.Equal(lines, $"{read["coveredLines"]}/{read["totalLines"]}");
        Check.Equal(branches, read["totalBranches"] is null ? null : $"{read["coveredBranches"]}/{read["totalBranches"]}");
        Check.Equal(files, string.Join(' ', read.Keys("fileLineRate").Select(path => $"{path}={read["fileLineRate/" + path]}")));
    }

    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("Coverage")
            .Test("cobertura joins its source folder and combines reports", Cobertura)
            .Test("cobertura ignores a DOCTYPE and reads an empty report", CoberturaEmpty)
            .Test("opencover skips hidden points and combines branches exactly", OpenCover)
            .Test("lcov", Lcov)
            .Test("jacoco", Jacoco)
            .Test("clover", Clover)
            .Test("go-cover", GoCover)
            .Test("coveragepy", CoveragePy)
            .Test("istanbul", Istanbul)
            .Test("a budget keeps the files with most uncovered lines", Budget);
    }

    private static string CoberturaXml(int one, int two, string condition) => $"""
        <?xml version="1.0"?><!DOCTYPE coverage SYSTEM "http://cobertura.sourceforge.net/xml/coverage-04.dtd">
        <coverage><sources><source>/repo/src</source></sources><packages><package><classes><class filename="a.py">
          <methods><method><lines><line number="1" hits="9"/></lines></method></methods>
          <lines><line number="1" hits="{one}"/><line number="2" hits="{two}" branch="true" condition-coverage="{condition}"/><line number="3" hits="0"/></lines>
        </class></classes></package></packages></coverage>
        """;

    private static void Cobertura()
    {
        Totals(Read("cobertura", CoberturaXml(1, 0, "0% (0/2)")), "1/3", "0/2", "src/a.py=0.333333");
        var both = Read("cobertura", CoberturaXml(1, 1, "50% (1/2)"), CoberturaXml(0, 1, "50% (1/2)"));
        Totals(both, "2/3", "1/2", "src/a.py=0.666667");
        Check.Equal("0.5", both["branchRate"]);
        Check.Contains("lower bound", both.Result.Notes.Single());
        Check.Equal(0, Read("cobertura", CoberturaXml(1, 1, "100% (2/2)"), CoberturaXml(0, 0, "0% (0/2)")).Result.Notes.Count, "nothing is lost when one report covers it all");
    }

    private static void CoberturaEmpty()
    {
        var empty = Read("cobertura", "<coverage><packages/></coverage>");
        Totals(empty, "0/0", "0/0", string.Empty);
        Check.Equal(null, empty["lineRate"], "a rate of nothing is absent, not zero");
        Check.Contains("not Cobertura", Read("cobertura", "<report/>").Problem);
    }

    private static string OpenCoverXml(int visits, int otherwise) => $"""
        <CoverageSession><Modules><Module><Files><File uid="1" fullPath="/repo/A.cs"/></Files><Classes><Class><Methods><Method><FileRef uid="1"/>
          <SequencePoints><SequencePoint vc="{visits}" sl="1" el="2" fileid="1"/><SequencePoint vc="0" sl="16707566" el="16707566"/><SequencePoint vc="0" sl="4" el="4"/></SequencePoints>
          <BranchPoints><BranchPoint vc="{visits}" sl="1" path="0" offset="5"/><BranchPoint vc="{otherwise}" sl="1" path="1" offset="5"/></BranchPoints>
        </Method></Methods></Class></Classes></Module></Modules></CoverageSession>
        """;

    private static void OpenCover()
    {
        Totals(Read("opencover", OpenCoverXml(3, 0)), "2/3", "1/2", "A.cs=0.666667");
        Totals(Read("opencover", OpenCoverXml(3, 0), OpenCoverXml(0, 1)), "2/3", "2/2", "A.cs=0.666667");
    }

    private static void Lcov()
    {
        var read = Read("lcov", "TN:\nSF:/repo/src/a.ts\nDA:1,3\nDA:2,0\nBRDA:1,0,0,2\nBRDA:1,0,1,-\nend_of_record\nSF:src/b.ts\nDA:1,1\nend_of_record\n");
        Totals(read, "2/3", "1/2", "src/a.ts=0.5 src/b.ts=1");
        Totals(Read("lcov", "SF:a\nDA:1,1\nend_of_record\n"), "1/1", null, "a=1");
        Check.Contains("line 2 is not a valid", Read("lcov", "SF:a\nDA:1\n").Problem);
        Check.Contains("names no source file", Read("lcov", "hello").Problem);
    }

    private static void Jacoco()
    {
        var read = Reading.Of(DatasetCatalog.Coverage, "jacoco", new ConverterContext { Options = new Dictionary<string, string> { ["sources"] = "src/main/java" } }, ("a", """
            <!DOCTYPE report PUBLIC "-//JACOCO//DTD Report 1.1//EN" "report.dtd"><report name="x"><package name="a/b"><sourcefile name="C.java"><line nr="3" mi="0" ci="2" mb="1" cb="1"/><line nr="4" mi="1" ci="0" mb="0" cb="0"/></sourcefile></package></report>
            """));
        Totals(read, "1/2", "1/2", "src/main/java/a/b/C.java=0.5");
    }

    private static void Clover() => Totals(
        Read("clover", """<coverage><project><file name="/repo/a.php"><line num="1" type="method" count="1"/><line num="2" type="cond" truecount="1" falsecount="0" count="1"/><line num="3" type="stmt" count="0"/></file></project></coverage>"""),
        "2/3", "1/2", "a.php=0.666667");

    private static void GoCover()
    {
        var read = Reading.Of(DatasetCatalog.Coverage, "go-cover", new ConverterContext { Options = new Dictionary<string, string> { ["strip"] = "example.com/m/" } },
            ("a", "mode: set\nexample.com/m/p/a.go:1.10,3.2 2 1\nexample.com/m/p/a.go:3.2,5.3 1 0\nexample.com/m/p/a.go:9.1,9.2 0 0\n"));
        Totals(read, "3/5", null, "p/a.go=0.6");
        Check.Contains("not a Go cover profile", Read("go-cover", "x").Problem);
        Check.Contains("line 2", Read("go-cover", "mode: set\nnope").Problem);
    }

    private static void CoveragePy() => Totals(
        Read("coveragepy", """{"meta":{"version":"7","branch_coverage":true},"files":{"a.py":{"executed_lines":[1,2],"missing_lines":[3],"executed_branches":[[1,2]],"missing_branches":[[1,-1]]}}}"""),
        "2/3", "1/2", "a.py=0.666667");

    private static void Istanbul()
    {
        Totals(
            Read("istanbul", """{"/repo/a.js":{"path":"/repo/a.js","statementMap":{"0":{"start":{"line":1}},"1":{"start":{"line":1}},"2":{"start":{"line":2}}},"s":{"0":0,"1":2,"2":0},"branchMap":{"0":{"type":"if","loc":{"start":{"line":1,"column":0}}}},"b":{"0":[1,0]}}}"""),
            "1/2", "1/2", "a.js=0.5");
        Check.Contains("summary has no lines", Read("istanbul", """{"total":{"lines":{}}}""").Problem);
    }

    private static void Budget()
    {
        var read = Reading.Of(DatasetCatalog.Coverage, "lcov", new ConverterContext { MaximumKeys = 1 }, ("a", "SF:a\nDA:1,1\nend_of_record\nSF:b\nDA:1,0\nend_of_record\n"));
        Totals(read, "1/2", null, "b=0");
        Check.Equal(1, read.Result.Truncated["fileLineRate"]);
    }
}
