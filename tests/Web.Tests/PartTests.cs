using Diffra.Converters;
using Diffra.Engine;
using Diffra.Testing;
using Diffra.Web.Parts;
using Diffra.Web.Sources;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace Diffra.Web.Tests;

/// <summary>The parts of the pages, written as HTML the way a server would.</summary>
public static class PartTests
{
    public static void Add(Suite suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        suite.Group("parts")
            .Test("a result is written whole, and its text is only ever text", Results)
            .Test("a flame graph lays out shares, and says which grew", Flames)
            .Test("a module map shows what was added, removed and wrong", Modules)
            .Test("a trend has its numbers as a table too", Trend)
            .Test("a long list comes in pages", Long)
            .Test("every converter's kind of data has a picture or a table", Data);
    }

    private static void Results()
    {
        var result = SourceTests.Wait(new DemoSource().Result("latest"));
        var html = Write<ResultView>(("Result", result with { Subject = "<img src=x onerror=alert(1)>" }), ("CommitHref", "https://github.com/o/r"));
        Check.Contains("<h1 tabindex=\"-1\">Needs action:", html);
        Check.Contains("&lt;img src=x", html);
        Check.Absent("<img", html);
        Check.Equal(result.Datasets.Count, html.Split("class=\"dataset\"").Length - 1);
        Check.Contains("case 4", html);
        Check.Absent(" style=", html);
    }

    private static void Flames()
    {
        var tree = Frame.Of(new Dictionary<string, double> { ["a;b"] = 1, ["a;c"] = 1 }, new Dictionary<string, double> { ["a;b"] = 30, ["a;c"] = 10, ["a"] = 40 });
        var a = tree.Children.Single();
        Check.Equal((1.0, 1.0), (a.Before, a.After));
        Check.Equal("all 0 1 0|a 0 1 1|b 0 0.375 2|c 0.375 0.125 2", string.Join('|', tree.Layout().Select(place => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{place.Frame.Name} {place.Left} {place.Width} {place.Row}"))));
        Check.Equal("a b", string.Join(' ', tree.Layout(0.2).Skip(1).Select(place => place.Frame.Name)));
        Check.Equal(3, tree.Depth);
        var html = Write<FlameGraph>(("After", new Dictionary<string, double> { ["a;b"] = 9, ["a;c"] = 1 }), ("Before", new Dictionary<string, double> { ["a;b"] = 5, ["a;c"] = 5 }));
        Check.Contains("class=\"frame more strong\"", html);
        Check.Contains("b: 50% → 90%", html);
        Check.Equal(string.Empty, Write<FlameGraph>(("After", new Dictionary<string, double>())).Trim());
    }

    private static void Modules()
    {
        var (after, before) = (View(0, "architecture"), View(1, "architecture"));
        var html = Write<ModuleMap>(("After", after), ("Before", before));
        Check.Equal(7, html.Split("class=\"module\"").Length - 1);
        Check.Contains("class=\"link added wrong\"", html);
        Check.Contains("cache → renderer, against the layers or in a cycle", html);
        Check.True(html.IndexOf(">entry<", StringComparison.Ordinal) < html.IndexOf(">core<", StringComparison.Ordinal), "the layer that uses the others is on top");
        Check.Contains("class=\"link removed ", Write<ModuleMap>(("After", before), ("Before", after)));
    }

    private static void Trend()
    {
        var line = SourceTests.Wait(new DemoSource().Series()).Single(series => series.Name == "size total");
        var html = Write<TrendChart>(("Line", line), ("Address", (Func<string?, string>)new DemoSource().Address));
        Check.Equal(24, html.Split("<tr><th scope=\"row\">").Length - 1);
        Check.Contains($"href=\"demo/{DemoSource.Commit(24)}\"", html);
        Check.Contains("KiB", html);
        Check.Absent("NaN", html);
        Check.Contains("5", Write<TrendChart>(("Line", line with { Points = [new TrendPoint(DemoSource.Commit(1), DateTimeOffset.UnixEpoch, null, "5")] }), ("Address", (Func<string?, string>)new DemoSource().Address)));
        Check.Equal("M0 18L50 10L100 2", Plot.Path([1, 2, 3], 100, 20, 2));
        Check.Equal("M0 10L100 10", Plot.Path([7, 7], 100, 20, 2));
    }

    private static void Long()
    {
        RenderFragment<IReadOnlyList<int>> show = items => builder => builder.AddContent(0, $"[{string.Join(' ', items)}]");
        Check.Contains("1 to 50 of 120", Write<Pages<int>>(("Items", Enumerable.Range(1, 120).ToList()), ("Text", (Func<int, string>)(item => $"{item}")), ("ChildContent", show)));
        var brief = Write<Pages<int>>(("Items", Enumerable.Range(1, 3).ToList()), ("Text", (Func<int, string>)(item => $"{item}")), ("ChildContent", show));
        Check.Contains("[1 2 3]", brief);
        Check.Absent("Filter", brief);
    }

    private static void Data()
    {
        foreach (var dataset in SourceTests.Wait(new DemoSource().Result("latest")).Datasets.Where(dataset => dataset.Name != "startup"))
        {
            var html = Write<DatasetView>(("Type", dataset.Type), ("After", View(0, dataset.Name)), ("Before", View(1, dataset.Name)));
            Check.True(html.Contains("<table>", StringComparison.Ordinal), $"{dataset.Name} has a table");
            Check.Absent("NaN", html);
        }

        Check.Contains("execution 1.63 min, queue 6 s, conclusion success", Write<DatasetView>(("Type", "diffra/ci-timing@1"), ("After", View(0, "ci"))));

        var converted = ConverterRegistry.All.First(converter => converter.Name == "junit").Convert([new InputFile("a.xml", "<testsuites><testsuite name=\"s\"><testcase classname=\"A\" name=\"one\" time=\"0.1\"/></testsuite></testsuites>"u8.ToArray())], new ConverterContext());
        Check.Contains("one", Write<DatasetView>(("Type", "diffra/test-results@1"), ("After", Samples.View(converted.Data!))));
        Check.Contains("…", Samples.Indented(converted.Data!, 10));
    }

    private static DatasetValues View(int back, string dataset) => RecordView.Of([DemoSource.All[back]], Shapes.Empty).Datasets.Single(values => values.Dataset == dataset);

    private static string Write<T>(params (string Name, object? Value)[] parameters) where T : IComponent
    {
        using var services = new ServiceCollection().AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance).AddSingleton<IJSRuntime>(new NoScript()).BuildServiceProvider();
        using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = SourceTests.Wait(renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<T>(ParameterView.FromDictionary(parameters.ToDictionary(pair => pair.Name, pair => pair.Value)))).ToHtmlString()));

        // The writer escapes more than it must, and what a reader sees is easier to check.
        return html.Replace("&#x2192;", "→", StringComparison.Ordinal).Replace("&#x2026;", "…", StringComparison.Ordinal).Replace("&#x2212;", "−", StringComparison.Ordinal);
    }

    private sealed class NoScript : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => throw new NotSupportedException();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => throw new NotSupportedException();
    }
}
