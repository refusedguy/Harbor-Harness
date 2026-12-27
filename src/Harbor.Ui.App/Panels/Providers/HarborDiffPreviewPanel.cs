using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.App.Projection;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Ui.App.Panels;

/// <summary>
///     Cell-native diff-preview panel: recent <c>edit</c> / <c>write</c> /
///     <c>read</c> / <c>patch</c> tool calls paired with their results via
///     <see cref="PanelExtractors.ExtractRecentChanges(HarborUiState, int)"/>.
///     The list is selectable; Enter opens the selected change as a scrollable
///     full-diff detail view and Esc returns to the list.
/// </summary>
public sealed class HarborDiffPreviewPanel : PanelProviderBase
{
    /// <summary>Body rows rendered per change before the virtualization marker.</summary>
    internal const int MaxBodyRows = 4;

    private readonly object _gate = new();
    private readonly PanelCursorState _cursor = new("diff-preview");
    private bool _detailOpen;
    private int _detailScroll;

    /// <inheritdoc />
    public override string Id => "diff-preview";

    /// <inheritdoc />
    public override string Title => "Diff Preview";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Bottom;

    /// <inheritdoc />
    public override int DefaultSize => 12;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        IReadOnlyList<PanelFileChange> changes = PanelExtractors.ExtractRecentChanges(ctx.State, 50);
        bool split = HunkVirtualizer.PreferSplit(ctx.Width);
        int cursor = _cursor.Clamped(ctx, changes.Count);
        bool processStored = ctx.Deps.Store is not null;
        bool detailOpen = processStored ? ctx.State.Panels.DiffDetailOpen : ReadDetailOpenFallback();
        int detailScroll = processStored ? ctx.State.Panels.DiffDetailScroll : ReadDetailScrollFallback();

        if (detailOpen && changes.Count > 0)
        {
            return RenderDetail(changes[cursor], cursor, changes.Count, split, detailScroll, ctx);
        }

        var rows = new List<PanelLine>(changes.Count * (MaxBodyRows + 2) + 4)
        {
            PanelView.Section($"Diff Preview ({changes.Count} recent change(s), {(split ? "split" : "unified")})"),
            PanelView.Rule(ctx.Width),
        };
        if (changes.Count == 0)
        {
            rows.Add(PanelView.Hint("No file edits yet."));
            rows.Add(PanelView.Label("Edits made by the agent will appear here."));
            return rows;
        }

        for (int i = 0; i < changes.Count; i++)
        {
            AppendChange(rows, changes[i], ctx.Width, i == cursor);
        }

        rows.Add(PanelView.Hint("j/k select · Enter open diff · Esc close"));
        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        IReadOnlyList<PanelFileChange> changes = PanelExtractors.ExtractRecentChanges(ctx.State, 50);
        int cursor = _cursor.Clamped(ctx, changes.Count);
        bool detailOpen = ctx.Deps.Store is not null
            ? ctx.State.Panels.DiffDetailOpen
            : ReadDetailOpenFallback();

        if (detailOpen)
        {
            if (key.Code == UiKeyCode.Escape)
            {
                SetDiffDetail(ctx, open: false, scroll: 0);
                return true;
            }

            if (changes.Count == 0)
            {
                return false;
            }

            List<PanelLine> body = BuildDetailLines(changes[cursor], ctx.Width);
            int page = Math.Max(1, ctx.Height - 5);
            int scroll = ctx.Deps.Store is not null
                ? ctx.State.Panels.DiffDetailScroll
                : ReadDetailScrollFallback();

            if (!PanelKeys.TryMove(key, scroll, body.Count, page, out int next))
            {
                return false;
            }

            SetDiffDetail(ctx, open: true, scroll: next);
            return true;
        }

        if (PanelKeys.IsEnter(key))
        {
            if (changes.Count == 0)
            {
                return true;
            }

            SetDiffDetail(ctx, open: true, scroll: 0);
            return true;
        }

        int listPage = Math.Max(1, ctx.Height - 5);
        if (PanelKeys.TryMove(key, cursor, changes.Count, listPage, out int moved))
        {
            _cursor.Write(ctx, moved);
            return true;
        }

