using System.Buffers;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge;
using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Generic;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// CF-E-002 wiring (TOP-1 #27): <see cref="LayoutTree"/> leaf hosting every
/// visible panel of one dock placement. The leaf owns no state of its own — each
/// frame it renders its providers through
/// <see cref="CellForgePanelAdapter.RenderToRows(IPanelProvider, UiState, int, int, PanelServices)"/>
/// into its resolved <see cref="Panel.Rect"/> and blits the rows as plain cells.
/// <see cref="StatusPanel"/> / <see cref="ComposerPanel"/> are untouched: dock
/// leaves are extra splits around the timeline band, never replacements.
/// </summary>
public sealed class CellForgeDockPanel : Panel
{
    /// <summary>Layout-tree id of the left-dock leaf.</summary>
    public const string LeftId = "chat.panels.left";

    /// <summary>Layout-tree id of the right-dock leaf.</summary>
    public const string RightId = "chat.panels.right";

    /// <summary>Layout-tree id of the bottom-dock leaf.</summary>
    public const string BottomId = "chat.panels.bottom";

    /// <summary>Collapse priority of the side docks (same as the sidebar: they collapse first).</summary>
    public const int SidePriority = 5;

    /// <summary>Collapse priority of the bottom dock (after side docks, before the timeline).</summary>
    public const int BottomPriority = 6;

    /// <summary>Visible close affordance on a shell dock/page header.</summary>
    public const string CloseLabel = "[x] close";

    public CellForgeDockPanel(string id, TuiPanelPlacement placement, int priority)
        : base(id, new Size(1, 1), priority)
    {
        Placement = placement;
    }

    /// <summary>Which placement this leaf hosts (Left, Right or Bottom).</summary>
    public TuiPanelPlacement Placement { get; }

    /// <summary>Active provider payload for <see cref="Placement"/> (UX1: at most the <c>PanelArbiter</c> winner; refreshed by <see cref="ChatScreenPanelDock"/>).</summary>
    public IReadOnlyList<IPanelProvider> Providers { get; set; } = Array.Empty<IPanelProvider>();

    /// <summary>Registry view carrying per-panel size overrides (null = every provider uses <c>DefaultSize</c>).</summary>
    public PanelRegistryView? View { get; set; }

    /// <summary>Latest UI snapshot (refreshed by <see cref="ChatScreenPanelDock"/>).</summary>
    public UiState State { get; set; } = new UiState();

    /// <summary>W16 panel page: the provider fills the whole reserved main-area rect.</summary>
    public bool Fill { get; set; }

    /// <summary>W16 shell dock/page: hosts the active winner regardless of its default placement.</summary>
    public bool HostsAnyPlacement { get; set; }

    /// <summary>
    ///     Typed panel dependencies (help/logs/subagents/jump) — #470 replaced the
    ///     <c>IServiceProvider? Services</c> + <c>UiStore? Store</c> pair this leaf used
    ///     to hold. Null degrades gracefully; never a live container in the paint path.
    /// </summary>
    public PanelServices? Services { get; set; }

    /// <summary>
    /// No decor today — the leaf is pure host surface, so the content is the
    /// whole rect. Slice math below still routes through this (never
    /// <see cref="Panel.Rect"/>) so a future frame cannot silently shift the
    /// hosted providers.
    /// </summary>
    public override Rect ContentRect => Rect;

    /// <summary>Effective size of a provider: the <see cref="PanelRegistryView.GetSize"/>
    /// override (rows for Top/Bottom, columns for Left/Right) or the provider's
    /// <c>DefaultSize</c> when no override is stored. At least 1.</summary>
    internal static int SizeOf(PanelRegistryView? view, IPanelProvider provider)
    {
        int size = view?.GetSize(provider.Id) ?? 0;
        return Math.Max(1, size > 0 ? size : provider.DefaultSize);
    }

