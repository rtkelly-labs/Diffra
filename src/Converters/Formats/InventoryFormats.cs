using System.Text.Json;
using System.Text.RegularExpressions;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// Gathers packages, keyed <c>ecosystem/name</c> with no version, so an upgrade is a change to one package
/// rather than one removed and one added. Several versions of a package are kept together.
/// </summary>
internal sealed class PackageCollector
{
    private readonly SortedDictionary<string, Package> packages = new(StringComparer.Ordinal);

    private sealed record Package(SortedSet<string> Versions, SortedSet<string> Licences, string? Scope);

    public void Add(string ecosystem, string name, string? version, string? licence = null, string? scope = null)
    {
        var key = $"{ecosystem}/{name}";
        if (!packages.TryGetValue(key, out var held))
        {
            packages[key] = held = new Package(new(StringComparer.Ordinal), new(StringComparer.Ordinal), scope);
        }

        if (!string.IsNullOrEmpty(version))
        {
            held.Versions.Add(version);
        }

        if (!string.IsNullOrEmpty(licence))
        {
            held.Licences.Add(licence);
        }

        // A package used both ways counts as the one that ships.
        if (held.Scope == "development" && scope != "development")
        {
            packages[key] = held with { Scope = scope };
        }
    }

    public void Write(DatasetBuilder output)
    {
        output.Empty("packages");
        foreach (var (key, package) in packages)
        {
            output.Keyed("packages", key, [("version", Join(package.Versions)), ("licence", Join(package.Licences)), ("scope", package.Scope)]);
        }

        if (packages.Values.Any(package => package.Licences.Count > 0))
        {
            foreach (var group in packages.Values.GroupBy(package => Join(package.Licences) ?? "unknown"))
            {
                output.Keyed("licences", group.Key, ExactDecimal.From(group.Count()), group.Count());
            }
        }

        output.Scalar("total", packages.Count);
    }

    private static string? Join(SortedSet<string> values) => values.Count == 0 ? null : string.Join(", ", values);
}

/// <summary>A converter for one SBOM or lock file format.</summary>
internal abstract class InventoryFormat(string name, string reads) : FormatConverter(name, DatasetCatalog.Inventory, reads)
{
    protected sealed override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var packages = new PackageCollector();
        foreach (var file in files)
        {
            Read(file, context, packages);
        }

        packages.Write(output);
    }

    protected abstract void Read(InputFile file, ConverterContext context, PackageCollector packages);

    /// <summary>The ecosystem, name and version of a package URL such as <c>pkg:npm/%40scope/name@1.0.0</c>.</summary>
    protected static (string Ecosystem, string Name, string? Version)? PackageUrl(string? url)
    {
        if (url?.StartsWith("pkg:", StringComparison.Ordinal) != true)
        {
            return null;
        }

        var text = url["pkg:".Length..].Split('?', '#')[0];
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0)
        {
            return null;
        }

        var at = text.LastIndexOf('@');
        var name = at > slash ? text[(slash + 1)..at] : text[(slash + 1)..];
        return (text[..slash], Uri.UnescapeDataString(name), at > slash ? Uri.UnescapeDataString(text[(at + 1)..]) : null);
    }
}

internal sealed class CycloneDxFormat() : InventoryFormat("cyclonedx", "CycloneDX SBOMs, JSON or XML")
{
    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        if (file.Bytes.AsSpan().TrimStart(" \t\r\n\u00EF\u00BB\u00BF"u8).StartsWith("<"u8))
        {
            var root = Input.ParseXml(file);
            if (root.Name.LocalName != "bom")
            {
                throw new ConverterException($"'{file.Path}' is not a CycloneDX SBOM.");
            }

            foreach (var component in root.Below("component").Where(component => component.Parent?.Name.LocalName == "components"))
            {
                string? Child(string name) => component.Named(name).FirstOrDefault()?.Value;
                var licences = component.Named("licenses").SelectMany(list => list.Descendants().Where(item => item.Name.LocalName is "id" or "expression" || (item.Name.LocalName == "name" && item.Parent?.Name.LocalName == "license"))).Select(item => item.Value);
                Add(packages, Child("purl"), component.Attr("type"), Child("group"), Child("name"), Child("version"), licences, Child("scope"));
            }

            return;
        }

        using var document = Input.ParseJson(file);
        if (document.RootElement.Text("bomFormat") != "CycloneDX")
        {
            throw new ConverterException($"'{file.Path}' is not a CycloneDX SBOM.");
        }

