using System.Text;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Generic.Widgets;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Wave 8 silk-render contracts: explicit theme backgrounds everywhere, clean
/// code blocks without literal backtick fences, horizontal toast accent,
/// non-white composer caret, standalone synchronized flushes and keyboard
/// copy of one-cell selections.
/// </summary>
public class XibePolishTests
{
    [Test]
    public async Task ScreenTree_HasNoDefaultBackgroundCells()
    {
        ChatPalette.PinFrame();
        try
        {
            var composer = new ComposerController();
            composer.Buffer.InsertText("fix");
            var status = new StatusViewModel { Model = "m", Mode = StatusBarMode.Idle };
            var screen = ChatScreen.Build(composer, status);
            screen.Composer.ShowChrome = true;
            screen.Status.ShowChrome = true;
            screen.Timeline.Timeline.ShowSeparators = true;
            screen.Timeline.Timeline.Append(new UserBlock("hello"));
            screen.Timeline.Timeline.Append(new AssistantMarkdownBlock("world"));
            screen.Tree.Solve(80, 20);

            var buffer = TestRender.Buffer(80, 20);
            screen.Tree.PaintAll(buffer);

            var defaultBg = new List<string>();
            for (int y = 0; y < buffer.Rows; y++)
            {
                for (int x = 0; x < buffer.Cols; x++)
                {
                    if (buffer.Get(x, y).Style.Bg.IsDefault)
                    {
                        defaultBg.Add($"({x},{y})");
                    }
                }
            }

            await Assert.That(string.Join(" ", defaultBg)).IsEqualTo(string.Empty);
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }
    }

    [Test]
    public async Task ScreenSession_CanvasStartsWithExplicitThemeBackground()
    {
        var backend = new RecordingBackend();
        var session = new ScreenSession(new AnsiWriter(backend, syncUpdates: true), 12, 4);
        session.BeginFrame();
        try
        {
            session.PaintBuffer.SetText(0, 0, "x", CellStyle.Plain);
            session.FlushFrame();
            for (int y = 0; y < session.CurrentRows; y++)
            {
                for (int x = 0; x < session.CurrentCols; x++)
                {
                    await Assert.That(session.PaintBuffer.Get(x, y).Style.Bg).IsEqualTo(ChatPalette.Bg);
                }
            }
        }
        finally
        {
            session.AbortFrame();
        }
    }

    [Test]
    public async Task TimelineGapRows_AndOverlayBacking_UseThemeSurfaces()
    {
        ChatPalette.PinFrame();
        try
        {
            var tl = new VirtualizedChatTimeline { ShowSeparators = true };
            tl.Append(new UserBlock("hello"));
            _ = tl.PrepareFrame(30, 6);
            var gap = TestRender.Buffer(30, 6);
            tl.Paint(gap, new Rect(0, 0, 30, 6));
            for (int y = 0; y < 6; y++)
            {
                for (int x = 0; x < 30; x++)
                {
                    await Assert.That(gap.Get(x, y).Style.Bg.IsDefault).IsFalse();
                }
            }

            var palette = new CommandPaletteView();
            palette.Model.Show([new CommandItem("quit", "Quit", "Exit Harbor")]);
            var overlay = TestRender.Buffer(40, 12);
            palette.Paint(overlay, new Rect(5, 2, 30, 8));
            await Assert.That(overlay.Get(10, 4).Style.Bg).IsEqualTo(ChatPalette.Panel);
            await Assert.That(overlay.Get(5, 2).Style.Bg).IsEqualTo(ChatPalette.Panel);
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }
    }

    [Test]
    public async Task MarkdownCodeFence_HasLanguagePill_NoLiteralBackticks()
    {
        var block = new AssistantMarkdownBlock("```csharp\nvar x = 1;\n```\n");
        int h = block.Measure(40).MinLines;
        var buffer = TestRender.Buffer(40, h);
        block.Paint(TestRender.Ctx(buffer, 40, h));

        string art = TestRender.Art(buffer);
        await Assert.That(art.Contains("```")).IsFalse();
        await Assert.That(art.Contains("csharp")).IsTrue();
        await Assert.That(art.Contains("var x = 1;")).IsTrue();
    }

