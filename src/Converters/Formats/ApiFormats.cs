using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Diffra.Converters.Formats;

internal sealed class OpenApiFormat() : ContractFormat("openapi", "OpenAPI 3 and Swagger 2, JSON or YAML")
{
    private static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch", "trace"];

    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        var root = Input.ParseDocument(file, context);
        if (root.Text("openapi") is null && root.Text("swagger") is null)
        {
            throw new ConverterException($"'{file.Path}' is not an OpenAPI document.");
        }

        var requests = new SchemaWalker(root, contract, "request", Direction.Input);
        var responses = new SchemaWalker(root, contract, "response", Direction.Output);
        foreach (var path in root.Get("paths").Members())
        {
            foreach (var method in Methods)
            {
                if (path.Value.Get(method) is not { } operation)
                {
                    continue;
                }

                var name = $"{prefix}{method.ToUpperInvariant()} {path.Name}";
                contract.Add("operation", name, operation.Get("deprecated") is { ValueKind: JsonValueKind.True } ? "deprecated" : "active", Impact.Compatible, Impact.Review);
                foreach (var given in path.Value.Items("parameters").Concat(operation.Items("parameters")))
                {
                    var parameter = given.Text("$ref") is { } reference ? requests.Resolve(reference) ?? given : given;
                    var required = parameter.Get("required") is { ValueKind: JsonValueKind.True };
                    requests.Walk(parameter.Get("schema") ?? parameter, $"{name} {parameter.Text("in")} {parameter.Text("name")}", required);
                }

                Bodies(operation.Get("requestBody"), requests, $"{name} body", operation.At("requestBody.required") is { ValueKind: JsonValueKind.True });
                foreach (var response in operation.Get("responses").Members())
                {
                    contract.Add("response", $"{name} {response.Name}", "declared", Impact.Review, Impact.Review);
                    Bodies(response.Value, responses, $"{name} {response.Name} body", true);
                    if (response.Value.Get("schema") is { } schema)
                    {
                        responses.Walk(schema, $"{name} {response.Name} body", true);
                    }
                }
            }
        }
    }

    private static void Bodies(JsonElement? holder, SchemaWalker walker, string path, bool required)
    {
        if (holder?.Text("$ref") is { } reference)
        {
            holder = walker.Resolve(reference);
        }

        foreach (var content in holder?.Get("content").Members() ?? [])
        {
            // Most APIs have one media type, so it is named only when it is not JSON.
            walker.Walk(content.Value.Get("schema") ?? default, content.Name == "application/json" ? path : $"{path} ({content.Name})", required);
        }
    }
}

internal sealed class JsonSchemaFormat() : ContractFormat("json-schema", "JSON Schema, JSON or YAML")
{
    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        var direction = context.Options.GetValueOrDefault("direction") switch
        {
            null or "both" => Direction.Both,
            "input" => Direction.Input,
            "output" => Direction.Output,
            var other => throw new ConverterException($"The option 'direction' is input, output or both, not '{other}'."),
        };
        var root = Input.ParseDocument(file, context);
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new ConverterException($"'{file.Path}' is not a JSON Schema.");
        }

        new SchemaWalker(root, contract, "property", direction).Walk(root, prefix.TrimEnd(), true);
    }
}

/// <summary>GraphQL schemas in the schema definition language.</summary>
internal sealed partial class GraphQLFormat() : ContractFormat("graphql", "GraphQL schemas (SDL)")
{
    [GeneratedRegex("\"\"\"(?>(?:[^\\\\\"]|\\\\.|\"(?!\"\"))*)\"\"\"|\"(?:[^\"\\\\\\n]|\\\\.)*\"|#[^\\n]*|(?<token>\\.\\.\\.|[A-Za-z_][A-Za-z0-9_]*|-?[0-9][0-9.eE+-]*|[{}()\\[\\]:!=|&@$])", RegexOptions.CultureInvariant, 10_000)]
    private static partial Regex Tokens();

    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        // Descriptions and comments are dropped; a default value that is text loses only its content.
        var tokens = Tokens().Matches(Input.ParseText(file)).Where(match => match.Groups["token"].Success).Select(match => match.Value).ToList();
        var at = 0;
        string Peek(int ahead = 0) => at + ahead < tokens.Count ? tokens[at + ahead] : string.Empty;
        string Next() => at < tokens.Count ? tokens[at++] : throw new ConverterException($"'{file.Path}' ends inside a definition.");
        void Expect(string token)
        {
            if (Next() is var got && got != token)
            {
                throw new ConverterException($"'{file.Path}' has '{got}' where '{token}' belongs.");
            }
        }

        void Directives()
        {
            while (Peek() == "@")
            {
                at += 2;
                if (Peek() == "(")
                {
                    var depth = 0;
                    do
                    {
                        depth += Next() switch { "(" => 1, ")" => -1, _ => 0 };
                    }
                    while (depth > 0);
                }
            }
        }

