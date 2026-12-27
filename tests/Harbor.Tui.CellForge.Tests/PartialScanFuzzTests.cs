using Harbor.TestKit;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Mascot;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Core;

using Harbor.Ui.App.State;
using Harbor.Ui.App.Settings;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// Deterministic partial-scan fuzz: resize, scroll, streaming, selection,
/// markup overlay and tool-card mutations run through twin sessions, one
/// full-scanning every frame and one using the conservative damage-hint
/// contract. Both must emit byte-identical frames and keep FRONT == BACK.
/// </summary>
[NotInParallel("pty")]
public class PartialScanFuzzTests
{
    [Test]
    public async Task Fuzz_HintedFrames_MatchFullScan_AcrossMixedMutations()
    {
        foreach (int seed in TestSeeds.Values(11, 23, 47))
        {
            await RunSeed(seed);
        }
    }

    private static async Task RunSeed(int seed)
    {
        var full = new Session(fullScan: true);
        var hinted = new Session(fullScan: false);
        var sessions = new[] { full, hinted };
        var rng = new Random(seed);
        int cols = 100;
        int rows = 32;
        string[] chords = ["alpha", "beta", "gamma"];

        for (int i = 0; i < 10; i++)
        {
            foreach (var s in sessions)
            {
                s.Timeline.Append(new UserBlock($"seed {seed} prompt {i} asking for a parser fix"));
                s.Timeline.Append(new AssistantMarkdownBlock($"## Answer {i}\n- alpha\n- beta\n`code` tail.\n"));
            }
        }

        var streams = new StreamingMarkdownBlock[sessions.Length];
        var tools = new ToolCallBlock[sessions.Length];
        for (int i = 0; i < sessions.Length; i++)
        {
            streams[i] = new StreamingMarkdownBlock();
            sessions[i].Timeline.Append(streams[i]);
        }

        for (int frame = 0; frame < 32; frame++)
        {
            bool broad = frame == 0;

            if (frame == 5)
            {
                cols = 126;
                rows = 34;
                broad = true;
            }
            else if (frame == 11)
            {
                cols = 100;
                rows = 30;
                broad = true;
            }
            else if (frame == 19)
            {
                cols = 126;
                rows = 28;
                broad = true;
            }

            if (frame == 2)
            {
                for (int i = 0; i < sessions.Length; i++)
                {
                    tools[i] = new ToolCallBlock(new ToolCallInfo($"t{seed}", "read", "{\"path\":\"src/app.cs\"}"));
                    sessions[i].Timeline.Append(tools[i]);
                }

                broad = true;
            }
            else if (frame == 8)
            {
                int scrollLines = 3 + rng.Next(4);
                for (int i = 0; i < sessions.Length; i++)
                {
                    sessions[i].Timeline.ScrollUp(scrollLines);
                }

                broad = true;
            }
            else if (frame == 14)
            {
                int scrollLines = 2 + rng.Next(3);
                for (int i = 0; i < sessions.Length; i++)
                {
                    sessions[i].Timeline.ScrollDown(scrollLines);
                }

                broad = true;
            }
            else if (frame == 16)
            {
                for (int i = 0; i < sessions.Length; i++)
                {
                    tools[i].State.Complete(new ToolResultBody("patched 3 lines", isError: false, TimeSpan.FromMilliseconds(12)));
                    sessions[i].Timeline.MarkDirty(tools[i]);
                }
            }

            if (frame == 4)
            {
                int dragX = 12 + rng.Next(6);
                foreach (var s in sessions)
                {
                    s.Selection.OnPress(2, 2, MouseButton.Left);
                    s.Selection.OnDrag(dragX, 7);
                }

                broad = true;
            }
            else if (frame == 7)
            {
                int dragX = 20 + rng.Next(6);
                foreach (var s in sessions)
                {
                    s.Selection.OnDrag(dragX, 9);
                }

                broad = true;
            }
            else if (frame == 10)
            {
                foreach (var s in sessions)
                {
                    _ = s.Selection.OnRelease(20, 9, cols, rows, s.Screen.PaintBuffer.Get);
                }

                broad = true;
            }

            if (frame == 6)
            {
                foreach (var s in sessions)
                {
                    s.Markup = MarkupOverlayState.Open("/shots/broken.png", "broken.png", 800, 600, scrollOffset: 0);
                }

                broad = true;
            }
            else if (frame == 13)
            {
                foreach (var s in sessions)
                {
                    s.Markup = s.Markup with
                    {
                        Model = s.Markup.Model.Add(
                            MarkupKind.Rectangle,
                            NormalizedPoint.Create(0.2, 0.2),
                            NormalizedPoint.Create(0.4, 0.4)),
                    };
                }

                broad = true;
            }
            else if (frame == 17)
            {
                foreach (var s in sessions)
                {
                    s.Markup = MarkupOverlayState.Closed;
                }

                broad = true;
            }

            if (frame == 9)
            {
                foreach (var s in sessions)
                {
                    s.Chat.Composer.Composer.Buffer.InsertText("draft ");
                }

                broad = true;
            }
            else if (frame == 18)
            {
                foreach (var s in sessions)
                {
                    s.Chat.Composer.Composer.Buffer.Clear();
                }

                broad = true;
            }

            if (!broad)
            {
                string chunk = $"stream seed {seed} line {frame} with {chords[frame % chords.Length]} and enough words to wrap\n";
                for (int i = 0; i < sessions.Length; i++)
                {
                    streams[i].Push(chunk);
                    sessions[i].Timeline.MarkDirty(streams[i]);
                }
            }

            foreach (var s in sessions)
            {
                s.Frame(cols, rows, broad);
            }

            await Assert.That(hinted.Screen.Engine.FrontMatches(hinted.Screen.Back))
                .IsTrue()
                .Because($"seed {seed} frame {frame}: hinted FRONT != BACK");
            await Assert.That(full.Screen.Engine.FrontMatches(full.Screen.Back))
                .IsTrue()
                .Because($"seed {seed} frame {frame}: full FRONT != BACK");
            await Assert.That(hinted.Backend.Text)
                .IsEqualTo(full.Backend.Text)
                .Because($"seed {seed} frame {frame}: hinted bytes diverged from full scan");
        }

        await Assert.That(hinted.Backend.Text.Length).IsGreaterThan(0);
    }

