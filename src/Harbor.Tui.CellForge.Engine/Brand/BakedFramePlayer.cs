using System;

namespace Harbor.Tui.CellForge.Brand;

/// <summary>
/// Universal zero-allocation player for a per-mood set of immutable
/// <see cref="BakedFrameTable" /> instances. Tracks elapsed time at the
/// registered mood's fps and exposes the current frame as a span.
/// </summary>
public sealed class BakedFramePlayer
{
    private readonly BakedFrameTable?[] _tables = new BakedFrameTable?[MascotVisualStateInfo.Count];
    private BakedFrameTable? _currentTable;
    private MascotVisualState _currentState;
    private long _stateStartMs;
    private int _currentFrame;
    private bool _hasFrame;

    /// <summary>Registers (or clears with null) the table for a visual state.</summary>
    public void Register(MascotVisualState state, BakedFrameTable? table)
    {
        int index = MascotVisualStateInfo.Index(state);
        if (!ReferenceEquals(_tables[index], table))
        {
            _tables[index] = table;
            if (_currentState == state)
            {
                _hasFrame = false;
                _currentTable = null;
            }
        }
    }

    /// <summary>Drops playback state; registrations stay.</summary>
    public void Reset()
    {
        _currentTable = null;
        _currentFrame = 0;
        _stateStartMs = 0;
        _hasFrame = false;
    }

    /// <summary>
    /// Advances to <paramref name="nowMs" /> for <paramref name="state" />.
    /// Returns true when the visible frame index/table changed.
    /// </summary>
    public bool Advance(long nowMs, MascotVisualState state)
    {
        int index = MascotVisualStateInfo.Index(state);
        BakedFrameTable? table = _tables[index];
        if (table is null)
        {
            bool hadFrame = _hasFrame;
            _hasFrame = false;
            _currentTable = null;
            _currentFrame = 0;
            return hadFrame;
        }

        if (!_hasFrame || !ReferenceEquals(table, _currentTable) || _currentState != state)
        {
            _stateStartMs = nowMs;
            _currentFrame = 0;
            _currentTable = table;
            _currentState = state;
            _hasFrame = true;
            return true;
        }

        long elapsed = nowMs - _stateStartMs;
        if (elapsed < 0)
        {
            elapsed = 0;
        }

        double framePosition = (elapsed / 1000.0) * table.Fps;
        int frame = (int)((long)framePosition % table.FrameCount);
        if (frame < 0)
        {
            frame += table.FrameCount;
        }

        if (frame == _currentFrame)
        {
            return false;
        }

        _currentFrame = frame;
        return true;
    }

    /// <summary>Current frame slice, or empty when no table is active.</summary>
    public ReadOnlySpan<MascotCell> CurrentFrame =>
        _currentTable is null
            ? ReadOnlySpan<MascotCell>.Empty
            : _currentTable.Frame(_currentFrame);

    /// <summary>Current frame index within the active table.</summary>
    public int CurrentFrameIndex => _currentFrame;

    /// <summary>Width in cells of the active table, or 0.</summary>
    public int Cols => _currentTable?.Cols ?? 0;

    /// <summary>Height in cells of the active table, or 0.</summary>
    public int Rows => _currentTable?.Rows ?? 0;

    /// <summary>Fps of the active table, or 0.</summary>
    public int Fps => _currentTable?.Fps ?? 0;

    /// <summary>Glyph style of the active table.</summary>
    public BakedGlyphStyle Style => _currentTable?.Style ?? BakedGlyphStyle.Ascii;

    /// <summary>Copies the current frame into <paramref name="destination" /> without allocating.</summary>
    public bool CopyCurrentFrame(Span<MascotCell> destination)
    {
        ReadOnlySpan<MascotCell> frame = CurrentFrame;
        if (frame.IsEmpty || destination.Length < frame.Length)
        {
            return false;
        }

        frame.CopyTo(destination);
        return true;
    }
}