    /// <summary>True when the close affordance on a shell dock/page header was hit.</summary>
    public bool TryHitClose(int col, int row)
    {
        Rect rect = Rect;
        int labelWidth = rect.Width >= CloseLabel.Length ? CloseLabel.Length : 3;
        return HostsAnyPlacement
            && rect.Width >= labelWidth
            && rect.Height > 0
            && row == rect.Y
            && col >= rect.Right - labelWidth
            && col < rect.Right;
    }

    public override void Paint(ScreenBuffer buffer)
    {
        if (Rect.Width <= 0 || Rect.Height <= 0)
        {
            return;
        }

        // Erase first: the back buffer persists across frames, so a shrinking
        // panel (toggle-off, resize, shorter rows) must not leave ghosts. The
        // panel surface matches the mascot sidebar's Panel slot, not the feed.
        buffer.Fill(Rect, Cell.From(new System.Text.Rune(' '), new CellStyle(bg: ChatPalette.Panel)));
        if (Providers.Count == 0)
        {
            return;
        }

        Rect body = ContentRect;
        if (HostsAnyPlacement && body.Height >= 1)
        {
            PaintHeader(buffer, body);
            body = PanelChrome.Inset(body, 0, 1, 0, 0);
        }

        if (body.Width <= 0 || body.Height <= 0)
        {
            return;
        }

        if (Placement is TuiPanelPlacement.Left or TuiPanelPlacement.Right)
        {
            PaintSide(buffer, body);
        }
        else
        {
            PaintStacked(buffer, body);
        }
    }

    private void PaintHeader(ScreenBuffer buffer, Rect content)
    {
        var providers = Providers;
        string title = providers.Count > 0 ? providers[0].Title : string.Empty;
        string close = content.Width >= CloseLabel.Length
            ? CloseLabel
            : "[x]";
        int ruleWidth = Math.Max(1, content.Width - close.Length);
        PanelChrome.PaintTitleRow(buffer, content.X, content.Y, ruleWidth, title);
        for (int cx = content.X + ruleWidth; cx < content.Right - close.Length; cx++)
        {
            buffer.SetRune(cx, content.Y, new Rune(PanelChrome.RuleGlyph), PanelChrome.BorderStyle);
        }

        if (content.Width >= close.Length)
        {
            buffer.SetText(content.Right - close.Length, content.Y, close, PanelChrome.FocusRingStyle);
        }
    }

    /// <summary>
    /// Side docks: every provider spans the full leaf width (the region width
    /// already is the max provider size — see <see cref="ChatScreenPanelDock"/>)
    /// and providers share the leaf height in equal slices (last takes the
    /// remainder). UX1 attaches at most one provider per leaf; the shares keep
    /// the paint path robust if a host ever overfills it.
    /// </summary>
    private void PaintSide(ScreenBuffer buffer, Rect content)
    {
        // #1203: hosted providers derive geometry from the inner content rect,
        // never from the outer rect — a future dock frame must not shift slices.
        int y = content.Y;
        int remaining = content.Height;
        // ENG12 #284 (TGui snapshot pattern): Providers is replaced wholesale
        // on visibility changes — pin the reference for this draw pass.
        var providers = Providers;
        for (int i = 0; i < providers.Count && remaining > 0; i++)
        {
            int left = providers.Count - i;
            int h = Math.Max(1, remaining / left);
            h = Math.Min(h, remaining);
            var rows = CellForgePanelAdapter.RenderToStyledRows(providers[i], State, content.Width, h, Services);
            BlitStyled(buffer, content.X, y, content.Width, rows, h);
            y += h;
            remaining -= h;
        }
    }

