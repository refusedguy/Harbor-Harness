using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Result = CSharpFunctionalExtensions.Result;

namespace Harbor.Tools.Builtin;

internal enum HashlineEditKind
{
    Replace,
    InsertBefore,
    InsertAfter,
}

internal sealed record HashlineAnchor(int Line, string Hash)
{
    public string ToDisplay() => $"@{Line:D4}#{Hash}";
}

internal sealed record HashlineOperation(HashlineEditKind Kind, HashlineAnchor Start, HashlineAnchor? End)
{
    public string ToDisplay() => Kind switch
    {
        HashlineEditKind.InsertBefore => $"{Start.ToDisplay()}-",
        HashlineEditKind.InsertAfter => $"{Start.ToDisplay()}+",
        _ when End is not null => $"{Start.ToDisplay()}..{End.ToDisplay()}",
        _ => Start.ToDisplay(),
    };
}

internal sealed record HashlineEditRequest(int Step, HashlineOperation Operation, string NewString);

internal static class Hashline
{
    internal const int HashHexLength = 4;

    internal static string ComputeLineHash(string line, int hexLength = HashHexLength)
    {
        if (line.Length > 0 && line[^1] == '\r')
            line = line[..^1];

        byte[] utf8 = Encoding.UTF8.GetBytes(line);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(utf8, digest);
        int bytesNeeded = (hexLength + 1) / 2;
        string hex = Convert.ToHexStringLower(digest[..bytesNeeded]);
        return hex.Length == hexLength ? hex : hex[..hexLength];
    }

    internal static bool TryParseOperation(string oldString, out HashlineOperation operation)
    {
        operation = null!;
        string s = oldString.Trim();
        if (s.Length < 7 || s[0] != '@')
            return false;

        HashlineEditKind kind = HashlineEditKind.Replace;
        if (s.EndsWith('+'))
        {
            kind = HashlineEditKind.InsertAfter;
            s = s[..^1].TrimEnd();
        }
        else if (s.EndsWith('-'))
        {
            kind = HashlineEditKind.InsertBefore;
            s = s[..^1].TrimEnd();
        }
        else
        {
            int separator = s.IndexOf("..", StringComparison.Ordinal);
            if (separator >= 0)
            {
                if (s.IndexOf("..", separator + 2, StringComparison.Ordinal) >= 0)
                    return false;
                if (!TryParseAnchor(s[..separator].Trim(), out HashlineAnchor start)
                    || !TryParseAnchor(s[(separator + 2)..].Trim(), out HashlineAnchor end))
                    return false;
                operation = new HashlineOperation(HashlineEditKind.Replace, start, end);
                return true;
            }
        }

        if (!TryParseAnchor(s, out HashlineAnchor anchor))
            return false;
        operation = new HashlineOperation(kind, anchor, null);
        return true;
    }

    internal static Result<string> ApplyAnchorEdits(
        string content,
        IReadOnlyList<HashlineEditRequest> edits,
        bool includeStepPrefix)
    {
        if (edits.Count == 0)
            return Result.Failure<string>("No anchored edits supplied.");

        List<LineRecord> lines = ScanLines(content);
        var resolved = new List<ResolvedAnchorEdit>(edits.Count);
        foreach (HashlineEditRequest edit in edits)
        {
            string? error = TryResolve(lines, edit, out ResolvedAnchorEdit? resolvedEdit);
            if (error is not null)
                return Result.Failure<string>(PrefixError(includeStepPrefix, edit.Step, error));
            resolved.Add(resolvedEdit!);
        }

        var spans = new List<SpanEdit>(resolved.Count);
        foreach (ResolvedAnchorEdit edit in resolved)
            spans.Add(BuildSpan(lines, edit));

        for (int i = 0; i < spans.Count; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (SpansConflict(spans[i], spans[j]))
                {
                    string message =
                        $"Anchored edits overlap: {spans[j].Label} and {spans[i].Label}.";
                    return Result.Failure<string>(PrefixError(includeStepPrefix, spans[i].Step, message));
                }
            }
        }

        spans.Sort(static (left, right) =>
        {
            int byStart = left.Start.CompareTo(right.Start);
            return byStart != 0 ? byStart : left.End.CompareTo(right.End);
        });

        var sb = new StringBuilder(content.Length);
        int cursor = 0;
        foreach (SpanEdit span in spans)
        {
            if (span.Start < cursor)
                return Result.Failure<string>("Anchored edits overlap.");
            sb.Append(content, cursor, span.Start - cursor);
            sb.Append(span.Replacement);
            cursor = span.End;
        }

