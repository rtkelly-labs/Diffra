using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Diffra.Protocol;

namespace Diffra.Converters;

/// <summary>One file given to a converter: its repository-relative path and its bytes.</summary>
public sealed record InputFile(string Path, byte[] Bytes);

/// <summary>What a converter needs besides the files, from the root file and the command line.</summary>
public sealed record ConverterContext
{
    /// <summary>The repository root, used to make absolute paths relative. Null when reading in a browser.</summary>
    public string? Root { get; init; }

    public int? MaximumKeys { get; init; }

    public int? MaximumTextLength { get; init; }

    /// <summary>The columns a table dataset declares, or null to use the converter's own.</summary>
    public IReadOnlyList<ColumnDefinition>? Columns { get; init; }

    /// <summary>Converter-specific settings the root file gives under <c>options</c>.</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>The dataset's name, which the payload converter looks up.</summary>
    public string? Dataset { get; init; }

    /// <summary>
    /// Reads YAML as a JSON array with one element for each document. The converters take no package, so the
    /// program that runs them supplies this; without it, a format that may be YAML is read as JSON only.
    /// </summary>
    public Func<byte[], JsonDocument>? Yaml { get; init; }

    /// <summary>
    /// Gives the rows of a Parquet file, with only the columns named, as a JSON array. Throws
    /// <see cref="InvalidDataException"/> when it cannot.
    /// </summary>
    public Func<byte[], IReadOnlyList<string>, byte[]>? Parquet { get; init; }
}

/// <summary>Why a converter rejects what it read. The message is shown to the adopter.</summary>
public sealed class ConverterException : Exception
{
    public ConverterException(string message) : base(message)
    {
    }

    public ConverterException(string message, Exception inner) : base(message, inner)
    {
    }

    public ConverterException()
    {
    }
}

/// <summary>
/// A converter for one tool format. It is given bytes, never paths to open, so the same code runs in the
/// CLI and in a browser. Everything it reads is untrusted (docs/datasets.md#untrusted-input).
/// </summary>
public abstract class FormatConverter(string name, string datasetType, string reads)
{
    /// <summary>The converter's name under <c>from</c>.</summary>
    public string Name { get; } = name;

    /// <summary>The dataset type it fills.</summary>
    public string DatasetType { get; } = datasetType;

    /// <summary>The tools or format it reads, in a few words.</summary>
    public string Reads { get; } = reads;

    /// <summary>The columns a table converter gives when the root file declares none.</summary>
    public virtual IReadOnlyList<ColumnDefinition> DefaultColumns => [];

    /// <summary>Converts the files, in the order given. Throws <see cref="ConverterException"/> to reject them.</summary>
    protected abstract void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output);

    /// <summary>The format version found in a file, when the format states one.</summary>
    protected virtual string? VersionOf(InputFile file) => null;

    /// <summary>Converts files already read. Never throws on bad input.</summary>
    public virtual ConverterResult Convert(IReadOnlyList<InputFile> files, ConverterContext context)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(context);
        var sources = files.Select(file => new ConverterSource(file.Path, Name, System.Convert.ToHexStringLower(SHA256.HashData(file.Bytes)))).ToList();
        try
        {
            var output = new DatasetBuilder(context.MaximumKeys, context.MaximumTextLength);
            Convert(files, context, output);
            var (data, truncated) = output.Build();
            for (var index = 0; index < sources.Count; index++)
            {
                sources[index] = sources[index] with { FormatVersion = VersionOf(files[index]) };
            }

            return new ConverterResult(sources, data, []) { Truncated = truncated, Notes = output.Notes };
        }
        catch (Exception exception) when (exception is ConverterException or JsonException or XmlException or InvalidDataException or FormatException or OverflowException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return new ConverterResult(sources, null, [Where(exception, files)]);
        }
    }

    /// <summary>Reads the files a glob matches under the repository root and converts them.</summary>
    public virtual ConverterResult Read(string root, string glob, ConverterContext context)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(glob);
        ArgumentNullException.ThrowIfNull(context);
        var problems = new List<string>();
        var match = SourceFiles.Find(root, glob, problems);
        var files = match is null || problems.Count > 0 ? null : SourceFiles.ReadFiles(root, match.Files, glob, problems);
        return files is null ? new ConverterResult([], null, problems) : Convert(files, context with { Root = root });
    }

    private string Where(Exception exception, IReadOnlyList<InputFile> files) =>
        exception is ConverterException
            ? exception.Message
            : $"{(files.Count == 1 ? $"'{files[0].Path}'" : $"One of the {files.Count.ToString(CultureInfo.InvariantCulture)} files")} cannot be read as {Name}: {exception.Message}";
}

