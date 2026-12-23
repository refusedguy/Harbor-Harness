using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Raster.Drawing;

namespace Harbor.Tui.CellForge.Raster.Logo;

/// <summary>
/// Harbor Plate asset: the HARBOR wordmark with a beam wedge under it.
/// Transparent output: only wordmark and beam pixels are written.
/// </summary>
public sealed class HarborPlate : IHarborLogo
{
    private const string Wordmark = "HARBOR";

    /// <inheritdoc />
    public string Name => "harbor-plate";

    /// <summary>Full welcome cut: wordmark scaled to fit, beam wedge below.</summary>
    public void Draw(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        int beamHeight = Math.Max(1, bounds.Height / 8);
        int gap = Math.Max(1, bounds.Height / 16);
        int lettersHeight = Math.Max(1, bounds.Height - beamHeight - gap);
        int scale = FitScale(bounds.Width, lettersHeight);
        int lettersWidth = TextVector.Measure(Wordmark, scale);
        int lettersX = bounds.X + ((bounds.Width - lettersWidth) / 2);
        int lettersY = bounds.Y + ((lettersHeight - TextVector.Height(scale)) / 2);
        TextVector.Draw(canvas, lettersX, lettersY, Wordmark, scale, color);

        int beamY = bounds.Y + lettersHeight + gap;
        int beamX0 = lettersX;
        int beamX1 = lettersX + lettersWidth - 1;
        int beamMid = beamY + (beamHeight / 2);
        Span<ShapePoint> beam =
        [
            new(beamX0, beamY),
            new(beamX1, beamMid),
            new(beamX0, beamY + beamHeight - 1),
        ];
        Shapes.FillPolygon(canvas, beam, color);
    }

    /// <summary>Sidebar cut: wordmark only, no beam, fitted to one-row height.</summary>
    public void DrawSidebarCut(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        int scale = FitScale(bounds.Width, bounds.Height);
        int lettersWidth = TextVector.Measure(Wordmark, scale);
        int x = bounds.X + ((bounds.Width - lettersWidth) / 2);
        int y = bounds.Y + ((bounds.Height - TextVector.Height(scale)) / 2);
        TextVector.Draw(canvas, x, y, Wordmark, scale, color);
    }

    /// <summary>Monogram cut: a single H with a beacon dot, for one-cell placements.</summary>
    public void DrawMonogram(Canvas canvas, Rect bounds, uint color)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        int scale = Math.Max(1, Math.Min(bounds.Width / TextVectorGlyphs.GlyphWidth, bounds.Height / TextVectorGlyphs.GlyphHeight));
        int width = TextVectorGlyphs.GlyphWidth * scale;
        int height = TextVector.Height(scale);
        int x = bounds.X + ((bounds.Width - width) / 2);
        int y = bounds.Y + ((bounds.Height - height) / 2);
        TextVector.Draw(canvas, x, y, "H", scale, color);
        int radius = Math.Max(1, scale / 2);
        Shapes.FillCircle(canvas, x + width - radius, y + radius, radius, color);
    }

    private static int FitScale(int availableWidth, int availableHeight)
    {
        int byWidth = Math.Max(1, availableWidth / TextVector.Measure(Wordmark, 1));
        int byHeight = Math.Max(1, availableHeight / TextVectorGlyphs.GlyphHeight);
        return Math.Max(1, Math.Min(byWidth, byHeight));
    }
}
