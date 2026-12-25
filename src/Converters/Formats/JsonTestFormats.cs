using System.Text;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>The Common Test Report Format, which reporters for many runners write.</summary>
internal sealed class CtrfFormat() : TestFormat("ctrf", "Common Test Report Format (CTRF) JSON")
{
    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.At("results.tests") is not { ValueKind: JsonValueKind.Array } list)
        {
            throw new ConverterException($"'{file.Path}' is not CTRF: it has no results.tests.");
        }

        foreach (var test in list.EnumerateArray())
        {
            var suite = test.Get("suite") is { ValueKind: JsonValueKind.Array } path ? string.Join(" > ", path.EnumerateArray().Select(part => part.ToString())) : test.Text("suite");
            var key = TestCollector.Name(suite, test.Text("name") ?? throw new ConverterException("A CTRF test has no name."), " > ");
            var duration = test.Number("duration") is { } time ? Values.Milliseconds(time) : (ExactDecimal?)null;
            var message = test.Text("message") ?? test.Text("trace");
            switch (test.Text("status"))
            {
                case "passed":
                    tests.Passed(key, duration);
                    break;
                case "failed":
                    tests.Failed(key, duration, "exception", message);
                    break;
                case var other:
                    tests.Skipped(key, message ?? other);
                    break;
            }
        }
    }
}

/// <summary>The JSON stream of <c>go test -json</c>.</summary>
internal sealed class GoTestFormat() : TestFormat("go-test", "go test -json")
{
    private const int KeptOutput = 4000;

    private sealed class Running
    {
        public StringBuilder Output { get; } = new();
    }

    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        var running = new Dictionary<(string Package, string? Test), Running>();
        var failedIn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in Input.JsonLines(file))
        {
            if (line.Text("Package") is not { } package || line.Text("Action") is not { } action)
            {
                continue;
            }

            var test = line.Text("Test");
            var id = (package, test);
            if (!running.TryGetValue(id, out var state))
            {
                running[id] = state = new Running();
            }

            var key = test is null ? package : $"{package}.{test}";
            var duration = line.Number("Elapsed") is { } seconds ? Values.Seconds(seconds) : (ExactDecimal?)null;
            switch (action)
            {
                case "output" when state.Output.Length < KeptOutput:
                    state.Output.Append(line.Text("Output"));
                    break;
                case "pass" or "bench":
                    running.Remove(id);
                    if (test is not null)
                    {
                        tests.Passed(key, duration);
                    }

                    break;
                case "skip":
                    running.Remove(id);
                    if (test is not null)
                    {
                        tests.Skipped(key, state.Output.ToString());
                    }

                    break;
                case "fail":
                    running.Remove(id);
                    if (test is not null)
                    {
                        failedIn.Add(package);
                        tests.Failed(key, duration, "assertion", state.Output.ToString());
                        break;
                    }

                    // A panic or a timeout ends the package while its tests are still running.
                    var text = state.Output.ToString();
                    var kind = text.Contains("test timed out", StringComparison.Ordinal) ? "timeout" : "exception";
                    foreach (var unfinished in running.Keys.Where(other => other.Package == package && other.Test is not null).ToList())
                    {
                        failedIn.Add(package);
                        tests.Failed($"{package}.{unfinished.Test}", null, kind, "The test did not finish. " + running[unfinished].Output);
                        running.Remove(unfinished);
                    }

                    // The package failed though no test did: it did not build, or its setup failed.
                    if (!failedIn.Contains(package))
                    {
                        tests.Failed(package, duration, kind, text);
                    }

                    break;
            }
        }
    }
}

