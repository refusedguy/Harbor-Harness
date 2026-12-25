using Harbor.Ui.Framework.Rendering.Widgets;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
/// Light, static dimming behind modal overlays. The backdrop is a plain
/// alpha blend with no transition, so <c>HARBOR_REDUCED_MOTION=1</c> renders
/// the same frame immediately.
/// </summary>
public static class OverlayBackdrop
{
    /// <summary>Blend weight toward the panel surface for the dimmed canvas.</summary>
    public const double DimAlpha = 0.72;

    /// <summary>Dims <paramref name="viewport"/> except the cells inside <paramref name="hole"/>.</summary>
    public static void DimOutside(ScreenBuffer buffer, Rect viewport, Rect? hole = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        Rect area = viewport.Intersect(new Rect(0, 0, buffer.Cols, buffer.Rows));
        if (area.Width <= 0 || area.Height <= 0)
        {
            return;
        }

        if (hole is not { } cut || cut.Width <= 0 || cut.Height <= 0)
        {
            Blend(buffer, area);
            return;
        }

        cut = cut.Intersect(area);
        if (cut.Width <= 0 || cut.Height <= 0)
        {
            Blend(buffer, area);
            return;
        }

        Blend(buffer, new Rect(area.X, area.Y, area.Width, cut.Y - area.Y));
        Blend(buffer, new Rect(area.X, cut.Bottom, area.Width, area.Bottom - cut.Bottom));
        Blend(buffer, new Rect(area.X, cut.Y, cut.X - area.X, cut.Height));
        Blend(buffer, new Rect(cut.Right, cut.Y, area.Right - cut.Right, cut.Height));
    }

    private static void Blend(ScreenBuffer buffer, Rect rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        // PanelFx takes the foreground opacity from the base surface, so the
        // blend weight toward Panel is the inverse of the keep factor.
        PanelFx.BlendRegion(buffer, rect, 1.0 - DimAlpha);
    }
}