        return false;
    }

    private void SetDiffDetail(PanelContext ctx, bool open, int scroll)
    {
        if (ctx.Deps.Store is { } store)
        {
            _ = store.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.SetDiffDetail(open, scroll)));
            return;
        }

        lock (_gate)
        {
            _detailOpen = open;
            _detailScroll = scroll;
        }
    }

    private bool ReadDetailOpenFallback()
    {
        lock (_gate)
        {
            return _detailOpen;
        }
    }

    private int ReadDetailScrollFallback()
    {
        lock (_gate)
        {
            return _detailScroll;
        }
    }

    private static List<PanelLine> RenderDetail(
        PanelFileChange change,
        int index,
        int count,
        bool split,
        int requestedScroll,
        PanelContext ctx)
    {
        List<PanelLine> body = BuildDetailLines(change, ctx.Width);
        int maxVisible = Math.Max(1, ctx.Height - 5);
        int start = Math.Max(0, Math.Min(requestedScroll, Math.Max(0, body.Count - maxVisible)));
        int end = Math.Min(body.Count, start + maxVisible);
        string icon = change.Glyph.Length > 0 ? change.Glyph : "·";
        string ok = change.IsError ? "✗" : "✓";
        var rows = new List<PanelLine>(end - start + 8)
        {
            new PanelLine($"{icon} {ok} {ShortenPath(change.FilePath, Math.Max(4, ctx.Width - 8))}",
                change.IsError ? PanelLineKind.Error : PanelLineKind.Section),
            PanelView.Label($"{change.ToolName} · change {index + 1}/{count} · {(split ? "split" : "unified")}"),
            PanelView.Rule(ctx.Width),
        };

        if (body.Count == 0)
        {
            rows.Add(PanelView.Hint("No diff body recorded for this change."));
        }
        else
        {
            if (start > 0)
            {
                rows.Add(PanelView.Hint("↑ more above"));
            }

            for (int i = start; i < end; i++)
            {
                rows.Add(new PanelLine(body[i].Text, ClassifyDiffLine(body[i].Text)));
            }

            if (end < body.Count)
            {
                rows.Add(PanelView.Hint("↓ more below"));
            }
        }

        string range = body.Count == 0 ? "0 lines" : $"{start + 1}-{end} of {body.Count}";
        rows.Add(PanelView.Hint($"j/k scroll · PgUp/PgDn page · Esc back · {range}"));
        return rows;
    }

    private static void AppendChange(List<PanelLine> rows, PanelFileChange change, int width, bool selected)
    {
        string icon = change.Glyph.Length > 0 ? change.Glyph : "·";
        string ok = change.IsError ? "✗" : "✓";
        string path = ShortenPath(change.FilePath, Math.Max(4, width - 12));
        rows.Add(PanelView.Row($"{icon} {ok} {path}", selected));

        List<PanelLine> body = BuildDetailLines(change, width);
        int shown = 0;
        for (int i = 0; i < body.Count && shown < MaxBodyRows; i++)
        {
            rows.Add(new PanelLine("  " + body[i].Text,
                shown == 0 && body[i].Kind == PanelLineKind.Error ? PanelLineKind.Error : PanelLineKind.Muted));
            shown++;
        }

        int remaining = body.Count - shown;
        if (remaining > 0)
        {
            rows.Add(PanelView.Hint($"  ⋯ {remaining} more line(s) · Enter opens the full diff"));
        }
    }

    private static List<PanelLine> BuildDetailLines(PanelFileChange change, int width)
    {
        var body = new List<PanelLine>();
        if (string.IsNullOrEmpty(change.DiffBody))
        {
            return body;
        }

        VirtualPatch patch = HunkVirtualizer.SplitPatchHunks(change.DiffBody);
        int gutter = HunkVirtualizer.GutterWidth(patch.MaxNewLine);
        int budget = Math.Max(1, width - 2);
        bool virtualized = HunkVirtualizer.NeedsVirtualization(patch.TotalLines);
        if (virtualized)
        {
            body.Add(PanelView.Hint(
                $"⋯ virtualized: {patch.TotalLines} lines ({(patch.WasChunked ? "chunked" : "head window")})"));
        }

        foreach (VirtualHunk hunk in patch.Hunks)
        {
            if (hunk.Header.Length > 0)
            {
                body.Add(new PanelLine(
                    PanelText.Truncate(hunk.Header.TrimEnd('\r'), budget),
                    PanelLineKind.Label));
            }

            int old = hunk.OldStart;
            int nw = hunk.NewStart;
            foreach (string raw in hunk.Lines)
            {
                string gutterText;
                if (raw.Length > 0 && raw[0] == '-')
                {
                    gutterText = new string(' ', gutter);
                    old++;
                }
                else
                {
                    gutterText = nw.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(gutter);
                    nw++;
                    if (raw.Length == 0 || raw[0] != '+')
                    {
                        old++;
                    }
                }

                string line = PanelText.Truncate(
                    gutterText + " " + raw.TrimEnd('\r'), budget);
                PanelLineKind kind = raw.StartsWith('+') ? PanelLineKind.Success
                    : raw.StartsWith('-') ? PanelLineKind.Error
                    : PanelLineKind.Value;
                body.Add(new PanelLine(line, kind));
            }
        }

        return body;
    }

    private static PanelLineKind ClassifyDiffLine(string line)
    {
        string trimmed = line.TrimStart();
        if (trimmed.StartsWith('+')) return PanelLineKind.Success;
        if (trimmed.StartsWith('-')) return PanelLineKind.Error;
        if (trimmed.StartsWith("@@")) return PanelLineKind.Label;
        return PanelLineKind.Value;
    }

    private static string ShortenPath(string path, int max)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= max)
        {
            return path;
        }

        int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        if (slash < 0 || path.Length - slash > max - 3)
        {
            return path[^(max - 1)] + "…" + path[^1];
        }

        string file = path[slash..];
        string dir = path[..slash];
        int budget = max - file.Length - 3;
        if (dir.Length > budget)
        {
            int keep = Math.Max(0, budget - 1);
            dir = keep == 0 ? "…" : "…" + dir[^keep..];
        }

        return dir + file;
    }
}
