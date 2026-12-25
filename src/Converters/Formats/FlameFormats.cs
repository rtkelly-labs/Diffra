using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Diffra.Protocol;

namespace Diffra.Converters.Formats;

/// <summary>A converter for one profile format. Every one is recorded as collapsed stacks, root first.</summary>
internal abstract class FlameFormat(string name, string reads) : FormatConverter(name, DatasetCatalog.FlameGraph, reads)
{
    private const int MaximumFrames = 512;

    protected sealed override void Convert(IReadOnlyList<InputFile> files, ConverterContext context, DatasetBuilder output)
    {
        var stacks = new Dictionary<string, long>(StringComparer.Ordinal);
        long total = 0;
        foreach (var file in files)
        {
            Read(file, context, (stack, count) =>
            {
                if (stack.Count(character => character == ';') >= MaximumFrames)
                {
                    throw new ConverterException($"'{file.Path}' has a stack of more than {MaximumFrames} frames.");
                }

                // A stack longer than a key may be keeps its leaf end, where the time is spent.
                var key = stack.Length <= 1000 ? stack : "…" + stack[^990..];
                total += count;
                stacks[key] = stacks.GetValueOrDefault(key) + count;
            });
        }

        output.Empty("stacks");
        foreach (var (stack, count) in stacks)
        {
            output.Keyed("stacks", stack, ExactDecimal.From(count), count);
        }

        output.Scalar("total", total);
    }

    protected abstract void Read(InputFile file, ConverterContext context, Action<string, long> add);

    /// <summary>A frame's name with the separator taken out of it.</summary>
    protected static string Frame(string? name) => string.IsNullOrWhiteSpace(name) ? "(anonymous)" : name.Replace(';', ':');
}

internal sealed class CollapsedFormat() : FlameFormat("collapsed", "Collapsed stacks: perf, py-spy, async-profiler, dotnet-trace")
{
    protected override void Read(InputFile file, ConverterContext context, Action<string, long> add)
    {
        foreach (var (number, line) in Input.Lines(file))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var space = line.TrimEnd().LastIndexOf(' ');
            if (space <= 0 || !long.TryParse(line.AsSpan(space + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                throw new ConverterException($"'{file.Path}' line {number} does not end in a whole number of samples.");
            }

            add(line[..space].TrimEnd(), count);
        }
    }
}

internal sealed class SpeedscopeFormat() : FlameFormat("speedscope", "speedscope JSON, sampled and evented: dotnet-trace, py-spy, rbspy")
{
    protected override void Read(InputFile file, ConverterContext context, Action<string, long> add)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.At("shared.frames") is not { ValueKind: JsonValueKind.Array } list || document.RootElement.Get("profiles") is null)
        {
            throw new ConverterException($"'{file.Path}' is not speedscope JSON.");
        }

        var frames = list.EnumerateArray().Select(frame => Frame(frame.Text("name"))).ToArray();
        string Name(int index) => index >= 0 && index < frames.Length ? frames[index] : throw new ConverterException($"'{file.Path}' names frame {index}, which it does not have.");
        foreach (var profile in document.RootElement.Items("profiles"))
        {
            if (profile.Text("type") == "sampled")
            {
                var weights = profile.Items("weights").Select(Weight).ToList();
                foreach (var (sample, index) in profile.Items("samples").Select((sample, index) => (sample, index)))
                {
                    if (sample.GetArrayLength() > 0)
                    {
                        add(string.Join(';', sample.EnumerateArray().Select(frame => Name(frame.GetInt32()))), index < weights.Count ? weights[index] : 1);
                    }
                }

                continue;
            }

            Events(profile, Name, add);
        }
    }

    // An evented profile opens and closes frames; the time between two events belongs to the open stack.
    private static void Events(JsonElement profile, Func<int, string> name, Action<string, long> add)
    {
        var open = new List<string>();
        var last = ExactDecimal.Zero;
        var first = true;
        foreach (var item in profile.Items("events"))
        {
            var at = item.Number("at") ?? throw new ConverterException("A speedscope event has no time.");
            if (!first && open.Count > 0 && at > last)
            {
                add(string.Join(';', open), (long)((at - last) * ExactDecimal.From(1000)).Round(0).Digits);
            }

            (first, last) = (false, at);
            if (item.Text("type") == "O")
            {
                open.Add(name((int)item.Whole("frame")));
            }
            else if (open.Count > 0)
            {
                open.RemoveAt(open.Count - 1);
            }
        }
    }

    // Weights may be fractions of a millisecond; thousandths keep them whole.
    private static long Weight(JsonElement weight) =>
        ((JsonElement?)weight).Number() is { } value ? value.Places == 0 ? (long)value.Digits : (long)(value * ExactDecimal.From(1000)).Round(0).Digits : 1;
}

internal sealed class CpuProfileFormat() : FlameFormat("cpuprofile", "V8 .cpuprofile: node --cpu-prof, Chrome")
{
    protected override void Read(InputFile file, ConverterContext context, Action<string, long> add)
    {
        using var document = Input.ParseJson(file);
        if (document.RootElement.Get("nodes") is not { ValueKind: JsonValueKind.Array } nodes)
        {
            throw new ConverterException($"'{file.Path}' is not a V8 CPU profile: it has no nodes.");
        }

        var names = new Dictionary<long, string>();
        var parents = new Dictionary<long, long>();
        foreach (var node in nodes.EnumerateArray())
        {
            var id = node.Whole("id");
            names[id] = Frame(node.At("callFrame.functionName")?.ToString());
            foreach (var child in node.Items("children"))
            {
                parents[child.GetInt64()] = id;
            }
        }

        foreach (var samples in document.RootElement.Items("samples").GroupBy(sample => sample.GetInt64()))
        {
            var stack = new List<string>();
            for (var at = samples.Key; names.TryGetValue(at, out var name); at = parents.GetValueOrDefault(at, -1))
            {
                stack.Insert(0, name);
                if (stack.Count > names.Count)
                {
                    throw new ConverterException($"'{file.Path}' has nodes that are their own parents.");
                }
            }

            if (stack.Count > 0)
            {
                add(string.Join(';', stack), samples.LongCount());
            }
        }
    }
}

