using System.Text.Json.Serialization;

namespace Diffra.Protocol;

/// <summary>
/// Writes a Delta and an Assessment without reflection, which a native build does not have
/// (docs/adr/0015-a-native-cli.md). A finding's observed and expected values are any of the types named here.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AssessmentDocument))]
[JsonSerializable(typeof(DeltaDocument))]
[JsonSerializable(typeof(NumericDeltaValue))]
[JsonSerializable(typeof(NumericLimit))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
public sealed partial class DocumentContext : JsonSerializerContext;
