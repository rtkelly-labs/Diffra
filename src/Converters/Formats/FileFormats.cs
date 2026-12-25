using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>
/// The length of any files. The option <c>compress</c> measures them as gzip or brotli, as a browser downloads
/// them, and <c>ignore</c> takes a pattern out of each name, such as a bundler's content hash.
/// </summary>
internal sealed class SizeFormat() : FormatConverter(SizeConverter.Name, DatasetCatalog.Size, "The length of any files")
{
    public override ConverterResult Read(string root, string glob, ConverterContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Plain lengths are streamed, so there is no limit on a file's size; compressing reads the file.
        return context.Options.ContainsKey("compress") || context.Options.ContainsKey("ignore")
            ? base.Read(root, glob, context)
            : SizeConverter.Read(root, glob, context.MaximumKeys);
    }

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var names = new FileNames(context);
        var total = 0L;
        output.Empty("files");
        foreach (var file in files)
        {
            var size = Measure(file.Bytes, context.Options.GetValueOrDefault("compress"));
            total += size;
            output.Keyed("files", names.Unique(file.Path), ExactDecimal.From(size), size);
        }

        output.Scalar("total", total);
    }

    private static long Measure(byte[] bytes, string? how)
    {
        if (how is null or "none")
        {
            return bytes.Length;
        }

        using var stream = new MemoryStream();
        using (Stream compressor = how switch
        {
            "gzip" => new GZipStream(stream, CompressionLevel.SmallestSize, leaveOpen: true),
            "brotli" => new BrotliStream(stream, CompressionLevel.SmallestSize, leaveOpen: true),
            _ => throw new ConverterException($"The option 'compress' is none, gzip or brotli, not '{how}'."),
        })
        {
            compressor.Write(bytes);
        }

        return stream.Length;
    }
}

/// <summary>File names with the option <c>ignore</c> removed, kept apart when that makes two the same.</summary>
internal sealed class FileNames
{
    private readonly Regex? ignore;
    private readonly HashSet<string> taken = new(StringComparer.Ordinal);

    public FileNames(ConverterContext context)
    {
        try
        {
            ignore = context.Options.TryGetValue("ignore", out var pattern) ? new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)) : null;
        }
        catch (ArgumentException exception)
        {
            throw new ConverterException($"The option 'ignore' is not a pattern: {exception.Message}", exception);
        }
    }

    public string Unique(string path)
    {
        var name = ignore is null ? path : ignore.Replace(path, string.Empty);
        var unique = name;
        for (var number = 2; !taken.Add(unique); number++)
        {
            unique = $"{name}#{number}";
        }

        return unique;
    }
}

/// <summary>The members of ZIP and tar archives: packages, wheels, jars, container layers.</summary>
internal sealed class ArchiveFormat() : FormatConverter("archive", DatasetCatalog.Size, "The members of ZIP, tar and tar.gz archives: NuGet packages, wheels, jars")
{
    private const long MaximumExpanded = 1024L * 1024 * 1024;
    private const int MaximumRatio = 100;
    private const int MaximumMembers = 200_000;

    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var names = new FileNames(context);
        var total = 0L;
        var members = 0;
        output.Empty("files");
        foreach (var file in files)
        {
            foreach (var (name, size) in Members(file))
            {
                if (++members > MaximumMembers)
                {
                    throw new ConverterException($"The archives hold more than {MaximumMembers} members.");
                }

                if (!SourceFiles.IsSafePath(name) || name.StartsWith('/') || name.Split('/').Contains(".."))
                {
                    throw new ConverterException($"'{file.Path}' holds a member whose path leaves the archive.");
                }

                total += size;
                output.Keyed("files", names.Unique(files.Count == 1 ? name : $"{file.Path}!/{name}"), ExactDecimal.From(size), size);
            }
        }

        output.Scalar("total", total);
    }

    private static List<(string Name, long Size)> Members(InputFile file)
    {
        var bytes = file.Bytes.AsSpan();
        if (bytes.StartsWith("PK"u8))
        {
            using var zip = new ZipArchive(new MemoryStream(file.Bytes, writable: false), ZipArchiveMode.Read);
            return [.. zip.Entries.Where(entry => !entry.FullName.EndsWith('/')).Select(entry => (Clean(entry.FullName), entry.Length))];
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]))
        {
            using var gzip = new GZipStream(new MemoryStream(file.Bytes, writable: false), CompressionMode.Decompress);
            using var limited = new LimitedStream(gzip, Math.Min(MaximumExpanded, Math.Max(1024 * 1024, file.Bytes.LongLength * MaximumRatio)));
            return Tar(limited);
        }

        if (bytes.Length > 262 && bytes.Slice(257, 5).SequenceEqual("ustar"u8))
        {
            using var stream = new MemoryStream(file.Bytes, writable: false);
            return Tar(stream);
        }

        throw new ConverterException($"'{file.Path}' is not a ZIP, tar or tar.gz archive.");
    }

    private static List<(string Name, long Size)> Tar(Stream stream)
    {
        var members = new List<(string, long)>();
        using var tar = new TarReader(stream);
        while (tar.GetNextEntry() is { } entry)
        {
            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                members.Add((Clean(entry.Name), entry.Length));
            }
        }

        return members;
    }

    private static string Clean(string name)
    {
        var text = name.Replace('\\', '/');
        return text.StartsWith("./", StringComparison.Ordinal) ? text[2..] : text;
    }

    // Stops an archive that expands far past its stored size.
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long read;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var got = inner.Read(buffer, offset, count);
            read += got;
            return read <= limit ? got : throw new ConverterException("The archive expands to more than 100 times its size, or to more than 1 GiB.");
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Any files, by hash, size and media type.</summary>
internal sealed class FilesFormat() : FormatConverter("files", DatasetCatalog.Files, "Any files, by hash, size and media type")
{
    protected override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        output.Empty("files");
        foreach (var file in files)
        {
            output.Keyed(
                "files",
                file.Path,
                [("sha256", System.Convert.ToHexStringLower(SHA256.HashData(file.Bytes))), ("bytes", file.Bytes.LongLength), ("mediaType", MediaType(file.Path))],
                file.Bytes.LongLength);
        }
    }

    // Shown in reports only; it never chooses how two files are compared.
    private static string MediaType(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".avif" => "image/avif",
        ".svg" => "image/svg+xml",
        ".pdf" => "application/pdf",
        ".html" or ".htm" => "text/html",
        ".css" => "text/css",
        ".js" or ".mjs" => "text/javascript",
        ".json" or ".sarif" => "application/json",
        ".xml" or ".trx" => "application/xml",
        ".txt" or ".log" => "text/plain",
        ".md" => "text/markdown",
        ".csv" => "text/csv",
        ".yml" or ".yaml" => "application/yaml",
        ".zip" or ".nupkg" or ".jar" or ".whl" => "application/zip",
        ".gz" or ".tgz" => "application/gzip",
        ".wasm" => "application/wasm",
        ".woff2" => "font/woff2",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".parquet" => "application/vnd.apache.parquet",
        _ => "application/octet-stream",
    };
}
