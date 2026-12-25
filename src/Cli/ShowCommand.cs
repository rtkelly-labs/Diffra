using System.Text;
using Diffra.Engine;
using Diffra.Reports;
using Diffra.RootFile;

namespace Diffra.Cli;

/// <summary><c>diffra show</c>: writes a result in another format, with no network and no root file needed.</summary>
internal static class ShowCommand
{
    internal const string Usage = "Usage: show <result.json-or-folder> [--format <name>] [--root-file <file>] [--link <url>] [--download <command>] [--waiting <workflow>]... [--always] [-o <file>] | show --formats";

    private const long MaximumBytes = 64 * 1024 * 1024;

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["format", "root-file", "link", "download", "waiting*", "out"], ["formats", "always"], rest: 1);
        if (options.Has("formats"))
        {
            foreach (var known in ReportFormats.All)
            {
                Console.WriteLine($"{known.Name,-12} {known.File,-18} {known.Description}");
            }

            return 0;
        }

        if (options.Rest.Count == 0)
        {
            throw new UsageException("show needs a result.json, or the folder that holds one.");
        }

        var name = options.Get("format") ?? "text";
        var format = ReportFormats.Find(name) ?? throw new UsageException($"There is no format '{name}'. The formats are {string.Join(", ", ReportFormats.All.Select(known => known.Name))}.");
        var path = Directory.Exists(options.Rest[0]) ? Path.Combine(options.Rest[0], "result.json") : options.Rest[0];
        if (new FileInfo(path) is { Exists: true, Length: > MaximumBytes })
        {
            throw new InvalidDataException($"'{path}' is over the limit of {MaximumBytes} bytes.");
        }

        var result = ResultJson.Read(File.ReadAllBytes(path));
        var settings = Common.Reports(options, RootFile(options)) with { Waiting = options.All("waiting") };

        // A quiet result has no comment, but one posted earlier still has to be brought up to date.
        var text = name == "comment" && options.Has("always") ? CommentReport.Any(result, settings) : format.Write(result, settings);
        if (options.Get("out") is { } output)
        {
            Common.Write(output, text);
            return 0;
        }

        Console.OutputEncoding = new UTF8Encoding(false);
        Console.Write(text);
        return 0;
    });

    // Only the output limits come from it, so a downloaded result can be shown anywhere.
    private static RootFileDocument? RootFile(Options options)
    {
        try
        {
            return Common.RootFile(options).Root;
        }
        catch (UsageException) when (options.Get("root-file") is null)
        {
            return null;
        }
    }
}
