using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Capabilities;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using TUnit.Core;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.Overlays;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// v0.7.1 competitor UX: session tab identity, cursor DECTCEM ordering,
/// settings mouse actions, queue-dock actions, diff line gutter/collapse,
/// compaction pill, context modal, @-picker catalog, OSC 8 file links and
/// approval deny-with-reason.
/// </summary>
[NotInParallel("pty")]
public class V071CompetitorUxTests
{
    private sealed class MouseSettingsStore : IClientPreferencesStore
    {
        public UiSettings Value { get; private set; } = UiSettings.Default;
        public int Saves { get; private set; }

        public Result<UiSettings> Load() => Result.Success(Value);

        public Result Save(UiSettings settings)
        {
            Value = settings;
            Saves++;
            return Result.Success();
        }
    }

    [Test]
    public async Task SessionTabLabel_UsesShortIdAndWorkingFolder()
    {
        string a = SessionTabLabel.Format("abcdef0123456789", "/repo/alpha");
        string b = SessionTabLabel.Format("abcdef02fedcba98", "/repo/alpha");
        await Assert.That(a).IsEqualTo("abcdef01 · alpha");
        await Assert.That(b).IsEqualTo("abcdef02 · alpha");
        await Assert.That(a).IsNotEqualTo(b);
        await Assert.That(SessionTabLabel.Format("", "/")).IsEqualTo(string.Empty);
        await Assert.That(SessionTabLabel.Format("short", null)).IsEqualTo("short");
    }

    [Test]
    public async Task PromptBuffer_ReplaceRange_CommitsPickerPath_AndUndoes()
    {
        var buffer = new PromptBuffer();
        _ = buffer.InsertText("open @");
        EditOutcome commit = buffer.ReplaceRange(5, 1, "@src/App.cs ");
        await Assert.That(commit.Kind).IsEqualTo(EditOutcomeKind.TextAndCursor);
        await Assert.That(buffer.SnapshotText()).IsEqualTo("open @src/App.cs ");
        await Assert.That(buffer.Cursor).IsEqualTo(buffer.Length);

        _ = buffer.Undo();
        await Assert.That(buffer.SnapshotText()).IsEqualTo("open @");
        await Assert.That(buffer.ReplaceRange(99, 99, "x").Kind).IsEqualTo(EditOutcomeKind.TextAndCursor);
    }

    [Test]
    public async Task FilePickerCatalog_ParsesRgOutput_AndRelativizesRoot()
    {
        IReadOnlyList<FilePickerItem> items = FilePickerCatalog.ParseRgFiles(
            "/repo/src/App.cs\r\n/repo/README.md\n/repo/src/Core/Engine.cs\n",
            "/repo");
        await Assert.That(items.Count).IsEqualTo(3);
        await Assert.That(items[0].Path).IsEqualTo("src/App.cs");
        await Assert.That(items[1].Path).IsEqualTo("README.md");
        await Assert.That(items[2].Path).IsEqualTo("src/Core/Engine.cs");
        await Assert.That(FilePickerCatalog.ParseRgFiles("   ").Count).IsEqualTo(0);
    }

    [Test]
    public async Task FileLineLinker_AttachesOsc8Link_AndResolvesClickTarget()
    {
        var buffer = TestRender.Buffer(44, 2);
        buffer.SetText(0, 0, "see src/App.cs:12 now", CellStyle.Plain);
        buffer.SetText(0, 1, "visit https://example.com:443", CellStyle.Plain);
        var links = new HyperlinkTable(44, 2) { Enabled = true };

        int applied = FileLineLinker.Apply(buffer, links, "/repo");

        await Assert.That(applied).IsEqualTo(1);
        await Assert.That(links.UrlAt(3, 0)).IsNull();
        string url = links.UrlAt(4, 0)!;
        await Assert.That(url).EndsWith("/repo/src/App.cs#L12", StringComparison.Ordinal);
        await Assert.That(links.UrlAt(0, 1)).IsNull();
        await Assert.That(FileLineLinker.TryTargetAt(
            buffer, 8, 0, "/repo", out string fullPath, out int line)).IsTrue();
        await Assert.That(fullPath).IsEqualTo(Path.GetFullPath("/repo/src/App.cs"));
        await Assert.That(line).IsEqualTo(12);
        await Assert.That(FileLineLinker.TryTargetAt(
            buffer, 0, 0, "/repo", out _, out _)).IsFalse();
    }