        Components(document.RootElement, packages, 0);
    }

    private static void Components(JsonElement parent, PackageCollector packages, int depth)
    {
        foreach (var component in parent.Items("components"))
        {
            var licences = component.Items("licenses").Select(item => item.Text("expression") ?? item.At("license.id")?.ToString() ?? item.At("license.name")?.ToString()).OfType<string>();
            Add(packages, component.Text("purl"), component.Text("type"), component.Text("group"), component.Text("name"), component.Text("version"), licences, component.Text("scope"));
            Components(component, packages, depth + 1);
        }
    }

    private static void Add(PackageCollector packages, string? url, string? type, string? group, string? name, string? version, IEnumerable<string> licences, string? scope)
    {
        var known = PackageUrl(url);
        var licence = string.Join(" AND ", licences.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        packages.Add(known?.Ecosystem ?? type ?? "component", known?.Name ?? (string.IsNullOrEmpty(group) ? name ?? "unnamed" : $"{group}/{name}"), known?.Version ?? version, licence, scope == "excluded" ? "development" : scope);
    }
}

internal sealed class SpdxFormat() : InventoryFormat("spdx", "SPDX 2 SBOMs in JSON, as GitHub and Syft write them")
{
    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        using var document = Input.ParseJson(file);

        // GitHub's API wraps the document in an 'sbom' member.
        var root = document.RootElement.Get("sbom") ?? document.RootElement;
        if (root.Text("spdxVersion")?.StartsWith("SPDX-2", StringComparison.Ordinal) != true)
        {
            throw new ConverterException($"'{file.Path}' is not an SPDX 2 JSON document.");
        }

        var described = root.Items("documentDescribes").Select(item => item.ToString())
            .Concat(root.Items("relationships").Where(item => item.Text("relationshipType") == "DESCRIBES").Select(item => item.Text("relatedSpdxElement"))).ToHashSet();
        foreach (var package in root.Items("packages").Where(package => !described.Contains(package.Text("SPDXID"))))
        {
            var known = package.Items("externalRefs").Where(item => item.Text("referenceType") == "purl").Select(item => PackageUrl(item.Text("referenceLocator"))).FirstOrDefault(item => item is not null);
            var licence = Stated(package.Text("licenseConcluded")) ?? Stated(package.Text("licenseDeclared"));
            packages.Add(known?.Ecosystem ?? "package", known?.Name ?? package.Text("name") ?? "unnamed", known?.Version ?? package.Text("versionInfo"), licence);
        }
    }

    private static string? Stated(string? licence) => licence is null or "NOASSERTION" or "NONE" ? null : licence;
}

internal sealed class NpmLockFormat() : InventoryFormat("npm-lock", "package-lock.json, versions 2 and 3")
{
    protected override string? VersionOf(InputFile file)
    {
        using var document = Input.ParseJson(file);
        return document.RootElement.Text("lockfileVersion");
    }

    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("packages") is not { ValueKind: JsonValueKind.Object } list)
        {
            throw new ConverterException($"'{file.Path}' is not a package-lock.json of version 2 or 3.");
        }

        const string folder = "node_modules/";
        foreach (var package in list.EnumerateObject())
        {
            var at = package.Name.LastIndexOf(folder, StringComparison.Ordinal);
            if (at >= 0 && package.Value.Get("link") is null)
            {
                var development = package.Value.Get("dev") is { ValueKind: JsonValueKind.True } || package.Value.Get("devOptional") is { ValueKind: JsonValueKind.True };
                packages.Add("npm", package.Value.Text("name") ?? package.Name[(at + folder.Length)..], package.Value.Text("version"), package.Value.Text("license"), development ? "development" : "runtime");
            }
        }
    }
}

/// <summary>A lock file read line by line, for the formats that have no reader in the base library.</summary>
internal abstract class LineLockFormat(string name, string reads, string ecosystem) : InventoryFormat(name, reads)
{
    protected string Ecosystem { get; } = ecosystem;

    protected static string Unquote(string text) => text.Trim().Trim('"', '\'');

    protected static void Require(bool found, InputFile file, string what)
    {
        if (!found)
        {
            throw new ConverterException($"'{file.Path}' is not {what}.");
        }
    }
}

