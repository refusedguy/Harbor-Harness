using System.Text;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Storage.Jsonl;
using Harbor.Storage.Memory;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using TUnit.Assertions;
using EngineInput = Harbor.Tui.CellForge.Input;
using RenderKeyEvent = Harbor.Ui.Framework.Rendering.Input.KeyEvent;
using RenderKeyEventType = Harbor.Ui.Framework.Rendering.Input.KeyEventType;
using RenderKeyModifiers = Harbor.Ui.Framework.Rendering.Input.KeyModifiers;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Tests;

/// <summary>
/// v0.7.1 host-level UX: canonical model ids on /new, /undo with file journal
/// restore, context/queue overlays, local !shell escape and compaction pill.
/// </summary>
[NotInParallel("pty")]
public class V071CompetitorUxTests
{
    private static readonly RenderKeyEvent Esc = new(
        KeyCode.Escape, default, RenderKeyModifiers.None, RenderKeyEventType.Press, false);

    [Test]
    public async Task NewSessionCommand_StripsProviderPrefix_AndLabelsTabUniquely()
    {
        var store = new MemorySessionStore();
        using var rig = ReplTestRig.Create(sessionStore: store);
        await new NewSessionCommand().ExecuteAsync(
            new TuiCommandContext(rig.Runner, "new"), CancellationToken.None);

        Session created = rig.Runner.SessionModel;
        await Assert.That(created.ProviderId).IsEqualTo("kilocode");
        await Assert.That(created.Model).IsEqualTo("tencent/hy3:free");
        await Assert.That(rig.Screen.Sidebar!.State.Model).IsEqualTo("kilocode/tencent/hy3:free");

        SessionTab? tab = rig.Runner._replStore.State.Chat.TabStrip.Find(SessionId.Create(created.Id));
        await Assert.That(tab).IsNotNull();
        await Assert.That(tab!.Title).StartsWith(created.Id[..8], StringComparison.Ordinal);
        await Assert.That(tab.Title).Contains(Path.GetFileName(created.Directory), StringComparison.Ordinal);
    }

    [Test]
    public async Task UndoCommand_RewindsLastTurn_AndRestoresJournaledFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "harbor-undo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new MemorySessionStore();
            Session created = (await store.CreateAsync(root, "code", "test", "test-model")).Value;
            _ = await store.AppendMessageAsync(
                created.Id, TestMessages.User("first", id: "m1", sessionId: created.Id));
            _ = await store.AppendMessageAsync(
                created.Id, TestMessages.Assistant("answer one", id: "m2", sessionId: created.Id));
            _ = await store.AppendMessageAsync(
                created.Id, TestMessages.User("second", id: "m3", sessionId: created.Id));
            _ = await store.AppendMessageAsync(
                created.Id, TestMessages.Assistant("answer two", id: "m4", sessionId: created.Id));

            string note = Path.Combine(root, "note.txt");
            await File.WriteAllTextAsync(note, "original");
            string sessionRewind = Path.Combine(root, ".rewind", created.Id);
            var blobs = new RewindBlobStore(sessionRewind);
            string hash = blobs.Store("original"u8.ToArray())!;
            await File.WriteAllTextAsync(note, "agent edit");
            new RewindJournal(sessionRewind).Record(
                new FileRewindEntry("note.txt", hash, RewindOriginGuard.Capture(note)));

            using var rig = ReplTestRig.Create(sessionStore: store, session: created);
            await rig.Runner.LoadInitialHistoryAsync(CancellationToken.None);
            await new UndoCommand().ExecuteAsync(
                new TuiCommandContext(rig.Runner, "undo"), CancellationToken.None);

            var surface = await store.GetMessagesAsync(created.Id);
            await Assert.That(surface.IsSuccess).IsTrue();
            await Assert.That(surface.Value.Count).IsEqualTo(2);
            await Assert.That(surface.Value[0].Id).IsEqualTo("m1");
            await Assert.That(surface.Value[1].Id).IsEqualTo("m2");
            await Assert.That(await File.ReadAllTextAsync(note)).IsEqualTo("original");

