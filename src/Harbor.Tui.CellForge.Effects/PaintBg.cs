using Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Effects;

/// <summary>Paints the background color of matching cells once.</summary>
public sealed class PaintBg : Effect
{
    private readonly PackedColor _bg;

    public PaintBg(uint bgColor, CellFilter filter = default)
        : base(default, filter)
    {
        _bg = PackedColor.FromRaw(bgColor);
    }

    /// <summary>Packed background color applied to matching cells.</summary>
    public uint BgColor => _bg.Value;

    public override bool Done => true;

    public override void Process(float deltaMs, ScreenBuffer buffer, Rect area)
    {
        Rect clipped = FadeOps.Clip(buffer, area);
        for (int y = clipped.Y; y < clipped.Bottom; y++)
        {
            for (int x = clipped.X; x < clipped.Right; x++)
            {
                ref Cell cell = ref buffer.At(x, y);
                if (cell.Width == Cell.WSkip || !Filter.Matches(in cell, x, y, clipped)) continue;
                cell = CellFx.WithBg(in cell, _bg);
            }
        }
        WideCellGuard.Repair(buffer, clipped);
    }
}
