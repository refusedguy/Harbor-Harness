using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Panels;

/// <summary>Visual role of one panel row, painted in the sidebar's muted/accent language.</summary>
internal enum PanelLineKind : byte
{
    Normal = 0,
    Section = 1,
    Label = 2,
    Value = 3,
    Selected = 4,
    Hint = 5,
    Error = 6,
    Success = 7,
    Warning = 8,
    Accent = 9,
    Separator = 10,
    Muted = 11,
}

/// <summary>One styled panel row. The text is the contract; the kind is presentation only.</summary>
internal readonly record struct PanelLine(string Text, PanelLineKind Kind = PanelLineKind.Normal);

/// <summary>
///     Shared row vocabulary for the CellForge builtin panels. Mirrors the right
///     mascot sidebar: accent section headings, muted hints, a selection bar,
///     and a background that belongs to the panel surface instead of the chat feed.
/// </summary>
internal static class PanelView
{
    public static PanelLine Section(string title) => new("● " + title, PanelLineKind.Section);

    public static PanelLine Label(string text) => new(text, PanelLineKind.Label);

    public static PanelLine Value(string text) => new(text, PanelLineKind.Value);

    public static PanelLine Hint(string text) => new(text, PanelLineKind.Hint);

    public static PanelLine Error(string text) => new(text, PanelLineKind.Error);

    public static PanelLine Success(string text) => new(text, PanelLineKind.Success);

    public static PanelLine Warning(string text) => new(text, PanelLineKind.Warning);

    public static PanelLine Accent(string text) => new(text, PanelLineKind.Accent);

    public static PanelLine Muted(string text) => new(text, PanelLineKind.Muted);

    public static PanelLine Rule(int width) => new(new string('─', Math.Max(1, width)), PanelLineKind.Separator);

    public static PanelLine Blank() => new(string.Empty);

    public static PanelLine Row(string text, bool selected) => selected
        ? new PanelLine("▌ " + text, PanelLineKind.Selected)
        : new PanelLine("  " + text);

    public static IReadOnlyList<PanelLine> Clip(IReadOnlyList<PanelLine> rows, int width, int height)
    {
        if (rows.Count == 0 || width <= 0 || height <= 0)
        {
            return Array.Empty<PanelLine>();
        }

        int take = Math.Min(rows.Count, height);
        var clipped = new List<PanelLine>(take);
        for (int i = 0; i < take; i++)
        {
            PanelLine row = rows[i];
            string text = row.Text ?? string.Empty;
            if (text.Length > width)
            {
                text = PanelText.Truncate(text, width);
            }

            clipped.Add(row with { Text = text });
        }

        return clipped;
    }

    public static List<string> ToText(IReadOnlyList<PanelLine> rows)
    {
        var text = new List<string>(rows.Count);
        for (int i = 0; i < rows.Count; i++)
        {
            text.Add(rows[i].Text ?? string.Empty);
        }

        return text;
    }

    public static string WindowStatus(int start, int end, int total) =>
        total <= end - start ? string.Empty : $"{start + 1}-{end} of {total}";
}

/// <summary>Key classification shared by the list-backed panels.</summary>
internal static class PanelKeys
{
    public static bool IsEnter(UiKey key) =>
        !key.Mods.IsCommandModifier()
        && (key.Code == UiKeyCode.Enter
            || (key.Code == UiKeyCode.Char
                && key.Character is '\r' or '\n'));

    /// <summary>
    ///     Map arrows, j/k, PgUp/PgDn and Home/End onto a clamped index. A chord
    ///     (Ctrl/Alt) is never a panel move; the host keeps it.
    /// </summary>
    public static bool TryMove(UiKey key, int current, int count, int page, out int next)
    {
        next = current;
        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        int max = Math.Max(0, count - 1);
        switch (key.Code)
        {
            case UiKeyCode.Up:
                next = Math.Max(0, current - 1);
                return true;
            case UiKeyCode.Down:
                next = Math.Min(max, current + 1);
                return true;
            case UiKeyCode.PageUp:
                next = Math.Max(0, current - Math.Max(1, page));
                return true;
            case UiKeyCode.PageDown:
                next = Math.Min(max, current + Math.Max(1, page));
                return true;
            case UiKeyCode.Home:
                next = 0;
                return true;
            case UiKeyCode.End:
                next = max;
                return true;
            case UiKeyCode.Char when key.Character is 'k' or 'K':
                next = Math.Max(0, current - 1);
                return true;
            case UiKeyCode.Char when key.Character is 'j' or 'J':
                next = Math.Min(max, current + 1);
                return true;
            default:
                return false;
        }
    }
}

/// <summary>
///     Per-panel cursor backed by <c>UiState.Ui.PanelCursors</c>, with the same
///     null-store fallback the earlier panels used so degraded hosts/tests still
///     move visibly without a store.
/// </summary>
internal sealed class PanelCursorState(string id)
{
    private readonly object _gate = new();
    private int _fallback;

    public int Read(PanelContext ctx)
    {
        if (ctx.State.Ui.PanelCursors.TryGetValue(id, out int stored))
        {
            return Math.Max(0, stored);
        }

        lock (_gate)
        {
            return Math.Max(0, _fallback);
        }
    }

    public int Clamped(PanelContext ctx, int count) =>
        count <= 0 ? 0 : Math.Clamp(Read(ctx), 0, count - 1);

    public void Write(PanelContext ctx, int next)
    {
        next = Math.Max(0, next);
        lock (_gate)
        {
            _fallback = next;
        }

        if (ctx.Deps.Store is { } store)
        {
            _ = store.Dispatch(new AppMsg.SetPanelCursor(id, next));
        }
    }
}
