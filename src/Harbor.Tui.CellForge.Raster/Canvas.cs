namespace Harbor.Tui.CellForge.Raster;

/// <summary>Reusable ARGB pixel canvas with fixed maximum dimensions.</summary>
public sealed class Canvas
{
    /// <summary>Maximum supported canvas width.</summary>
    public const int MaxWidth = 1920;

    /// <summary>Maximum supported canvas height.</summary>
    public const int MaxHeight = 1080;

    private uint[] _pixels;

    /// <summary>Creates a canvas of <paramref name="width"/> by <paramref name="height"/> pixels.</summary>
    public Canvas(int width, int height)
    {
        ValidateSize(width, height);
        _pixels = new uint[width * height];
        Width = width;
        Height = height;
    }

    /// <summary>Current canvas width in pixels.</summary>
    public int Width { get; private set; }

    /// <summary>Current canvas height in pixels.</summary>
    public int Height { get; private set; }

    /// <summary>Number of active pixels.</summary>
    public int PixelCount => Width * Height;

    /// <summary>Row-major packed ARGB pixels (<c>0xAARRGGBB</c>).</summary>
    public Span<uint> Pixels => _pixels.AsSpan(0, PixelCount);

    /// <summary>Changes canvas dimensions, reusing the backing array when possible.</summary>
    public void Resize(int width, int height)
    {
        ValidateSize(width, height);
        int needed = width * height;
        if (needed > _pixels.Length)
        {
            _pixels = new uint[needed];
        }

        Width = width;
        Height = height;
        Array.Clear(_pixels, 0, needed);
    }

    /// <summary>Fills every pixel with <paramref name="argb"/>.</summary>
    public void Clear(uint argb = 0) => Array.Fill(_pixels, argb, 0, PixelCount);

    private static void ValidateSize(int width, int height)
    {
        if (width <= 0 || width > MaxWidth)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"Canvas width must be between 1 and {MaxWidth}.");
        }

        if (height <= 0 || height > MaxHeight)
        {
            throw new ArgumentOutOfRangeException(nameof(height), $"Canvas height must be between 1 and {MaxHeight}.");
        }
    }
}
