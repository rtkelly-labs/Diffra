using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Diffra.Protocol;

namespace Diffra.Converters;

/// <summary>Small readers the converters share, all exact and culture-independent.</summary>
internal static class Values
{
    /// <summary>The decimal places a converted number keeps (docs/datasets.md#the-shape-of-data).</summary>
    public const int Places = 9;

    private static readonly ExactDecimal NanosecondsPerSecond = ExactDecimal.From(1_000_000_000);

    public static JsonElement? Get(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    /// <summary>The value at a dotted path, such as <c>Statistics.Mean</c>.</summary>
    public static JsonElement? At(this JsonElement element, string path)
    {
        JsonElement? current = element;
        foreach (var name in path.Split('.'))
        {
            current = current?.Get(name);
        }

        return current;
    }

    public static string? Text(this JsonElement element, string name) =>
        element.Get(name) is { } value ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText() : null;

    public static IEnumerable<JsonElement> Items(this JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Array } array ? array.EnumerateArray() : [];

    public static IEnumerable<JsonElement> Items(this JsonElement element, string name) => element.Get(name).Items();

    public static IEnumerable<JsonProperty> Members(this JsonElement? element) =>
        element is { ValueKind: JsonValueKind.Object } value ? value.EnumerateObject() : [];

    /// <summary>A JSON number, or a string holding one, or null when it is neither.</summary>
    public static ExactDecimal? Number(this JsonElement? element) => element switch
    {
        { ValueKind: JsonValueKind.Number } value => Number(value.GetRawText()),
        { ValueKind: JsonValueKind.String } value => Number(value.GetString()),
        _ => null,
    };

    public static ExactDecimal? Number(this JsonElement element, string name) => element.Get(name).Number();

    public static ExactDecimal? Number(string? text) => ExactDecimal.TryParse(text?.Trim(), out var value) ? value : null;

    public static long Whole(this JsonElement element, string name) =>
        element.Number(name) is { Places: 0 } value && value.Digits <= long.MaxValue && value.Digits >= long.MinValue ? (long)value.Digits : 0;

    /// <summary>Whole nanoseconds from seconds.</summary>
    public static ExactDecimal Seconds(ExactDecimal seconds) => (seconds * NanosecondsPerSecond).Round(0);

    public static ExactDecimal Milliseconds(ExactDecimal value) => (value * ExactDecimal.From(1_000_000)).Round(0);

    /// <summary>Nanoseconds in one of a unit, or null when the unit is not a time.</summary>
    public static ExactDecimal? Nanoseconds(string unit) => unit switch
    {
        "ns" or "nanoseconds" => ExactDecimal.From(1),
        "us" or "µs" or "μs" or "microseconds" => ExactDecimal.From(1_000),
        "ms" or "milliseconds" => ExactDecimal.From(1_000_000),
        "s" or "sec" or "seconds" => NanosecondsPerSecond,
        "m" or "min" or "minutes" => ExactDecimal.From(60_000_000_000),
        _ => null,
    };

    public static string? Attribute(this XElement element, string name) => element.Attribute(XName.Get(name))?.Value;

    /// <summary>Elements with a local name, whatever namespace a tool puts them in.</summary>
    public static IEnumerable<XElement> Named(this XElement element, string name) => element.Elements().Where(child => child.Name.LocalName == name);

    public static IEnumerable<XElement> Below(this XElement element, string name) => element.Descendants().Where(child => child.Name.LocalName == name);

    public static ExactDecimal Ratio(long part, long whole) =>
        whole == 0 ? ExactDecimal.Zero : ExactDecimal.From(part).DivideBy(ExactDecimal.From(whole), 6);

    public static string Digest(string text, int length = 12) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..length];

    /// <summary>
    /// A path a tool wrote, made relative to the repository. One outside it is kept as
    /// <c>&lt;outside&gt;/&lt;digest&gt;/&lt;name&gt;</c>, so that two outside files do not collide.
    /// </summary>
    public static string RepositoryPath(string path, string? root, string? folder = null)
    {
        var text = path.Replace('\\', '/').Trim();
        if (text.StartsWith("file://", StringComparison.Ordinal))
        {
            text = Uri.UnescapeDataString(text["file://".Length..]);
        }

        if (!IsAbsolute(text) && folder is { Length: > 0 })
        {
            text = folder.Replace('\\', '/').TrimEnd('/') + "/" + text;
        }

        if (IsAbsolute(text))
        {
            var prefix = root?.Replace('\\', '/').TrimEnd('/') + "/";
            if (root is not null && text.StartsWith(prefix, StringComparison.Ordinal))
            {
                text = text[prefix.Length..];
            }
            else if (CheckoutPath(text) is { } known)
            {
                text = known;
            }
            else
            {
                return Outside(path);
            }
        }

        var segments = new List<string>();
        foreach (var segment in text.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count == 0)
                {
                    return Outside(path);
                }

                segments.RemoveAt(segments.Count - 1);
                continue;
            }

            segments.Add(segment);
        }

        return segments.Count == 0 ? Outside(path) : string.Join('/', segments);
    }

    private static bool IsAbsolute(string path) =>
        path.StartsWith('/') || (path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '/');

    // A report is often written by a container or another job, whose checkout is not this one. The hosts'
    // documented checkout folders are recognised, so that the same file has the same key in both.
    private static string? CheckoutPath(string path)
    {
        string[] twoDeep = ["/home/runner/work/", "D:/a/", "/Users/runner/work/", "/__w/", "/builds/"];
        foreach (var prefix in twoDeep)
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal))
            {
                var parts = path[prefix.Length..].Split('/', 3);
                return parts.Length == 3 ? parts[2] : null;
            }
        }

        foreach (var prefix in (string[])["/github/workspace/", "/opt/atlassian/pipelines/agent/build/"])
        {
            if (path.StartsWith(prefix, StringComparison.Ordinal))
            {
                return path[prefix.Length..];
            }
        }

        return null;
    }

    private static string Outside(string path)
    {
        var name = path.Replace('\\', '/').TrimEnd('/').Split('/')[^1];
        return $"<outside>/{Digest(path)}/{(name.Length == 0 ? "file" : name)}";
    }

    public static string Count(long number) => number.ToString(CultureInfo.InvariantCulture);
}