        string Type()
        {
            var type = Peek() == "[" ? Next() + Type() + Next() : Next();
            return Peek() == "!" ? type + Next() : type;
        }

        string? Default()
        {
            if (Peek() != "=")
            {
                return null;
            }

            Next();
            var text = new StringBuilder();
            var depth = 0;
            do
            {
                var token = Next();
                depth += token is "[" or "{" ? 1 : token is "]" or "}" ? -1 : 0;
                text.Append(token);
            }
            while (depth > 0);
            return text.ToString();
        }

        void Arguments(string owner)
        {
            if (Peek() != "(")
            {
                return;
            }

            for (Next(); Peek() != ")";)
            {
                Field($"{owner}(", ")", "argument", input: true);
            }

            Next();
        }

        void Field(string owner, string end, string kind, bool input)
        {
            var name = Next();
            if (!input)
            {
                Arguments($"{owner}{name}");
            }

            Expect(":");
            var type = Type();
            var value = Default();
            Directives();
            var required = type.EndsWith('!') && value is null;
            contract.Add(kind, $"{prefix}{owner}{name}{end}", value is null ? type : $"{type} = {value}", input && required ? Impact.Breaking : Impact.Compatible, Impact.Breaking, Impact.Breaking);
        }

        while (at < tokens.Count)
        {
            var word = Next();
            if (word == "extend")
            {
                word = Next();
            }

            switch (word)
            {
                case "type" or "interface" or "input":
                {
                    var name = Next();
                    contract.Add("type", prefix + name, word);
                    if (Peek() == "implements")
                    {
                        for (Next(); Peek() is not ("{" or "@" or "") && !IsDefinition(Peek());)
                        {
                            if (Next() is var implemented and not "&")
                            {
                                contract.Add("implements", $"{prefix}{name} implements {implemented}", "declared");
                            }
                        }
                    }

                    Directives();
                    if (Peek() == "{")
                    {
                        for (Next(); Peek() != "}";)
                        {
                            Field($"{name}.", string.Empty, word == "input" ? "input field" : "field", word == "input");
                        }

                        Next();
                    }

                    break;
                }

                case "enum":
                {
                    var name = Next();
                    contract.Add("type", prefix + name, word);
                    Directives();
                    Expect("{");
                    while (Peek() != "}")
                    {
                        contract.Add("enum value", $"{prefix}{name}.{Next()}", "allowed", Impact.Review);
                        Directives();
                    }

                    Next();
                    break;
                }

                case "union":
                {
                    var name = Next();
                    contract.Add("type", prefix + name, word);
                    Directives();
                    if (Peek() == "=")
                    {
                        do
                        {
                            Next();
                            if (Peek() == "|")
                            {
                                Next();
                            }

                            contract.Add("union member", $"{prefix}{name} | {Next()}", "allowed", Impact.Review);
                        }
                        while (Peek() == "|");
                    }

                    break;
                }

                case "scalar":
                    contract.Add("type", prefix + Next(), word);
                    Directives();
                    break;
                case "schema":
                    Directives();
                    for (Expect("{"); Peek() != "}";)
                    {
                        Field("schema.", string.Empty, "root", input: false);
                    }

                    Next();
                    break;
                case "directive":
                    Expect("@");
                    var directive = "@" + Next();
                    contract.Add("directive", prefix + directive, word);
                    Arguments(directive);
                    while (at < tokens.Count && !IsDefinition(Peek()))
                    {
                        Next();
                    }

                    break;
                default:
                    throw new ConverterException($"'{file.Path}' has '{word}' where a definition belongs.");
            }
        }
    }

    private static bool IsDefinition(string token) => token is "type" or "interface" or "input" or "enum" or "union" or "scalar" or "schema" or "directive" or "extend";
}

