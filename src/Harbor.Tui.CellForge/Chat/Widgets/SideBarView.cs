using Harbor.Abstractions.Models;
using Harbor.DesignSystem;
using Harbor.Tui.CellForge.Layout;
using Harbor.Ui.App.Shell;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Right sidebar (OpenCode/Kilo pattern): a 42-column context panel shown
/// automatically on wide terminals. Pure paint over <see cref="SideBarState" />.
/// The section, slot and scrollbar layout lives in <see cref="SideBarComponent" />.
/// </summary>
public static class SideBarView
{
    [ThreadStatic]
    private static SideBarComponent? _staticComponent;

    [ThreadStatic]
    private static SideBarSlotTracker? _staticSlots;

    /// <summary>True when (col, row) lands on the sidebar header/title row.</summary>
    public static bool TryHitHeader(Rect rect, int col, int row) =>
        rect.Width > 0 && rect.Height > 0 && row == rect.Y && col >= rect.X && col < rect.Right;

    /// <summary>Paints the sidebar into <paramref name="rect" />. Tiny rects are skipped.</summary>
    public static void Paint(
        ScreenBuffer buffer,
        Rect rect,
        SideBarState state,
        IReadOnlyList<SideBarSlot>? extraSlots = null)
    {
        _staticComponent ??= new SideBarComponent();
        _staticSlots ??= new SideBarSlotTracker();
        Paint(buffer, rect, state, extraSlots, _staticComponent, _staticSlots);
    }

    internal static void Paint(
        ScreenBuffer buffer,
        Rect rect,
        SideBarState state,
        IReadOnlyList<SideBarSlot>? extraSlots,
        SideBarComponent component,
        SideBarSlotTracker tracker)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(state);
        if (rect.Width <= 0 || rect.Height <= 0 || rect.X >= buffer.Cols || rect.Y >= buffer.Rows)
        {
            return;
        }

