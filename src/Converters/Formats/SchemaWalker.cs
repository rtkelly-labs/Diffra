using System.Text.Json;

namespace Diffra.Converters.Formats;

/// <summary>Who writes a value that a schema describes, which decides what a change to it breaks.</summary>
internal enum Direction
{
    /// <summary>The user of the contract writes it: a new required field breaks them.</summary>
    Input,

    /// <summary>The user reads it: a field that goes away breaks them.</summary>
    Output,

    /// <summary>Both, as for a schema on its own.</summary>
    Both,
}

/// <summary>Flattens a JSON Schema into one contract element for each property.</summary>
internal sealed class SchemaWalker(JsonElement root, ContractCollector contract, string kind, Direction direction)
{
    private const int MaximumDepth = 12;
    private const int MaximumElements = 100_000;
    private int count;

    /// <summary>Adds an element for the value at <paramref name="path"/> and everything under it.</summary>
    public void Walk(JsonElement schema, string path, bool required, int depth = 0, HashSet<string>? following = null)
    {
        following ??= new HashSet<string>(StringComparer.Ordinal);
        string? reference = null;
        if (schema.Text("$ref") is { } name)
        {
            reference = name;
            if (!following.Add(name) || Resolve(name) is not { } target)
            {
                Element(path, $"{Last(name)} (recursive)", required);
                return;
            }

            schema = target;
        }

        Element(path, Shape(schema, required), required);
        if (depth < MaximumDepth)
        {
            var needed = schema.Items("required").Select(item => item.ToString()).ToHashSet(StringComparer.Ordinal);
            foreach (var property in schema.Get("properties").Members())
            {
                Walk(property.Value, path.Length == 0 ? property.Name : $"{path}.{property.Name}", needed.Contains(property.Name), depth + 1, following);
            }

            if (schema.Get("items") is { ValueKind: JsonValueKind.Object } items)
            {
                Walk(items, path + "[]", true, depth + 1, following);
            }

            if (schema.Get("additionalProperties") is { ValueKind: JsonValueKind.Object } values)
            {
                Walk(values, path + ".*", false, depth + 1, following);
            }

            // Every part of allOf applies to the same value; each choice of the others is its own.
            foreach (var part in schema.Items("allOf"))
            {
                Walk(part, path, required, depth + 1, following);
            }

            foreach (var word in (string[])["oneOf", "anyOf"])
            {
                foreach (var (choice, index) in schema.Items(word).Select((choice, index) => (choice, index)))
                {
                    Walk(choice, $"{path}<{(choice.Text("$ref") is { } given ? Last(given) : choice.Text("title") ?? index.ToString(System.Globalization.CultureInfo.InvariantCulture))}>", required, depth + 1, following);
                }
            }
        }

        // An enum's members are elements, since adding one is a different change from removing one.
        foreach (var member in schema.Items("enum"))
        {
            contract.Add("enum value", $"{path} = {member}", "allowed", direction == Direction.Input ? Impact.Compatible : Impact.Review, Impact.Breaking, direction == Direction.Output ? Impact.Compatible : Impact.Breaking);
        }

        if (reference is not null)
        {
            following.Remove(reference);
        }
    }

    private void Element(string path, string shape, bool required)
    {
        if (path.Length == 0)
        {
            return;
        }

        if (++count > MaximumElements)
        {
            throw new ConverterException($"The schema has more than {MaximumElements} properties once its references are followed.");
        }

        var onAdd = required && direction != Direction.Output ? Impact.Breaking : Impact.Compatible;
        contract.Add(kind, path, shape, onAdd, Impact.Breaking, direction == Direction.Input ? Impact.Review : Impact.Breaking);
    }

    private static string Shape(JsonElement schema, bool required)
    {
        var type = schema.Get("type") is { ValueKind: JsonValueKind.Array } several ? string.Join('|', several.EnumerateArray().Select(item => item.ToString()).Order(StringComparer.Ordinal)) : schema.Text("type");
        var parts = new List<string> { type ?? (schema.Get("properties") is not null ? "object" : schema.Get("const") is { } constant ? $"const {constant}" : "any") };
        parts.AddRange(((string[])["format", "pattern", "minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "minLength", "maxLength", "minItems", "maxItems"])
            .Where(word => schema.Get(word) is not null).Select(word => word == "format" ? schema.Text(word)! : $"{word}={schema.Text(word)}"));
        if (schema.Get("nullable") is { ValueKind: JsonValueKind.True })
        {
            parts.Add("nullable");
        }

        parts.Add(required ? "required" : "optional");
        return string.Join(' ', parts);
    }

    public JsonElement? Resolve(string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            return null;
        }

        JsonElement? at = root;
        foreach (var part in reference[2..].Split('/'))
        {
            at = at?.Get(Uri.UnescapeDataString(part).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal));
        }

        return at;
    }

    private static string Last(string reference) => reference[(reference.LastIndexOf('/') + 1)..];
}
