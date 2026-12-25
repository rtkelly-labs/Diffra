using System.Globalization;
using System.Xml.Linq;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>JUnit XML, in the shape Surefire, pytest, Vitest, Gradle, GoogleTest and most other runners share.</summary>
internal sealed class JUnitFormat() : TestFormat("junit", "JUnit XML: Surefire, pytest, Vitest, Gradle, GoogleTest, PHPUnit and others")
{
    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName is not ("testsuites" or "testsuite"))
        {
            throw new ConverterException($"'{file.Path}' is not JUnit XML: its root is '{root.Name.LocalName}'.");
        }

        Suite(root, null, tests);
    }

    private static void Suite(XElement suite, string? enclosing, TestCollector tests)
    {
        var name = suite.Name.LocalName == "testsuite" ? suite.Attr("name") ?? enclosing : enclosing;
        foreach (var child in suite.Elements())
        {
            if (child.Name.LocalName is "testsuite" or "testsuites")
            {
                Suite(child, name, tests);
            }
            else if (child.Name.LocalName == "testcase")
            {
                Case(child, name, tests);
            }
        }
    }

    private static void Case(XElement test, string? suite, TestCollector tests)
    {
        var group = test.Attr("classname");
        var key = TestCollector.Name(string.IsNullOrWhiteSpace(group) ? suite : group, test.Attr("name") ?? throw new ConverterException("A JUnit testcase has no name."));
        var duration = Time(test.Attr("time"));
        if (test.Named("skipped").Concat(test.Named("disabled")).FirstOrDefault() is { } skipped)
        {
            tests.Skipped(key, skipped.Attr("message") ?? skipped.Value);
        }
        else if (test.Attr("status") is "notrun" or "disabled" or "skipped")
        {
            tests.Skipped(key, test.Attr("status"));
        }
        else if (test.Named("error").Concat(test.Named("failure")).FirstOrDefault() is { } problem)
        {
            var timedOut = problem.Attr("type")?.Contains("timeout", StringComparison.OrdinalIgnoreCase) == true;
            tests.Failed(key, duration, timedOut ? "timeout" : problem.Name.LocalName == "error" ? "exception" : "assertion", problem.Attr("message") is { Length: > 0 } message ? message : problem.Value);
        }
        else
        {
            tests.Passed(key, duration);
        }
    }

    // Some runners write a thousands separator, such as 1,234.5.
    private static ExactDecimal? Time(string? seconds) =>
        Values.Number(seconds?.Replace(",", string.Empty, StringComparison.Ordinal)) is { } value ? Values.Seconds(value) : null;
}

/// <summary>Visual Studio test results, as <c>dotnet test --logger trx</c> writes them.</summary>
internal sealed class TrxFormat() : TestFormat("trx", "Visual Studio TRX, from dotnet test")
{
    private const string Namespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    protected override string? VersionOf(InputFile file) => "2010";

    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        var root = Input.ParseXml(file);
        if (root.Name != XName.Get("TestRun", Namespace))
        {
            throw new ConverterException($"'{file.Path}' is not a TRX file in the 2010 namespace.");
        }

        var classes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in root.Named("TestDefinitions").SelectMany(definitions => definitions.Elements()))
        {
            if (definition.Attr("id") is { } id && definition.Named("TestMethod").FirstOrDefault()?.Attr("className") is { } name)
            {
                // MSTest once wrote an assembly-qualified name here.
                classes[id] = name.Split(',')[0].Trim();
            }
        }

        foreach (var result in root.Named("Results").SelectMany(results => results.Elements()))
        {
            Result(result, classes, tests);
        }
    }

    private static void Result(XElement result, Dictionary<string, string> classes, TestCollector tests)
    {
        // A data-driven test holds one inner result for each row; the outer one only sums them up.
        var inner = result.Named("InnerResults").SelectMany(results => results.Elements()).ToList();
        if (inner.Count > 0)
        {
            inner.ForEach(row => Result(row, classes, tests));
            return;
        }

        if (result.Attr("testName") is not { } name)
        {
            return;
        }

        var key = TestCollector.Name(classes.GetValueOrDefault(result.Attr("testId") ?? string.Empty), name);
        var duration = Duration(result.Attr("duration"));
        var message = result.Below("Message").FirstOrDefault()?.Value;
        switch (result.Attr("outcome"))
        {
            case "Passed" or "PassedButRunAborted" or "Warning" or "Completed":
                tests.Passed(key, duration);
                break;
            case "Timeout":
                tests.Failed(key, duration, "timeout", message);
                break;
            case "Failed" or "Error" or "Aborted" or null:
                tests.Failed(key, duration, "exception", message);
                break;
            case { } other:
                tests.Skipped(key, message ?? other);
                break;
        }
    }

    private static ExactDecimal? Duration(string? text) =>
        TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var span) ? ExactDecimal.From(span.Ticks) * ExactDecimal.From(100) : null;
}

/// <summary>NUnit 3 result XML.</summary>
internal sealed class NUnitFormat() : TestFormat("nunit", "NUnit 3 result XML")
{
    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName is not ("test-run" or "test-suite"))
        {
            throw new ConverterException($"'{file.Path}' is not NUnit 3 XML: its root is '{root.Name.LocalName}'.");
        }

        foreach (var test in root.Below("test-case"))
        {
            var key = test.Attr("fullname") ?? test.Attr("name") ?? throw new ConverterException("An NUnit test-case has no name.");
            var duration = Values.Number(test.Attr("duration")) is { } seconds ? Values.Seconds(seconds) : (ExactDecimal?)null;
            var message = test.Named("failure").Concat(test.Named("reason")).SelectMany(element => element.Named("message")).FirstOrDefault()?.Value;
            switch (test.Attr("result"))
            {
                case "Passed" or "Warning":
                    tests.Passed(key, duration);
                    break;
                case "Failed":
                    tests.Failed(key, duration, test.Attr("label") == "Error" ? "exception" : "assertion", message);
                    break;
                case var other:
                    tests.Skipped(key, message ?? other);
                    break;
            }
        }
    }
}

/// <summary>xUnit.net's own XML, versions 2 and 3.</summary>
internal sealed class XUnitFormat() : TestFormat("xunit", "xUnit.net XML, v2 and v3")
{
    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        var root = Input.ParseXml(file);
        if (root.Name.LocalName is not ("assemblies" or "assembly"))
        {
            throw new ConverterException($"'{file.Path}' is not xUnit.net XML: its root is '{root.Name.LocalName}'.");
        }

        foreach (var test in root.Below("test"))
        {
            var key = TestCollector.Name(test.Attr("type"), test.Attr("name") ?? throw new ConverterException("An xUnit.net test has no name."));
            var duration = Values.Number(test.Attr("time")) is { } seconds ? Values.Seconds(seconds) : (ExactDecimal?)null;
            var failure = test.Named("failure").FirstOrDefault();
            switch (test.Attr("result"))
            {
                case "Pass":
                    tests.Passed(key, duration);
                    break;
                case "Fail":
                    var type = failure?.Attr("exception-type") ?? string.Empty;
                    var kind = type.Contains("Timeout", StringComparison.Ordinal) ? "timeout" : type.StartsWith("Xunit.", StringComparison.Ordinal) ? "assertion" : "exception";
                    tests.Failed(key, duration, kind, failure?.Named("message").FirstOrDefault()?.Value);
                    break;
                default:
                    tests.Skipped(key, test.Named("reason").FirstOrDefault()?.Value ?? test.Attr("result"));
                    break;
            }
        }
    }
}
