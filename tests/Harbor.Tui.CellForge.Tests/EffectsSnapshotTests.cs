using Harbor.Tui.CellForge.Effects;
using Engine = Harbor.Tui.CellForge.Rendering;

namespace Harbor.Tui.CellForge.Tests;

public sealed class EffectsSnapshotTests
{
    private static readonly Engine.Rect Area3 = new(0, 0, 3, 1);

    private static Engine.ScreenBuffer Painted(int cols, int rows, int rune, uint fg)
    {
        var buffer = new Engine.ScreenBuffer(cols, rows);
        Engine.Cell cell = Engine.Cell.FromRaw(rune, fg, 0u, 0, Engine.Cell.Narrow);
        buffer.Fill(new Engine.Rect(0, 0, cols, rows), in cell);
        return buffer;
    }

    [Test]
    public async Task ZeroProgress_Replays_Snapshot_And_FullProgress_Keeps_Destination()
    {
        uint snapFg = Engine.PackedColor.Rgb(10, 20, 30).Value;
        uint destFg = Engine.PackedColor.Rgb(100, 110, 120).Value;
        Engine.ScreenBuffer snap = Painted(3, 1, 'A', snapFg);
        var crossfade = new SnapshotCrossfade(100f);
        crossfade.Capture(snap);

        Engine.ScreenBuffer dest = Painted(3, 1, 'B', destFg);
        crossfade.Process(0f, dest, Area3);
        for (int x = 0; x < 3; x++)
        {
            await Assert.That(dest.Get(x, 0)).IsEqualTo(snap.Get(x, 0));
        }

        Engine.ScreenBuffer full = Painted(3, 1, 'B', destFg);
        crossfade.Process(100f, full, Area3);
        await Assert.That(crossfade.Done).IsTrue();
        for (int x = 0; x < 3; x++)
        {
            await Assert.That(full.Get(x, 0)).IsEqualTo(Painted(3, 1, 'B', destFg).Get(x, 0));
        }
    }

    [Test]
    public async Task SweepPattern_Midpoint_Blends_Color_And_Switches_Rune()
    {
        uint black = Engine.PackedColor.Rgb(0, 0, 0).Value;
        uint gray = Engine.PackedColor.Rgb(100, 100, 100).Value;
        var crossfade = new SnapshotCrossfade(100f, pattern: Pattern.Sweep);
        crossfade.Capture(Painted(3, 1, 'A', black));
        Engine.ScreenBuffer dest = Painted(3, 1, 'B', gray);

        crossfade.Process(50f, dest, Area3);

        await Assert.That(dest.Get(0, 0)).IsEqualTo(Painted(3, 1, 'B', gray).Get(0, 0));
        await Assert.That(dest.Get(2, 0)).IsEqualTo(Painted(3, 1, 'A', black).Get(0, 0));
        await Assert.That(dest.Get(1, 0).Rune).IsEqualTo((int)'B');
        await Assert.That(Engine.PackedColor.FromRaw(dest.Get(1, 0).Fg).RgbChannels)
            .IsEqualTo(((byte)50, (byte)50, (byte)50));
    }

    [Test]
    public async Task Filter_And_Missing_Snapshot_Leave_Cells_Alone()
    {
        uint snapFg = Engine.PackedColor.Rgb(10, 10, 10).Value;
        uint destFg = Engine.PackedColor.Rgb(90, 90, 90).Value;
        var noSnapshot = new SnapshotCrossfade(100f);
        Engine.ScreenBuffer untouched = Painted(3, 1, 'B', destFg);
        noSnapshot.Process(50f, untouched, Area3);
        await Assert.That(untouched.Get(1, 0)).IsEqualTo(Painted(3, 1, 'B', destFg).Get(1, 0));

        var onlyRight = new SnapshotCrossfade(
            100f,
            filter: CellFilter.Area(new Engine.Rect(2, 0, 1, 1)));
        onlyRight.Capture(Painted(3, 1, 'A', snapFg));
        Engine.ScreenBuffer dest = Painted(3, 1, 'B', destFg);
        onlyRight.Process(0f, dest, Area3);
        await Assert.That(dest.Get(0, 0).Rune).IsEqualTo((int)'B');
        await Assert.That(dest.Get(1, 0).Rune).IsEqualTo((int)'B');
        await Assert.That(dest.Get(2, 0).Rune).IsEqualTo((int)'A');
        await Assert.That(dest.Get(2, 0).Fg).IsEqualTo(snapFg);
    }

    [Test]
    public async Task Capture_Grows_Once_And_Mix_Clips_To_Snapshot_Bounds()
    {
        uint fg = Engine.PackedColor.Rgb(40, 40, 40).Value;
        var crossfade = new SnapshotCrossfade(100f);
        crossfade.Capture(Painted(2, 1, 'A', fg));
        crossfade.Capture(Painted(4, 2, 'C', fg));
        await Assert.That(crossfade.Snapshot.Cols).IsEqualTo(4);
        await Assert.That(crossfade.Snapshot.Rows).IsEqualTo(2);
        await Assert.That(crossfade.HasSnapshot).IsTrue();

        Engine.Rect area4 = new(0, 0, 4, 2);
        Engine.ScreenBuffer dest = Painted(4, 2, 'B', fg);
        crossfade.Process(0f, dest, area4);
        await Assert.That(dest.Get(3, 1).Rune).IsEqualTo((int)'C');

        var small = new SnapshotCrossfade(100f);
        small.Capture(Painted(2, 1, 'A', fg));
        Engine.ScreenBuffer wide = Painted(4, 1, 'B', fg);
        small.Process(0f, wide, new Engine.Rect(0, 0, 4, 1));
        await Assert.That(wide.Get(0, 0).Rune).IsEqualTo((int)'A');
        await Assert.That(wide.Get(3, 0).Rune).IsEqualTo((int)'B');
    }

    [Test]
    public async Task Capture_Area_Copies_Only_That_Rect_And_WidePair_Replays()
    {
        uint fg = Engine.PackedColor.Rgb(40, 40, 40).Value;
        Engine.ScreenBuffer source = Painted(4, 1, 'A', fg);
        var crossfade = new SnapshotCrossfade(100f);
        crossfade.Capture(source, new Engine.Rect(2, 0, 1, 1));
        Engine.ScreenBuffer dest = Painted(4, 1, 'B', fg);
        crossfade.Process(0f, dest, new Engine.Rect(0, 0, 4, 1));
        await Assert.That(dest.Get(2, 0).Rune).IsEqualTo((int)'A');
        await Assert.That(dest.Get(0, 0)).IsEqualTo(Engine.Cell.Blank);

        var snap = new Engine.ScreenBuffer(4, 1);
        snap.At(0, 0) = Engine.Cell.FromRaw('界', 7u, 1u, 0, Engine.Cell.Wide);
        snap.At(1, 0) = Engine.Cell.WideTail;
        var wideFade = new SnapshotCrossfade(100f);
        wideFade.Capture(snap);
        Engine.ScreenBuffer narrow = Painted(4, 1, 'x', fg);
        wideFade.Process(0f, narrow, new Engine.Rect(0, 0, 4, 1));
        await Assert.That(narrow.Get(0, 0).Width).IsEqualTo(Engine.Cell.Wide);
        await Assert.That(narrow.Get(1, 0).Width).IsEqualTo(Engine.Cell.WSkip);
    }
}