internal sealed partial class PnpmLockFormat() : LineLockFormat("pnpm-lock", "pnpm-lock.yaml, versions 6 and 9", "npm")
{
    [GeneratedRegex(@"^  (?<quote>['""]?)/?(?<name>(?:@[^/@\s]+/)?[^@/\s:]+)@(?<version>[^(:'""\s]+)[^:]*\k<quote>:", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Entry();

    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        var known = false;
        var inside = false;
        foreach (var (_, line) in Input.Lines(file))
        {
            known |= line.StartsWith("lockfileVersion:", StringComparison.Ordinal);
            if (line.Length > 0 && line[0] is not (' ' or '#'))
            {
                inside = line.TrimEnd() == "packages:";
            }
            else if (inside && Entry().Match(line) is { Success: true } entry)
            {
                packages.Add(Ecosystem, entry.Groups["name"].Value, entry.Groups["version"].Value);
            }
        }

        Require(known, file, "a pnpm-lock.yaml");
    }
}

internal sealed partial class YarnLockFormat() : LineLockFormat("yarn-lock", "yarn.lock, classic and Berry", "npm")
{
    [GeneratedRegex(@"^""?(?<name>(?:@[^/@\s]+/)?[^@\s,""]+)@", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Entry();

    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        string? name = null;
        var any = file.Bytes.Length == 0;
        foreach (var (_, line) in Input.Lines(file))
        {
            any |= line.Contains("yarn lockfile", StringComparison.Ordinal) || line.StartsWith("__metadata:", StringComparison.Ordinal);
            if (line.Length > 0 && line[0] is not (' ' or '#'))
            {
                // A workspace of this repository is not a package it installs.
                name = Entry().Match(line) is { Success: true } entry && !line.Contains("@workspace:", StringComparison.Ordinal) ? entry.Groups["name"].Value : null;
            }
            else if (name is not null && line.TrimStart() is var text && text.StartsWith("version", StringComparison.Ordinal))
            {
                packages.Add(Ecosystem, name, Unquote(text["version".Length..].TrimStart(':', ' ')));
                name = null;
            }
        }

        Require(any, file, "a yarn.lock");
    }
}

/// <summary>Lock files made of TOML <c>[[package]]</c> tables with a name and a version.</summary>
internal sealed class TomlLockFormat(string name, string reads, string ecosystem) : LineLockFormat(name, reads, ecosystem)
{
    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        string? package = null, version = null, category = null;
        var inside = false;
        var local = false;
        var any = file.Bytes.Length == 0;

        void Close()
        {
            // A package with no source is one of this workspace's own.
            if (package is not null && !local)
            {
                packages.Add(Ecosystem, package, version, null, category == "dev" ? "development" : null);
            }

            (package, version, category, local) = (null, null, null, Ecosystem == "cargo");
        }

        foreach (var (_, line) in Input.Lines(file))
        {
            any |= line.StartsWith("version = ", StringComparison.Ordinal) || line.StartsWith("[[package]]", StringComparison.Ordinal);
            if (line.StartsWith('['))
            {
                if (inside)
                {
                    Close();
                }

                inside = line.Trim() == "[[package]]";
                local = Ecosystem == "cargo";
                continue;
            }

            var equals = line.IndexOf(" = ", StringComparison.Ordinal);
            if (!inside || equals <= 0)
            {
                continue;
            }

            var value = line[(equals + 3)..];
            switch (line[..equals])
            {
                case "name":
                    package = Unquote(value);
                    break;
                case "version":
                    version = Unquote(value);
                    break;
                case "category":
                    category = Unquote(value);
                    break;
                case "source":
                    local = value.Contains("virtual =", StringComparison.Ordinal) || value.Contains("editable =", StringComparison.Ordinal);
                    break;
            }
        }

        if (inside)
        {
            Close();
        }

        Require(any, file, $"a {Name.Replace("-lock", ".lock", StringComparison.Ordinal)} file");
    }
}

internal sealed class NuGetFormat() : InventoryFormat("nuget-lock", "NuGet packages.lock.json and project.assets.json")
{
    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("libraries") is { ValueKind: JsonValueKind.Object } libraries)
        {
            foreach (var library in libraries.EnumerateObject().Where(library => library.Value.Text("type") == "package"))
            {
                var slash = library.Name.LastIndexOf('/');
                packages.Add("nuget", library.Name[..slash], library.Name[(slash + 1)..]);
            }

            return;
        }

        if (document.RootElement.Get("dependencies") is not { ValueKind: JsonValueKind.Object } frameworks)
        {
            throw new ConverterException($"'{file.Path}' is neither a packages.lock.json nor a project.assets.json.");
        }

        foreach (var package in frameworks.EnumerateObject().SelectMany(framework => framework.Value.EnumerateObject()).Where(package => package.Value.Text("type") != "Project"))
        {
            packages.Add("nuget", package.Name, package.Value.Text("resolved"));
        }
    }
}

