using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>Trivy JSON: vulnerabilities, misconfigurations, secrets and licences.</summary>
internal sealed class TrivyFormat() : FindingFormat("trivy", "Trivy JSON")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("SchemaVersion") is null)
        {
            throw new ConverterException($"'{file.Path}' is not Trivy JSON: it has no SchemaVersion.");
        }

        foreach (var result in document.RootElement.Items("Results"))
        {
            var target = result.Text("Target") ?? FindingCollector.NoPath;
            foreach (var item in result.Items("Vulnerabilities"))
            {
                // Keyed by package, not version, so an upgrade that is still affected is the same finding.
                var package = item.Text("PkgName") ?? "unknown";
                var fixedIn = item.Text("FixedVersion") is { Length: > 0 } version ? $", fixed in {version}" : ", no fix";
                findings.Add(tool, item.Text("VulnerabilityID") ?? "unknown", Severity(item), target, null, $"{package} {item.Text("InstalledVersion")}: {item.Text("Title")}{fixedIn}", package);
            }

            foreach (var item in result.Items("Misconfigurations"))
            {
                if (item.Text("Status") is null or "FAIL")
                {
                    findings.Add(tool, item.Text("ID") ?? "unknown", Severity(item), target, item.Get("CauseMetadata")?.Whole("StartLine"), item.Text("Message") ?? item.Text("Title") ?? string.Empty);
                }
            }

            foreach (var item in result.Items("Secrets"))
            {
                // The matched text is the secret itself, so only the rule's title is kept.
                findings.Add(tool, item.Text("RuleID") ?? "secret", Severity(item), target, item.Whole("StartLine"), item.Text("Title") ?? "Secret");
            }

            foreach (var item in result.Items("Licenses"))
            {
                findings.Add(tool, "licence", Severity(item), target, null, $"{item.Text("PkgName")}: {item.Text("Name")}", item.Text("PkgName"));
            }
        }
    }

    private static string Severity(JsonElement item) => FindingCollector.Level(item.Text("Severity"));
}

/// <summary>OSV-Scanner JSON.</summary>
internal sealed class OsvFormat() : FindingFormat("osv", "OSV-Scanner JSON", "osv-scanner")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("results") is not { ValueKind: JsonValueKind.Array } results)
        {
            throw new ConverterException($"'{file.Path}' is not OSV-Scanner JSON: it has no results.");
        }

        foreach (var result in results.EnumerateArray())
        {
            var path = Path(result.At("source.path")?.ToString(), context);
            foreach (var package in result.Items("packages"))
            {
                var name = package.At("package.name")?.ToString() ?? "unknown";
                foreach (var vulnerability in package.Items("vulnerabilities"))
                {
                    var id = vulnerability.Text("id") ?? "unknown";
                    findings.Add(tool, id, Severity(package, id, vulnerability), path, null, $"{name} {package.At("package.version")}: {vulnerability.Text("summary") ?? vulnerability.Text("details") ?? id}", name);
                }
            }
        }
    }

    // The group a vulnerability is in holds its CVSS score; the advisory may state a word instead.
    private static string Severity(JsonElement package, string id, JsonElement vulnerability)
    {
        foreach (var group in package.Items("groups"))
        {
            if (group.Items("ids").Any(member => member.ToString() == id) && group.Number("max_severity") is { } score)
            {
                return score >= ExactDecimal.From(7) ? "error" : score >= ExactDecimal.From(4) ? "warning" : "note";
            }
        }

        return FindingCollector.Level(vulnerability.At("database_specific.severity")?.ToString());
    }
}

/// <summary><c>npm audit --json</c>, from npm 7 on.</summary>
internal sealed class NpmAuditFormat() : FindingFormat("npm-audit", "npm audit --json")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("vulnerabilities") is not { ValueKind: JsonValueKind.Object } packages)
        {
            throw new ConverterException($"'{file.Path}' is not npm audit JSON from npm 7 or later: it has no vulnerabilities.");
        }

        var seen = new HashSet<(string, string)>();
        foreach (var package in packages.EnumerateObject())
        {
            // An entry that is only text names another package here, which has the advisory itself.
            foreach (var advisory in package.Value.Items("via").Where(via => via.ValueKind == JsonValueKind.Object))
            {
                var name = advisory.Text("name") ?? package.Name;
                var id = advisory.Text("url") is { } url && url.LastIndexOf('/') is var slash and >= 0 ? url[(slash + 1)..] : advisory.Text("source") ?? "unknown";
                if (seen.Add((name, id)))
                {
                    findings.Add(tool, id, FindingCollector.Level(advisory.Text("severity")), "package-lock.json", null, $"{name} {advisory.Text("range")}: {advisory.Text("title")}", name);
                }
            }
        }
    }
}

/// <summary>
/// The mutation testing report Stryker.NET, StrykerJS and Stryker4s share. A mutant that survived or that no
/// test covers is a finding; one a test killed is not.
/// </summary>
internal sealed class StrykerFormat() : FindingFormat("stryker", "Mutation testing report JSON: Stryker.NET, StrykerJS, Stryker4s")
{
    protected override void Read(InputFile file, ConverterContext context, string tool, FindingCollector findings)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("files") is not { ValueKind: JsonValueKind.Object } files)
        {
            throw new ConverterException($"'{file.Path}' is not a mutation testing report: it has no files.");
        }

        var folder = document.RootElement.Text("projectRoot");
        foreach (var source in files.EnumerateObject())
        {
            var path = Values.RepositoryPath(source.Name, context.Root, folder);
            foreach (var mutant in source.Value.Items("mutants"))
            {
                var status = mutant.Text("status");
                if (status is not ("Survived" or "NoCoverage"))
                {
                    continue;
                }

                var mutator = mutant.Text("mutatorName") ?? "mutant";
                var replacement = mutant.Text("replacement") ?? mutant.Text("description") ?? string.Empty;
                findings.Add(
                    tool,
                    mutator,
                    status == "Survived" ? "warning" : "note",
                    path,
                    mutant.At("location.start.line").Number() is { } line ? (long)line.Digits : null,
                    $"{(status == "Survived" ? "Survived" : "Not covered")}: {replacement}",
                    Values.Digest($"{mutator}\n{replacement}"));
            }
        }
    }
}
