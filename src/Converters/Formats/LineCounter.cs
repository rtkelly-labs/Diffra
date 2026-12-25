namespace Diffra.Converters.Formats;

/// <summary>The lines of one file by kind.</summary>
internal readonly record struct LineCount(long Code, long Comments, long Blanks);

/// <summary>How one language marks comments and strings.</summary>
/// <param name="Name">The name scc, tokei and cloc give the language.</param>
/// <param name="Line">What starts a comment that runs to the end of its line.</param>
/// <param name="Block">What opens and closes a comment that may span lines. They do not nest.</param>
/// <param name="Strings">Delimiters, longest first. One that may span lines is given in <paramref name="Multiline"/>.</param>
internal sealed record Language(
    string Name,
    IReadOnlyList<string> Line,
    IReadOnlyList<(string Open, string Close)> Block,
    IReadOnlyList<string> Strings,
    IReadOnlyList<string> Multiline)
{
    /// <summary>C# verbatim and raw strings.</summary>
    public bool CSharp { get; init; }

    /// <summary>A triple-quoted string that is a whole statement is a comment.</summary>
    public bool Docstrings { get; init; }

    /// <summary>A slash may open a regular expression.</summary>
    public bool RegularExpressions { get; init; }
}

/// <summary>
/// Counts lines as code, comments or blanks. A line holding any code is code; a blank line inside a comment
/// is a comment. Lines end at LF only.
/// </summary>
internal static class LineCounter
{
    private static readonly (string, string)[] Slashes = [("/*", "*/")];

    private static readonly Dictionary<string, Language> ByExtension = Table();

    public static Language? LanguageOf(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var dot = name.LastIndexOf('.');
        return ByExtension.GetValueOrDefault(dot < 0 ? name : name[dot..].ToLowerInvariant());
    }

