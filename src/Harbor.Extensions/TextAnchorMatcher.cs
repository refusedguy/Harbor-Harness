using System.Collections.Generic;
using System.Text;

namespace Harbor.Abstractions.Extensions;

/// <summary>
///     Deterministic text-anchor matching shared by edit diagnostics and the
///     opt-in tool-repair path. Whitespace-equivalent means line endings are
///     normalized (CRLF/LF/CR) and runs of spaces/tabs collapse to one space;
///     the non-whitespace characters must match exactly.
/// </summary>
public static class TextAnchorMatcher
{
    /// <summary>A matched span in the original content.</summary>
    public readonly record struct AnchorMatch(int Index, int Length);

    /// <summary>Count non-overlapping exact ordinal occurrences.</summary>
    public static int CountExact(string content, string needle)
    {
        if (needle.Length == 0)
        {
            return 0;
        }

        int count = 0;
        int index = 0;
        while ((index = content.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    /// <summary>Count occurrences after normalizing line endings only.</summary>
    public static int CountLineEndingNormalized(string content, string needle)
    {
        if (needle.Length == 0)
        {
            return 0;
        }

        return CountExact(NormalizeLineEndings(content), NormalizeLineEndings(needle));
    }

    /// <summary>
    ///     Find non-overlapping whitespace-equivalent occurrences and map each
    ///     normalized index back to the original content span.
    /// </summary>
    public static IReadOnlyList<AnchorMatch> FindWhitespaceEquivalentMatches(string content, string needle)
    {
        if (content.Length == 0 || needle.Length == 0)
        {
            return Array.Empty<AnchorMatch>();
        }

        (string normalizedContent, int[] starts, int[] ends) = NormalizeWithMap(content);
        (string normalizedNeedle, _, _) = NormalizeWithMap(needle);
        if (normalizedNeedle.Length == 0 || normalizedNeedle.Length > normalizedContent.Length)
        {
            return Array.Empty<AnchorMatch>();
        }

        var matches = new List<AnchorMatch>();
        int position = 0;
        while (position <= normalizedContent.Length - normalizedNeedle.Length)
        {
            int found = normalizedContent.IndexOf(normalizedNeedle, position, StringComparison.Ordinal);
            if (found < 0)
            {
                break;
            }

            int originalStart = starts[found];
            int originalEnd = ends[found + normalizedNeedle.Length - 1];
            matches.Add(new AnchorMatch(originalStart, originalEnd - originalStart));
            position = found + normalizedNeedle.Length;
        }

        return matches;
    }

    /// <summary>Whether the text contains CRLF line endings.</summary>
    public static bool HasCrlf(string text) => text.Contains("\r\n", StringComparison.Ordinal);

    /// <summary>Whether the text contains an LF not preceded by CR.</summary>
    public static bool HasLoneLf(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' && (i == 0 || text[i - 1] != '\r'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the text contains a bare CR not followed by LF.</summary>
    public static bool HasLoneCr(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Normalize CRLF and CR to LF.</summary>
    public static string NormalizeLineEndings(string text)
    {
        if (!text.Contains('\r'))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                sb.Append('\n');
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>
    ///     Adapt replacement text line endings to the file's dominant style.
    ///     Called only on a whitespace-equivalent retry so a CRLF file stays CRLF.
    /// </summary>
    public static string AdaptNewLines(string replacement, string fileContent, string matchedSpan)
    {
        string target;
        if (HasCrlf(matchedSpan) && !HasLoneLf(matchedSpan))
        {
            target = "\r\n";
        }
        else if (HasCrlf(fileContent) && !HasLoneLf(fileContent) && !HasLoneCr(fileContent))
        {
            target = "\r\n";
        }
        else if (fileContent.Contains('\n'))
        {
            target = "\n";
        }
        else
        {
            return replacement;
        }

        string normalized = NormalizeLineEndings(replacement);
        return string.Equals(target, "\n", StringComparison.Ordinal)
            ? normalized
            : normalized.Replace("\n", target, StringComparison.Ordinal);
    }

    /// <summary>
    ///     Strip a read/grep line-number prefix from every non-empty line when
    ///     every non-empty line carries one. Supported shapes:
    ///     <c>[0001] </c>, <c>[0001#abcd] </c>, and <c>63: </c> (also <c>63| </c>).
    ///     Returns null when any non-empty line lacks a prefix.
    /// </summary>
    public static string? StripLineNumberPrefixes(string text)
    {
        if (text.Length == 0)
        {
            return null;
        }

        var lines = new List<string>();
        int start = 0;
        bool anyPrefixed = false;
        for (int i = 0; i <= text.Length; i++)
        {
            bool atEnd = i == text.Length;
            if (!atEnd && text[i] != '\n' && text[i] != '\r')
            {
                continue;
            }

            int lineEnd = i;
            string line = text[start..lineEnd];
            string? stripped = StripPrefixFromLine(line);
            if (line.Length > 0)
            {
                if (stripped is null)
                {
                    return null;
                }

                anyPrefixed = true;
                line = stripped;
            }

            lines.Add(line);
            if (!atEnd && text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }

            start = i + 1;
        }

        return anyPrefixed ? string.Join("\n", lines) : null;
    }

    private static string? StripPrefixFromLine(string line)
    {
        if (line.Length == 0)
        {
            return line;
        }

        if (line[0] == '[')
        {
            int i = 1;
            int digits = 0;
            while (i < line.Length && char.IsAsciiDigit(line[i]))
            {
                i++;
                digits++;
            }

            if (digits == 0)
            {
                return null;
            }

            if (i < line.Length && line[i] == '#')
            {
                i++;
                int hex = 0;
                while (i < line.Length && char.IsAsciiHexDigit(line[i]))
                {
                    i++;
                    hex++;
                }

                if (hex == 0)
                {
                    return null;
                }
            }

            if (i < line.Length && line[i] == ']')
            {
                i++;
                if (i < line.Length && line[i] == ' ')
                {
                    i++;
                }

                return line[i..];
            }

            return null;
        }

        int digitCount = 0;
        while (digitCount < line.Length && char.IsAsciiDigit(line[digitCount]))
        {
            digitCount++;
        }

        if (digitCount == 0 || digitCount >= line.Length)
        {
            return null;
        }

        char separator = line[digitCount];
        if (separator != ':' && separator != '|')
        {
            return null;
        }

        int consumed = digitCount + 1;
        if (consumed < line.Length && line[consumed] == ' ')
        {
            consumed++;
        }

        return line[consumed..];
    }

    private static (string Normalized, int[] Starts, int[] Ends) NormalizeWithMap(string text)
    {
        var sb = new StringBuilder(text.Length);
        var starts = new List<int>(text.Length);
        var ends = new List<int>(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\r')
            {
                int end = i + 1;
                if (end < text.Length && text[end] == '\n')
                {
                    end++;
                }

                sb.Append('\n');
                starts.Add(i);
                ends.Add(end);
                i = end;
                continue;
            }

            if (c == '\n')
            {
                sb.Append('\n');
                starts.Add(i);
                ends.Add(i + 1);
                i++;
                continue;
            }

            if (c == ' ' || c == '\t')
            {
                int end = i + 1;
                while (end < text.Length && (text[end] == ' ' || text[end] == '\t'))
                {
                    end++;
                }

                sb.Append(' ');
                starts.Add(i);
                ends.Add(end);
                i = end;
                continue;
            }

            sb.Append(c);
            starts.Add(i);
            ends.Add(i + 1);
            i++;
        }

        return (sb.ToString(), starts.ToArray(), ends.ToArray());
    }
}