    [Test]
    public async Task FilePickerOverlayLayer_ShowsFilePickerAsModal()
    {
        var picker = new FilePickerView();
        picker.Show([new FilePickerItem("src/App.cs", "1 line", PreviewLines: ["class App"])]);
        var layer = new FilePickerOverlayLayer(picker);
        layer.Sync(new Rect(0, 0, 80, 24));

        await Assert.That(layer.Id).IsEqualTo(FilePickerOverlayLayer.LayerId);
        await Assert.That(layer.Visible).IsTrue();
        await Assert.That(layer.IsModal).IsTrue();
        var buffer = TestRender.Buffer(80, 24);
        layer.Paint(buffer, new Rect(0, 0, 80, 24));
        await Assert.That(TestRender.Art(buffer)).Contains("src/App.cs");
    }

    [Test]
    public async Task ScreenSession_HardwareCursor_HidesAfterCursorShape_AndDeduplicates()
    {
        var backend = new RecordingBackend();
        var writer = new AnsiWriter(backend, syncUpdates: true);
        var session = new ScreenSession(
            writer,
            12,
            2,
            null,
            new ScreenSession.ScreenCapabilities(
                Hyperlinks: false,
                UnderlineColors: false,
                ProgramStatus: false,
                Progress: false,
                WorkingDirectory: false,
                CursorShape: true));
        session.CursorShape.Set(DecscusrCursorShape.Shape.SteadyBar);
        session.BeginFrame();
        session.HideHardwareCursor();
        session.FlushFrame();

        string first = backend.Text;
        int shapeAt = first.IndexOf("\u001B[6q", StringComparison.Ordinal);
        int hideAt = first.IndexOf("\u001B[?25l", StringComparison.Ordinal);
        await Assert.That(shapeAt).IsGreaterThanOrEqualTo(0);
        await Assert.That(hideAt).IsGreaterThan(shapeAt)
            .Because("DECTCEM reset must follow DECSCUSR so a cursor-shape change cannot re-show the hardware cursor");
        await Assert.That(session.HardwareCursorHidden).IsTrue();

        session.BeginFrame();
        session.HideHardwareCursor();
        session.FlushFrame();
        await Assert.That(CountOf(backend.Text, "\u001B[?25l")).IsEqualTo(1)
            .Because("a repeated hide is elided after the first emitted state");

        session.BeginFrame();
        session.ShowHardwareCursor();
        session.FlushFrame();
        await Assert.That(backend.Text).Contains("\u001B[?25h");
        await Assert.That(session.HardwareCursorHidden).IsFalse();

        session.BeginFrame();
        session.HideHardwareCursor();
        session.FlushFrame();
        await Assert.That(CountOf(backend.Text, "\u001B[?25l")).IsEqualTo(2);
    }

    [Test]
    public async Task SettingsWindow_MouseSelectsCategoryAndCyclesChoices()
    {
        var store = new MouseSettingsStore();
        var controller = new SettingsController(store, applyTheme: false);
        var window = new SettingsWindow(controller);
        window.Open();
        Rect viewport = new(0, 0, 100, 30);
        var buffer = TestRender.Buffer(100, 30);
        window.Paint(buffer, viewport);
        Rect box = window.ComputeBox(viewport);
        int contentX = box.X + 2;
        int contentY = box.Y + 1;

        // Appearance is the second category.
        await Assert.That(window.TryHandleMouse(contentX + 2, contentY + 2)).IsTrue();
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("Appearance");
        window.Paint(buffer, viewport);
        box = window.ComputeBox(viewport);
        contentX = box.X + 2;
        contentY = box.Y + 1;

        int rightX = box.X + 2 + 19 + 2;
        int rightW = box.Right - 2 - rightX;
        // Appearance rows: Theme header 0, theme 1.
        int themeRow = box.Y + 3 + 1;
        await Assert.That(window.TryHandleMouse(rightX + rightW - 3, themeRow)).IsTrue();
        await Assert.That(window.Editor.ThemePreview).IsEqualTo("harbor-dark");
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(0);
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.Theme).IsEqualTo("harbor-dark");
        await Assert.That(store.Saves).IsEqualTo(1);

        await Assert.That(window.TryHandleMouse(rightX + 1, themeRow)).IsTrue();
        _ = window.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(controller.Current.Theme).IsEqualTo("system");
        await Assert.That(store.Saves).IsEqualTo(2);