/// <summary>The JSON of <c>jest --json</c>, which <c>vitest --reporter=json</c> also writes.</summary>
internal sealed class JestFormat() : TestFormat("jest", "Jest and Vitest JSON")
{
    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("testResults") is not { ValueKind: JsonValueKind.Array } files)
        {
            throw new ConverterException($"'{file.Path}' is not Jest JSON: it has no testResults.");
        }

        foreach (var suite in files.EnumerateArray())
        {
            var path = Values.RepositoryPath(suite.Text("name") ?? suite.Text("testFilePath") ?? "unknown", context.Root);
            var any = false;
            foreach (var test in suite.Items("assertionResults"))
            {
                any = true;
                var name = string.Join(" > ", test.Items("ancestorTitles").Select(title => title.ToString()).Append(test.Text("title") ?? test.Text("fullName") ?? "unnamed").Where(title => title.Length > 0));
                var key = $"{path} > {name}";
                var duration = test.Number("duration") is { } time ? Values.Milliseconds(time) : (ExactDecimal?)null;
                switch (test.Text("status"))
                {
                    case "passed":
                        tests.Passed(key, duration);
                        break;
                    case "failed":
                        tests.Failed(key, duration, "assertion", Terminal.Plain(string.Join("\n", test.Items("failureMessages").Select(message => message.ToString()))));
                        break;
                    case var other:
                        tests.Skipped(key, other);
                        break;
                }
            }

            if (!any && suite.Text("status") == "failed")
            {
                tests.Failed(path, null, "exception", Terminal.Plain(suite.Text("message") ?? "The file did not run."));
            }
        }
    }
}

/// <summary>Playwright's JSON reporter.</summary>
internal sealed class PlaywrightFormat() : TestFormat("playwright", "Playwright JSON")
{
    protected override void Read(InputFile file, ConverterContext context, TestCollector tests, DatasetBuilder output)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("suites") is not { ValueKind: JsonValueKind.Array } suites)
        {
            throw new ConverterException($"'{file.Path}' is not Playwright JSON: it has no suites.");
        }

        foreach (var suite in suites.EnumerateArray())
        {
            Suite(suite, null, tests);
        }

        foreach (var error in document.RootElement.Items("errors"))
        {
            tests.Failed("<outside any test>", null, "exception", Terminal.Plain(error.Text("message") ?? "Playwright reported an error."));
        }
    }

    private static void Suite(JsonElement suite, string? path, TestCollector tests)
    {
        var title = suite.Text("title");
        var here = path is null ? title : string.IsNullOrEmpty(title) ? path : $"{path} > {title}";
        foreach (var spec in suite.Items("specs"))
        {
            foreach (var test in spec.Items("tests"))
            {
                var project = test.Text("projectName");
                var key = $"{here} > {spec.Text("title")}{(string.IsNullOrEmpty(project) ? string.Empty : $" [{project}]")}";
                var expectsFailure = test.Text("expectedStatus") == "failed";
                foreach (var run in test.Items("results"))
                {
                    var duration = run.Number("duration") is { } time ? Values.Milliseconds(time) : (ExactDecimal?)null;
                    var message = Terminal.Plain(run.At("error.message")?.ToString() ?? string.Empty);
                    switch (run.Text("status"))
                    {
                        case "passed" when !expectsFailure:
                        case "failed" when expectsFailure:
                            tests.Passed(key, duration);
                            break;
                        case "skipped" or null:
                            tests.Skipped(key, null);
                            break;
                        case var status:
                            tests.Failed(key, duration, status == "timedOut" ? "timeout" : "assertion", message);
                            break;
                    }
                }

                if (!test.Items("results").Any())
                {
                    tests.Skipped(key, test.Text("status"));
                }
            }
        }

        foreach (var child in suite.Items("suites"))
        {
            Suite(child, here, tests);
        }
    }
}

/// <summary>Removes the colours a tool writes into its messages for a terminal.</summary>
internal static partial class Terminal
{
    [System.Text.RegularExpressions.GeneratedRegex("\u001b\\[[0-9;?]*[ -/]*[@-~]", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Escapes();

    public static string Plain(string text) => Escapes().Replace(text, string.Empty);
}
