using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.State;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

// Rendering reads global TerminalColorPalette — serialized vs theme tests.
[NotInParallel("pty")]
public class ToolCallCardStateTests
{
    [Test]
    public async Task DiffRenderer_CountsAndCapsLines_AndPaintsTruncatedMarker()
    {
        await Assert.That(DiffRenderer.CountLines("a\nb\nc")).IsEqualTo(3);
        await Assert.That(DiffRenderer.CountLines("a\nb\nc", maxLines: 2)).IsEqualTo(3);
        await Assert.That(DiffRenderer.CountLines("a\nb\nc\nd", maxLines: 2)).IsEqualTo(3);
        await Assert.That(DiffRenderer.CountLines(string.Empty)).IsEqualTo(0);

        var buffer = TestRender.Buffer(30, 4);
        DiffRenderer.RenderPlain(
            "@@ -1,2 +1,2 @@\n-old\n+new\n+extra",
            buffer,
            0,
            0,
            4,
            30,
            ChatPalette.Bg,
            maxLines: 2);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("@@ -1,2 +1,2 @@");
        await Assert.That(art).Contains("-old");
        await Assert.That(art).DoesNotContain("+extra");
        await Assert.That(art).Contains(DiffRenderer.TruncatedMarker);
    }
}
