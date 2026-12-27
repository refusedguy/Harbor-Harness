using System.Globalization;
using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Modal context-window breakdown opened by <c>/context</c> or a click on the
/// footer/sidebar <c>ctx NN%</c> segment. Visibility and snapshot live in the
/// renderer-neutral <see cref="ContextBreakdownUiState" /> (ADR-088 S10); this
/// overlay paints and forwards keys only.
/// </summary>
public sealed class ContextBreakdownOverlay
{
    public const int MinWidth = 44;
    public const int MaxWidth = 72;
    public const int MinHeight = 9;
    public const int MaxHeight = 16;
    public const string Shortcut = "/context";

    private const int Padding = 1;

    private readonly HarborUiStore? _store;
    private ContextBreakdownUiState _state = ContextBreakdownUiState.Empty;

    public ContextBreakdownOverlay()
    {
    }

    /// <summary>Store-backed overlay over the shared context-breakdown slice.</summary>
    public ContextBreakdownOverlay(HarborUiStore store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    private ContextBreakdownUiState State => _store?.State.ContextBreakdown ?? _state;

    private void Apply(ContextBreakdownMsg message)
    {
        if (_store is not null)
        {
            _ = _store.Dispatch(new HarborAppMsg.ContextBreakdown(message));
        }
        else
        {
            _state = ContextBreakdownReducer.Reduce(_state, message);
        }
    }

    public bool Visible => State.Visible;

    public ContextBreakdownData Data => State.Data;

    public void Show(ContextBreakdownData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Apply(new ContextBreakdownMsg.Show(data));
    }

    public void Hide() => Apply(new ContextBreakdownMsg.Hide());

    /// <summary>Esc / q / Enter closes the modal; every key is swallowed while open.</summary>
    public bool HandleKey(in KeyEvent key)
    {
        if (!Visible || key.EventType == KeyEventType.Release)
        {
            return false;
        }

        if (key.Key is KeyCode.Escape or KeyCode.Enter
            || (key.Key == KeyCode.Char && key.Character.Value is 'q' or 'Q'))
        {
            Hide();
            return true;
        }

        return true;
    }

    public Rect ComputeBox(Rect viewport)
    {
        if (viewport.Width < MinWidth || viewport.Height < MinHeight)
        {
            return default;
        }

        int width = Math.Min(MaxWidth, Math.Max(MinWidth, viewport.Width - 4));
        int height = Math.Min(MaxHeight, Math.Min(viewport.Height, 15));
        int x = viewport.X + Math.Max(0, (viewport.Width - width) / 2);
        int y = viewport.Y + Math.Max(0, (viewport.Height - height) / 2);
        return new Rect(x, y, width, height);
    }

    public void Paint(ScreenBuffer buffer, Rect viewport)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        if (!Visible)
        {
            return;
        }

        Rect box = ComputeBox(viewport);
        if (box.Width <= 0 || box.Height <= 0 || box.X >= buffer.Cols || box.Y >= buffer.Rows)
        {
            return;
        }

        OverlayBackdrop.DimOutside(buffer, viewport, box);
        PanelChrome.PaintBorderBox(buffer, box);

        int x = box.X + Padding + 1;
        int y = box.Y + Padding;
        int innerW = Math.Max(0, box.Width - (2 * (Padding + 1)));
        if (innerW <= 0)
        {
            return;
        }

        buffer.SetText(x, y, PanelChrome.FitOverlayText("CONTEXT WINDOW", innerW), PanelChrome.TitleStyle);
        int pct = Data.ContextWindow > 0
            ? ContextUsage.PercentUsed(Data.ContextTokensUsed, Data.ContextWindow)
            : 0;
        int shown = Data.ContextTokensUsed;
        int window = Math.Max(1, Data.ContextWindow);
        string usedText = $"ctx {pct.ToString(CultureInfo.InvariantCulture)}% · {shown.ToString(CultureInfo.InvariantCulture)} / {window.ToString(CultureInfo.InvariantCulture)} tokens";
        buffer.SetText(x, y + 2, PanelChrome.FitOverlayText(usedText, innerW), new CellStyle(ChatPalette.Text));

        int barCells = Math.Max(0, innerW - 2);
        int filled = Math.Clamp((pct * barCells + 50) / 100, 0, barCells);
        if (barCells > 0)
        {
            var filledStyle = new CellStyle(ChatPalette.Accent);
            var emptyStyle = new CellStyle(ChatPalette.Border);
            for (int i = 0; i < barCells; i++)
            {
                buffer.SetRune(x + 1 + i, y + 3, new Rune(i < filled ? '█' : '░'),
                    i < filled ? filledStyle : emptyStyle);
            }
        }

        int footerRow = box.Bottom - 2;
        int row = y + 4;
        string free = Math.Max(0, window - shown).ToString(CultureInfo.InvariantCulture);
        row = Line(buffer, x, row, footerRow, innerW, "free", free + " tokens");
        row = Line(buffer, x, row, footerRow, innerW, "messages", Data.MessageCount.ToString(CultureInfo.InvariantCulture));
        row = Line(buffer, x, row, footerRow, innerW, "session input", Data.TokensIn.ToString(CultureInfo.InvariantCulture) + " tokens");
        row = Line(buffer, x, row, footerRow, innerW, "session output", Data.TokensOut.ToString(CultureInfo.InvariantCulture) + " tokens");
        row = Line(buffer, x, row, footerRow, innerW, "cache read", Data.CacheRead.ToString(CultureInfo.InvariantCulture) + " tokens");
        row = Line(buffer, x, row, footerRow, innerW, "cache write", Data.CacheWrite.ToString(CultureInfo.InvariantCulture) + " tokens");
        if (row < footerRow)
        {
            _ = Line(buffer, x, row, footerRow, innerW, "session cost",
                Data.IsCostUnpriced ? UsdCell.Unpriced : UsdCell.ToUsd(Data.CostUsd));
        }

        buffer.SetText(x, footerRow, PanelChrome.FitOverlayText("esc close", innerW), ChatPalette.Dim);
    }

    private static int Line(
        ScreenBuffer buffer, int x, int y, int limitRow, int width, string label, string value)
    {
        if (y >= limitRow)
        {
            return limitRow;
        }

        string text = label + ": " + value;
        buffer.SetText(x, y, PanelChrome.FitOverlayText(text, width), ChatPalette.ToolArgs);
        return y + 1;
    }
}

/// <summary>Modal overlay seat for <see cref="ContextBreakdownOverlay" />.</summary>
public sealed class ContextBreakdownLayer : OverlayLayerBase<ContextBreakdownOverlay>
{
    /// <summary>Stable layer id.</summary>
    public const string LayerId = "context";

    public ContextBreakdownLayer(ContextBreakdownOverlay overlay)
        : base(overlay, LayerId, opaque: true, hitTransparent: false, isModal: true)
    {
    }

    /// <inheritdoc />
    public override bool OnKey(in KeyEvent key) => Overlay.HandleKey(key);

    /// <inheritdoc />
    protected override Rect ComputeBoundsCore(Rect viewport) => Overlay.ComputeBox(viewport);

    /// <inheritdoc />
    protected override bool IsShownCore => Overlay.Visible;

    /// <inheritdoc />
    protected override void PaintCore(ScreenBuffer buffer, Rect box) => Overlay.Paint(buffer, Viewport);
}