        rect = ClampTo(buffer, rect);
        SideBarSlotsSnapshot slots = rect.Width < 12 || rect.Height < 6
            ? SideBarSlotsSnapshot.Empty
            : tracker.Update(state, extraSlots);
        SideBarProps props = PropsOf(state, slots, rect.Height);
        component.Layout(in props, rect.Width).Paint(buffer, rect);
    }

    internal static SideBarProps PropsOf(SideBarState state, SideBarSlotsSnapshot slots, int height) =>
        new(state, slots, height, TerminalColorPalette.Current, TerminalColorPalette.ColorMode);

    internal static int ValueLine(
        CellCard<SideBarAction> card,
        int height,
        int y,
        int x,
        int innerW,
        string value,
        CellStyle style)
    {
        if (y >= height - 1)
        {
            return y + 1;
        }

        SideBarComponent.PaintClamped(card, x + 1, y, value, Math.Max(0, innerW - 1), style);
        return y + 1;
    }

    internal static PackedColor ContextGaugeColor(int pct)
    {
        double ratio = pct / 100.0;
        return ratio >= ContextUsage.DangerThreshold ? ChatPalette.Error
            : ratio >= ContextUsage.WarnThreshold ? ChatPalette.Warning
            : ChatPalette.Accent;
    }

    private static Rect ClampTo(ScreenBuffer buffer, Rect rect)
    {
        int width = Math.Min(rect.Width, buffer.Cols - rect.X);
        int height = Math.Min(rect.Height, buffer.Rows - rect.Y);
        return new Rect(rect.X, rect.Y, Math.Max(0, width), Math.Max(0, height));
    }

    /// <summary>Writes digits followed by a literal suffix («12 errors»); returns length.</summary>
    internal static int FormatWithSuffix(int value, string suffix, Span<char> into)
    {
        int len = AppendDigits(value, into);
        suffix.AsSpan().CopyTo(into[len..]);
        len += suffix.Length;
        return Math.Min(len, into.Length);
    }

    /// <summary>Writes «<paramref name="prefix" /><paramref name="value" /><paramref name="suffix" />» into the buffer; returns length.</summary>
    internal static int FormatSectionTitle(string prefix, int value, char suffix, Span<char> into)
    {
        int len = 0;
        prefix.AsSpan().CopyTo(into[len..]);
        len += prefix.Length;
        len += AppendDigits(value, into[len..]);
        if (len < into.Length)
        {
            into[len++] = suffix;
        }

        return Math.Min(len, into.Length);
    }

    /// <summary>
    /// Allocation-free twin of the interpolated token line
    /// «<c>{in}↑ {out}↓</c>»: both figures formatted into one buffer so the
    /// every-frame sidebar paint stays zero-alloc. Returns the written length.
    /// </summary>
    private static int FormatTokensLine(long tokensIn, long tokensOut, Span<char> into)
    {
        int len = FormatTokensTo(tokensIn, into);
        if (len < into.Length)
        {
            into[len++] = '\u2191';
        }

        if (len < into.Length)
        {
            into[len++] = ' ';
        }

        len += FormatTokensTo(tokensOut, into[len..]);
        if (len < into.Length)
        {
            into[len++] = '\u2193';
        }

        return len;
    }

    /// <summary>Span twin of <see cref="TokenCell.ToCompact" /> — same figures, no string; it cannot delegate because the sidebar paints every frame.</summary>
    private static int FormatTokensTo(long tokens, Span<char> into)
    {
        if (into.Length == 0)
        {
            return 0;
        }

        if (tokens < 1_000)
        {
            return AppendDigits(tokens, into);
        }

        double scaled;
        char suffix;
        if (tokens < 1_000_000)
        {
            scaled = tokens / 1000.0;
            suffix = 'k';
        }
        else
        {
            scaled = tokens / 1_000_000.0;
            suffix = 'M';
        }

        // "0.#": one decimal, dropped when integral.
        long whole = (long)scaled;
        int len = AppendDigits(whole, into);
        int tenth = (int)Math.Round((scaled - whole) * 10);
        if (tenth > 0 && len < into.Length)
        {
            into[len++] = '.';
            into[len++] = (char)('0' + Math.Min(9, tenth));
        }

        if (len < into.Length)
        {
            into[len++] = suffix;
        }

        return len;
    }

    internal static int AppendTokenLine(long tokensIn, long tokensOut, Span<char> into) =>
        FormatTokensLine(tokensIn, tokensOut, into);

    internal static int AppendCompact(long tokens, Span<char> into) => FormatTokensTo(tokens, into);

    /// <summary>Writes <paramref name="value" /> in decimal digits; returns length.</summary>
    internal static int AppendDigits(long value, Span<char> into)
    {
        if (value == 0)
        {
            if (into.Length > 0)
            {
                into[0] = '0';
                return 1;
            }

            return 0;
        }

        int len = 0;
        while (value > 0 && len < into.Length)
        {
            into[len++] = (char)('0' + value % 10);
            value /= 10;
        }

        into[..len].Reverse();
        return len;
    }

    internal static int AppendLabeledCount(string label, long tokens, Span<char> into)
    {
        label.AsSpan().CopyTo(into);
        int len = label.Length;
        len += FormatTokensTo(tokens, into[len..]);
        return Math.Min(len, into.Length);
    }

    internal static int AppendUsd(double cost, Span<char> into) => FormatCostUsd(cost, into);

    /// <summary>
    /// Span twin of <c>cost.ToString("0.####")</c> prefixed with «$»: integer
    /// part plus up to four decimals without trailing zeros, invariant style.
    /// </summary>
    private static int FormatCostUsd(double cost, Span<char> into)
    {
        if (into.Length == 0)
        {
            return 0;
        }

        into[0] = '$';
        double clamped = Math.Max(0, cost);
        long whole = (long)clamped;
        long frac = (long)Math.Round((clamped - whole) * 10_000);
        if (frac >= 10_000)
        {
            whole++; // rounding carried into the integer part
            frac = 0;
        }

        int len = 1 + AppendDigits(whole, into[1..]);
        if (frac <= 0)
        {
            return len;
        }

        Span<char> fracDigits = stackalloc char[4];
        for (int i = 3; i >= 0; i--)
        {
            fracDigits[i] = (char)('0' + frac % 10);
            frac /= 10;
        }

        int significant = 4;
        while (significant > 0 && fracDigits[significant - 1] == '0')
        {
            significant--;
        }

        if (len < into.Length)
        {
            into[len++] = '.';
        }

        for (int i = 0; i < significant && len < into.Length; i++)
        {
            into[len++] = fracDigits[i];
        }

        return len;
    }
}