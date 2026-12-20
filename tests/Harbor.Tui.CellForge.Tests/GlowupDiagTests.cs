using Harbor.DesignSystem;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Core;

namespace Harbor.Tui.CellForge.Tests;

[NotInParallel]
public class GlowupDiagTests
{
    [Test]
    public async Task Diag_Matrix_SecondFrame()
    {
        MascotModeEnv.SetOverrideForTests(MascotMode.Footer);
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
        try
        {
            var composer = new ComposerController();
            composer.Buffer.InsertText("fix the parser|");
            var status = new StatusViewModel { Model = "kilocode/hy3", Mode = StatusBarMode.Running };
            status.SetContext(4300, 10_000);
            status.SetUsage(12_400, 5_200, 0.0021m);
            var screen = ChatScreen.Build(
                composer,
                status,
                includeSidebar: true,
                includeTabStrip: true,
                mascotMode: MascotMode.Footer,
                timeProvider: new ManualTimeProvider(),
                enableEntranceFx: false,
                fixedTick: 0);
            screen.Composer.ShowChrome = true;
            screen.Status.ShowChrome = true;
            screen.Timeline.Timeline.ShowSeparators = true;
            screen.Tree.Solve(120, 36);
            var timeline = screen.Timeline.Timeline;
            timeline.BudgetBytes = Math.Max(timeline.BudgetBytes, 16L << 20);
            for (int i = 0; i < 12; i++)
            {
                timeline.Append(new UserBlock($"user prompt {i} asking for a parser fix in src/app.cs"));
                timeline.Append(new AssistantMarkdownBlock($"## Answer {i}\n- alpha\n- beta\n`code` tail.\n"));
            }

            _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);

            var backend = new RecordingBackend();
            var session = new ScreenSession(
                new AnsiWriter(backend, syncUpdates: true), 120, 36, null, ScreenSession.ScreenCapabilities.None);

            PaintSessionFrame(session, screen);
            var first = Copy(session.PaintBuffer);

            backend.ResetForTests();
            PaintSessionFrame(session, screen);
            var second = session.PaintBuffer;
            var changes = new List<string>();
            for (int y = 0; y < 36; y++)
            {
                for (int x = 0; x < 120; x++)
                {
                    var a = first.Get(x, y);
                    var b = second.Get(x, y);
                    if (a.Rune != b.Rune || a.Style != b.Style)
                    {
                        changes.Add($"({x},{y}) {a.Rune}/{a.Style} -> {b.Rune}/{b.Style}");
                    }
                }
            }

            await Assert.That(backend.Writes.Count).IsEqualTo(0)
                .Because($"changed cells: {string.Join("; ", changes.Take(10))}; escaped={backend.Escaped}");
        }
        finally
        {
            ChatPalette.UnpinFrame();
            MascotModeEnv.SetOverrideForTests(null);
            TerminalColorPalette.Apply(HarborTheme.HarborDark);
        }
    }

    [Test]
    public async Task Diag_PinnedTail()
    {
        TerminalColorPalette.Apply(HarborTheme.HarborDark);
        try
        {
            var backend = new RecordingBackend();
            var screen = new ScreenSession(
                new AnsiWriter(backend, syncUpdates: true), 120, 40, null, ScreenSession.ScreenCapabilities.None);
            var chat = ChatScreen.Build(new ComposerController(), new StatusViewModel { Model = "kilocode/hy3" });
            chat.Status.Vm.Mode = StatusBarMode.Running;
            var tl = chat.Timeline.Timeline;
            tl.BudgetBytes = Math.Max(tl.BudgetBytes, 16L << 20);
            for (int i = 0; tl.TotalHeight < 80; i++)
            {
                tl.Append(new UserBlock($"user prompt {i} asking something reasonably long to wrap the row"));
                tl.Append(new AssistantMarkdownBlock($"## Answer {i}\n- alpha\n- beta\n`code` tail.\n"));
                _ = tl.PrepareFrame(120, 40);
            }

            var stream = new StreamingMarkdownBlock();
            tl.Append(stream);
            var fx = new Rect[VirtualizedChatTimeline.MaxFxDamage];

            _ = Frame(screen, chat, tl, 120, 40, fx, fxEnabled: false);

            var trace = new List<string>();
            for (int tick = 0; tick < 6; tick++)
            {
                stream.Push($"streamed line {tick} with a little text on it\n");
                tl.MarkDirty(stream);
                var beforeTotal = tl.TotalHeight;
                var beforeScroll = tl.ScrollY;
                var frame = Frame(screen, chat, tl, 120, 40, fx, fxEnabled: true);
                trace.Add($"t{tick}: full={frame.FullScan} fx={frame.FxCount} dirty={frame.HasDirtyRect} total {beforeTotal}->{tl.TotalHeight} scroll {beforeScroll}->{tl.ScrollY} h={stream.Measure(78).MinLines} follow={tl.FollowTail}");
                if (!frame.FullScan)
                {
                    break;
                }
            }

            await Assert.That(trace.All(s => s.Contains("full=True", StringComparison.Ordinal))).IsTrue()
                .Because(string.Join(" | ", trace));
        }
        finally
        {
            ChatPalette.UnpinFrame();
            TerminalColorPalette.Apply(HarborTheme.HarborDark);
        }
    }

    private sealed record Outcome(bool FullScan, int FxCount, bool HasDirtyRect);

    private static Outcome Frame(
        ScreenSession screen, ChatScreen chat, VirtualizedChatTimeline tl, int cols, int rows, Rect[] fx, bool fxEnabled)
    {
        screen.CheckAutoSize();
        chat.Tree.Solve(cols, rows);
        var tlRect = chat.Timeline.Rect;
        _ = tl.PrepareFrame(tlRect.Width > 0 ? tlRect.Width : cols, Math.Max(0, tlRect.Height));
        screen.BeginFrame();
        chat.Tree.PaintAll(screen.PaintBuffer);
        bool hasDirtyRect = tl.HasDirtyRect;
        bool fullScan = tl.ConsumeFrameDamage(fx, out int fxCount);
        if (fxEnabled && !fullScan)
        {
            var statusRect = chat.Status.Rect;
            if (statusRect.Height > 0)
            {
                screen.Damage(new Rect(0, statusRect.Y, cols, statusRect.Height));
            }

            for (int i = 0; i < fxCount; i++)
            {
                screen.Damage(fx[i]);
            }
        }

        screen.FlushFrame();
        return new Outcome(fullScan, fxEnabled ? fxCount : 0, hasDirtyRect);
    }

    private static void PaintSessionFrame(ScreenSession session, ChatScreen screen)
    {
        screen.Tree.Solve(session.CurrentCols, session.CurrentRows);
        var timeline = screen.Timeline.Timeline;
        _ = timeline.PrepareFrame(screen.Timeline.Rect.Width, screen.Timeline.Rect.Height);
        session.BeginFrame();
        screen.Tree.PaintAll(session.PaintBuffer);
        session.FlushFrame();
    }

    private static ScreenBuffer Copy(ScreenBuffer source)
    {
        var copy = new ScreenBuffer(source.Cols, source.Rows);
        for (int y = 0; y < source.Rows; y++)
        {
            for (int x = 0; x < source.Cols; x++)
            {
                copy.At(x, y) = source.Get(x, y);
            }
        }

        return copy;
    }
}