    /// <summary>
    /// Bottom dock (and any other vertical placement): providers stack top-down,
    /// each reserving its own size (<see cref="PanelRegistryView.GetSize"/> or
    /// <c>DefaultSize</c>) so a panel's rows never shift when a neighbour below
    /// toggles.
    /// </summary>
    private void PaintStacked(ScreenBuffer buffer, Rect content)
    {
        // #1203: see PaintSide — provider slices come from the inner content rect.
        int y = content.Y;
        int remaining = content.Height;
        // ENG12 #284 (TGui snapshot pattern): see PaintSide.
        var providers = Providers;
        for (int i = 0; i < providers.Count && remaining > 0; i++)
        {
            int h = Fill
                ? remaining
                : Math.Min(SizeOf(View, providers[i]), remaining);
            var rows = CellForgePanelAdapter.RenderToStyledRows(providers[i], State, content.Width, h, Services);
            BlitStyled(buffer, content.X, y, content.Width, rows, h);
            y += h;
            remaining -= h;
        }
    }

    /// <summary>
    /// Blits at most <paramref name="h"/> styled rows at (<paramref name="x"/>,
    /// <paramref name="y"/>). Rows are hard-sliced to <paramref name="w"/> columns
    /// as belt-and-braces: builtins pre-clip to the passed geometry themselves, but
    /// a third-party provider that ignores it must not overwrite the neighbouring rect.
    /// </summary>
    private static void BlitStyled(
        ScreenBuffer buffer, int x, int y, int w, IReadOnlyList<PanelLine> rows, int h)
    {
        int n = Math.Min(rows.Count, h);
        for (int i = 0; i < n; i++)
        {
            PaintStyledRow(buffer, x, y + i, w, rows[i]);
        }
    }

    internal static void PaintStyledRow(ScreenBuffer buffer, int x, int y, int w, PanelLine row)
    {
        if (w <= 0)
        {
            return;
        }

        if (row.Spans is { Count: > 0 } spans)
        {
            bool selected = row.Kind == PanelLineKind.Selected;
            PackedColor background = selected ? ChatPalette.Surface2 : ChatPalette.Panel;
            if (selected)
            {
                buffer.Fill(new Rect(x, y, w, 1), Cell.From(new Rune(' '), new CellStyle(bg: background)));
            }

            int col = x;
            int limit = x + w;
            for (int i = 0; i < spans.Count && col < limit; i++)
            {
                PanelSpan span = spans[i];
                string part = span.Text ?? string.Empty;
                int take = Math.Min(part.Length, limit - col);
                if (take <= 0)
                {
                    break;
                }

                CellStyle style = DockStyle(span.Kind);
                if (selected)
                {
                    style = new CellStyle(style.Fg, background, style.Attrs);
                }

                buffer.SetText(col, y, part.AsSpan(0, take), style);
                col += take;
            }

            return;
        }

        CellStyle plain = DockStyle(row.Kind);
        string text = row.Text ?? string.Empty;
        buffer.SetText(x, y, text.AsSpan(0, Math.Min(text.Length, w)), plain);
    }

    internal static CellStyle DockStyle(PanelLineKind kind) => kind switch
    {
        PanelLineKind.Section or PanelLineKind.Accent or PanelLineKind.Selected =>
            new CellStyle(ChatPalette.Accent, ChatPalette.Panel, StyleAttr.Bold),
        PanelLineKind.Label or PanelLineKind.Hint =>
            new CellStyle(ChatPalette.Muted, ChatPalette.Panel),
        PanelLineKind.Value => new CellStyle(ChatPalette.Text, ChatPalette.Panel),
        PanelLineKind.Error => new CellStyle(ChatPalette.Error, ChatPalette.Panel),
        PanelLineKind.Success => new CellStyle(ChatPalette.Success, ChatPalette.Panel),
        PanelLineKind.Warning => new CellStyle(ChatPalette.Warning, ChatPalette.Panel),
        PanelLineKind.Muted => new CellStyle(ChatPalette.Muted, ChatPalette.Panel),
        PanelLineKind.Debug => new CellStyle(ChatPalette.Tool, ChatPalette.Panel),
        PanelLineKind.Separator => new CellStyle(ChatPalette.Border, ChatPalette.Panel),
        _ => new CellStyle(ChatPalette.Text, ChatPalette.Panel),
    };
}