/// <summary>Protocol Buffers definitions. A field is named by its number, which is what the wire holds.</summary>
internal sealed partial class ProtobufFormat() : ContractFormat("protobuf", "Protocol Buffers .proto files")
{
    [GeneratedRegex("//[^\\n]*|/\\*(?:[^*]|\\*+[^*/])*\\*+/|(?<token>\"(?:[^\"\\\\\\n]|\\\\.)*\"|'(?:[^'\\\\\\n]|\\\\.)*'|[A-Za-z_.][A-Za-z0-9_.]*|-?[0-9][0-9A-Za-z.+-]*|[{}()\\[\\]<>;=,:])", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Tokens();

    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        var tokens = Tokens().Matches(Input.ParseText(file)).Where(match => match.Groups["token"].Success).Select(match => match.Value).ToList();
        var at = 0;
        string Peek() => at < tokens.Count ? tokens[at] : string.Empty;
        string Next() => at < tokens.Count ? tokens[at++] : throw new ConverterException($"'{file.Path}' ends inside a definition.");
        List<string> Statement()
        {
            // Everything up to the semicolon, or to the end of the block that follows it.
            var parts = new List<string>();
            var depth = 0;
            while (true)
            {
                var token = Next();
                depth += token is "{" or "[" ? 1 : token is "}" or "]" ? -1 : 0;
                if (depth == 0 && token is ";" or "}")
                {
                    return parts;
                }

                parts.Add(token);
            }
        }

        var package = string.Empty;

        void Members(string scope, string owner, bool isEnum)
        {
            while (Peek() != "}")
            {
                switch (Peek())
                {
                    case ";":
                        Next();
                        break;
                    case "option" or "extensions" or "extend":
                        Statement();
                        break;
                    case "reserved":
                        contract.Add("reserved", $"{scope} reserved {string.Join(' ', Statement().Skip(1))}", "reserved");
                        break;
                    case "message" or "enum" when !isEnum:
                        Definition(scope + ".");
                        break;
                    case "oneof":
                        Next();
                        var choice = Next();
                        Next();
                        Members(scope, $"oneof {choice}", false);
                        Next();
                        break;
                    default:
                        var parts = Statement();
                        var equals = parts.IndexOf("=");
                        if (equals < 1 || equals + 1 >= parts.Count)
                        {
                            throw new ConverterException($"'{file.Path}' has a member of {scope} with no number.");
                        }

                        var number = parts[equals + 1];
                        var name = parts[equals - 1];
                        var type = string.Join(' ', parts.Take(equals - 1)).Replace(" < ", "<", StringComparison.Ordinal).Replace(" , ", ", ", StringComparison.Ordinal).Replace(" >", ">", StringComparison.Ordinal);
                        contract.Add(
                            isEnum ? "enum value" : "field",
                            $"{scope}.{number}",
                            string.Join(' ', new[] { owner, type, name }.Where(part => part.Length > 0)),
                            type.StartsWith("required", StringComparison.Ordinal) ? Impact.Breaking : isEnum ? Impact.Review : Impact.Compatible);
                        break;
                }
            }
        }

        void Definition(string scope)
        {
            var word = Next();
            var name = scope + Next();
            contract.Add(word == "enum" ? "enum" : "message", name, word);
            if (Next() != "{")
            {
                throw new ConverterException($"'{file.Path}' has no body for {name}.");
            }

            Members(name, string.Empty, word == "enum");
            Next();
        }

        while (at < tokens.Count)
        {
            switch (Peek())
            {
                case "package":
                    package = Statement()[1] + ".";
                    break;
                case "message" or "enum":
                    Definition(package);
                    break;
                case "service":
                    Next();
                    var service = package + Next();
                    contract.Add("service", service, "service");
                    for (Next(); Peek() != "}";)
                    {
                        if (Peek() == "rpc")
                        {
                            Next();
                            var method = Next();
                            var shape = new StringBuilder();
                            while (Peek() is not (";" or "{"))
                            {
                                shape.Append(Next()).Append(' ');
                            }

                            contract.Add("rpc", $"{service}/{method}", shape.ToString().Trim());
                            if (Peek() == "{")
                            {
                                Statement();
                            }
                        }
                        else
                        {
                            Statement();
                        }
                    }

                    Next();
                    break;
                case ";":
                    Next();
                    break;
                default:
                    Statement();
                    break;
            }
        }
    }
}

/// <summary>
/// A public API written as one declaration a line, sorted or not: Roslyn's PublicAPI files, Kotlin's
/// binary-compatibility dumps, <c>go doc</c> output, Rust's cargo-public-api and similar.
/// </summary>
internal sealed class PublicApiFormat() : ContractFormat("public-api", "Public API listings, one declaration a line")
{
    private const string Removed = "*REMOVED*";

    protected override void Read(InputFile file, string prefix, ConverterContext context, ContractCollector contract)
    {
        var lines = Input.Lines(file).Select(line => line.Text.TrimEnd()).Where(line => line.Length > 0 && !line.StartsWith('#') && !line.StartsWith("//", StringComparison.Ordinal)).ToList();

        // Roslyn's unshipped file takes back a shipped line by repeating it with a mark.
        var removed = lines.Where(line => line.StartsWith(Removed, StringComparison.Ordinal)).Select(line => line[Removed.Length..]).ToHashSet(StringComparer.Ordinal);
        var owner = string.Empty;
        foreach (var line in lines.Where(line => !line.StartsWith(Removed, StringComparison.Ordinal) && !removed.Contains(line)))
        {
            // A Kotlin dump indents members under the class that holds them.
            var text = line.Trim();
            if (text is "}" or "{")
            {
                continue;
            }

            var isMember = char.IsWhiteSpace(line[0]);
            owner = isMember ? owner : text.TrimEnd('{').TrimEnd();
            contract.Add("declaration", isMember && owner.Length > 0 ? $"{owner} :: {text}" : owner, "public");
        }
    }
}