        sb.Append(content, cursor, content.Length - cursor);
        return Result.Success(sb.ToString());
    }

    private static bool TryParseAnchor(string s, out HashlineAnchor anchor)
    {
        anchor = null!;
        if (s.Length < 7 || s[0] != '@')
            return false;

        int hashSeparator = s.IndexOf('#');
        if (hashSeparator <= 1 || hashSeparator == s.Length - 1)
            return false;

        ReadOnlySpan<char> linePart = s.AsSpan(1, hashSeparator - 1);
        if (!int.TryParse(linePart, NumberStyles.None, CultureInfo.InvariantCulture, out int line)
            || line < 1)
            return false;

        ReadOnlySpan<char> hashPart = s.AsSpan(hashSeparator + 1);
        if (hashPart.Length < 4 || hashPart.Length > 8)
            return false;
        for (int i = 0; i < hashPart.Length; i++)
        {
            char c = hashPart[i];
            bool hex = c is >= '0' and <= '9'
                       or >= 'a' and <= 'f'
                       or >= 'A' and <= 'F';
            if (!hex)
                return false;
        }

        anchor = new HashlineAnchor(line, new string(hashPart).ToLowerInvariant());
        return true;
    }

    private static string? TryResolve(
        List<LineRecord> lines,
        HashlineEditRequest edit,
        out ResolvedAnchorEdit? resolved)
    {
        resolved = null;
        HashlineOperation operation = edit.Operation;

        if (operation.Kind == HashlineEditKind.Replace
            && operation.End is not null
            && operation.End.Line < operation.Start.Line)
        {
            return $"Anchor range {operation.ToDisplay()} is reversed; start line must be <= end line.";
        }

        if (operation.Kind is HashlineEditKind.InsertBefore or HashlineEditKind.InsertAfter
            && edit.NewString.Length == 0)
        {
            return $"Insert anchor {operation.ToDisplay()} requires a non-empty newString.";
        }

        string? startError = ValidateAnchor(lines, operation.Start);
        if (startError is not null)
            return startError;

        if (operation.End is not null)
        {
            string? endError = ValidateAnchor(lines, operation.End);
            if (endError is not null)
                return endError;
        }

        int firstLine = operation.Start.Line;
        int lastLine = operation.End?.Line ?? firstLine;
        resolved = new ResolvedAnchorEdit(edit.Step, operation, firstLine, lastLine, edit.NewString);
        return null;
    }

    private static string? ValidateAnchor(List<LineRecord> lines, HashlineAnchor anchor)
    {
        if (anchor.Line < 1 || anchor.Line > lines.Count)
        {
            return $"Anchor {anchor.ToDisplay()} refers to line {anchor.Line}, which is missing from the file snapshot ({lines.Count} line(s)).";
        }

        LineRecord line = lines[anchor.Line - 1];
        string current = ComputeLineHash(line.Text, anchor.Hash.Length);
        if (string.Equals(current, anchor.Hash, StringComparison.Ordinal))
            return null;

        (int Line, int Distance)? nearest = FindNearestHash(lines, anchor.Hash, anchor.Line);
        if (nearest is not null)
        {
            string nearestAnchor = new HashlineAnchor(nearest.Value.Line, anchor.Hash).ToDisplay();
            return $"Anchor {anchor.ToDisplay()} hash mismatch: current line {anchor.Line} hash is #{current}; nearest matching hash #{anchor.Hash} is at {nearestAnchor}.";
        }

        return $"Anchor {anchor.ToDisplay()} hash mismatch: current line {anchor.Line} hash is #{current}; no line has hash #{anchor.Hash}.";
    }

    private static (int Line, int Distance)? FindNearestHash(
        List<LineRecord> lines,
        string hash,
        int aroundLine)
    {
        (int Line, int Distance)? best = null;
        foreach (LineRecord line in lines)
        {
            if (!string.Equals(ComputeLineHash(line.Text, hash.Length), hash, StringComparison.Ordinal))
                continue;

            int distance = Math.Abs(line.Number - aroundLine);
            if (best is null
                || distance < best.Value.Distance
                || (distance == best.Value.Distance && line.Number < best.Value.Line))
            {
                best = (line.Number, distance);
            }
        }

        return best;
    }

    private static SpanEdit BuildSpan(List<LineRecord> lines, ResolvedAnchorEdit edit)
    {
        HashlineOperation operation = edit.Operation;
        string label = operation.ToDisplay();

        if (operation.Kind == HashlineEditKind.Replace)
        {
            LineRecord first = lines[edit.FirstLine - 1];
            LineRecord last = lines[edit.LastLine - 1];
            string replacement = edit.NewString.Length == 0
                ? string.Empty
                : BuildReplacement(
                    edit.NewString,
                    DetectNewline(lines, edit.FirstLine - 1, edit.LastLine - 1),
                    appendTrailingNewline: last.Terminator.Length > 0);
            return new SpanEdit(first.Start, last.End, replacement, edit.Step, label);
        }

        LineRecord anchorLine = lines[operation.Start.Line - 1];
        string newlineStyle = anchorLine.Terminator.Length > 0
            ? anchorLine.Terminator
            : FindFallbackNewline(lines, anchorLine.Number - 1) ?? "\n";

        if (operation.Kind == HashlineEditKind.InsertBefore)
        {
            string replacement = BuildReplacement(edit.NewString, newlineStyle, appendTrailingNewline: true);
            return new SpanEdit(anchorLine.Start, anchorLine.Start, replacement, edit.Step, label);
        }

        if (anchorLine.Terminator.Length > 0)
        {
            string replacement = BuildReplacement(edit.NewString, newlineStyle, appendTrailingNewline: true);
            return new SpanEdit(anchorLine.End, anchorLine.End, replacement, edit.Step, label);
        }

        string tail = BuildReplacement(edit.NewString, newlineStyle, appendTrailingNewline: false);
        return new SpanEdit(anchorLine.End, anchorLine.End, newlineStyle + tail, edit.Step, label);
    }

    private static string DetectNewline(List<LineRecord> lines, int firstIndex, int lastIndex)
    {
        for (int i = firstIndex; i <= lastIndex; i++)
        {
            if (lines[i].Terminator.Length > 0)
                return lines[i].Terminator;
        }

        return FindFallbackNewline(lines, firstIndex) ?? "\n";
    }

    private static string? FindFallbackNewline(List<LineRecord> lines, int index)
    {
        if (index > 0 && lines[index - 1].Terminator.Length > 0)
            return lines[index - 1].Terminator;
        if (index + 1 < lines.Count && lines[index + 1].Terminator.Length > 0)
            return lines[index + 1].Terminator;
        return null;
    }

    private static string BuildReplacement(string newString, string newlineStyle, bool appendTrailingNewline)
    {
        List<string> newLines = SplitLogicalLines(newString);
        var sb = new StringBuilder(newString.Length + 2);
        for (int i = 0; i < newLines.Count; i++)
        {
            if (i > 0)
                sb.Append(newlineStyle);
            sb.Append(newLines[i]);
        }

        if (appendTrailingNewline)
            sb.Append(newlineStyle);
        return sb.ToString();
    }

    private static List<string> SplitLogicalLines(string text)
    {
        var lines = new List<string>();
        if (text.Length == 0)
            return lines;

        int start = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c != '\r' && c != '\n')
            {
                i++;
                continue;
            }

            lines.Add(text[start..i]);
            if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i += 2;
            else
                i++;
            start = i;
        }

        if (start < text.Length)
            lines.Add(text[start..]);
        return lines;
    }

    private static List<LineRecord> ScanLines(string content)
    {
        var lines = new List<LineRecord>();
        int start = 0;
        int number = 1;
        while (start < content.Length)
        {
            int relative = content.AsSpan(start).IndexOfAny('\r', '\n');
            if (relative < 0)
            {
                lines.Add(new LineRecord(number, start, content.Length, content[start..], string.Empty));
                break;
            }

            int nl = start + relative;
            string terminator;
            int end;
            if (content[nl] == '\r' && nl + 1 < content.Length && content[nl + 1] == '\n')
            {
                terminator = "\r\n";
                end = nl + 2;
            }
            else
            {
                terminator = content[nl] == '\r' ? "\r" : "\n";
                end = nl + 1;
            }

            lines.Add(new LineRecord(number, start, end, content[start..nl], terminator));
            start = end;
            number++;
        }

        return lines;
    }

    private static bool SpansConflict(SpanEdit left, SpanEdit right)
    {
        bool leftInsert = left.Start == left.End;
        bool rightInsert = right.Start == right.End;
        if (leftInsert && rightInsert)
            return left.Start == right.Start;
        if (leftInsert)
            return left.Start >= right.Start && left.Start <= right.End;
        if (rightInsert)
            return right.Start >= left.Start && right.Start <= left.End;
        return left.Start < right.End && right.Start < left.End;
    }

    private static string PrefixError(bool includeStepPrefix, int step, string error) =>
        includeStepPrefix ? $"Edit #{step} failed: {error}" : error;

    private sealed record ResolvedAnchorEdit(
        int Step,
        HashlineOperation Operation,
        int FirstLine,
        int LastLine,
        string NewString);

    private sealed record SpanEdit(
        int Start,
        int End,
        string Replacement,
        int Step,
        string Label);

    private sealed record LineRecord(
        int Number,
        int Start,
        int End,
        string Text,
        string Terminator);
}
