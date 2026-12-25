using System.Text;

namespace Diffra.Reports;

/// <summary>
/// Puts untrusted text into Markdown. A test's name or a package's version comes from the change under review, so it
/// must not be able to write a link, an image, a mention, HTML or a table cell of its own.
/// </summary>
internal static class Markdown
{
    /// <summary>Text on one line that shows as itself, cut to a length.</summary>
    public static string Text(string? text, int maximum = 200)
    {
        var output = new StringBuilder();
        foreach (var character in Line(text, maximum))
        {
            switch (character)
            {
                case '<': output.Append("&lt;"); break;
                case '>': output.Append("&gt;"); break;
                case '&': output.Append("&amp;"); break;
                // A zero-width space after these stops GitHub from notifying a person or linking an issue.
                case '@' or '#': output.Append(character).Append('\u200b'); break;
                case '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '|' or '~' or '!': output.Append('\\').Append(character); break;
                default: output.Append(character); break;
            }
        }

        // A bare address becomes a link by itself in GitHub's Markdown.
        return output.Replace("://", ":\u200b//").Replace("www.", "www\u200b.").ToString();
    }

    /// <summary>A code span. Its fence is longer than any run of backquotes inside.</summary>
    public static string Code(string text, int maximum = 200)
    {
        var line = Line(text, maximum).Replace("|", "\\|", StringComparison.Ordinal);
        var (longest, run) = (0, 0);
        foreach (var character in line)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        var fence = new string('`', longest + 1);
        return longest == 0 ? fence + line + fence : $"{fence} {line} {fence}";
    }

    /// <summary>A link, when the address is plain HTTPS or HTTP, and otherwise just its text.</summary>
    public static string Link(string text, string? address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? $"[{text}](<{uri.AbsoluteUri.Replace(">", "%3E", StringComparison.Ordinal).Replace("<", "%3C", StringComparison.Ordinal)}>)"
            : text;

    /// <summary>One line with no control or direction characters, cut to a length.</summary>
    public static string Line(string? text, int maximum)
    {
        var output = new StringBuilder();
        foreach (var rune in (text ?? string.Empty).EnumerateRunes())
        {
            if (output.Length >= maximum)
            {
                return output.Append('…').ToString();
            }

            var category = Rune.GetUnicodeCategory(rune);
            output.Append(category is System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator ? " " : rune.ToString());
        }

        return output.ToString();
    }
}
