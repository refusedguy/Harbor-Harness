using Harbor.Tui.CellForge.Brand;

namespace Harbor.Tui.CellForge.Raster;

/// <summary>Adapts the engine high-resolution mascot renderer into a scene layer.</summary>
public sealed class MascotLayer
{
    private readonly MascotHiResRenderer _renderer;

    /// <summary>Creates a mascot layer with the given source pixel dimensions.</summary>
    public MascotLayer(
        int width = MascotHiResRenderer.DefaultWidth,
        int height = MascotHiResRenderer.DefaultHeight)
    {
        _renderer = new MascotHiResRenderer(width, height);
    }

    /// <summary>Current source width in pixels.</summary>
    public int Width => _renderer.Width;

    /// <summary>Current source height in pixels.</summary>
    public int Height => _renderer.Height;

    /// <summary>Hash of the last rendered source frame.</summary>
    public ulong FrameHash => _renderer.FrameHash;

    /// <summary>Renders and blits the mascot into <paramref name="canvas"/> at the given position.</summary>
    public void Render(Canvas canvas, in MascotHiResScene scene, int x, int y)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        _ = scene;
        _ = x;
        _ = y;
        throw new NotImplementedException("MascotLayer rendering is implemented by T2.");
    }
}