internal sealed partial class GoModFormat() : LineLockFormat("go-mod", "go.mod", "golang")
{
    [GeneratedRegex(@"^\s*(?:require\s+)?(?<name>[^\s()]+)\s+(?<version>v\S+)(?<rest>.*)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Requirement();

    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        var inside = false;
        var any = false;
        foreach (var (_, line) in Input.Lines(file))
        {
            any |= line.StartsWith("module ", StringComparison.Ordinal);
            if (line.StartsWith("require (", StringComparison.Ordinal))
            {
                inside = true;
            }
            else if (line.StartsWith(')'))
            {
                inside = false;
            }
            else if ((inside || line.StartsWith("require ", StringComparison.Ordinal)) && Requirement().Match(line) is { Success: true } found)
            {
                packages.Add(Ecosystem, found.Groups["name"].Value, found.Groups["version"].Value);
            }
        }

        Require(any, file, "a go.mod");
    }
}

internal sealed partial class PipFormat() : LineLockFormat("pip-requirements", "requirements.txt with pinned versions", "pypi")
{
    [GeneratedRegex(@"^(?<name>[A-Za-z0-9][A-Za-z0-9._-]*)(?:\[[^\]]*\])?\s*(?:===?\s*(?<version>[^\s;\\#,]+))?", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Requirement();

    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        foreach (var (_, line) in Input.Lines(file))
        {
            if (Requirement().Match(line) is { Success: true } found && !line.Contains("://", StringComparison.Ordinal))
            {
                // PyPI treats runs of '-', '_' and '.' as one, and ignores case.
                packages.Add(Ecosystem, Separators().Replace(found.Groups["name"].Value, "-").ToLowerInvariant(), found.Groups["version"].Value);
            }
        }
    }

    [GeneratedRegex("[-_.]+", RegexOptions.CultureInvariant)]
    private static partial Regex Separators();
}

internal sealed class ComposerFormat() : InventoryFormat("composer-lock", "composer.lock")
{
    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        using var document = Input.ParseJson(file);
        foreach (var (list, scope) in new[] { ("packages", "runtime"), ("packages-dev", "development") })
        {
            foreach (var package in document.RootElement.Items(list))
            {
                packages.Add("composer", package.Text("name") ?? "unnamed", package.Text("version"), string.Join(" OR ", package.Items("license").Select(licence => licence.ToString())), scope);
            }
        }
    }
}

internal sealed partial class GemfileLockFormat() : LineLockFormat("gemfile-lock", "Gemfile.lock", "gem")
{
    [GeneratedRegex(@"^    (?<name>[^\s(]+) \((?<version>[^)]+)\)$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Entry();

    protected override void Read(InputFile file, ConverterContext context, PackageCollector packages)
    {
        var inside = false;
        foreach (var (_, line) in Input.Lines(file))
        {
            inside = line.Length == 0 ? inside : line[0] == ' ' ? inside : line is "GEM" or "GIT";
            if (inside && Entry().Match(line) is { Success: true } entry)
            {
                packages.Add(Ecosystem, entry.Groups["name"].Value, entry.Groups["version"].Value);
            }
        }
    }
}

/// <summary>The licence inventory that <c>rig repo-governance license --deps --emit</c> writes (issue 168).</summary>
internal sealed class LicencesFormat() : FormatConverter("licences", DatasetCatalog.Inventory, "rig's licence inventory")
{
    protected override string? VersionOf(InputFile file)
    {
        using var document = Input.ParseJson(file);
        return document.RootElement.Text("schema_version");
    }

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        output.Empty("licences");
        output.Empty("packages");
        long total = 0;
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            if (document.RootElement.Get("repos") is not { ValueKind: JsonValueKind.Array } repositories)
            {
                throw new ConverterException($"'{file.Path}' is not a licence inventory: it has no repos.");
            }

            foreach (var repository in repositories.EnumerateArray())
            {
                var prefix = repositories.GetArrayLength() > 1 || files.Count > 1 ? repository.Text("repo") + " " : string.Empty;
                foreach (var use in repository.Get("contexts").Members())
                {
                    foreach (var licence in use.Value.Items("licenses"))
                    {
                        var count = licence.Whole("packages");
                        total += count;
                        output.Keyed("licences", $"{prefix}{use.Name}: {licence.Text("license")}", ExactDecimal.From(count), count);
                    }
                }

                // An exception is a named package the policy lets through; one appearing is worth a look.
                foreach (var exception in repository.Items("exceptions"))
                {
                    output.Keyed("packages", $"{prefix}exception/{exception.Text("ecosystem")}/{exception.Text("package")}", [("licence", exception.Text("license")), ("scope", exception.Text("context"))]);
                }
            }

            foreach (var exception in document.RootElement.Items("stale_exceptions"))
            {
                output.Note($"The policy's exception for {exception.Text("package")} matched nothing.");
            }
        }

        output.Scalar("total", total);
    }
}
