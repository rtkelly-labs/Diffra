using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Diffra.RootFile;

/// <summary>
/// Reads YAML that other tools wrote as JSON: one array element for each document. Unlike the root file it may
/// use anchors, aliases and merge keys; how far those may expand is bounded, since the text is untrusted.
/// </summary>
public static partial class YamlJson
{
    private const int MaximumDepth = 128;
    private const int MaximumNodes = 1_000_000;

    [GeneratedRegex(@"^[-+]?(0|[1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Whole();

    [GeneratedRegex(@"^[-+]?(([0-9]+\.[0-9]*|\.[0-9]+)([eE][-+]?[0-9]+)?|[0-9]+[eE][-+]?[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex Fraction();

    /// <summary>Converts YAML text. Throws <see cref="InvalidDataException"/> when it is not valid.</summary>
    public static JsonDocument Convert(byte[] yaml)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        try
        {
            var reader = new Reader(new Parser(new StringReader(new UTF8Encoding(false, true).GetString(yaml).TrimStart('\uFEFF'))));
            return JsonDocument.Parse(reader.Documents().ToJsonString(), new JsonDocumentOptions { MaxDepth = MaximumDepth * 2 });
        }
        catch (Exception exception) when (exception is YamlException or ArgumentException or InvalidOperationException or DecoderFallbackException or JsonException)
        {
            throw new InvalidDataException($"it is not valid YAML: {exception.Message}", exception);
        }
    }

    private sealed class Reader(Parser parser)
    {
        private readonly Dictionary<string, JsonNode?> anchors = new(StringComparer.Ordinal);
        private int nodes;

        public JsonArray Documents()
        {
            var documents = new JsonArray();
            while (parser.MoveNext())
            {
                if (parser.Current is DocumentStart)
                {
                    parser.MoveNext();
                    anchors.Clear();
                    documents.Add(Node(0));
                }
            }

            return documents;
        }

        private JsonNode? Node(int depth)
        {
            Charge(1);
            if (depth > MaximumDepth)
            {
                throw new InvalidDataException($"it nests more than {MaximumDepth} levels deep.");
            }

            switch (parser.Current)
            {
                case AnchorAlias alias:
                    if (!anchors.TryGetValue(alias.Value.Value, out var held))
                    {
                        throw new InvalidDataException($"the alias '{alias.Value.Value}' has no anchor.");
                    }

                    Charge(Size(held));
                    return held?.DeepClone();
                case Scalar scalar:
                    return Anchor(scalar, Value(scalar));
                case SequenceStart start:
                {
                    var list = new JsonArray();
                    for (parser.MoveNext(); parser.Current is not SequenceEnd; parser.MoveNext())
                    {
                        list.Add(Node(depth + 1));
                    }

                    return Anchor(start, list);
                }

                case MappingStart start:
                {
                    var map = new JsonObject();
                    var merged = new List<JsonObject>();
                    for (parser.MoveNext(); parser.Current is not MappingEnd; parser.MoveNext())
                    {
                        var key = parser.Current is Scalar text ? text.Value : Node(depth + 1)?.ToJsonString() ?? "null";
                        var plain = parser.Current is Scalar { Style: ScalarStyle.Plain };
                        parser.MoveNext();
                        var value = Node(depth + 1);
                        if (key == "<<" && plain)
                        {
                            merged.AddRange(value is JsonArray several ? several.OfType<JsonObject>() : value is JsonObject one ? [one] : []);
                            continue;
                        }

                        map[key] = value;
                    }

                    foreach (var (key, value) in merged.SelectMany(source => source).Where(entry => !map.ContainsKey(entry.Key)).ToList())
                    {
                        map.TryAdd(key, value?.DeepClone());
                    }

                    return Anchor(start, map);
                }

                default:
                    throw new InvalidDataException("the document ends unexpectedly.");
            }
        }

        private JsonNode? Anchor(NodeEvent node, JsonNode? value)
        {
            if (!node.Anchor.IsEmpty)
            {
                anchors[node.Anchor.Value] = value;
            }

            return value;
        }

        private void Charge(int count)
        {
            nodes += count;
            if (nodes > MaximumNodes)
            {
                throw new InvalidDataException("its aliases expand to more than 1,000,000 values.");
            }
        }

        private static int Size(JsonNode? node) => node switch
        {
            JsonArray list => 1 + list.Sum(Size),
            JsonObject map => 1 + map.Sum(entry => Size(entry.Value)),
            _ => 1,
        };

        private static JsonValue? Value(Scalar scalar)
        {
            if (scalar.Style != ScalarStyle.Plain || (!scalar.Tag.IsEmpty && scalar.Tag.Value == "tag:yaml.org,2002:str"))
            {
                return JsonValue.Create(scalar.Value);
            }

            var text = scalar.Value;
            return text switch
            {
                "" or "~" or "null" or "Null" or "NULL" => null,
                "true" or "True" or "TRUE" => JsonValue.Create(true),
                "false" or "False" or "FALSE" => JsonValue.Create(false),
                _ when Whole().IsMatch(text) && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole) => JsonValue.Create(whole),
                _ when Fraction().IsMatch(text) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => JsonValue.Create(number),
                _ => JsonValue.Create(text),
            };
        }
    }
}
