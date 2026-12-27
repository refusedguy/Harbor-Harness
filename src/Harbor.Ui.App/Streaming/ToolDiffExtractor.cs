using System.Globalization;
using System.Text;
using System.Text.Json;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Ui.App.Streaming;

/// <summary>
///     Typed-ish diff extraction for tool results (widgets §5): tools that
///     attach a unified diff in Metadata win; otherwise a raw diff-shaped
///     Output is used verbatim, then embedded Edit/Patch diff blocks are
///     normalized and Write results synthesize a diff from their args.
///     Owned by the renderer-neutral streaming slice (ADR-088 S14).
/// </summary>
public static class ToolDiffExtractor
{
    /// <summary>Typed-ish diff extraction (widgets §5): tools that attach a
    /// unified diff in Metadata win; otherwise a raw diff-shaped Output is
    /// used verbatim, then the embedded Edit/Patch diff blocks are normalized.</summary>
    public static string? TryExtractDiff(ToolResult result) =>
        TryExtractDiffParts(result, out _, out string? diff) ? diff : null;

    public static bool TryExtractDiffParts(ToolResult result, out string? header, out string? diff)
    {
        header = null;
        diff = null;
        if (result.Metadata is string meta && UnifiedDiffParser.LooksLikeDiff(meta))
        {
            diff = meta;
            return true;
        }

        string output = result.Output ?? string.Empty;
        if (UnifiedDiffParser.LooksLikeDiff(output))
        {
            diff = output;
            return true;
        }

        return TrySplitEmbeddedDiff(output, out header, out diff);
    }

    private static bool TrySplitEmbeddedDiff(string output, out string? header, out string? diff)
    {
        header = null;
        diff = null;
        if (string.IsNullOrEmpty(output))
        {
            return false;
        }

        string marker = "Diff (context):";
        int markerIndex = output.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            marker = "Patch preview:";
            markerIndex = output.IndexOf(marker, StringComparison.Ordinal);
        }

        if (markerIndex < 0)
        {
            return false;
        }

        int bodyStart = markerIndex + marker.Length;
        int markerLineEnd = output.IndexOf('\n', bodyStart);
        string head = (markerLineEnd < 0 ? output : output[..markerLineEnd]).TrimEnd();
        header = head.Length > 0 ? head : null;
        if (markerLineEnd < 0)
        {
            return false;
        }

        var body = new StringBuilder();
        bool hasHunk = false;
        int contextCount = 0;
        int addCount = 0;
        int deleteCount = 0;
        ReadOnlySpan<char> rest = output.AsSpan(markerLineEnd + 1);
        while (!rest.IsEmpty)
        {
            int nl = rest.IndexOf('\n');
            ReadOnlySpan<char> rawLine = nl < 0 ? rest : rest[..nl];
            rest = nl < 0 ? default : rest[(nl + 1)..];
            if (!rawLine.IsEmpty && rawLine[^1] == '\r')
            {
                rawLine = rawLine[..^1];
            }

            if (rawLine.IsEmpty)
            {
                continue;
            }

            if (rawLine.StartsWith("@@", StringComparison.Ordinal))
            {
                hasHunk = true;
                body.Append(rawLine).Append('\n');
                continue;
            }

            if (rawLine.StartsWith("  ", StringComparison.Ordinal))
            {
                contextCount++;
                body.Append(' ').Append(rawLine[2..]).Append('\n');
            }
            else if (rawLine.StartsWith("- ", StringComparison.Ordinal))
            {
                deleteCount++;
                body.Append('-').Append(rawLine[2..]).Append('\n');
            }
            else if (rawLine.StartsWith("+ ", StringComparison.Ordinal))
            {
                addCount++;
                body.Append('+').Append(rawLine[2..]).Append('\n');
            }
            else if (rawLine[0] is ' ' or '-' or '+')
            {
                char sign = rawLine[0];
                if (sign == ' ')
                {
                    contextCount++;
                }
                else if (sign == '-')
                {
                    deleteCount++;
                }
                else
                {
                    addCount++;
                }

                body.Append(rawLine).Append('\n');
            }
            else
            {
                break;
            }
        }

        if (body.Length == 0)
        {
            return false;
        }

        string text = body.ToString().TrimEnd('\n');
        if (!hasHunk)
        {
            int oldCount = contextCount + deleteCount;
            int newCount = contextCount + addCount;
            text = $"@@ -1,{oldCount} +1,{newCount} @@\n" + text;
        }

        diff = text;
        return true;
    }

    public static bool TrySynthesizeWriteDiff(
        ToolCallInfo info, string output, out string? header, out string? diff)
    {
        header = null;
        diff = null;
        if (string.IsNullOrWhiteSpace(info.ArgsFull) || info.ArgsFull[0] != '{')
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(info.ArgsFull);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("content", out JsonElement contentElement)
                || contentElement.ValueKind != JsonValueKind.String
                || contentElement.GetString() is not { Length: > 0 } content)
            {
                return false;
            }

            string path = root.TryGetProperty("path", out JsonElement pathElement)
                && pathElement.ValueKind == JsonValueKind.String
                ? pathElement.GetString() ?? "file"
                : info.FilePath ?? "file";
            string normalizedPath = path.Replace('\\', '/');
            int lineCount = 0;
            for (int i = 0; i < content.Length; i++)
            {
                if (content[i] == '\n')
                {
                    lineCount++;
                }
            }

            lineCount++;
            if (content.EndsWith('\n'))
            {
                lineCount--;
            }

            if (lineCount <= 0)
            {
                return false;
            }

            var builder = new StringBuilder();
            builder.Append("--- /dev/null\n+++ b/").Append(normalizedPath).Append('\n');
            builder.Append("@@ -0,0 +1,")
                .Append(lineCount.ToString(CultureInfo.InvariantCulture))
                .Append(" @@\n");
            ReadOnlySpan<char> rest = content.AsSpan();
            while (!rest.IsEmpty)
            {
                int nl = rest.IndexOf('\n');
                ReadOnlySpan<char> line = nl < 0 ? rest : rest[..nl];
                rest = nl < 0 ? default : rest[(nl + 1)..];
                if (!line.IsEmpty && line[^1] == '\r')
                {
                    line = line[..^1];
                }

                builder.Append('+').Append(line).Append('\n');
            }

            header = output?.TrimEnd();
            diff = builder.ToString().TrimEnd('\n');
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
