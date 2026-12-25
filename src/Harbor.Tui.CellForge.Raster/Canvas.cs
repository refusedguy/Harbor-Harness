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

    /// <summary>Backing array length, including slack past the active size.</summary>
    public int Capacity => _pixels.Length;

    internal uint[] BackingForTests => _pixels;

    /// <summary>Reads one pixel. Throws when (x,y) is outside the active size.</summary>
    public uint GetPixel(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "Pixel coordinate is outside the canvas.");
        }

        return _pixels[(y * Width) + x];
    }

    /// <summary>Writes one pixel without blending. Out-of-range writes are ignored.</summary>
    public void SetPixel(int x, int y, uint argb)
    {
        if ((uint)x < (uint)Width && (uint)y < (uint)Height)
        {
            _pixels[(y * Width) + x] = argb;
        }
    }

    /// <summary>Blends one pixel over the current value. Out-of-range writes are ignored.</summary>
    internal void Plot(int x, int y, uint argb)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            return;
        }

        int index = (y * Width) + x;
        _pixels[index] = (argb >> 24) == 0xFFu ? argb : Drawing.Blend.Over(_pixels[index], argb);
    }

    /// <summary>Deterministic FNV-1a hash over dimensions and active pixels.</summary>
    public ulong ComputeHash()
    {
        ulong hash = 0xCBF2_9CE4_8422_2325UL;
        hash = (hash ^ (uint)Width) * 0x0000_0100_0000_01B3UL;
        hash = (hash ^ (uint)Height) * 0x0000_0100_0000_01B3UL;
        for (int i = 0; i < PixelCount; i++)
        {
            hash = (hash ^ _pixels[i]) * 0x0000_0100_0000_01B3UL;
        }

        return hash;
    }

    /// <summary>Blits packed ARGB pixels 1:1 at (destX,destY), clipped to the canvas, blended over.</summary>
    public void Blit(ReadOnlySpan<uint> source, int sourceWidth, int sourceHeight, int destX, int destY)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sourceWidth);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceHeight);
        if (source.Length < sourceWidth * sourceHeight)
        {
            throw new ArgumentException("Source buffer is smaller than sourceWidth*sourceHeight.", nameof(source));
        }

        for (int sy = 0; sy < sourceHeight; sy++)
        {
            int dy = destY + sy;
            if ((uint)dy >= (uint)Height)
            {
                continue;
            }

            int row = sy * sourceWidth;
            for (int sx = 0; sx < sourceWidth; sx++)
            {
                Plot(destX + sx, dy, source[row + sx]);
            }
        }
    }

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
