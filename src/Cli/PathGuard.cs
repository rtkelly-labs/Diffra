namespace Diffra.Cli;

/// <summary>Compares file paths the way the host file system resolves them, including directory symlinks.</summary>
internal static class PathGuard
{
    private const int MaxLinkHops = 64;

    /// <summary>
    /// Windows and macOS file systems are case-insensitive by default, so paths that differ only
    /// in case name the same file there.
    /// </summary>
    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>Returns whether two paths resolve to the same full path on this host.</summary>
    public static bool SameFile(string left, string right) =>
        string.Equals(Canonicalize(left), Canonicalize(right), Comparison);

    private static string Canonicalize(string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            return ResolveAliases(full, 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return full;
        }
    }

    private static string ResolveAliases(string fullPath, int depth)
    {
        if (depth >= MaxLinkHops)
        {
            return fullPath;
        }

        var trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        var root = Path.GetPathRoot(trimmed);
        if (string.IsNullOrEmpty(trimmed) || string.Equals(trimmed, root, Comparison))
        {
            return trimmed;
        }

        var parent = Path.GetDirectoryName(trimmed);
        var name = Path.GetFileName(trimmed);
        var resolvedParent = parent is not null ? ResolveAliases(parent, depth) : null;
        var candidate = resolvedParent is not null ? Path.Combine(resolvedParent, name) : trimmed;

        FileSystemInfo? linkInfo = null;
        if (Directory.Exists(candidate))
        {
            linkInfo = new DirectoryInfo(candidate);
        }
        else if (File.Exists(candidate))
        {
            linkInfo = new FileInfo(candidate);
        }

        if (linkInfo?.LinkTarget is not null)
        {
            var target = linkInfo.ResolveLinkTarget(returnFinalTarget: true);
            if (target is not null)
            {
                return ResolveAliases(Path.GetFullPath(target.FullName), depth + 1);
            }
        }

        return candidate;
    }
}
