using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters;

/// <summary>
/// The <c>payload</c> converter for a dataset with a custom type: a JSON object the repository writes itself,
/// holding each dataset's value under the dataset's name (docs/datasets.md#custom-datasets).
/// </summary>
internal sealed class PayloadConverter() : FormatConverter("payload", "custom", "A JSON object the repository writes itself")
{
    /// <summary>The field a custom dataset's value is recorded under.</summary>
    public const string Field = "value";

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var name = context.Dataset ?? throw new ConverterException("The payload converter needs the dataset's name.");
        JsonElement? found = null;
        foreach (var file in files)
        {
            using var document = Input.ParseJson(file);
            if (document.RootElement.Get(name) is not { } value)
            {
                continue;
            }

            if (found is not null)
            {
                throw new ConverterException($"More than one payload file holds '{name}'.");
            }

            found = value.Clone();
        }

        switch (found)
        {
            case null:
                throw new ConverterException($"No payload file holds '{name}' at its top level.");
            case { ValueKind: JsonValueKind.Array } list:
                output.Empty(Field);
                foreach (var item in list.EnumerateArray())
                {
                    output.Keyed(Field, Leaf(item, name), ExactDecimal.From(1));
                }

                break;
            case { ValueKind: JsonValueKind.Object } value when value.Get("tag") is null:
                output.Empty(Field);
                foreach (var member in value.EnumerateObject())
                {
                    Member(output, member.Name, member.Value);
                }

                break;
            case { ValueKind: JsonValueKind.Object } value:
                output.Scalar(Field, Parts(value));
                break;
            default:
                var text = Leaf(found.Value, name);
                if (ExactDecimal.TryParse(text, out var number))
                {
                    output.Scalar(Field, number);
                }
                else
                {
                    output.Scalar(Field, text);
                }

                break;
        }
    }

    private static void Member(DatasetBuilder output, string key, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            output.Keyed(Field, key, Parts(value));
        }
        else if (((JsonElement?)value).Number() is { } number)
        {
            output.Keyed(Field, key, number);
        }
        else
        {
            output.Keyed(Field, key, [("text", Leaf(value, key))]);
        }
    }

    private static IEnumerable<(string, object?)> Parts(JsonElement value) =>
        value.EnumerateObject().Select(part => (part.Name, (object?)Leaf(part.Value, part.Name)));

    private static string Leaf(JsonElement value, string name) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!,
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => throw new ConverterException($"'{name}' holds a value that is not text, a number, or true or false."),
    };
}