            List<string> lines = SystemLines(rig);
            await Assert.That(lines.Any(l => l.Contains("undone 2 messages", StringComparison.Ordinal))).IsTrue();
            await Assert.That(lines.Any(l => l.Contains("Restored note.txt", StringComparison.Ordinal))).IsTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task ContextQueueAndEditorCommands_AreCatalogued_AndOverlaysToggle()
    {
        var catalog = ReplCommandCatalog.CreateDefault();
        await Assert.That(catalog.TryResolve("context", out var contextCmd)).IsTrue();
        await Assert.That(catalog.TryResolve("queue", out var queueCmd)).IsTrue();
        await Assert.That(catalog.TryResolve("editor", out _)).IsTrue();
        await Assert.That(catalog.TryResolve("undo", out _)).IsTrue();

        using var rig = ReplTestRig.Create();
        rig.Status.SetContext(4_000, 20_000);
        await contextCmd!.ExecuteAsync(
            new TuiCommandContext(rig.Runner, "context"), CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Visible).IsTrue();
        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Data.ContextTokensUsed).IsEqualTo(4_000);
        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Data.ContextWindow).IsEqualTo(20_000);
        await rig.Runner.Input.HandleKeyAsync(Esc, CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Visible).IsFalse();

        rig.Composer.EnqueueQueued("waiting");
        await queueCmd!.ExecuteAsync(
            new TuiCommandContext(rig.Runner, "queue"), CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.QueuedDock.IsOpen).IsTrue();
        await rig.Runner.Input.HandleKeyAsync(Esc, CancellationToken.None);
        await Assert.That(rig.Runner.Overlays.QueuedDock.IsOpen).IsFalse();
    }

    [Test]
    public async Task SidebarContextClick_OpensBreakdownOverlay()
    {
        using var rig = ReplTestRig.Create(cols: 140, rows: 40);
        rig.Screen.Tree.Solve(140, 40);
        var sidebar = rig.Screen.Sidebar!;
        sidebar.State = sidebar.State with
        {
            SessionTitle = "Context test",
            Model = "test/test-model",
            ContextTokens = 25_000,
            ContextWindow = 100_000,
        };
        sidebar.Paint(rig.ScreenSession.PaintBuffer);
        (int col, int row) = FindCell(rig.ScreenSession.PaintBuffer, sidebar.Rect, "ctx 25%");

        await rig.Runner.Input.HandleInputAsync(
            EngineInput.InputEvent.FromMouse(new EngineInput.MouseEvent(
                EngineInput.MouseEventType.Press,
                EngineInput.MouseButton.Left,
                col,
                row,
                EngineInput.KeyModifiers.None)),
            CancellationToken.None);

        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Visible).IsTrue();
        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Data.ContextTokensUsed).IsEqualTo(25_000);
        await Assert.That(rig.Runner.Overlays.ContextBreakdown.Overlay.Data.ContextWindow).IsEqualTo(100_000);
    }

    [Test]
    public async Task CompactionCompleted_ReplacesSystemNoticeWithPill()
    {
        using var rig = ReplTestRig.Create();
        rig.Status.SetContext(10_000, 100_000);
        rig.Bridge.AppendSystemLine("history compacted");

        rig.Runner.Lifecycle.ApplyCompactionCompleted(
            TestEvents.CompactionCompleted(tokensSaved: 4_000));

        await Assert.That(rig.Runner._timeline.Count).IsGreaterThan(0);
        await Assert.That(rig.Runner._timeline.BlockAt(rig.Runner._timeline.Count - 1))
            .IsTypeOf<CompactionPillBlock>();
        var pill = (CompactionPillBlock)rig.Runner._timeline.BlockAt(rig.Runner._timeline.Count - 1);
        await Assert.That(pill.Text).IsEqualTo("⟳ compacted 10000 → 6000 tokens");
        await Assert.That(rig.Status.ContextTokensUsed).IsEqualTo(6_000);
    }

    [Test]
    public async Task LocalShellEscape_PaintsOutput_WithoutCallingAgent()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Composer.Buffer.InsertText("!echo harbor-shell-ok");
        await rig.Runner.Pipeline.SubmitAsync(CancellationToken.None);

        await Assert.That(rig.TestAgent!.PromptCalls).IsEqualTo(0);
        List<string> lines = SystemLines(rig);
        await Assert.That(lines.Any(l => l.Contains("harbor-shell-ok", StringComparison.Ordinal))).IsTrue();
        SystemBlock block = LastSystemBlock(rig);
        await Assert.That(block.IsError).IsFalse()
            .Because("a successful local shell command is a neutral system notice, not an error card");
        await Assert.That(block.RawText()).StartsWith("! echo harbor-shell-ok", StringComparison.Ordinal);
    }

    [Test]
    public async Task LocalShellEscape_NonZeroExit_IsMarkedAsError()
    {
        using var rig = ReplTestRig.Create();
        _ = rig.Composer.Buffer.InsertText("!exit 3");
        await rig.Runner.Pipeline.SubmitAsync(CancellationToken.None);

        SystemBlock block = LastSystemBlock(rig);
        await Assert.That(block.IsError).IsTrue();
        await Assert.That(block.RawText()).Contains("exited with 3", StringComparison.Ordinal);
    }

    private static SystemBlock LastSystemBlock(ReplTestRig rig)
    {
        for (int i = rig.Runner._timeline.Count - 1; i >= 0; i--)
        {
            if (rig.Runner._timeline.BlockAt(i) is SystemBlock block)
            {
                return block;
            }
        }

        throw new InvalidOperationException("timeline has no SystemBlock");
    }

    [Test]
    public async Task ExternalEditor_FileArgumentQuotesSpaces_AndKeepsFlags()
    {
        await Assert.That(ExternalEditorScope.AppendFileArgument("nvim -f", "/tmp/a b.cs:12"))
            .IsEqualTo("nvim -f \"/tmp/a b.cs:12\"");
        await Assert.That(ExternalEditorScope.AppendFileArgument("  ", "src/App.cs:3"))
            .IsEqualTo(ExternalEditorScope.FallbackEditor + " src/App.cs:3");
    }

    private static List<string> SystemLines(ReplTestRig rig)
    {
        var lines = new List<string>();
        for (int i = 0; i < rig.Runner._timeline.Count; i++)
        {
            if (rig.Runner._timeline.BlockAt(i) is SystemBlock block)
            {
                lines.Add(block.RawText());
            }
        }

        return lines;
    }

    private static (int Col, int Row) FindCell(
        Harbor.Ui.Framework.Rendering.ScreenBuffer buffer, Rect rect, string text)
    {
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            var row = new StringBuilder();
            for (int x = rect.X; x < rect.Right; x++)
            {
                int rune = buffer.Get(x, y).Rune;
                row.Append(rune is >= 0x20 and <= 0xFFFF ? (char)rune : ' ');
            }

            int index = row.ToString().IndexOf(text, StringComparison.Ordinal);
            if (index >= 0)
            {
                return (rect.X + index, y);
            }
        }

        throw new InvalidOperationException($"'{text}' was not painted inside {rect}");
    }
}