    private sealed class Session
    {
        public readonly ScreenSession Screen;
        public readonly ChatScreen Chat;
        public readonly RecordingBackend Backend;
        public readonly SelectionEngine Selection = new();
        public readonly Rect[] Fx = new Rect[VirtualizedChatTimeline.MaxFxDamage];

        private readonly bool _fullScan;
        private int _lastCols;
        private int _lastRows;

        public Session(bool fullScan)
        {
            _fullScan = fullScan;
            Backend = new RecordingBackend();
            Screen = new ScreenSession(
                new AnsiWriter(Backend, syncUpdates: true),
                100,
                32,
                null,
                ScreenSession.ScreenCapabilities.None);
            Chat = ChatScreen.Build(
                new ComposerController(),
                new StatusViewModel { Model = "kilocode/hy3", Mode = StatusBarMode.Running },
                includeSidebar: true,
                includeTabStrip: true,
                mascotMode: MascotMode.Off,
                timeProvider: new ManualTimeProvider(),
                enableEntranceFx: false);
            Chat.Composer.ShowChrome = true;
            Chat.Composer.ShowFeedback = true;
            Chat.Status.ShowChrome = true;
            Chat.Timeline.Timeline.ShowSeparators = true;
            Chat.Timeline.Timeline.ShowScrollbar = true;
            Chat.Timeline.Timeline.BudgetBytes = 64L << 20;
            _lastCols = 100;
            _lastRows = 32;
        }

        public VirtualizedChatTimeline Timeline => Chat.Timeline.Timeline;

        public MarkupOverlayState Markup { get; set; } = MarkupOverlayState.Closed;

        public void Frame(int cols, int rows, bool broad)
        {
            bool geometryChanged = cols != _lastCols || rows != _lastRows;
            if (geometryChanged)
            {
                Screen.Resize(cols, rows);
                _lastCols = cols;
                _lastRows = rows;
            }

            Chat.Tree.Solve(cols, rows);
            var tlRect = Chat.Timeline.Rect;
            _ = Timeline.PrepareFrame(tlRect.Width > 0 ? tlRect.Width : cols, Math.Max(0, tlRect.Height));
            Chat.SyncMarkup(Markup);
            Chat.SyncOverlays(new Rect(0, 0, cols, rows));

            Screen.BeginFrame();
            Chat.Tree.PaintAll(Screen.PaintBuffer);
            if (Selection.IsActive)
            {
                Selection.Paint(Screen.PaintBuffer);
            }

            bool fullScan = broad || geometryChanged || _fullScan;
            int fxCount = 0;
            if (fullScan)
            {
                _ = Timeline.ConsumeFrameDamage(Fx, out _);
            }
            else
            {
                fullScan = Timeline.ConsumeFrameDamage(Fx, out fxCount);
                if (!fullScan)
                {
                    var statusRect = Chat.Status.Rect;
                    if (statusRect.Height > 0)
                    {
                        Screen.Damage(new Rect(0, statusRect.Y, cols, statusRect.Height));
                    }

                    if (Chat.Composer.IsAnimating && Chat.Composer.Rect.Height > 0)
                    {
                        Screen.Damage(Chat.Composer.Rect);
                    }

                    for (int i = 0; i < fxCount; i++)
                    {
                        Screen.Damage(Fx[i]);
                    }

                    if (Selection.NormalizedRect(cols, rows) is { } selRect)
                    {
                        Screen.Damage(selRect);
                    }
                }
            }

            Screen.FlushFrame();
        }
    }
}