    public static LineCount Count(ReadOnlySpan<byte> bytes, Language language)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            bytes = bytes[3..];
        }

        // Every marker is ASCII, so the text is scanned as Latin-1 and need not be valid UTF-8.
        var text = System.Text.Encoding.Latin1.GetString(bytes);
        long code = 0, comments = 0, blanks = 0;
        string? closesComment = null;
        string? closesString = null;
        var escapes = false;
        var docstring = false;
        var start = 0;
        while (start < text.Length)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end;
            var hasCode = false;
            var hasComment = closesComment is not null || (closesString is not null && docstring);
            if (closesString is not null && !docstring)
            {
                hasCode = !IsBlank(text, start, end);
            }

            var at = start;
            var previous = '\0';
            while (at < end)
            {
                if (closesComment is not null)
                {
                    var close = text.IndexOf(closesComment, at, end - at, StringComparison.Ordinal);
                    at = close < 0 ? end : close + closesComment.Length;
                    closesComment = close < 0 ? closesComment : null;
                    continue;
                }

                if (closesString is not null)
                {
                    at = Close(text, at, end, closesString, escapes, out var closed);
                    if (closed)
                    {
                        closesString = null;
                        docstring = false;
                        previous = '"';
                    }

                    continue;
                }

                var character = text[at];
                if (char.IsWhiteSpace(character))
                {
                    at++;
                    continue;
                }

                if (Starts(text, at, end, language.Line) is not null)
                {
                    hasComment = true;
                    break;
                }

                if (Block(text, at, end, language.Block) is { } block)
                {
                    hasComment = true;
                    closesComment = block.Close;
                    at += block.Open.Length;
                    continue;
                }

                if (Open(text, at, end, language, previous, out var opened, out var length, out escapes, out var multiline))
                {
                    docstring = language.Docstrings && multiline && !hasCode && previous == '\0';
                    hasComment |= docstring;
                    hasCode |= !docstring;
                    closesString = opened;
                    at = Close(text, at + length, end, opened, escapes, out var closed);
                    if (closed || !multiline)
                    {
                        closesString = null;
                        docstring = false;
                        previous = '"';
                    }

                    continue;
                }

                hasCode = true;
                previous = character;
                at++;
            }

            if (hasCode)
            {
                code++;
            }
            else if (hasComment)
            {
                comments++;
            }
            else
            {
                blanks++;
            }

            start = end + 1;
        }

        return new LineCount(code, comments, blanks);
    }

    private static bool Open(string text, int at, int end, Language language, char previous, out string close, out int length, out bool escapes, out bool multiline)
    {
        close = string.Empty;
        length = 0;
        escapes = true;
        multiline = false;
        var character = text[at];
        if (language.CSharp && character is '$' or '@' or '"')
        {
            var quote = at;
            var verbatim = false;
            while (quote < end && text[quote] is '$' or '@')
            {
                verbatim |= text[quote] == '@';
                quote++;
            }

            var quotes = 0;
            while (quote + quotes < end && text[quote + quotes] == '"')
            {
                quotes++;
            }

            if (quotes == 0)
            {
                return false;
            }

            if (quotes >= 3 && !verbatim)
            {
                close = new string('"', quotes);
                length = quote + quotes - at;
                escapes = false;
                multiline = true;
                return true;
            }

            close = "\"";
            length = quote + 1 - at;
            escapes = !verbatim;
            multiline = verbatim;
            return true;
        }

        if (Starts(text, at, end, language.Multiline) is { } wide)
        {
            (close, length, multiline) = (wide, wide.Length, true);
            return true;
        }

        if (Starts(text, at, end, language.Strings) is { } plain)
        {
            (close, length) = (plain, plain.Length);
            return true;
        }

        // After an operator or an opening bracket, a slash starts a regular expression, not a division.
        if (language.RegularExpressions && character == '/' && (previous == '\0' || "(,=:[!&|?{};+-*%~^<>".Contains(previous, StringComparison.Ordinal)))
        {
            (close, length) = ("/", 1);
            return true;
        }

        return false;
    }

    private static int Close(string text, int at, int end, string close, bool escapes, out bool closed)
    {
        while (at < end)
        {
            if (escapes && text[at] == '\\')
            {
                at += 2;
                continue;
            }

            if (string.CompareOrdinal(text, at, close, 0, close.Length) == 0 && at + close.Length <= end)
            {
                closed = true;
                return at + close.Length;
            }

            at++;
        }

        closed = false;
        return end;
    }

    private static string? Starts(string text, int at, int end, IReadOnlyList<string> markers)
    {
        foreach (var marker in markers)
        {
            if (at + marker.Length <= end && string.CompareOrdinal(text, at, marker, 0, marker.Length) == 0)
            {
                return marker;
            }
        }

        return null;
    }

    private static (string Open, string Close)? Block(string text, int at, int end, IReadOnlyList<(string Open, string Close)> blocks)
    {
        foreach (var block in blocks)
        {
            if (at + block.Open.Length <= end && string.CompareOrdinal(text, at, block.Open, 0, block.Open.Length) == 0)
            {
                return block;
            }
        }

        return null;
    }

    private static bool IsBlank(string text, int start, int end)
    {
        for (var at = start; at < end; at++)
        {
            if (!char.IsWhiteSpace(text[at]))
            {
                return false;
            }
        }

        return true;
    }

    private static Dictionary<string, Language> Table()
    {
        var table = new Dictionary<string, Language>(StringComparer.Ordinal);
        void Add(Language language, params string[] extensions)
        {
            foreach (var extension in extensions)
            {
                table[extension] = language;
            }
        }

        Language C(string name) => new(name, ["//"], Slashes, ["\"", "'"], []);
        Language Hash(string name) => new(name, ["#"], [], ["\"", "'"], []);
        Language Script(string name) => new(name, ["//"], Slashes, ["\"", "'"], ["`"]) { RegularExpressions = true };

        Add(new Language("C#", ["//"], Slashes, ["'"], []) { CSharp = true }, ".cs");
        Add(new Language("Python", ["#"], [], ["\"", "'"], ["\"\"\"", "'''"]) { Docstrings = true }, ".py", ".pyi");
        Add(Script("TypeScript"), ".ts", ".tsx", ".mts", ".cts");
        Add(Script("JavaScript"), ".js", ".jsx", ".mjs", ".cjs");
        Add(new Language("Markdown", [], [], [], []), ".md", ".markdown");
        Add(C("C"), ".c", ".h");
        Add(C("C++"), ".cpp", ".cc", ".cxx", ".hpp", ".hh", ".hxx");
        Add(C("Java"), ".java");
        Add(new Language("Kotlin", ["//"], Slashes, ["\"", "'"], ["\"\"\""]), ".kt", ".kts");
        Add(new Language("Scala", ["//"], Slashes, ["\"", "'"], ["\"\"\""]), ".scala");
        Add(new Language("Swift", ["//"], Slashes, ["\""], ["\"\"\""]), ".swift");
        Add(new Language("Go", ["//"], Slashes, ["\"", "'"], ["`"]), ".go");
        Add(new Language("Rust", ["//"], Slashes, [], ["\""]), ".rs");
        Add(new Language("F#", ["//"], [("(*", "*)")], [], ["\"\"\"", "\""]), ".fs", ".fsi", ".fsx");
        Add(new Language("Dart", ["//"], Slashes, ["\"", "'"], ["\"\"\"", "'''"]), ".dart");
        Add(new Language("PHP", ["//", "#"], Slashes, [], ["\"", "'"]), ".php");
        Add(Hash("Ruby"), ".rb");
        Add(Hash("Shell"), ".sh", ".bash", ".zsh");
        Add(new Language("PowerShell", ["#"], [("<#", "#>")], ["\"", "'"], []), ".ps1", ".psm1");
        Add(Hash("YAML"), ".yml", ".yaml");
        Add(Hash("TOML"), ".toml");
        Add(Hash("Makefile"), "Makefile", ".mk");
        Add(Hash("Dockerfile"), "Dockerfile", ".dockerfile");
        Add(new Language("HCL", ["#", "//"], Slashes, ["\""], []), ".tf", ".hcl", ".tfvars");
        Add(new Language("SQL", ["--"], Slashes, [], ["'", "\""]), ".sql");
        Add(new Language("Protocol Buffers", ["//"], Slashes, ["\"", "'"], []), ".proto");
        Add(new Language("GraphQL", ["#"], [], ["\""], ["\"\"\""]), ".graphql", ".gql");
        Add(new Language("CSS", [], Slashes, ["\"", "'"], []), ".css");
        Add(new Language("Sass", ["//"], Slashes, ["\"", "'"], []), ".scss", ".sass", ".less");
        Add(new Language("HTML", [], [("<!--", "-->")], [], []), ".html", ".htm");
        Add(new Language("XML", [], [("<!--", "-->")], [], []), ".xml", ".csproj", ".props", ".targets", ".fsproj", ".xaml", ".svg");
        Add(new Language("Razor", [], [("<!--", "-->"), ("@*", "*@")], [], []), ".razor", ".cshtml");
        Add(new Language("Vue", [], [("<!--", "-->")], [], []), ".vue");
        Add(new Language("Svelte", [], [("<!--", "-->")], [], []), ".svelte");
        Add(new Language("JSON", [], [], [], []), ".json");
        return table;
    }
}
