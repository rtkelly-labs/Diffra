using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Diffra.Protocol;

namespace Diffra.Engine;

/// <summary>
/// Reads and writes a result as JSON, in the form of <c>schemas/result-v1.schema.json</c>. The serializer is
/// generated at build time, so that it also works in the trimmed browser build.
/// </summary>
public static class ResultJson
{
    public const string SchemaId = "https://diffra.net/schemas/result-v1.schema.json";

    /// <summary>The largest result read, in bytes.</summary>
    public const int MaximumBytes = 128 * 1024 * 1024;

    private static readonly ResultContext Context = new(new JsonSerializerOptions(ResultContext.Default.Options)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new Names<PointKind>(), new Names<FindingKind>(), new Names<AttentionLevel>() },
    });

    /// <summary>The result as indented JSON.</summary>
    public static string Write(DiffraResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var body = JsonSerializer.SerializeToNode(result, Context.DiffraResult)!.AsObject();
        var document = new JsonObject { ["schema"] = SchemaId };
        foreach (var (name, value) in body.ToList())
        {
            body.Remove(name);
            document[name] = value;
        }

        return document.ToJsonString(Context.Options);
    }

    /// <summary>Reads a result. Throws <see cref="InvalidDataException"/> when it is not one this version knows.</summary>
    public static DiffraResult Read(ReadOnlySpan<byte> json)
    {
        if (json.Length > MaximumBytes)
        {
            throw new InvalidDataException($"The result is larger than {MaximumBytes / 1024 / 1024} MiB.");
        }

        try
        {
            var document = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("The result is not a JSON object.");
            var schema = document["schema"]?.ToString();
            if (schema != SchemaId)
            {
                throw new InvalidDataException($"The result has the schema '{schema}', which this version does not read.");
            }

            return document.Deserialize(Context.DiffraResult) ?? throw new InvalidDataException("The result is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The result is not valid: {exception.Message}", exception);
        }
    }

    // The words of an enum, as record files and settings write them: merge-base, not MergeBase.
    private sealed class Names<T>() : JsonStringEnumConverter<T>(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false)
        where T : struct, Enum;
}

[JsonSourceGenerationOptions(
    GenerationMode = JsonSourceGenerationMode.Metadata,
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(DiffraResult))]
internal sealed partial class ResultContext : JsonSerializerContext;
