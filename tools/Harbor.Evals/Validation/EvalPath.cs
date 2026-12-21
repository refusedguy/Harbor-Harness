namespace Harbor.Evals.Validation;

/// <summary>Path normalisation and confinement helpers used by constraints and validation.</summary>
internal static class EvalPath
{
    /// <summary>Forward-slashed relative path without a leading "./".</summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        string normalized = path.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized;
    }

    /// <summary>
    ///     True when the value is a non-empty relative path with no traversal,
    ///     drive prefix, absolute root, NUL or empty segment.
    /// </summary>
    public static bool IsSafeRelative(string? raw, out string normalized)
    {
        normalized = Normalize(raw);
        if (normalized.Length == 0 || normalized.StartsWith('/') || normalized.StartsWith('~')
            || normalized.Contains(':') || normalized.Contains('\0'))
            return false;

        foreach (string segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }

        return true;
    }

    /// <summary>True for a single safe file-name token: ASCII letters, digits, '-', '_' or '.'.</summary>
    public static bool IsSafeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        foreach (char c in raw)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                return false;
        }

        return raw is not "." and not "..";
    }

    /// <summary>True when <paramref name="child" /> is the same path as, or inside, <paramref name="parent" />.</summary>
    public static bool IsWithin(string parent, string child)
    {
        string p = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string c = Path.GetFullPath(child).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(p, c, comparison))
            return true;
        string prefix = p + Path.DirectorySeparatorChar;
        return c.StartsWith(prefix, comparison);
    }

    public static bool IsOutside(string parent, string child) => !IsWithin(parent, child);
}
