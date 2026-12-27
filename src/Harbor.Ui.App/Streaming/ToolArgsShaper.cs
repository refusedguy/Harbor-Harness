using System.Buffers;
using System.Text.Json;

namespace Harbor.Ui.App.Streaming;

/// <summary>
///     Single-pass args shaping for tool cards: the &lt;=48-char header
///     summary and the bounded expanded payload. Owned by the renderer-neutral
///     streaming slice (ADR-088 S14) so the tracker owns only card/task/read
///     state.
/// </summary>
public static class ToolArgsShaper
{
    /// <summary>Args-shape caps (summary line vs expanded payload).</summary>
    private const int SummaryCap = 48;
    private const int FullArgsCap = 2000;

    public static string Summarize(JsonElement args)
    {
        ShapeArgs(args, out string summary, out _);
        return summary;
    }

    /// <summary>Complete single-line args payload for the expanded card row (bounded for eviction accounting).</summary>
    public static string FullArgs(JsonElement args)
    {
        ShapeArgs(args, out _, out string full);
        return full;
    }

    /// <summary>Fused per-tool-start args shaping: one <c>GetRawText</c>
    /// materialization feeds both the header summary and the expanded payload.
    /// The previous shape called <c>GetRawText</c> twice (once per helper) plus
    /// up to three <c>Replace</c> temporaries per tool-call start event; this
    /// is one raw string plus one single-pass result per output. The transform
    /// is an exact port of the old chain — <c>'\n' → ' '</c>, one
    /// non-overlapping <c>"  " → " "</c> pass for the summary, truncate at
    /// <c>cap - 1</c> plus <c>"…"</c> — so card text is byte-identical.</summary>
    public static void ShapeArgs(JsonElement args, out string summary, out string full)
    {
        if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            summary = string.Empty;
            full = string.Empty;
            return;
        }

        string raw = args.GetRawText();
        ReadOnlySpan<char> span = raw.AsSpan();
        full = SingleLine(span, collapseDoubleSpaces: false, cap: FullArgsCap, clean: raw);
        summary = SingleLine(span, collapseDoubleSpaces: true, cap: SummaryCap, clean: raw);
    }

    /// <summary>Single-pass single-line projection of <paramref name="span"/>
    /// with no intermediate strings. When nothing needs rewriting and the text
    /// fits, <paramref name="clean"/> (the already-materialized raw) is
    /// returned as-is — zero further allocation.</summary>
    private static string SingleLine(ReadOnlySpan<char> span, bool collapseDoubleSpaces, int cap, string clean)
    {
        int dirty = -1;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c == '\n'
                || (collapseDoubleSpaces && c == ' ' && i + 1 < span.Length && span[i + 1] == ' '))
            {
                dirty = i;
                break;
            }
        }

        if (dirty < 0)
        {
            return span.Length <= cap ? clean : clean[..(cap - 1)] + "…";
        }

        char[] buf = ArrayPool<char>.Shared.Rent(cap);
        try
        {
            int n = 0;
            char prev = '\0';
            bool justCollapsed = false;
            for (int i = 0; i < span.Length; i++)
            {
                char c = span[i] == '\n' ? ' ' : span[i];
                if (collapseDoubleSpaces && c == ' ' && prev == ' ' && !justCollapsed)
                {
                    justCollapsed = true;
                    continue;
                }

                justCollapsed = false;
                if (n >= cap - 1)
                {
                    return new string(buf.AsSpan(0, n)) + "…";
                }

                buf[n++] = c;
                prev = c;
            }

            return new string(buf.AsSpan(0, n));
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buf);
        }
    }
}
