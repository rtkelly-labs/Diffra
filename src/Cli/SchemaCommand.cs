namespace Diffra.Cli;

/// <summary><c>diffra schema</c>: the root file's JSON Schema, of this version and with no network, for an editor.</summary>
internal static class SchemaCommand
{
    internal const string Usage = "Usage: schema [-o <file>]";

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["out"], []);
        if (options.Get("out") is { } output)
        {
            Common.Write(output, McpCommand.Schema());
        }
        else
        {
            Console.Write(McpCommand.Schema());
        }

        return 0;
    });
}
