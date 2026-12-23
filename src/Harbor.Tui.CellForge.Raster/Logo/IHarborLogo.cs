using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Logo;

/// <summary>Vector logo draw contract for Harbor Plate and Beam Mark assets.</summary>
public interface IHarborLogo
{
    /// <summary>Stable logo asset name.</summary>
    string Name { get; }

    /// <summary>Draws the logo into <paramref name="bounds"/> using <paramref name="color"/>.</summary>
    void Draw(Canvas canvas, Rect bounds, uint color);
}