/// <summary>Reads untrusted JSON, XML and text within the safety limits every converter shares.</summary>
internal static class Input
{
    private const int MaximumDepth = 256;
    private const int MaximumLine = 1024 * 1024;

    private static readonly JsonDocumentOptions Json = new() { MaxDepth = MaximumDepth };

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static JsonDocument ParseJson(InputFile file) => Guard(file, "JSON", () => JsonDocument.Parse(WithoutMark(file.Bytes), Json));

    /// <summary>The documents of a file that is either JSON or YAML, going by its first character.</summary>
    public static IReadOnlyList<JsonElement> ParseDocuments(InputFile file, ConverterContext context)
    {
        var first = WithoutMark(file.Bytes).Span.TrimStart(" \t\r\n"u8);
        if (context.Yaml is null || (first.Length > 0 && first[0] is (byte)'{' or (byte)'['))
        {
            using var document = ParseJson(file);
            return [document.RootElement.Clone()];
        }

        try
        {
            using var documents = context.Yaml(file.Bytes);
            return [.. documents.RootElement.EnumerateArray().Select(document => document.Clone())];
        }
        catch (InvalidDataException exception)
        {
            throw new ConverterException($"'{file.Path}' cannot be read: {exception.Message}", exception);
        }
    }

    /// <summary>The first document of a file that is either JSON or YAML; an empty file gives no value.</summary>
    public static JsonElement ParseDocument(InputFile file, ConverterContext context) =>
        ParseDocuments(file, context) is { Count: > 0 } documents ? documents[0] : default;

    /// <summary>Loads XML with no DTD processing, no resolver and a nesting limit.</summary>
    public static XElement ParseXml(InputFile file) => Guard(file, "XML", () =>
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true };
        using (var depth = XmlReader.Create(new MemoryStream(file.Bytes, writable: false), settings))
        {
            while (depth.Read())
            {
                if (depth.Depth > MaximumDepth)
                {
                    throw new ConverterException($"'{file.Path}' nests more than {MaximumDepth} elements deep.");
                }
            }
        }

        using var reader = XmlReader.Create(new MemoryStream(file.Bytes, writable: false), settings);
        return XDocument.Load(reader).Root!;
    });

    public static string ParseText(InputFile file) => Guard(file, "UTF-8 text", () => Strict.GetString(WithoutMark(file.Bytes).Span));

    /// <summary>The lines of a text file, with their 1-based numbers.</summary>
    public static IEnumerable<(int Number, string Text)> Lines(InputFile file)
    {
        using var reader = new StringReader(ParseText(file));
        var number = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (line.Length > MaximumLine)
            {
                throw new ConverterException($"'{file.Path}' line {number} is longer than 1 MiB.");
            }

            yield return (number, line);
        }
    }

    /// <summary>JSON values written one after another, or one per line, as many tools stream them.</summary>
    public static IEnumerable<JsonElement> JsonLines(InputFile file)
    {
        foreach (var (number, text) in Lines(file))
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            JsonElement element;
            try
            {
                using var document = JsonDocument.Parse(text, Json);
                element = document.RootElement.Clone();
            }
            catch (JsonException exception)
            {
                throw new ConverterException($"'{file.Path}' line {number} is not JSON: {exception.Message}", exception);
            }

            yield return element;
        }
    }

    private static T Guard<T>(InputFile file, string what, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is JsonException or XmlException or DecoderFallbackException)
        {
            throw new ConverterException($"'{file.Path}' is not valid {what}: {exception.Message}", exception);
        }
    }

    private static ReadOnlyMemory<byte> WithoutMark(byte[] bytes) =>
        bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes.AsMemory(3) : bytes;
}
