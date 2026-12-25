using System.Text.Json;
using System.Text.RegularExpressions;

namespace Diffra.Converters.Formats;

/// <summary>What a Terraform or OpenTofu plan would do, from <c>terraform show -json</c>.</summary>
internal sealed class TerraformPlanFormat() : ContractFormat("terraform-plan", "Terraform and OpenTofu plans, from show -json")
{
    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Text("format_version") is null || document.RootElement.Get("planned_values") is null)
        {
            throw new ConverterException($"'{file.Path}' is not a Terraform plan in JSON.");
        }

        foreach (var (list, kind) in new[] { ("resource_changes", "resource"), ("resource_drift", "drift") })
        {
            foreach (var change in document.RootElement.Items(list))
            {
                var actions = string.Join('+', (change.At("change.actions")).Items().Select(action => action.ToString()));
                if (actions is "no-op" or "read" or "")
                {
                    continue;
                }

                // Only the names of the attributes that differ are kept: their values may be secrets.
                var attributes = Changed(change.At("change.before"), change.At("change.after"));
                var destroys = actions.Contains("delete", StringComparison.Ordinal);
                var impact = destroys ? Impact.Breaking : Impact.Review;
                contract.Add(kind, prefix + (kind == "drift" ? "drift " : string.Empty) + change.Text("address"), attributes.Length > 0 && !destroys ? $"{actions}: {attributes}" : actions, impact, impact, Impact.Compatible);
            }
        }
    }

    private static string Changed(JsonElement? before, JsonElement? after) => before is null || after is null
        ? string.Empty
        : string.Join(", ", before.Members().Select(member => member.Name).Union(after.Members().Select(member => member.Name))
            .Where(name => before.Value.Get(name)?.GetRawText() != after.Value.Get(name)?.GetRawText()).Order(StringComparer.Ordinal));
}

/// <summary>Kubernetes manifests, as written or as Helm and Kustomize render them.</summary>
internal sealed class KubernetesFormat() : ContractFormat("kubernetes", "Kubernetes manifests, and what helm template and kustomize build print")
{
    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        foreach (var document in Input.ParseDocuments(file, context))
        {
            var objects = document.Text("kind") == "List" ? document.Items("items") : document.ValueKind == JsonValueKind.Object ? [document] : [];
            foreach (var item in objects)
            {
                Object(item, contract);
            }
        }
    }

    private static void Object(JsonElement item, ContractCollector contract)
    {
        if (item.Text("kind") is not { } kind)
        {
            return;
        }

        var space = item.At("metadata.namespace")?.ToString();
        var name = $"{kind} {(space is null ? string.Empty : space + "/")}{item.At("metadata.name")}";
        contract.Add("object", name, item.Text("apiVersion") ?? "v1", Impact.Review, Impact.Review, Impact.Breaking);
        foreach (var replicas in new[] { item.At("spec.replicas") }.Where(value => value is not null))
        {
            contract.Add("replicas", $"{name} replicas", replicas!.Value.ToString(), Impact.Review, Impact.Review, Impact.Review);
        }

        foreach (var port in item.At("spec.ports").Items())
        {
            contract.Add("port", $"{name} port {port.Text("name") ?? port.Text("port")}", $"{port.Text("port")}/{port.Text("protocol") ?? "TCP"}", Impact.Compatible);
        }

        var pod = item.At("spec.jobTemplate.spec.template.spec") ?? item.At("spec.template.spec") ?? (kind == "Pod" ? item.Get("spec") : null);
        foreach (var list in (string[])["initContainers", "containers"])
        {
            foreach (var container in pod?.Items(list) ?? [])
            {
                var path = $"{name} {container.Text("name")}";
                contract.Add("image", $"{path} image", container.Text("image") ?? "none", Impact.Review, Impact.Review, Impact.Review);
                foreach (var kindOf in (string[])["requests", "limits"])
                {
                    foreach (var amount in container.At($"resources.{kindOf}").Members())
                    {
                        contract.Add("resources", $"{path} {kindOf}.{amount.Name}", amount.Value.ToString(), Impact.Review, Impact.Review, Impact.Review);
                    }
                }

                // A variable's value may be a secret, so only its name is recorded.
                foreach (var variable in container.Items("env"))
                {
                    contract.Add("environment", $"{path} env {variable.Text("name")}", variable.Get("valueFrom") is null ? "value" : "reference", Impact.Review, Impact.Review, Impact.Review);
                }

                foreach (var privilege in (string[])["privileged", "allowPrivilegeEscalation", "runAsNonRoot", "readOnlyRootFilesystem"])
                {
                    if (container.Get("securityContext")?.Get(privilege) is { } value)
                    {
                        contract.Add("security", $"{path} {privilege}", value.ToString().ToLowerInvariant(), Impact.Review, Impact.Review, Impact.Review);
                    }
                }
            }
        }

        // Each permission a role grants is an element, so a wider role shows as an addition.
        foreach (var rule in item.Items("rules").Where(_ => kind is "Role" or "ClusterRole"))
        {
            foreach (var resource in rule.Items("resources"))
            {
                foreach (var verb in rule.Items("verbs"))
                {
                    contract.Add("permission", $"{name} may {verb} {resource}", "granted", Impact.Review, Impact.Review, Impact.Compatible);
                }
            }
        }
    }
}

