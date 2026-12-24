using System.Text.Json;
using System.Text.RegularExpressions;

namespace Diffra.Regression;

public sealed record DeclaredBreakRule(
    string DocumentKind,
    string JsonPath,
    string Reason,
    Func<JsonElement, JsonElement, bool>? Validator = null,
    Func<JsonElement, JsonElement, bool>? RootValidator = null);

public static class DeclaredBreakAllowList
{
    private static readonly List<DeclaredBreakRule> Rules =
    [
        // PR #115: Keep host runtime out of Delta identity
        new(
            DocumentKind: "delta",
            JsonPath: "/provenance/environment/runtime",
            Reason: "DECLARED-BREAK delta-identity-runtime (PR #115)",
            Validator: (expected, actual) =>
                expected.ValueKind == JsonValueKind.String &&
                IsPatchVersionRuntimeString(expected.GetString()) &&
                actual.ValueKind == JsonValueKind.String &&
                actual.GetString() == "dotnet"
        ),
        new(
            DocumentKind: "delta",
            JsonPath: "/id",
            Reason: "DECLARED-BREAK delta-identity-runtime (PR #115)",
            Validator: (expected, actual) =>
                expected.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(expected.GetString()) &&
                actual.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(actual.GetString())
        ),

        // Evidence host environment variance for collect cases across platforms/runtimes
        new(
            DocumentKind: "evidence",
            JsonPath: "/environment/platform",
            Reason: "ENVIRONMENT-PLATFORM host-platform-drift (diffra collect records host OS)",
            Validator: (expected, actual) =>
                expected.ValueKind == JsonValueKind.String &&
                actual.ValueKind == JsonValueKind.String
        ),
        new(
            DocumentKind: "evidence",
            JsonPath: "/environment/runtime",
            Reason: "ENVIRONMENT-RUNTIME host-runtime-drift (diffra collect records host framework)",
            Validator: (expected, actual) =>
                expected.ValueKind == JsonValueKind.String &&
                actual.ValueKind == JsonValueKind.String
        ),
        // Only the version of the single dotnet-sdk tool entry may vary. The tool id, the array
        // length, and any key added to or removed from a tool entry are not allow-listed, so they
        // surface as their own differences and fail.
        new(
            DocumentKind: "evidence",
            JsonPath: "/environment/tools/0/version",
            Reason: "ENVIRONMENT-TOOLS host-sdk-drift (diffra collect records host SDK version)",
            Validator: (expected, actual) =>
                expected.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(expected.GetString()) &&
                actual.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(actual.GetString()),
            RootValidator: (expectedRoot, actualRoot) =>
                IsSingleDotnetSdkToolEntry(expectedRoot) &&
                IsSingleDotnetSdkToolEntry(actualRoot)
        ),
        new(
            DocumentKind: "evidence",
            JsonPath: "/id",
            Reason: "IDENTITY-UNVERIFIED evidence-environment-drift (diffra collect incorporates host environment in Evidence ID)",
            Validator: (expected, actual) =>
                expected.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(expected.GetString()) &&
                actual.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(actual.GetString())
        ),
    ];

    public static bool TryMatch(
        string documentKind,
        string jsonPath,
        JsonElement expectedRoot,
        JsonElement actualRoot,
        out string reason)
    {
        reason = "";

        foreach (var rule in Rules)
        {
            if (!string.Equals(rule.DocumentKind, documentKind, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!string.Equals(rule.JsonPath, jsonPath, StringComparison.Ordinal))
            {
                continue;
            }

            if (rule.RootValidator != null && !rule.RootValidator(expectedRoot, actualRoot))
            {
                return false;
            }

            if (rule.Validator != null)
            {
                var hasExp = JsonDiff.TryResolvePointer(expectedRoot, jsonPath, out var expVal);
                var hasAct = JsonDiff.TryResolvePointer(actualRoot, jsonPath, out var actVal);

                if (!hasExp || !hasAct || !rule.Validator(expVal, actVal))
                {
                    return false;
                }
            }

            reason = rule.Reason;
            return true;
        }

        return false;
    }

    public const string HtmlReportLayoutReason = "DECLARED-BREAK html-report-layout (design-system report layout)";

    // The HTML report is a page for a person, not a protocol document, and its layout was replaced by the design
    // system's. The frozen 0.0.1-alpha.1 pages stay as that release wrote them. A page that differs from one is
    // accepted only when the frozen page has the old layout, the candidate has the new one, both give the same
    // verdict, and every path, finding ID and document ID on the frozen page is still on the candidate's.
    public static bool TryMatchHtmlReport(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, out string reason)
    {
        const string Title = "<title>Diffra comparison report</title>";
        const string OldLayout = "<caption>Recorded Delta changes</caption>";
        var frozen = System.Text.Encoding.UTF8.GetString(expected);
        var candidate = System.Text.Encoding.UTF8.GetString(actual);
        var matched = frozen.Contains(Title, StringComparison.Ordinal) && candidate.Contains(Title, StringComparison.Ordinal) &&
            frozen.Contains(OldLayout, StringComparison.Ordinal) && !candidate.Contains(OldLayout, StringComparison.Ordinal) &&
            candidate.Contains("id=\"provenance-heading\"", StringComparison.Ordinal) &&
            Regex.Match(frozen, "class=\"verdict-banner[ a-z-]*").Value == Regex.Match(candidate, "class=\"verdict-banner( verdict-[a-z-]+)?").Value &&
            Regex.Matches(frozen, "<code>[^<]*</code>|sha256:[0-9a-f]{64}").All(kept => candidate.Contains(kept.Value, StringComparison.Ordinal));
        reason = matched ? HtmlReportLayoutReason : "";
        return matched;
    }

    private static bool IsSingleDotnetSdkToolEntry(JsonElement root)
    {
        if (!JsonDiff.TryResolvePointer(root, "/environment/tools", out var tools) ||
            tools.ValueKind != JsonValueKind.Array ||
            tools.GetArrayLength() != 1)
        {
            return false;
        }

        var entry = tools[0];
        if (entry.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var props = entry.EnumerateObject().ToList();
        return props.Count == 2 &&
               entry.TryGetProperty("id", out var id) &&
               id.ValueKind == JsonValueKind.String &&
               string.Equals(id.GetString(), "dotnet-sdk", StringComparison.Ordinal) &&
               entry.TryGetProperty("version", out var version) &&
               version.ValueKind == JsonValueKind.String;
    }

    private static bool IsPatchVersionRuntimeString(string? runtime)
    {
        if (string.IsNullOrWhiteSpace(runtime))
        {
            return false;
        }

        var trimmed = runtime.Trim();
        if (trimmed.StartsWith(".NET ", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[".NET ".Length..].Trim();
        }

        if (Version.TryParse(trimmed, out var v) && v.Build >= 0)
        {
            return true;
        }

        return Regex.IsMatch(trimmed, @"^\d+\.\d+\.\d+");
    }

    public static bool IsExactInvariantDeltaEnvironment(JsonElement envElement)
    {
        if (envElement.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var props = envElement.EnumerateObject().ToList();
        return props.Count == 1 &&
               string.Equals(props[0].Name, "runtime", StringComparison.Ordinal) &&
               props[0].Value.ValueKind == JsonValueKind.String &&
               string.Equals(props[0].Value.GetString(), "dotnet", StringComparison.Ordinal);
    }
}
