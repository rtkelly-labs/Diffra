using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Diffra.Converters;
using Diffra.Engine;
using Diffra.History;

namespace Diffra.Cli;

/// <summary>What <c>check --json</c> says of one dataset.</summary>
internal sealed record CheckedDataset(string Name, string Type, string From, IReadOnlyDictionary<string, string?> Rules);

/// <summary>What <c>check --json</c> writes.</summary>
internal sealed record CheckedFile(string Path, IReadOnlyList<CheckedDataset> Datasets, IReadOnlyList<string> Problems);

/// <summary>One converter, as <c>converters --json</c> lists it.</summary>
internal sealed record ListedConverter(string Name, string Type, string Reads);

/// <summary>What <c>convert</c> writes.</summary>
internal sealed record ConvertedFile(string Type, IReadOnlyList<ConverterSource> Sources, IReadOnlyDictionary<string, int> Truncated, JsonNode? Data);

/// <summary>A change with the dataset it is in, as the MCP server lists it.</summary>
internal sealed record ListedChange(string Project, IReadOnlyDictionary<string, string> Dimensions, string Kind, string Field, string Key, string? Part, string? Before, string? After, string Summary);

/// <summary>The first of a list, and how many there are.</summary>
internal sealed record Shown<T>(int Total, [property: JsonPropertyName("shown")] int Count, IReadOnlyList<T> Items);

/// <summary>Every type a command writes as JSON. A native build has no reflection to find them with.</summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata, WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CheckedFile))]
[JsonSerializable(typeof(ConvertedFile))]
[JsonSerializable(typeof(IReadOnlyList<IndexEntry>))]
[JsonSerializable(typeof(IReadOnlyList<ListedConverter>))]
[JsonSerializable(typeof(IReadOnlyList<Trend>))]
[JsonSerializable(typeof(Shown<Finding>), TypeInfoPropertyName = "Findings")]
[JsonSerializable(typeof(Shown<ListedChange>), TypeInfoPropertyName = "Changes")]
internal sealed partial class CliContext : JsonSerializerContext;