    [Test]
    public async Task Toast_AccentStripIsHorizontal_AndSeatAvoidsTopRightSidebar()
    {
        var overlay = new ToastOverlay();
        overlay.Show("saved", Harbor.Ui.Framework.Services.ToastKind.Success);
        var viewport = new Rect(0, 0, 80, 24);
        Rect box = overlay.ComputeBounds(viewport);
        await Assert.That(box.Bottom).IsLessThanOrEqualTo(viewport.Bottom - 1);

        var buffer = TestRender.Buffer(80, 24);
        overlay.Paint(buffer, box);
        overlay.Paint(buffer, box);
        Rect painted = overlay.ComputeBounds(viewport);
        await Assert.That(painted.Height).IsEqualTo(1);

        uint accentColor = buffer.Get(painted.X, painted.Y).Style.Fg.Value;
        for (int dx = 0; dx < 3; dx++)
        {
            await Assert.That(buffer.Get(painted.X + dx, painted.Y).Rune).IsEqualTo((int)'█');
            await Assert.That(buffer.Get(painted.X + dx, painted.Y).Style.Fg.Value).IsEqualTo(accentColor);
        }
    }

    [Test]
    public async Task PanelFx_BlendRegion_KeepsExplicitBackground_NoDefaultCells()
    {
        ChatPalette.PinFrame();
        try
        {
            var buffer = TestRender.Buffer(10, 2);
            var canvas = Cell.From(new Rune(' '), new CellStyle(bg: ChatPalette.Surface));
            buffer.FillAll(canvas);
            buffer.SetText(1, 0, "hi", new CellStyle(ChatPalette.Text));

            PanelFx.BlendRegion(buffer, new Rect(0, 0, 10, 2), 0.5);

            for (int y = 0; y < 2; y++)
            {
                for (int x = 0; x < 10; x++)
                {
                    await Assert.That(buffer.Get(x, y).Style.Bg).IsEqualTo(ChatPalette.Surface);
                }
            }
        }
        finally
        {
            ChatPalette.UnpinFrame();
        }
    }

    [Test]
    public async Task AnsiWriter_StandaloneFlush_WrapsInSynchronizedOutput()
    {
        var backend = new RecordingBackend();
        var writer = new AnsiWriter(backend, syncUpdates: true);
        writer.WriteText("hi");
        writer.FlushSync();

        await Assert.That(backend.Text).IsEqualTo("\x1B[?2026hhi\x1B[?2026l");
    }

    [Test]
    public async Task CapabilityProbe_DetectsGhosttySyncUpdates()
    {
        bool ghostty = TerminalProtocolProbe.DetectSyncUpdates(env =>
            env == "TERM_PROGRAM" ? "ghostty" : null);
        bool off = TerminalProtocolProbe.DetectSyncUpdates(env =>
            env == "TERM_PROGRAM" ? "ghostty" : env == TerminalProtocolProbe.SyncUpdatesOverride ? "off" : null);

        await Assert.That(ghostty).IsTrue();
        await Assert.That(off).IsFalse();
    }

    [Test]
    public async Task CopyMode_SingleCellKeyboardSelection_CopiesOneCharacter()
    {
        var buffer = ScreenFixtures.BufferFromLines(["abc"]);
        var mode = new CopyMode();
        mode.Enter(1, 0);
        mode.OnKey(KeyEvent.Char(new Rune('v')), buffer.Cols, buffer.Rows, buffer.Get);

        CopyKeyResult result = mode.OnKey(KeyEvent.Simple(KeyCode.Enter), buffer.Cols, buffer.Rows, buffer.Get);

        await Assert.That(result.ClipboardSequence).IsNotNull();
        string sequence = result.ClipboardSequence!;
        int payloadStart = sequence.LastIndexOf(';') + 1;
        string payload = sequence[payloadStart..^1];
        await Assert.That(Encoding.UTF8.GetString(Convert.FromBase64String(payload))).IsEqualTo("b");
    }
}