/// <summary>pprof profiles, plain or gzipped, as Go and many other runtimes write them.</summary>
internal sealed class PprofFormat() : FlameFormat("pprof", "pprof protobuf: Go, and other runtimes' exporters")
{
    private const int MaximumExpanded = 256 * 1024 * 1024;

    protected override void Read(InputFile file, ConverterContext context, Action<string, long> add)
    {
        var strings = new List<string>();
        var functions = new Dictionary<ulong, ulong>();
        var locations = new Dictionary<ulong, List<ulong>>();
        var samples = new List<(List<ulong> Locations, List<ulong> Values)>();
        var types = 0;
        var reader = new ScipProtobufReader.WireReader(Expand(file));
        while (!reader.IsAtEnd)
        {
            var (field, wire) = reader.ReadTag();
            switch (field, wire)
            {
                case (1, 2):
                    reader.SkipField(wire);
                    types++;
                    break;
                case (2, 2):
                    samples.Add(Sample(reader.ReadBytes()));
                    break;
                case (4, 2):
                    var (location, lines) = Location(reader.ReadBytes());
                    locations[location] = lines;
                    break;
                case (5, 2):
                    var (function, name) = Pair(reader.ReadBytes());
                    functions[function] = name;
                    break;
                case (6, 2):
                    strings.Add(reader.ReadString());
                    break;
                default:
                    reader.SkipField(wire);
                    break;
            }
        }

        if (types == 0 || strings.Count == 0)
        {
            throw new ConverterException($"'{file.Path}' is not a pprof profile.");
        }

        // A profile measures several things for each sample; the option 'sample' picks one, else the last.
        var chosen = int.TryParse(context.Options.GetValueOrDefault("sample"), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : types - 1;
        foreach (var (path, values) in samples)
        {
            if (chosen >= values.Count || values[chosen] is 0 or > long.MaxValue)
            {
                continue;
            }

            // pprof lists the leaf first, and an inlined caller after the function inlined into it.
            var frames = path.SelectMany(id => locations.GetValueOrDefault(id) ?? []).Select(id => functions.TryGetValue(id, out var name) && name < (ulong)strings.Count ? Frame(strings[(int)name]) : "(unknown)");
            add(string.Join(';', frames.Reverse()), (long)values[chosen]);
        }
    }

    private static byte[] Expand(InputFile file)
    {
        if (!file.Bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]))
        {
            return file.Bytes;
        }

        using var gzip = new GZipStream(new MemoryStream(file.Bytes, writable: false), CompressionMode.Decompress);
        using var expanded = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = gzip.Read(buffer)) > 0)
        {
            expanded.Write(buffer, 0, read);
            if (expanded.Length > MaximumExpanded)
            {
                throw new ConverterException($"'{file.Path}' expands to more than 256 MiB.");
            }
        }

        return expanded.ToArray();
    }

    private static (List<ulong> Locations, List<ulong> Values) Sample(ReadOnlySpan<byte> bytes)
    {
        var locations = new List<ulong>();
        var values = new List<ulong>();
        var reader = new ScipProtobufReader.WireReader(bytes);
        while (!reader.IsAtEnd)
        {
            var (field, wire) = reader.ReadTag();
            if (field is not (1 or 2))
            {
                reader.SkipField(wire);
                continue;
            }

            var target = field == 1 ? locations : values;
            if (wire == 0)
            {
                target.Add(reader.ReadVarint());
                continue;
            }

            var packed = new ScipProtobufReader.WireReader(reader.ReadBytes());
            while (!packed.IsAtEnd)
            {
                target.Add(packed.ReadVarint());
            }
        }

        return (locations, values);
    }

    private static (ulong Id, List<ulong> Functions) Location(ReadOnlySpan<byte> bytes)
    {
        ulong id = 0;
        var functions = new List<ulong>();
        var reader = new ScipProtobufReader.WireReader(bytes);
        while (!reader.IsAtEnd)
        {
            var (field, wire) = reader.ReadTag();
            switch (field, wire)
            {
                case (1, 0):
                    id = reader.ReadVarint();
                    break;
                case (4, 2):
                    functions.Add(Pair(reader.ReadBytes()).Id);
                    break;
                default:
                    reader.SkipField(wire);
                    break;
            }
        }

        return (id, functions);
    }

    // A function's id and name, or a line's function: both are the first two whole-number fields.
    private static (ulong Id, ulong Name) Pair(ReadOnlySpan<byte> bytes)
    {
        ulong id = 0, name = 0;
        var reader = new ScipProtobufReader.WireReader(bytes);
        while (!reader.IsAtEnd)
        {
            var (field, wire) = reader.ReadTag();
            if (field == 1 && wire == 0)
            {
                id = reader.ReadVarint();
            }
            else if (field == 2 && wire == 0)
            {
                name = reader.ReadVarint();
            }
            else
            {
                reader.SkipField(wire);
            }
        }

        return (id, name);
    }
}
