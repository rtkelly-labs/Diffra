namespace Diffra.Converters;

/// <summary>One file a converter read: its path, the converter, its SHA-256 digest and the format version found.</summary>
public sealed record ConverterSource(string Path, string Format, string Sha256, string? FormatVersion = null);

/// <summary>
/// What a converter read: every file, and either the entry's <c>data</c> as JSON or the problems that
/// reject the entry. <see cref="Truncated"/> counts the keys a budget dropped from each field.
/// </summary>
public sealed record ConverterResult(IReadOnlyList<ConverterSource> Sources, string? Data, IReadOnlyList<string> Problems)
{
    public IReadOnlyDictionary<string, int> Truncated { get; init; } = new Dictionary<string, int>();

    /// <summary>What a reader should know about the data, such as samples with no decimal value.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}
