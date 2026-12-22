using System.Text;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>One pre-baked colored cell of a mascot frame.</summary>
public readonly record struct MascotCanvasCell(Rune Glyph, PackedColor Color);

/// <summary>One immutable pre-baked frame: glyph grid plus per-cell foreground colors.</summary>
public sealed class MascotCanvasFrame
{
    private static readonly MascotCanvasCell[] NoCells = Array.Empty<MascotCanvasCell>();

    /// <summary>Empty frame.</summary>
    public static MascotCanvasFrame Empty { get; } = new(0, 0, NoCells);

    /// <summary>Creates a frame from a flat row-major cell array.</summary>
    public MascotCanvasFrame(int width, int height, MascotCanvasCell[] cells)
    {
        Width = Math.Max(0, width);
        Height = Math.Max(0, height);
        Cells = cells ?? NoCells;
    }

    /// <summary>Frame width in terminal cells.</summary>
    public int Width { get; }

    /// <summary>Frame height in terminal cells.</summary>
    public int Height { get; }

    /// <summary>Flat row-major cells (Width * Height).</summary>
    public MascotCanvasCell[] Cells { get; }

    /// <summary>Returns the cell at (x, y) or a blank cell when out of range.</summary>
    public MascotCanvasCell CellAt(int x, int y)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height)
        {
            return default;
        }

        int index = (y * Width) + x;
        return (uint)index < (uint)Cells.Length ? Cells[index] : default;
    }
}

/// <summary>Frame track for one named animation state.</summary>
public sealed class MascotCanvasTrack
{
    private static readonly MascotCanvasFrame[] NoFrames = Array.Empty<MascotCanvasFrame>();

    /// <summary>Track name (state id such as <c>idle</c> or <c>boop</c>).</summary>
    public string Name { get; }

    /// <summary>Nominal frames per second.</summary>
    public int Fps { get; }

    /// <summary>Ordered pre-baked frames.</summary>
    public MascotCanvasFrame[] Frames { get; }

    /// <summary>Creates a track; fps is clamped to a positive value.</summary>
    public MascotCanvasTrack(string name, int fps, MascotCanvasFrame[] frames)
    {
        Name = name ?? string.Empty;
        Fps = Math.Max(1, fps);
        Frames = frames ?? NoFrames;
    }

    /// <summary>Deterministic frame for the given monotonic millisecond timestamp.</summary>
    public MascotCanvasFrame FrameAt(long nowMs)
    {
        if (Frames.Length == 0)
        {
            return MascotCanvasFrame.Empty;
        }

        if (Frames.Length == 1)
        {
            return Frames[0];
        }

        long ms = nowMs < 0 ? 0 : nowMs;
        long frame = (ms * Fps) / 1000;
        int index = (int)(frame % Frames.Length);
        return Frames[index];
    }
}

/// <summary>
/// Generic frame-player widget for a baked mascot canvas. It carries no chat,
/// event or LLM state: callers hand it a baked frame and it paints it clipped
/// to the supplied rect.
/// </summary>
public sealed class MascotCanvas
{
    /// <summary>Frame to paint.</summary>
    public MascotCanvasFrame Frame { get; set; } = MascotCanvasFrame.Empty;

    /// <summary>Canvas background color (default keeps the surface beneath).</summary>
    public PackedColor Background { get; set; } = PackedColor.Default;

    /// <summary>True centers the frame inside the rect; false anchors at the top-left.</summary>
    public bool Center { get; set; } = true;

    /// <summary>Rectangle painted by the last <see cref="Paint"/> call.</summary>
    public Rect LastRect { get; private set; }

    /// <summary>Paints the current frame into <paramref name="rect"/>.</summary>
    public void Paint(ScreenBuffer buffer, Rect rect)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        LastRect = default;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        if (!Background.IsDefault)
        {
            buffer.Fill(rect, Cell.From(new Rune(' '), new CellStyle(bg: Background)));
        }

        MascotCanvasFrame frame = Frame;
        if (frame.Width <= 0 || frame.Height <= 0)
        {
            return;
        }

        int offsetX = Center ? Math.Max(0, (rect.Width - frame.Width) / 2) : 0;
        int offsetY = Center ? Math.Max(0, (rect.Height - frame.Height) / 2) : 0;
        int originX = rect.X + offsetX;
        int originY = rect.Y + offsetY;

        for (int y = 0; y < frame.Height; y++)
        {
            int screenY = originY + y;
            if (screenY < rect.Y || screenY >= rect.Bottom)
            {
                continue;
            }

            for (int x = 0; x < frame.Width; x++)
            {
                int screenX = originX + x;
                if (screenX < rect.X || screenX >= rect.Right)
                {
                    continue;
                }

                MascotCanvasCell cell = frame.CellAt(x, y);
                if (cell.Glyph.Value == 0 || cell.Glyph.Value == ' ')
                {
                    continue;
                }

                var style = new CellStyle(cell.Color, Background.IsDefault ? default : Background);
                buffer.SetRune(screenX, screenY, cell.Glyph, in style);
            }
        }

        LastRect = new Rect(originX, originY, frame.Width, frame.Height);
    }

    /// <summary>Paints an arbitrary frame centered in <paramref name="rect"/>.</summary>
    public static void PaintFrame(
        ScreenBuffer buffer,
        Rect rect,
        MascotCanvasFrame frame,
        PackedColor background = default,
        bool center = true)
    {
        var canvas = new MascotCanvas { Frame = frame, Background = background, Center = center };
        canvas.Paint(buffer, rect);
    }
}
