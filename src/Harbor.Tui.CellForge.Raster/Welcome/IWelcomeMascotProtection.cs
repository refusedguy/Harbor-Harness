using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster.Welcome;

/// <summary>
/// Optional scene contract naming the terminal cells occupied by its mascot.
/// Post-effects read it so glitch and tear rows never cross the mascot.
/// </summary>
public interface IWelcomeMascotProtection
{
    /// <summary>Mascot bounds in grid cells relative to a scene of the given cell size.</summary>
    Rect GetMascotCellRect(int cols, int rows);
}