        // Resume working directory lives under General > Behavior.
        await Assert.That(window.TryHandleMouse(contentX + 2, contentY + 1)).IsTrue();
        await Assert.That(window.Editor.CategoryTitle).IsEqualTo("General");
        window.Paint(buffer, viewport);
        box = window.ComputeBox(viewport);
        rightX = box.X + 2 + 19 + 2;
        // General rows: Session header 0, model 1, provider 2, agent 3,
        // spacer 4, Behavior header 5, resume 6.
        await Assert.That(window.TryHandleMouse(rightX + 4, box.Y + 3 + 6)).IsTrue();
        await Assert.That(controller.Current.ResumeCwd).IsTrue();
        await Assert.That(window.TryHandleMouse(0, 0)).IsFalse();
    }

    [Test]
    public async Task QueuedPromptDock_KeysEditCancelAndInjectSelected()
    {
        var composer = new ComposerController();
        composer.EnqueueQueued("first");
        composer.EnqueueQueued("second");
        composer.EnqueueQueued("third");
        var dock = new QueuedPromptDock(composer);
        int changes = 0;
        var injected = new List<string>();
        dock.SetInjectHandler(text => injected.Add(text));
        dock.SetChangedHandler(() => changes++);
        dock.Open();

        await Assert.That(dock.HandleKey(KeyEvent.Char(new Rune('e')))).IsTrue();
        await Assert.That(composer.Buffer.SnapshotText()).IsEqualTo("third");
        await Assert.That(composer.QueuedPrompts).IsEquivalentTo(new[] { "first", "second" });
        await Assert.That(dock.SelectedIndex).IsEqualTo(1);

        await Assert.That(dock.HandleKey(KeyEvent.Simple(KeyCode.Up))).IsTrue();
        await Assert.That(dock.SelectedIndex).IsEqualTo(0);
        await Assert.That(dock.HandleKey(KeyEvent.Char(new Rune('x')))).IsTrue();
        await Assert.That(composer.QueuedPrompts).IsEquivalentTo(new[] { "second" });

        await Assert.That(dock.HandleKey(KeyEvent.Char(new Rune('i')))).IsTrue();
        await Assert.That(injected).IsEquivalentTo(new[] { "second" });
        await Assert.That(composer.QueuedCount).IsEqualTo(0);
        await Assert.That(dock.IsOpen).IsFalse();
        await Assert.That(changes).IsEqualTo(3);
    }

    [Test]
    public async Task QueuedPromptDock_InjectWithoutHandler_LeavesEntryQueued()
    {
        var composer = new ComposerController();
        composer.EnqueueQueued("only");
        var dock = new QueuedPromptDock(composer);
        dock.Open();

        bool injected = dock.InjectSelected();

        await Assert.That(injected).IsFalse();
        await Assert.That(composer.QueuedPrompts).IsEquivalentTo(new[] { "only" });
        await Assert.That(dock.IsOpen).IsTrue();
    }

    [Test]
    public async Task ToolCardTracker_ExtractsEmbeddedEditDiff_AndSynthesizesWriteDiff()
    {
        var panel = new ChatTimelinePanel("chat", 80, 20);
        var tracker = new ToolCardTracker(panel, new InlineImageAdapter(panel));
        tracker.EnsureCard("e1", "edit", TestArgs.FromJson("{\"path\":\"src/App.cs\"}"));
        ToolResult editResult = ToolResult.Success(
            "Edited src/App.cs\nDiff (context):\n@@ -1,2 +1,2 @@\n-old line\n+new line\n context");
        tracker.CompleteCard(new ToolExecutionEndEvent("e1", editResult, IsError: false));
        var editCard = (ToolCallBlock)panel.Timeline.BlockAt(0);

        await Assert.That(editCard.State.Body.Value.DiffHeader).Contains("Edited src/App.cs");
        await Assert.That(editCard.State.Body.Value.DiffText).Contains("@@ -1,2 +1,2 @@");
        await Assert.That(editCard.State.Body.Value.DiffText).Contains("-old line");
        await Assert.That(editCard.State.Body.Value.DiffText).Contains("+new line");

        tracker.EnsureCard(
            "w1",
            "write",
            TestArgs.FromJson("{\"path\":\"notes/new.txt\",\"content\":\"one\\ntwo\\n\"}"));
        tracker.CompleteCard(new ToolExecutionEndEvent(
            "w1",
            ToolResult.Success("Wrote notes/new.txt"), IsError: false));
        var writeCard = (ToolCallBlock)panel.Timeline.BlockAt(1);

        await Assert.That(writeCard.State.Body.Value.DiffText).Contains("+++ b/notes/new.txt");
        await Assert.That(writeCard.State.Body.Value.DiffText).Contains("+one");
        await Assert.That(writeCard.State.Body.Value.DiffText).Contains("+two");
        await Assert.That(writeCard.State.Body.Value.DiffHeader).Contains("Wrote notes/new.txt");
    }

    [Test]
    public async Task ToolCallBlock_ParsedDiff_PaintsGutterColorsAndHiddenCount()
    {
        var diff = new StringBuilder("--- a/f.cs\n+++ b/f.cs\n@@ -0,0 +1,10 @@\n");
        for (int i = 1; i <= 10; i++)
        {
            diff.Append("+line ").Append(i).Append('\n');
        }

        var block = new ToolCallBlock(new ToolCallInfo("d1", "edit", "f.cs"));
        block.State.Complete(new ToolResultBody(
            string.Empty, false, TimeSpan.FromMilliseconds(4), diff.ToString(), "Edited f.cs"));
        int height = block.Measure(60).MinLines;
        var buffer = TestRender.Buffer(60, height);
        block.Paint(TestRender.Ctx(buffer));
        string art = TestRender.Art(buffer);
        string[] rows = art.Split('\n');

        await Assert.That(height).IsEqualTo(1 + 1 + 6 + 1);
        await Assert.That(art).Contains("Edited f.cs");
        await Assert.That(art).Contains("... (7 hidden)");
        await Assert.That(art).Contains(new string(' ', 10) + "2 + line 1");
        await Assert.That(art).DoesNotContain("line 10");

        int plusRow = Array.FindIndex(rows, r => r.Contains("+ line 1", StringComparison.Ordinal));
        int plusX = rows[plusRow].IndexOf("line 1", StringComparison.Ordinal);
        await Assert.That(buffer.Get(plusX, plusRow).Style.Fg).IsEqualTo(ChatPalette.ToolOk.Fg);

        block.SetExpanded(true);
        string expanded = TestRender.Art(block, 60, block.Measure(60).MinLines);
        await Assert.That(expanded).Contains("line 10");
        await Assert.That(expanded).DoesNotContain("... (7 hidden)");
    }

    [Test]
    public async Task CompactionPillBlock_PaintsTokenTransition()
    {
        var pill = new CompactionPillBlock(12_000, 3_400);

        await Assert.That(pill.Text).IsEqualTo("⟳ compacted 12000 → 3400 tokens");
        await Assert.That(pill.Kind).IsEqualTo("compaction");
        await Assert.That(pill.Measure(50).MinLines).IsEqualTo(1);
        var buffer = TestRender.Buffer(50, 1);
        pill.Paint(TestRender.Ctx(buffer));
        await Assert.That(TestRender.Art(buffer)).Contains("⟳ compacted 12000 → 3400 tokens");
    }

    [Test]
    public async Task ContextBreakdownOverlay_PaintsCountsAndCloses()
    {
        var overlay = new ContextBreakdownOverlay();
        overlay.Show(new ContextBreakdownData(
            ContextTokensUsed: 2_500,
            ContextWindow: 10_000,
            TokensIn: 3_000,
            TokensOut: 500,
            CacheRead: 1_000,
            CacheWrite: 100,
            CostUsd: 0.012m,
            MessageCount: 7));

        var buffer = TestRender.Buffer(80, 24);
        overlay.Paint(buffer, new Rect(0, 0, 80, 24));
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("CONTEXT WINDOW");
        await Assert.That(art).Contains("ctx 25% · 2500 / 10000 tokens");
        await Assert.That(art).Contains("free: 7500 tokens");
        await Assert.That(art).Contains("messages: 7");
        await Assert.That(art).Contains("session cost: $0.0120");

        var layer = new ContextBreakdownLayer(overlay);
        layer.Sync(new Rect(0, 0, 80, 24));
        await Assert.That(layer.Id).IsEqualTo(ContextBreakdownLayer.LayerId);
        await Assert.That(layer.IsModal).IsTrue();
        await Assert.That(layer.Visible).IsTrue();

        await Assert.That(overlay.HandleKey(KeyEvent.Simple(KeyCode.Escape))).IsTrue();
        await Assert.That(overlay.Visible).IsFalse();
        overlay.Show(new ContextBreakdownData(CostUsd: 0m, IsCostUnpriced: true));
        var unpriced = TestRender.Buffer(80, 24);
        overlay.Paint(unpriced, new Rect(0, 0, 80, 24));
        await Assert.That(TestRender.Art(unpriced)).Contains("session cost: —");
        await Assert.That(overlay.HandleKey(KeyEvent.Char(new Rune('q')))).IsTrue();
        await Assert.That(overlay.Visible).IsFalse();
    }

    [Test]
    public async Task TableBlock_NarrowWideCells_ClipInsideWidth()
    {
        string[] lines =
        [
            "| 項目 | name |",
            "| --- | ---: |",
            "| 漢字かな | 36 |",
        ];
        bool parsed = TableBlock.TryParse(lines, 0, out TableBlock? block, out _);
        await Assert.That(parsed).IsTrue();
        foreach (int width in new[] { 6, 8, 11, 15 })
        {
            int height = block!.Measure(width).MinLines;
            var buffer = TestRender.Buffer(width, height);
            block.Paint(TestRender.Ctx(buffer));
            foreach (string row in TestRender.Art(buffer).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                await Assert.That(row.Length).IsLessThanOrEqualTo(width);
            }
        }
    }

    private static int CountOf(string text, string needle) =>
        text.Split(needle, StringSplitOptions.None).Length - 1;
}
