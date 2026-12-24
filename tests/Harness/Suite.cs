using System.Diagnostics;
using System.Globalization;
using System.Xml.Linq;

namespace Diffra.Testing;

/// <summary>
/// The test runner every executable suite here shares. It runs all tests even when one fails, prints one line
/// for each, and can write JUnit XML, which Diffra then records about itself.
/// </summary>
public sealed class Suite(string name)
{
    private readonly List<(string Group, string Name, Action Run)> tests = [];
    private string group = "all";

    /// <summary>Names the group that the tests added next belong to.</summary>
    public Suite Group(string title)
    {
        group = title;
        return this;
    }

    public Suite Test(string title, Action run)
    {
        tests.Add((group, title, run));
        return this;
    }

    /// <summary>
    /// Runs the tests and returns the exit code. <c>--only a,b</c> runs the groups whose name holds one of the
    /// texts, <c>--part 1/3</c> runs every third group, and <c>--junit file</c> writes the results.
    /// </summary>
    public int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var only = Option(args, "--only")?.Split(',');
        var part = Option(args, "--part")?.Split('/').Select(text => int.Parse(text, CultureInfo.InvariantCulture)).ToArray();
        var groups = tests.Select(test => test.Group).Distinct().ToList();
        var chosen = tests.Where(test =>
            (only is null || only.Any(text => test.Group.Contains(text, StringComparison.OrdinalIgnoreCase)))
            && (part is null || groups.IndexOf(test.Group) % part[1] == part[0] - 1)).ToList();

        var cases = new List<XElement>();
        var failed = 0;
        var whole = Stopwatch.StartNew();
        foreach (var test in chosen)
        {
            var time = Stopwatch.StartNew();
            var result = new XElement("testcase", new XAttribute("classname", $"{name}.{test.Group}"), new XAttribute("name", test.Name));
            try
            {
                test.Run();
                Console.WriteLine($"PASS {test.Group}: {test.Name}");
            }
#pragma warning disable CA1031 // A test may fail with any exception; the runner reports it and goes on.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                failed++;
                Console.WriteLine($"FAIL {test.Group}: {test.Name}\n{exception}");
                result.Add(new XElement("failure", new XAttribute("message", Printable(exception.Message)), Printable(exception.ToString())));
            }

            result.Add(new XAttribute("time", time.Elapsed.TotalSeconds.ToString("0.000000", CultureInfo.InvariantCulture)));
            cases.Add(result);
        }

        if (Option(args, "--junit") is { } path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            new XDocument(new XElement("testsuites", new XElement(
                "testsuite",
                new XAttribute("name", name),
                new XAttribute("tests", chosen.Count),
                new XAttribute("failures", failed),
                new XAttribute("time", whole.Elapsed.TotalSeconds.ToString("0.000000", CultureInfo.InvariantCulture)),
                cases))).Save(path);
        }

        Console.WriteLine($"{name}: {chosen.Count - failed} of {chosen.Count} passed in {whole.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s.");
        return failed > 0 || chosen.Count == 0 ? 1 : 0;
    }

    private static string? Option(string[] args, string option)
    {
        var index = Array.IndexOf(args, option);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static string Printable(string text) => new([.. text.Where(System.Xml.XmlConvert.IsXmlChar)]);
}

/// <summary>Assertions that say what differs.</summary>
public static class Check
{
    public static void Equal<T>(T expected, T actual, string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{(what is null ? string.Empty : what + ": ")}expected '{expected}', got '{actual}'.");
        }
    }

    public static void True(bool condition, string what)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Expected: {what}.");
        }
    }

    public static void Contains(string expected, string actual)
    {
        ArgumentNullException.ThrowIfNull(actual);
        if (!actual.Contains(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected text holding '{expected}', got: {actual}");
        }
    }

    public static void Absent(string unexpected, string actual)
    {
        ArgumentNullException.ThrowIfNull(actual);
        if (actual.Contains(unexpected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Expected text without '{unexpected}', got: {actual}");
        }
    }

    public static TException Throws<TException>(Action action) where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            action();
        }
        catch (TException exception)
        {
            return exception;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}, but nothing was thrown.");
    }
}

/// <summary>A folder under the repository's ignored <c>temp</c>, removed when disposed.</summary>
public sealed class TemporaryFolder : IDisposable
{
    public TemporaryFolder(string name)
    {
        Root = Path.Combine(Repository(), "temp", $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string Write(string path, string text)
    {
        var full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    /// <summary>The folder that holds <c>Diffra.slnx</c>.</summary>
    public static string Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Diffra.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new InvalidOperationException("The tests run from a build inside the repository.");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temporary folder is harmless.
        }
    }
}