/// <summary>A database schema, from the CREATE statements a schema-only dump holds.</summary>
internal sealed partial class SqlSchemaFormat() : ContractFormat("sql-schema", "SQL schema dumps: pg_dump --schema-only, mysqldump --no-data, sqlite .schema")
{
    [GeneratedRegex("--[^\\n]*|/\\*(?:[^*]|\\*+[^*/])*\\*+/|(?<token>'(?:[^']|'')*'|\"[^\"]*\"|`[^`]*`|\\[[^\\]\\n]*\\]|[A-Za-z_][A-Za-z0-9_$.]*|[0-9][0-9.]*|\\$[A-Za-z_]*\\$|[^\\s])", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Tokens();

    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        var tokens = Tokens().Matches(Input.ParseText(file)).Where(match => match.Groups["token"].Success).Select(match => match.Value).ToList();
        var statement = new List<string>();
        string? quote = null;
        foreach (var token in tokens)
        {
            // A dollar-quoted body, such as a function's, holds semicolons that end nothing.
            quote = quote is null ? token.Length >= 2 && token[0] == '$' && token[^1] == '$' ? token : null : token == quote ? null : quote;
            if (token == ";" && quote is null)
            {
                Statement(statement, prefix, contract);
                statement.Clear();
            }
            else
            {
                statement.Add(token);
            }
        }

        Statement(statement, prefix, contract);
    }

    private static void Statement(List<string> tokens, string prefix, ContractCollector contract)
    {
        var words = tokens.Select(token => token.ToUpperInvariant()).ToList();
        if (words.Count < 3 || words[0] != "CREATE")
        {
            return;
        }

        var at = 1;
        var unique = false;
        while (at < words.Count && words[at] is "OR" or "REPLACE" or "UNIQUE" or "UNLOGGED" or "TEMPORARY" or "MATERIALIZED")
        {
            unique |= words[at++] == "UNIQUE";
        }

        if (at + 1 >= words.Count)
        {
            return;
        }

        var kind = words[at++];
        while (at < words.Count && words[at] is "IF" or "NOT" or "EXISTS" or "CONCURRENTLY")
        {
            at++;
        }

        var name = Named(tokens, ref at);
        switch (kind)
        {
            case "TABLE":
                contract.Add("table", prefix + name, "table");
                Columns(tokens, words, at, prefix + name, contract);
                break;
            case "INDEX":
                contract.Add("index", prefix + "index " + name, string.Join(' ', tokens.Skip(at).Select(Bare)) + (unique ? " unique" : string.Empty), unique ? Impact.Review : Impact.Compatible, Impact.Review, Impact.Review);
                break;
            case "VIEW" or "TYPE" or "SEQUENCE" or "DOMAIN" or "EXTENSION" or "SCHEMA":
                contract.Add(kind.ToLowerInvariant(), $"{prefix}{kind.ToLowerInvariant()} {name}", kind is "VIEW" or "SEQUENCE" ? "declared" : string.Join(' ', tokens.Skip(at).Select(Bare)), Impact.Compatible, Impact.Review);
                break;
            case "FUNCTION" or "PROCEDURE" or "TRIGGER":
                contract.Add(kind.ToLowerInvariant(), $"{prefix}{kind.ToLowerInvariant()} {name}", string.Join(' ', tokens.Skip(at).TakeWhile(token => token[0] != '$' && !token.Equals("AS", StringComparison.OrdinalIgnoreCase)).Select(Bare)), Impact.Compatible, Impact.Review);
                break;
        }
    }

    private static string Named(List<string> tokens, ref int at)
    {
        if (at >= tokens.Count)
        {
            return "unnamed";
        }

        var name = Bare(tokens[at++]);
        while (at + 1 < tokens.Count && tokens[at] == ".")
        {
            name += "." + Bare(tokens[at + 1]);
            at += 2;
        }

        return name;
    }

    private static void Columns(List<string> tokens, List<string> words, int at, string table, ContractCollector contract)
    {
        if (at >= tokens.Count || tokens[at] != "(")
        {
            return;
        }

        var depth = 0;
        var part = new List<int>();
        for (var index = at; index < tokens.Count; index++)
        {
            depth += tokens[index] == "(" ? 1 : tokens[index] == ")" ? -1 : 0;
            if (depth == 0 || (depth == 1 && tokens[index] == ","))
            {
                Column(part, tokens, words, table, contract);
                part.Clear();
                if (depth == 0)
                {
                    return;
                }
            }
            else if (index > at)
            {
                part.Add(index);
            }
        }
    }

    private static void Column(List<int> part, List<string> tokens, List<string> words, string table, ContractCollector contract)
    {
        if (part.Count < 2)
        {
            return;
        }

        var shape = string.Join(' ', part.Skip(1).Select(index => Bare(tokens[index]).ToLowerInvariant())).Replace(" ( ", "(", StringComparison.Ordinal).Replace(" )", ")", StringComparison.Ordinal).Replace(" , ", ",", StringComparison.Ordinal);
        if (words[part[0]] is "PRIMARY" or "FOREIGN" or "UNIQUE" or "CHECK" or "CONSTRAINT" or "KEY" or "INDEX" or "EXCLUDE")
        {
            contract.Add("constraint", $"{table} {string.Join(' ', part.Select(index => Bare(tokens[index]).ToLowerInvariant()))}", "declared", Impact.Review, Impact.Review, Impact.Review);
            return;
        }

        // A column that must have a value and has no default breaks whoever inserts without it.
        var text = part.Select(index => words[index]).ToList();
        var filled = text.Contains("DEFAULT") || text.Contains("GENERATED") || text.Contains("AUTO_INCREMENT") || text.Contains("SERIAL") || text.Contains("BIGSERIAL");
        var required = !filled && Enumerable.Range(0, text.Count - 1).Any(index => text[index] == "NOT" && text[index + 1] == "NULL");
        contract.Add("column", $"{table}.{Bare(tokens[part[0]])}", shape, required ? Impact.Breaking : Impact.Compatible);
    }

    private static string Bare(string token) => token.Length >= 2 && token[0] is '"' or '`' or '[' ? token[1..^1] : token;
}

/// <summary>What GitHub Actions workflows may do and what they run: triggers, permissions, actions and jobs.</summary>
internal sealed partial class GitHubWorkflowsFormat() : ContractFormat("github-workflows", "GitHub Actions workflows")
{
    [GeneratedRegex("^[0-9a-f]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex Commit();

    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        var name = file.Path[(file.Path.LastIndexOf('/') + 1)..];
        var workflow = Input.ParseDocument(file, context);
        if (workflow.Get("jobs") is not { ValueKind: JsonValueKind.Object } jobs)
        {
            throw new ConverterException($"'{file.Path}' is not a GitHub Actions workflow: it has no jobs.");
        }

        // YAML 1.1 readers take the key 'on' for true.
        var triggers = workflow.Get("on") ?? workflow.Get("true");
        foreach (var trigger in triggers switch
        {
            { ValueKind: JsonValueKind.Object } => triggers.Members().Select(member => member.Name),
            { ValueKind: JsonValueKind.Array } => triggers.Items().Select(item => item.ToString()),
            { } one => [one.ToString()],
            null => [],
        })
        {
            // pull_request_target runs with the repository's secrets on a stranger's pull request.
            var risky = trigger is "pull_request_target" or "workflow_run";
            contract.Add("trigger", $"{name} on {trigger}", "declared", risky ? Impact.Breaking : Impact.Review, Impact.Review, Impact.Review);
        }

        Permissions(workflow.Get("permissions"), name, contract);
        foreach (var job in jobs.EnumerateObject())
        {
            var path = $"{name} {job.Name}";
            contract.Add("job", path, job.Value.Get("runs-on")?.ToString() ?? "calls a workflow", Impact.Compatible, Impact.Review, Impact.Review);
            Permissions(job.Value.Get("permissions"), path, contract);
            if (job.Value.Get("continue-on-error") is { ValueKind: JsonValueKind.True })
            {
                contract.Add("gate", $"{path} continues on error", "declared", Impact.Review, Impact.Review, Impact.Compatible);
            }

            foreach (var used in job.Value.Items("steps").Select(step => step.Text("uses")).Prepend(job.Value.Text("uses")).OfType<string>())
            {
                var at = used.LastIndexOf('@');
                var version = at < 0 ? "local" : used[(at + 1)..];
                contract.Add("action", $"{name} uses {(at < 0 ? used : used[..at])}", version, at < 0 || Commit().IsMatch(version) ? Impact.Compatible : Impact.Review, Impact.Review, Impact.Compatible);
            }
        }
    }

    private static void Permissions(JsonElement? permissions, string path, ContractCollector contract)
    {
        if (permissions is { ValueKind: JsonValueKind.String } all)
        {
            contract.Add("permission", $"{path} permission all", all.ToString(), Impact.Review, Impact.Review, Impact.Review);
        }

        foreach (var permission in permissions.Members())
        {
            var write = permission.Value.ToString() == "write";
            contract.Add("permission", $"{path} permission {permission.Name}", permission.Value.ToString(), write ? Impact.Review : Impact.Compatible, Impact.Review, Impact.Compatible);
        }
    }
}

internal sealed class CodeOwnersFormat() : ContractFormat("codeowners", "CODEOWNERS files")
{
    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        foreach (var (_, line) in Input.Lines(file))
        {
            var text = line.Split('#')[0].Trim();
            if (text.Length == 0 || text[0] is '[' or '^')
            {
                continue;
            }

            var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            contract.Add("rule", prefix + parts[0], parts.Length == 1 ? "no owner" : string.Join(' ', parts.Skip(1).Order(StringComparer.Ordinal)), Impact.Review, Impact.Review, Impact.Review);
        }
    }
}

/// <summary>The names an environment file declares. Values are never read into the record.</summary>
internal sealed class DotEnvFormat() : ContractFormat("dotenv", "Environment files such as .env.example, names only")
{
    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        foreach (var (_, line) in Input.Lines(file))
        {
            var text = line.Trim();
            text = text.StartsWith("export ", StringComparison.Ordinal) ? text["export ".Length..] : text;
            var equals = text.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && text[0] != '#')
            {
                contract.Add("variable", prefix + text[..equals].TrimEnd(), equals + 1 < text.Length ? "has a default" : "has no default", equals + 1 < text.Length ? Impact.Compatible : Impact.Breaking, Impact.Review, Impact.Review);
            }
        }
    }
}
