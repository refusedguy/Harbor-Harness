namespace Harbor.Evals.Constraints;

/// <summary>
///     Ordinal glob matcher for constraints: <c>*</c> stays within one path
///     segment, <c>?</c> matches one character in a segment, and a <c>**</c>
///     segment matches zero or more segments. Separators are normalised.
/// </summary>
internal static class GlobMatcher
{
    public static bool IsMatch(string pattern, string path)
    {
        string normalizedPattern = Validation.EvalPath.Normalize(pattern);
        string normalizedPath = Validation.EvalPath.Normalize(path);
        if (normalizedPattern.Length == 0 || normalizedPath.Length == 0)
            return false;

        string[] patternSegments = normalizedPattern.Split('/');
        string[] pathSegments = normalizedPath.Split('/');
        return MatchSegments(patternSegments, pathSegments, 0, 0, new Dictionary<(int, int), bool>());
    }

    public static bool MatchesAny(IEnumerable<string>? patterns, string path)
    {
        if (patterns is null)
            return false;
        foreach (string pattern in patterns)
        {
            if (IsMatch(pattern, path))
                return true;
        }

        return false;
    }

    /// <summary>Conservative overlap check for validation conflicts.</summary>
    public static bool MayOverlap(string left, string right)
    {
        string a = Validation.EvalPath.Normalize(left);
        string b = Validation.EvalPath.Normalize(right);
        if (a.Length == 0 || b.Length == 0)
            return false;
        if (string.Equals(a, b, StringComparison.Ordinal))
            return true;
        if (a == "**" || b == "**")
            return true;
        return IsMatch(a, b) || IsMatch(b, a);
    }

    private static bool MatchSegments(
        string[] pattern,
        string[] path,
        int patternIndex,
        int pathIndex,
        Dictionary<(int, int), bool> memo)
    {
        if (memo.TryGetValue((patternIndex, pathIndex), out bool cached))
            return cached;

        bool result;
        if (patternIndex == pattern.Length)
        {
            result = pathIndex == path.Length;
        }
        else if (pattern[patternIndex] == "**")
        {
            result = MatchSegments(pattern, path, patternIndex + 1, pathIndex, memo)
                || (pathIndex < path.Length && MatchSegments(pattern, path, patternIndex, pathIndex + 1, memo));
        }
        else
        {
            result = pathIndex < path.Length
                && MatchSegment(pattern[patternIndex], path[pathIndex])
                && MatchSegments(pattern, path, patternIndex + 1, pathIndex + 1, memo);
        }

        memo[(patternIndex, pathIndex)] = result;
        return result;
    }

    private static bool MatchSegment(string pattern, string value)
    {
        int p = 0, v = 0, star = -1, starValue = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == value[v]))
            {
                p++;
                v++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                starValue = v;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++starValue;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }
}
