using System.Text;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters.Tests;

/// <summary>What a converter gave, with short ways to look inside it.</summary>
public sealed class Reading
{
    private readonly JsonElement data;

    public Reading(ConverterResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Result = result;
        if (result.Data is not null)
        {
            using var document = JsonDocument.Parse(result.Data);
            data = document.RootElement.Clone();
        }
    }

    public ConverterResult Result { get; }

    /// <summary>Converts text files with the converter a dataset type and name give.</summary>
    public static Reading Of(string type, string converter, ConverterContext context, params (string Path, string Text)[] files) =>
        new((ConverterRegistry.Find(type, converter) ?? throw new InvalidOperationException($"No converter {converter} for {type}."))
            .Convert([.. files.Select(file => new InputFile(file.Path, Encoding.UTF8.GetBytes(file.Text)))], context));

    public static Reading Of(string type, string converter, params string[] texts) =>
        Of(type, converter, new ConverterContext { Root = "/repo" }, [.. texts.Select((text, index) => ($"reports/{index}.txt", text))]);

    /// <summary>The value at <c>field</c>, <c>field/key</c> or <c>field/key#part</c>, as text; null when absent.</summary>
    public string? this[string path]
    {
        get
        {
            if (Result.Data is null)
            {
                throw new InvalidOperationException("Rejected: " + string.Join(" ", Result.Problems));
            }

            var hash = path.EndsWith('#') ? -1 : path.LastIndexOf('#');
            var part = hash < 0 ? null : path[(hash + 1)..];
            var rest = hash < 0 ? path : path[..hash];
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            JsonElement at = data;
            foreach (var name in slash < 0 ? [rest] : new[] { rest[..slash], rest[(slash + 1)..] })
            {
                if (!at.TryGetProperty(name, out at))
                {
                    return null;
                }
            }

            var value = at.GetProperty("value");
            if (part is not null && !value.TryGetProperty(part, out value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        }
    }

    public IReadOnlyList<string> Keys(string field) =>
        Result.Data is null
            ? throw new InvalidOperationException("Rejected: " + string.Join(" ", Result.Problems))
            : data.TryGetProperty(field, out var members) ? [.. members.EnumerateObject().Select(member => member.Name)] : [];

    public string Problem => Result.Data is null ? Result.Problems.Single() : throw new InvalidOperationException("Expected a rejection, got: " + Result.Data);
}
