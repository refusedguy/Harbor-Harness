using Harbor.Tui.CellForge.Brand;
using Harbor.Tui.CellForge.Raster.Drawing;
using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Raster;

/// <summary>
/// Adapts the engine high-resolution mascot renderer into a scene layer.
/// Transparent source pixels leave the canvas untouched. Pixels inside a
/// keep-out rectangle are never written, so scene overlays stay clear.
/// </summary>
public sealed class MascotLayer
{
    // The SDF renderer is far more expensive per pixel than a scene draw; the
    // workspace mascot already advances at TickIntervalMs, so scene layers
    // sample the same cadence and reuse pixels between ticks.
    private const float TicksPerSecond = 1000f / MascotEngine.TickIntervalMs;

    private readonly MascotHiResRenderer _renderer;
    private MascotHiResScene _cachedScene;
    private bool _hasCachedScene;
    private int[] _xMap = [];

    /// <summary>Creates a mascot layer with the given source pixel dimensions (clamped by the engine renderer).</summary>
    public MascotLayer(
        int width = MascotHiResRenderer.DefaultWidth,
        int height = MascotHiResRenderer.DefaultHeight)
    {
        _renderer = new MascotHiResRenderer(width, height) { HideWater = true };
    }

    /// <summary>Current source width in pixels.</summary>
    public int Width => _renderer.Width;

    /// <summary>Current source height in pixels.</summary>
    public int Height => _renderer.Height;

    /// <summary>Hash of the last rendered source frame.</summary>
    public ulong FrameHash => _renderer.FrameHash;

    /// <summary>Pixels of the last rendered source frame, packed ARGB.</summary>
    public ReadOnlySpan<uint> LastPixels => _renderer.Pixels;

    /// <summary>Resizes the source renderer. The next render reports a new frame.</summary>
    public void Resize(int width, int height)
    {
        _renderer.Resize(width, height);
        _hasCachedScene = false;
    }

    /// <summary>Renders and blits the mascot 1:1 into <paramref name="canvas"/> at (x,y).</summary>
    public void Render(Canvas canvas, in MascotHiResScene scene, int x, int y) =>
        Render(canvas, scene, new Rect(x, y, Width, Height), default);

    /// <summary>
    /// Renders the mascot nearest-neighbour scaled into <paramref name="destination"/>
    /// (canvas pixels) and blits it over the canvas. <paramref name="keepOut"/> uses the
    /// same canvas coordinates; an empty rect disables it. Reduced-motion scenes render
    /// at time zero through the engine renderer.
    /// </summary>
    public void Render(Canvas canvas, in MascotHiResScene scene, Rect destination, Rect keepOut = default)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (destination.Width <= 0 || destination.Height <= 0)
        {
            return;
        }

        MascotHiResScene effective = scene.ReducedMotion ? scene with { Time = 0f } : scene;
        long tick = effective.ReducedMotion
            ? 0
            : (long)MathF.Floor(MathF.Max(0f, effective.Time) * TicksPerSecond);
        float tickTime = effective.ReducedMotion ? 0f : tick / TicksPerSecond;
        MascotHiResScene key = effective with { Time = tickTime };
        if (!_hasCachedScene || !key.Equals(_cachedScene))
        {
            _renderer.Render(key);
            _cachedScene = key;
            _hasCachedScene = true;
        }

        ReadOnlySpan<uint> source = _renderer.Pixels;
        int sourceWidth = _renderer.Width;
        int sourceHeight = _renderer.Height;
        int startDx = Math.Max(0, -destination.X);
        int endDx = Math.Min(destination.Width, canvas.Width - destination.X);
        int startDy = Math.Max(0, -destination.Y);
        int endDy = Math.Min(destination.Height, canvas.Height - destination.Y);
        if (startDx >= endDx || startDy >= endDy)
        {
            return;
        }

        if (_xMap.Length < destination.Width)
        {
            _xMap = new int[destination.Width];
        }

        int[] xMap = _xMap;
        for (int dx = 0; dx < destination.Width; dx++)
        {
            xMap[dx] = (dx * sourceWidth) / destination.Width;
        }

        bool hasKeepOut = keepOut.Width > 0 && keepOut.Height > 0;
        int canvasWidth = canvas.Width;
        Span<uint> pixels = canvas.Pixels;
        for (int dy = startDy; dy < endDy; dy++)
        {
            int canvasY = destination.Y + dy;
            int sy = (dy * sourceHeight) / destination.Height;
            int sourceRow = sy * sourceWidth;
            int destRow = canvasY * canvasWidth;
            bool keepRow = hasKeepOut && canvasY >= keepOut.Y && canvasY < keepOut.Bottom;
            for (int dx = startDx; dx < endDx; dx++)
            {
                int canvasX = destination.X + dx;
                if (keepRow && canvasX >= keepOut.X && canvasX < keepOut.Right)
                {
                    continue;
                }

                uint pixel = source[sourceRow + xMap[dx]];
                if ((pixel >> 24) == 0u)
                {
                    continue;
                }

                int index = destRow + canvasX;
                pixels[index] = (pixel >> 24) == 0xFFu ? pixel : Blend.Over(pixels[index], pixel);
            }
        }
    }

    /// <summary>Encodes the last rendered mascot frame as PNG through the engine encoder.</summary>
    public byte[] EncodePng() => _renderer.EncodePng();
}
