using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Harbor.Tools.Builtin;

/// <summary>
///     Regex-based HTML → markdown converter. No deps. Lossy but agent-friendly.
///     Pure static function, moved verbatim from <see cref="WebFetchTool" />
///     (#95 giant-files backlog, one seam: HtmlToMarkdown + StripTags).
/// </summary>
public static class HtmlToMarkdownConverter
{
    /// <summary>Per-regex match timeout: a pathological page degrades instead of hanging.</summary>
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

    private static readonly Regex PreBlockRegex = SharedRegex(
        @"<pre\b[^>]*>(.*?)</pre>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex CodeInlineRegex = SharedRegex(
        @"<code\b[^>]*>(.*?)</code>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex LinkRegex = SharedRegex(
        @"<a\b[^>]*href=[""']([^""']+)[""'][^>]*>(.*?)</a>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex ListItemOpenRegex = SharedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase);

    private static readonly Regex ListItemCloseRegex = SharedRegex(@"</li>", RegexOptions.IgnoreCase);

    private static readonly Regex BreakRegex = SharedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase);

    private static readonly Regex BlockRegex = SharedRegex(
        @"</?(p|div|section|article|header|footer|main|nav|aside)\b[^>]*>",
        RegexOptions.IgnoreCase);

    private static readonly Regex ScriptRegex = SharedRegex(
        @"<script\b[^>]*>.*?</script>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex StyleRegex = SharedRegex(
        @"<style\b[^>]*>.*?</style>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex CommentRegex = SharedRegex(@"<!--.*?-->", RegexOptions.Singleline);

    private static readonly Regex TagRegex = SharedRegex(@"<[^>]+>", RegexOptions.None);

    private static readonly Regex BlankLinesRegex = SharedRegex(@"\n{3,}", RegexOptions.None);

    private static readonly (Regex Pattern, string Prefix)[] HeadingMatchers = BuildHeadingMatchers();

    /// <summary>
    ///     Converts an HTML fragment to agent-friendly markdown (tags stripped,
    ///     headings/links/code preserved as markdown). Returns
    ///     <see cref="string.Empty" /> for null or empty input.
    /// </summary>
    public static string Convert(string html)
    {
        if (string.IsNullOrEmpty(html)) return string.Empty;

        try
        {
            return ConvertCore(html);
        }
        catch (RegexMatchTimeoutException)
        {
            return StripTagsLinear(html);
        }
    }

    private static string ConvertCore(string html)
    {
        string s = html.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        var codeBlocks = new List<string>(4);
        s = PreBlockRegex.Replace(s, m =>
        {
            string code = StripTags(m.Groups[1].Value);
            code = WebUtility.HtmlDecode(code).Trim();
            string fenced = "```\n" + code + "\n```";
            codeBlocks.Add(fenced);
            return "\u0000CODE" + (codeBlocks.Count - 1) + "\u0000";
        });

        s = CodeInlineRegex.Replace(s,
            m => "`" + StripTags(m.Groups[1].Value).Trim() + "`");

        foreach (var (headingPattern, prefix) in HeadingMatchers)
        {
            s = headingPattern.Replace(s,
                m => "\n\n" + prefix + StripTags(m.Groups[1].Value).Trim() + "\n\n");
        }

        s = LinkRegex.Replace(s,
            m => "[" + StripTags(m.Groups[2].Value).Trim() + "](" + m.Groups[1].Value + ")");

        s = ListItemOpenRegex.Replace(s, "\n- ");
        s = ListItemCloseRegex.Replace(s, "");

        s = BreakRegex.Replace(s, "\n");

        s = BlockRegex.Replace(s, "\n\n");

        s = ScriptRegex.Replace(s, "");
        s = StyleRegex.Replace(s, "");
        s = CommentRegex.Replace(s, "");

        s = StripTags(s);

        for (int i = 0; i < codeBlocks.Count; i++)
            s = s.Replace("\u0000CODE" + i + "\u0000", codeBlocks[i]);

        s = WebUtility.HtmlDecode(s);

        s = BlankLinesRegex.Replace(s, "\n\n");

        return s.Trim();
    }

    private static Regex SharedRegex(string pattern, RegexOptions options) =>
        BoundedRegexCache.Shared.GetOrAdd(
            pattern, options, RegexTimeout,
            static (p, o, t) => new Regex(p, o, t));

    private static (Regex Pattern, string Prefix)[] BuildHeadingMatchers()
    {
        var matchers = new (Regex Pattern, string Prefix)[6];
        for (int level = 1; level <= 6; level++)
        {
            string h = "h" + level;
            string pattern = $"<{h}\\b[^>]*>(.*?)</{h}>";
            matchers[level - 1] = (
                SharedRegex(pattern, RegexOptions.Singleline | RegexOptions.IgnoreCase),
                new string('#', level) + " ");
        }

        return matchers;
    }

    private static string StripTags(string s)
        => TagRegex.Replace(s, string.Empty);

    /// <summary>
    ///     Linear fallback for a regex timeout: strips complete tags and decodes
    ///     entities without running another regex. Deterministic and bounded by
    ///     input size. An unclosed '&lt;' is kept as text, matching the tag regex.
    /// </summary>
    private static string StripTagsLinear(string html)
    {
        var sb = new StringBuilder(html.Length);
        int i = 0;
        while (i < html.Length)
        {
            char ch = html[i];
            if (ch != '<')
            {
                sb.Append(ch);
                i++;
                continue;
            }

            int end = html.IndexOf('>', i + 1);
            if (end < 0)
            {
                sb.Append(html, i, html.Length - i);
                break;
            }

            if (end == i + 1)
            {
                // "<>" has no tag body, so <[^>]+> leaves it as text.
                sb.Append(ch);
                i++;
                continue;
            }

            i = end + 1;
        }

        return WebUtility.HtmlDecode(sb.ToString()).Trim();
    }
}
