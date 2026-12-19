namespace Harbor.TestKit;

/// <summary>
///     Small source-text helpers shared by the test suites. The line-comment
///     strip is the simple <c>//</c> shape used by guards that explain the
///     banned spelling in prose; string-aware strippers stay local to the rule
///     that needs them.
/// </summary>
public static class TestSourceText
{
    /// <summary>Cuts a trailing <c>//</c> comment off a single source line.</summary>
    public static string StripLineComment(string line)
    {
        int at = line.IndexOf("//", StringComparison.Ordinal);
        return at >= 0 ? line[..at] : line;
    }
}
