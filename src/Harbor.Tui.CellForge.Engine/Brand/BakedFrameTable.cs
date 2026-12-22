using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>Glyph family of a baked animation table.</summary>
public enum BakedGlyphStyle : byte
{
    /// <summary>One ASCII glyph per cell.</summary>
    Ascii = 0,

    /// <summary>Half-block glyphs with foreground/background RGB colors.</summary>
    HalfBlock = 1,
}

/// <summary>
/// Immutable flat table of pre-baked frames for one mood: fixed cols/rows,
/// fixed fps, contiguous cells (frameCount * cols * rows). Construct once at
/// load time; playback reads slices without allocating.
/// </summary>
public sealed class BakedFrameTable
{
    /// <summary>Hard limit on baked width in cells.</summary>
    public const int MaxCols = 64;

    /// <summary>Hard limit on baked height in cells.</summary>
    public const int MaxRows = 32;

    /// <summary>Hard limit on frames per mood.</summary>
    public const int MaxFrames = 512;

    /// <summary>Hard limit on max fps for playback.</summary>
    public const int MaxFps = 120;

    private readonly MascotCell[] _cells;

    private BakedFrameTable(int cols, int rows, int fps, int frameCount, BakedGlyphStyle style, MascotCell[] cells)
    {
        Cols = cols;
        Rows = rows;
        Fps = fps;
        FrameCount = frameCount;
        Style = style;
        _cells = cells;
    }

    /// <summary>Width in cells.</summary>
    public int Cols { get; }

    /// <summary>Height in cells.</summary>
    public int Rows { get; }

    /// <summary>Frames per second for this mood.</summary>
    public int Fps { get; }

    /// <summary>Number of frames.</summary>
    public int FrameCount { get; }

    /// <summary>Glyph family.</summary>
    public BakedGlyphStyle Style { get; }

    /// <summary>Cells per frame.</summary>
    public int CellsPerFrame => Cols * Rows;

    /// <summary>Flat backing cells (all frames, row-major).</summary>
    public ReadOnlySpan<MascotCell> FlatCells => _cells;

    /// <summary>
    /// Creates an immutable table by copying the flat frame cells. The input
    /// span must hold an exact positive multiple of cols*rows cells.
    /// </summary>
    public static BakedFrameTable Create(
        int cols,
        int rows,
        int fps,
        BakedGlyphStyle style,
        ReadOnlySpan<MascotCell> flatFrames)
    {
        if (cols <= 0 || cols > MaxCols)
        {
            throw new ArgumentOutOfRangeException(nameof(cols), $"cols must be in 1..{MaxCols}");
        }

        if (rows <= 0 || rows > MaxRows)
        {
            throw new ArgumentOutOfRangeException(nameof(rows), $"rows must be in 1..{MaxRows}");
        }

        if (fps <= 0 || fps > MaxFps)
        {
            throw new ArgumentOutOfRangeException(nameof(fps), $"fps must be in 1..{MaxFps}");
        }

        long cellsPerFrame = (long)cols * rows;
        if (flatFrames.Length == 0 || flatFrames.Length % cellsPerFrame != 0)
        {
            throw new ArgumentException(
                "flatFrames must contain an exact positive multiple of cols*rows cells",
                nameof(flatFrames));
        }

        long frameCount = flatFrames.Length / cellsPerFrame;
        if (frameCount > MaxFrames)
        {
            throw new ArgumentOutOfRangeException(
                nameof(flatFrames),
                $"frame count must not exceed {MaxFrames}");
        }

        var copy = new MascotCell[flatFrames.Length];
        flatFrames.CopyTo(copy);
        return new BakedFrameTable(cols, rows, fps, (int)frameCount, style, copy);
    }

    /// <summary>Returns the slice for one frame, or empty when the index is out of range.</summary>
    public ReadOnlySpan<MascotCell> Frame(int frameIndex)
    {
        if ((uint)frameIndex >= (uint)FrameCount)
        {
            return ReadOnlySpan<MascotCell>.Empty;
        }

        return _cells.AsSpan(frameIndex * CellsPerFrame, CellsPerFrame);
    }
}
