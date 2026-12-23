using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Logo;

/// <summary>
/// Vector logo contract for Harbor Plate and Beam Mark assets.
/// Every cut writes only logo pixels. The background stays untouched, so a
/// cleared canvas gives transparent logo output. The default cuts reuse
/// <see cref="Draw"/> scaled into the given bounds; assets override them
/// when a dedicated cut reads better at small sizes.
/// </summary>
public interface IHarborLogo
{
    /// <summary>Stable logo asset name.</summary>
    string Name { get; }

    /// <summary>Draws the full logo into <paramref name="bounds"/> using <paramref name="color"/>.</summary>
    void Draw(Canvas canvas, Rect bounds, uint color);

    /// <summary>Draws the one-row sidebar cut: the logo compressed to a single text-row height.</summary>
    void DrawSidebarCut(Canvas canvas, Rect bounds, uint color) => Draw(canvas, bounds, color);

    /// <summary>Draws the monogram cut: one cell worth of mark, square bounds.</summary>
    void DrawMonogram(Canvas canvas, Rect bounds, uint color) => Draw(canvas, bounds, color);
}
