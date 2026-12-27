using System.Collections.Immutable;
using System.IO;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Diagnostics;
using Harbor.Ui.App.Panels;
using Harbor.Abstractions.Models;
using Microsoft.Extensions.Logging;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     CF-E-002 contract tests for the cell-native builtin panels: identity
///     (Id/Title/Placement/Size), <c>Build</c> on empty + populated + clipped +
///     dependency-free states, and <c>OnKey</c> consumption. No Spectre, no
///     filesystem fixtures — since #667 the file-tree panel reads its listing
///     from state and never touches the disk, so it has a fixture to assert
///     against for the first time.
/// </summary>
public class CellForgeBuiltinPanelsTests
{
    // #470: panels read typed dependencies, never a container.
    private static PanelContext Ctx(HarborUiState state, int width = 80, int height = 24, PanelServices? services = null) =>
        new(state, width, height, services);

    private static HarborUiStore SeededStore(string id, int size)
    {
        var store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.SeedPanels(
            ImmutableArray.Create(id),
            ImmutableDictionary<string, TuiPanelState>.Empty.Add(id, TuiPanelState.Hidden),
            ImmutableDictionary<string, int>.Empty.Add(id, size)));
        return store;
    }

    private static IPanelProvider[] AllPanels() =>
    [
        new HarborHelpPanel(),
        new HarborTodoListPanel(),
        new HarborDiffPreviewPanel(),
        new HarborFileTreePanel(),
        new HarborTokenBreakdownPanel(),
        new HarborDiagnosticsPanel(),
        new HarborLogsPanel(),
        new HarborToolsPanel(),
        new HarborTerminalPanel(),
    ];

    [Test]
    public async Task Contract_Ids_Titles_Placements_Sizes()
    {
        var help = new HarborHelpPanel();
        await Assert.That(help.Id).IsEqualTo("help");
        await Assert.That(help.Title).IsEqualTo("Help");
        await Assert.That(help.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Right);
        await Assert.That(help.DefaultSize).IsEqualTo(48);

        var todo = new HarborTodoListPanel();
        await Assert.That(todo.Id).IsEqualTo("todo-list");
        await Assert.That(todo.Title).IsEqualTo("Todo List");
        await Assert.That(todo.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Right);
        await Assert.That(todo.DefaultSize).IsEqualTo(40);

        var diff = new HarborDiffPreviewPanel();
        await Assert.That(diff.Id).IsEqualTo("diff-preview");
        await Assert.That(diff.Title).IsEqualTo("Diff Preview");
        await Assert.That(diff.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Bottom);
        await Assert.That(diff.DefaultSize).IsEqualTo(12);

        var tree = new HarborFileTreePanel();
        await Assert.That(tree.Id).IsEqualTo("file-tree");
        await Assert.That(tree.Title).IsEqualTo("File Tree");
        await Assert.That(tree.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Left);
        await Assert.That(tree.DefaultSize).IsEqualTo(32);

        var tokens = new HarborTokenBreakdownPanel();
        await Assert.That(tokens.Id).IsEqualTo("token-breakdown");
        await Assert.That(tokens.Title).IsEqualTo("Token Breakdown");
        await Assert.That(tokens.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Bottom);
        await Assert.That(tokens.DefaultSize).IsEqualTo(10);

        var diags = new HarborDiagnosticsPanel();
        await Assert.That(diags.Id).IsEqualTo("diagnostics");
        await Assert.That(diags.Title).IsEqualTo("Diagnostics");
        await Assert.That(diags.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Bottom);
        await Assert.That(diags.DefaultSize).IsEqualTo(10);

        var logs = new HarborLogsPanel();
        await Assert.That(logs.Id).IsEqualTo("logs");
        await Assert.That(logs.Title).IsEqualTo("Logs");
        await Assert.That(logs.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Bottom);
        await Assert.That(logs.DefaultSize).IsEqualTo(10);

        var tools = new HarborToolsPanel();
        await Assert.That(tools.Id).IsEqualTo("tools");
        await Assert.That(tools.Title).IsEqualTo("Tools");
        await Assert.That(tools.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Bottom);
        await Assert.That(tools.DefaultSize).IsEqualTo(10);

        var terminal = new HarborTerminalPanel();
        await Assert.That(terminal.Id).IsEqualTo("terminal");
        await Assert.That(terminal.Title).IsEqualTo("Terminal");
        await Assert.That(terminal.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Bottom);
        await Assert.That(terminal.DefaultSize).IsEqualTo(10);
    }

    [Test]
    public async Task ToolsPanel_RendersToolCallSnapshots()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                ToolCalls = [ToolCallSnapshot.Named("call-1", "bash")],
            },
        };
        string text = WidgetFixtures.Joined(new HarborToolsPanel().Build(Ctx(state)));
        await Assert.That(text).Contains("Tools (1)");
        await Assert.That(text).Contains("bash");
    }

    [Test]
    public async Task TerminalPanel_RendersLiveSessionOrIdleHint()
    {
        string idle = WidgetFixtures.Joined(new HarborTerminalPanel().Build(Ctx(new HarborUiState())));
        await Assert.That(idle).Contains("No live terminal session.");

        var session = new Harbor.Tui.CellForge.Widgets.FloatingTerminalSession();
        session.AppendOutput("hello terminal");
        string live = WidgetFixtures.Joined(
            new HarborTerminalPanel(() => session).Build(Ctx(new HarborUiState())));
        await Assert.That(live).Contains("hello terminal");
    }

    [Test]
    public async Task Build_Returns_CellRows_NotSpectreWidgets()
    {
        foreach (var panel in AllPanels())
        {
            object? widget = panel.Build(Ctx(new HarborUiState()));
            await Assert.That(widget is IReadOnlyList<string>).IsTrue();
        }
    }

    [Test]
    public async Task Clipping_TinyViewport_NullServices_NeverThrows()
    {
        foreach (var panel in AllPanels())
        {
            var rows = WidgetFixtures.Rows(panel.Build(Ctx(new HarborUiState(), width: 10, height: 3, services: null)));
            await Assert.That(rows.Count <= 3).IsTrue();
            foreach (string line in rows)
            {
                await Assert.That(line.Length <= 10).IsTrue();
            }
        }
    }

    [Test]
    public async Task Clipping_ZeroGeometry_ReturnsEmpty()
    {
        var panel = new HarborHelpPanel();
        await Assert.That(WidgetFixtures.Rows(panel.Build(Ctx(new HarborUiState(), width: 0, height: 24))).Count).IsEqualTo(0);
        await Assert.That(WidgetFixtures.Rows(panel.Build(Ctx(new HarborUiState(), width: 80, height: 0))).Count).IsEqualTo(0);
    }

    [Test]
    public async Task Todo_Empty_RendersPlaceholder()
    {
        string text = WidgetFixtures.Joined(new HarborTodoListPanel().Build(Ctx(new HarborUiState())));
        await Assert.That(text).Contains("No todos yet.");
    }

    [Test]
    public async Task Todo_WithItems_RendersSpectreParityIconsAndContent()
    {
        var state = WidgetFixtures.StateWithLines(new ChatLine(
            ChatRole.ToolResult, "[ ] Write code\n[x] Done thing\n[~] Doing other"));
        string text = WidgetFixtures.Joined(new HarborTodoListPanel().Build(Ctx(state)));
        await Assert.That(text).Contains("○");
        await Assert.That(text).Contains("Write code");
        await Assert.That(text).Contains("✓");
        await Assert.That(text).Contains("Done thing");
        await Assert.That(text).Contains("→");
        await Assert.That(text).Contains("Doing other");
        await Assert.That(text).Contains("✓ 1  → 1  ○ 1");
        await Assert.That(text).DoesNotContain("[ ]");
        await Assert.That(text).DoesNotContain("[x]");
        await Assert.That(text).DoesNotContain("[~]");
    }

    [Test]
    public async Task Todo_LongContent_TruncatedToWidth()
    {
        var state = WidgetFixtures.StateWithLines(new ChatLine(
            ChatRole.ToolResult, "[ ] " + new string('a', 60)));
        var rows = WidgetFixtures.Rows(new HarborTodoListPanel().Build(Ctx(state, width: 30, height: 24)));
        await Assert.That(string.Join("\n", rows)).Contains("…");
        foreach (string line in rows)
        {
            await Assert.That(line.Length <= 30).IsTrue();
        }
    }

    [Test]
    public async Task Diff_Empty_RendersPlaceholder()
    {
        string text = WidgetFixtures.Joined(new HarborDiffPreviewPanel().Build(Ctx(new HarborUiState())));
        await Assert.That(text).Contains("No file edits yet.");
    }

    [Test]
    public async Task Diff_WithChange_RendersIconPathStatusAndBody()
    {
        var state = WidgetFixtures.StateWithLines(
            new ChatLine(ChatRole.Tool, "→ edit {\"path\": \"src/a.cs\"}", "tc1"),
            new ChatLine(ChatRole.ToolResult, "✓ +added line\n-removed line\n context", "tc1"));
        string text = WidgetFixtures.Joined(new HarborDiffPreviewPanel().Build(Ctx(state)));
        await Assert.That(text).Contains("src/a.cs");
        await Assert.That(text).Contains("✓");
        await Assert.That(text).Contains("+added line");
    }

    [Test]
    public async Task Diff_LongPath_KeepsFileNameWithEllipsis()
    {
        const string file = "very-long-file-name.cs";
        var state = WidgetFixtures.StateWithLines(
            new ChatLine(ChatRole.Tool, "→ edit {\"path\": \"src/a/very/deep/dir/" + file + "\"}", "tc1"),
            new ChatLine(ChatRole.ToolResult, "✓ ok", "tc1"));
        string text = WidgetFixtures.Joined(new HarborDiffPreviewPanel().Build(Ctx(state, width: 40, height: 24)));
        await Assert.That(text).Contains(file);
        await Assert.That(text).Contains("…");
    }

    [Test]
    public async Task Diff_LongBodyLine_TruncatedToWidth()
    {
        var state = WidgetFixtures.StateWithLines(
            new ChatLine(ChatRole.Tool, "→ edit {\"path\": \"src/a.cs\"}", "tc1"),
            new ChatLine(ChatRole.ToolResult, "✓ " + new string('b', 100), "tc1"));
        var rows = WidgetFixtures.Rows(new HarborDiffPreviewPanel().Build(Ctx(state, width: 40, height: 24)));
        await Assert.That(string.Join("\n", rows)).Contains("…");
        foreach (string line in rows)
        {
            await Assert.That(line.Length <= 40).IsTrue();
        }
    }

    /// <summary>
    ///     Issues arrive already classified from the headless core (#674), so the
    ///     panel's fixtures seed <see cref="ChatDomainState.Diagnostics" /> rather
    ///     than pasting build-log text into the transcript. A transcript that
    ///     merely LOOKS like errors no longer produces any.
    /// </summary>
    private static DiagnosticIssue Issue(
        DiagnosticIssueSource source,
        DiagnosticIssueSeverity severity,
        string producer,
        string? filePath,
        int line,
        string message) => new(source, severity, producer, filePath, line, message);

    [Test]
    public async Task Diagnostics_Empty_RendersPlaceholder()
    {
        string text = WidgetFixtures.Joined(new HarborDiagnosticsPanel().Build(Ctx(new HarborUiState())));
        await Assert.That(text).Contains("No diagnostics reported.");
    }

    [Test]
    public async Task Diagnostics_TranscriptTextAloneProducesNothing()
    {
        // The #674 shape: a build log that every old detector regex would have
        // matched, sitting in the transcript and NOT in the core's snapshot.
        var state = WidgetFixtures.StateWithLines(
            new ChatLine(ChatRole.ToolResult, "✗ error CS0001: something broke"),
            new ChatLine(ChatRole.ToolResult, "✗ warning: deprecated API used"),
            new ChatLine(ChatRole.Error, "error MSB3021: could not copy"));

        string text = WidgetFixtures.Joined(new HarborDiagnosticsPanel().Build(Ctx(state)));

        await Assert.That(text).Contains("No diagnostics reported.")
            .Because("the panel draws what the core classified. Re-deriving it from transcript text "
                   + "is the leak #674 closed, and a panel that still does it is indistinguishable "
                   + "from one that never worked.");
    }

    [Test]
    public async Task Diagnostics_WithError_RendersCrossIconAndMessage()
    {
        var state = WidgetFixtures.StateWithDiagnostics(
            Issue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error,
                "csharp", "src/a.cs", 3, "CS0001: something broke"));
        string text = WidgetFixtures.Joined(new HarborDiagnosticsPanel().Build(Ctx(state)));
        await Assert.That(text).Contains("✗");
        await Assert.That(text).Contains("CS0001");
    }

    [Test]
    public async Task Diagnostics_WithWarning_RendersTriangleIcon()
    {
        var state = WidgetFixtures.StateWithDiagnostics(
            Issue(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Warning,
                "node", null, 0, "deprecated API used"));
        string text = WidgetFixtures.Joined(new HarborDiagnosticsPanel().Build(Ctx(state)));
        await Assert.That(text).Contains("▲");
    }

    [Test]
    public async Task Diagnostics_OnKey_JK_MovesCursor()
    {
        var state = WidgetFixtures.StateWithDiagnostics(
            Issue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error, "csharp", null, 0, "first broke"),
            Issue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error, "csharp", null, 0, "second broke"),
            Issue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error, "csharp", null, 0, "third broke"));
        var panel = new HarborDiagnosticsPanel();
        var ctx = Ctx(state);

        IReadOnlyList<string> initial = WidgetFixtures.Rows(panel.Build(ctx));
        await Assert.That(initial[2]).StartsWith("▌");

        await Assert.That(panel.OnKey(UiKey.ForChar('j'), ctx)).IsTrue();
        IReadOnlyList<string> moved = WidgetFixtures.Rows(panel.Build(ctx));
        await Assert.That(moved[2]).StartsWith(" ");
        await Assert.That(moved[3]).StartsWith("▌");
        await Assert.That(moved[3]).Contains("second broke");

        await Assert.That(panel.OnKey(UiKey.ForChar('k'), ctx)).IsTrue();
        IReadOnlyList<string> back = WidgetFixtures.Rows(panel.Build(ctx));
        await Assert.That(back[2]).StartsWith("▌");
    }

    [Test]
    public async Task Diagnostics_OnKey_CursorClampsAtEnds()
    {
        var state = WidgetFixtures.StateWithDiagnostics(
            Issue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Error, "csharp", null, 0, "only"));
        var panel = new HarborDiagnosticsPanel();
        var ctx = Ctx(state);

        await Assert.That(panel.OnKey(UiKey.ForChar('k'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('j'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('j'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('J'), ctx)).IsTrue();
        IReadOnlyList<string> rows = WidgetFixtures.Rows(panel.Build(ctx));
        await Assert.That(rows[2]).StartsWith("▌");
        await Assert.That(rows[2]).Contains("only");
    }

    [Test]
    public async Task Diagnostics_OnKey_FiltersErrorsAndExpandsDetails()
    {
        var state = WidgetFixtures.StateWithDiagnostics(
            Issue(DiagnosticIssueSource.LanguageServer, DiagnosticIssueSeverity.Warning, "node", "src/b.cs", 2, "warning text"),
            Issue(DiagnosticIssueSource.ToolOutput, DiagnosticIssueSeverity.Error, "csharp", "src/a.cs", 7, "error text"));
        var panel = new HarborDiagnosticsPanel();
        var ctx = Ctx(state, height: 24);

        await Assert.That(panel.OnKey(UiKey.ForChar('f'), ctx)).IsTrue();
        string filtered = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(filtered).Contains("error text");
        await Assert.That(filtered).DoesNotContain("warning text");

        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
        string details = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(details).Contains("tool output");
        await Assert.That(details).Contains("csharp");
    }

    [Test]
    public async Task Diagnostics_OnKey_UnknownKey_NotConsumed()
    {
        var panel = new HarborDiagnosticsPanel();
        await Assert.That(panel.OnKey(UiKey.ForChar('z'), Ctx(new HarborUiState()))).IsFalse();
    }

    [Test]
    public async Task TokenBreakdown_RendersBarsAndTotals()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Cost = new CostSnapshot(1500, 300, 0.0042m)
            }
        };
        string text = WidgetFixtures.Joined(new HarborTokenBreakdownPanel().Build(Ctx(state)));
        await Assert.That(text).Contains("Token Breakdown");
        await Assert.That(text).Contains("1.5K");
        await Assert.That(text).Contains("300");
        await Assert.That(text).Contains("$0.0042");
        await Assert.That(text).Contains("█");
    }

    [Test]
    public async Task TokenBreakdown_ZeroCost_RendersWithoutThrowing()
    {
        string text = WidgetFixtures.Joined(new HarborTokenBreakdownPanel().Build(Ctx(new HarborUiState())));
        await Assert.That(text).Contains("total");
    }

    [Test]
    public async Task Help_NullServices_RendersHotkeysSlashAndFallback()
    {
        string text = WidgetFixtures.Joined(new HarborHelpPanel().Build(Ctx(new HarborUiState(), services: null)));
        await Assert.That(text).Contains("Alt+1..9");
        await Assert.That(text).Contains("F12");
        await Assert.That(text).Contains("/model");
        await Assert.That(text).Contains("(no panels)");
    }

    [Test]
    public async Task Help_RendersEverySharedKeymapRow()
    {
        string text = WidgetFixtures.Joined(new HarborHelpPanel().Build(Ctx(new HarborUiState(), services: null)));
        foreach (HelpKeymap.Entry hotkey in HelpKeymap.Rows)
        {
            await Assert.That(text).Contains(hotkey.Gesture);
            await Assert.That(text).Contains(hotkey.Description);
        }
    }

    [Test]
    public async Task HelpKeymap_HasElevenUniqueKeys()
    {
        await Assert.That(HelpKeymap.Rows.Count).IsEqualTo(11);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (HelpKeymap.Entry hotkey in HelpKeymap.Rows)
        {
            await Assert.That(hotkey.Gesture.Length).IsGreaterThan(0);
            await Assert.That(hotkey.Description.Length).IsGreaterThan(0);
            await Assert.That(keys.Add(hotkey.Gesture)).IsTrue();
        }
    }

    [Test]
    public async Task Help_WithRegistry_ListsPanels()
    {
        var registry = new PanelRegistry();
        _ = registry.Register(new TestPanelProvider("stub-a", "Stub A", "stub"));
        var services = new PanelServices { PanelRegistry = registry };
        string text = WidgetFixtures.Joined(new HarborHelpPanel().Build(Ctx(new HarborUiState(), services: services)));
        await Assert.That(text).Contains("Stub A");
        await Assert.That(text).DoesNotContain("Stub A  Stub A");
        await Assert.That(text).DoesNotContain("(no panels)");
    }

    [Test]
    public async Task Help_PanelRows_ShowTitleOnceAndIdOnlyWhenDifferent()
    {
        var registry = new PanelRegistry();
        _ = registry.Register(new TestPanelProvider("help", "Help", "stub"));
        _ = registry.Register(new TestPanelProvider("diag-x", "Diagnostics", "stub"));
        var services = new PanelServices { PanelRegistry = registry };
        string text = WidgetFixtures.Joined(new HarborHelpPanel().Build(Ctx(new HarborUiState(), width: 80, services: services)));
        string[] rows = text.Split('\n');

        string helpRow = rows.First(row => row.Contains("Help", StringComparison.Ordinal) && !row.Contains("Harbor", StringComparison.Ordinal));
        await Assert.That(helpRow.Split("Help", StringSplitOptions.None).Length - 1).IsEqualTo(1);
        await Assert.That(helpRow.Contains("help ", StringComparison.Ordinal)).IsFalse();

        string diagRow = rows.First(row => row.Contains("Diagnostics", StringComparison.Ordinal));
        await Assert.That(diagRow).Contains("Diagnostics [diag-x]");
        await Assert.That(diagRow).Contains("closed");
    }

    [Test]
    public async Task Help_PanelRows_KeepStateAndShortcutAligned()
    {
        var registry = new PanelRegistry();
        _ = registry.Register(new TestPanelProvider("help", "Help", "stub"));
        _ = registry.Register(new TestPanelProvider("todo-list", "Todo List", "stub"));
        var store = HarborAppReducer.CreateStore(new HarborUiState
        {
            Ui = FrameworkUiState.Empty with {
                PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty
                    .Add("help", TuiPanelState.Focused)
                    .Add("todo-list", TuiPanelState.Visible),
                PanelSizes = ImmutableDictionary<string, int>.Empty
                    .Add("help", 48)
                    .Add("todo-list", 40),
                FocusedPanelId = "help"
            },
        });
        var services = new PanelServices { Store = store, PanelRegistry = registry };
        string text = WidgetFixtures.Joined(new HarborHelpPanel().Build(Ctx(store.State, width: 80, services: services)));
        string[] rows = text.Split('\n');
        string helpRow = rows.First(row => row.Contains("  Help ", StringComparison.Ordinal));
        string todoRow = rows.First(row => row.Contains("Todo List", StringComparison.Ordinal));
        await Assert.That(helpRow).Contains("*focused*");
        await Assert.That(todoRow).Contains("open");
        await Assert.That(helpRow.IndexOf("*focused*", StringComparison.Ordinal) + "*focused*".Length)
            .IsEqualTo(todoRow.IndexOf("open", StringComparison.Ordinal) + "open".Length)
            .Because("state column ends at the same cell on every row");
    }

    [Test]
    public async Task Help_OnKey_QuestionMark_DispatchesToggle()
    {
        var store = SeededStore("help", 48);
        var services = new PanelServices { Store = store };
        bool consumed = new HarborHelpPanel().OnKey(UiKey.ForChar('?'), Ctx(store.State, services: services));
        await Assert.That(consumed).IsTrue();
        await Assert.That(store.State.Ui.PanelStates["help"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task Help_OnKey_WithoutStore_StillConsumed()
    {
        bool consumed = new HarborHelpPanel().OnKey(UiKey.ForChar('?'), Ctx(new HarborUiState()));
        await Assert.That(consumed).IsTrue();
    }

    [Test]
    public async Task Help_OnKey_OtherKey_NotConsumed()
    {
        bool consumed = new HarborHelpPanel().OnKey(UiKey.ForChar('x'), Ctx(new HarborUiState()));
        await Assert.That(consumed).IsFalse();
    }

    [Test]
    public async Task Logs_NullServices_RendersFallback()
    {
        string text = WidgetFixtures.Joined(new HarborLogsPanel().Build(Ctx(new HarborUiState(), services: null)));
        await Assert.That(text).Contains("not registered");
    }

    [Test]
    public async Task Logs_EmptyBuffer_RendersPlaceholder()
    {
        var services = new PanelServices { Diagnostics = new InMemoryDiagnosticsPanel() };
        string text = WidgetFixtures.Joined(new HarborLogsPanel().Build(Ctx(new HarborUiState(), services: services)));
        await Assert.That(text).Contains("No log entries yet.");
    }

    [Test]
    public async Task Logs_WithEntries_RendersLevelCategoryAndMessage()
    {
        var diagnostics = new InMemoryDiagnosticsPanel();
        diagnostics.Log(LogLevel.Warning, "Harbor.Core.AgentLoop", "hello world");
        var services = new PanelServices { Diagnostics = diagnostics };
        string text = WidgetFixtures.Joined(new HarborLogsPanel().Build(Ctx(new HarborUiState(), services: services)));
        await Assert.That(text).Contains("WARN");
        await Assert.That(text).Contains("AgentLoop");
        await Assert.That(text).Contains("hello world");
    }

    [Test]
    public async Task Logs_RowsCarryLevelTimestampFilterAndSelectionStyles()
    {
        var diagnostics = new InMemoryDiagnosticsPanel();
        diagnostics.Log(LogLevel.Debug, "Harbor.Core.Debug", "debug body");
        diagnostics.Log(LogLevel.Information, "Harbor.Core.Info", "info body");
        diagnostics.Log(LogLevel.Warning, "Harbor.Core.Warn", "warn body");
        diagnostics.Log(LogLevel.Error, "Harbor.Core.Error", "error body");
        var panel = new HarborLogsPanel();
        var ctx = Ctx(
            new HarborUiState(),
            width: 80,
            height: 24,
            services: new PanelServices { Diagnostics = diagnostics });

        IReadOnlyList<PanelLine> rows = panel.BuildRows(ctx);
        PanelLine filter = rows.Single(r => r.Text.StartsWith("filter:", StringComparison.Ordinal));
        await Assert.That(filter.Spans).IsNotNull();
        await Assert.That(filter.Spans!.Any(s => s.Text == "DEBUG " && s.Kind == PanelLineKind.Debug)).IsTrue();
        await Assert.That(filter.Spans!.Any(s => s.Text == "INFO " && s.Kind == PanelLineKind.Success)).IsTrue();
        await Assert.That(filter.Spans!.Any(s => s.Text == "WARN " && s.Kind == PanelLineKind.Warning)).IsTrue();
        await Assert.That(filter.Spans!.Any(s => s.Text == "ERROR" && s.Kind == PanelLineKind.Error)).IsTrue();

        PanelLine debug = rows.Single(r => r.Text.Contains("debug body", StringComparison.Ordinal));
        await Assert.That(debug.Spans!.Any(s => s.Kind == PanelLineKind.Debug && s.Text == "DBUG")).IsTrue();
        await Assert.That(debug.Spans!.Any(s => s.Kind == PanelLineKind.Muted && s.Text.Length == 12)).IsTrue();
        await Assert.That(debug.Spans!.Any(s => s.Kind == PanelLineKind.Muted && s.Text == "debug body")).IsTrue();

        PanelLine info = rows.Single(r => r.Text.Contains("info body", StringComparison.Ordinal));
        await Assert.That(info.Spans!.Any(s => s.Kind == PanelLineKind.Success && s.Text == "INFO")).IsTrue();

        PanelLine selected = rows.Single(r => r.Text.Contains("error body", StringComparison.Ordinal));
        await Assert.That(selected.Kind).IsEqualTo(PanelLineKind.Selected);
        await Assert.That(selected.Spans!.Any(s => s.Kind == PanelLineKind.Error && s.Text == "error body")).IsTrue();

        ScreenBuffer buffer = TestRender.Buffer(80, 2);
        CellForgeDockPanel.PaintStyledRow(buffer, 0, 0, 80, selected);
        await Assert.That(buffer.Get(0, 0).Style.Fg).IsEqualTo(ChatPalette.Accent);
        await Assert.That(buffer.Get(0, 0).Style.Bg).IsEqualTo(ChatPalette.Surface2);
        await Assert.That(buffer.Get(2, 0).Style.Fg).IsEqualTo(ChatPalette.Muted)
            .Because("the timestamp stays muted even on the selected row");
        await Assert.That(CellForgeDockPanel.DockStyle(PanelLineKind.Debug).Fg).IsEqualTo(ChatPalette.Tool);
    }

    [Test]
    public async Task Logs_OnKey_F12_DispatchesToggle()
    {
        var store = SeededStore("logs", 10);
        var services = new PanelServices { Store = store };
        bool consumed = new HarborLogsPanel().OnKey(new UiKey(UiKeyCode.F12), Ctx(store.State, services: services));
        await Assert.That(consumed).IsTrue();
        await Assert.That(store.State.Ui.PanelStates["logs"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task Logs_OnKey_OtherKey_NotConsumed()
    {
        bool consumed = new HarborLogsPanel().OnKey(UiKey.ForChar('x'), Ctx(new HarborUiState()));
        await Assert.That(consumed).IsFalse();
    }

    [Test]
    public async Task TokenBreakdown_OnKey_NeverConsumes()
    {
        var panel = new HarborTokenBreakdownPanel();
        await Assert.That(panel.OnKey(UiKey.ForChar('j'), Ctx(new HarborUiState()))).IsFalse();
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), Ctx(new HarborUiState()))).IsFalse();
    }

    [Test]
    public async Task Todo_OnKey_MovesCursorAndFilters()
    {
        var state = WidgetFixtures.StateWithLines(new ChatLine(
            ChatRole.ToolResult, "[ ] Write code\n[x] Done thing\n[~] Doing other"));
        var panel = new HarborTodoListPanel();
        var ctx = Ctx(state, height: 24);

        await Assert.That(panel.OnKey(UiKey.ForChar('j'), ctx)).IsTrue();
        string moved = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(moved).Contains("▌ ✓  Done thing");

        await Assert.That(panel.OnKey(UiKey.ForChar('f'), ctx)).IsTrue();
        string filtered = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(filtered).Contains("Write code");
        await Assert.That(filtered).DoesNotContain("Done thing");
        await Assert.That(filtered).Contains("filter:pending");
    }

    [Test]
    public async Task Diff_OnKey_EnterOpensScrollableDetailAndEscReturns()
    {
        string body = "✓ +line-1\n+line-2\n+line-3\n+line-4\n+line-5\n+line-6";
        var state = WidgetFixtures.StateWithLines(
            new ChatLine(ChatRole.Tool, "→ edit {\"path\": \"src/a.cs\"}", "tc1"),
            new ChatLine(ChatRole.ToolResult, body, "tc1"));
        var panel = new HarborDiffPreviewPanel();
        var ctx = Ctx(state, width: 80, height: 12);

        string list = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(list).DoesNotContain("line-6");

        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
        string detail = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(detail).Contains("change 1/1");
        await Assert.That(detail).Contains("line-6");

        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Escape), ctx)).IsTrue();
        string back = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(back).Contains("Diff Preview (1 recent change(s)");
    }

    [Test]
    public async Task Logs_OnKey_ScrollsFiltersClearsAndExpands()
    {
        var diagnostics = new InMemoryDiagnosticsPanel();
        diagnostics.Log(LogLevel.Information, "Harbor.Core.First", "first message");
        diagnostics.Log(LogLevel.Warning, "Harbor.Core.Second", "second message");
        diagnostics.Log(LogLevel.Error, "Harbor.Core.Third", "third message");
        var panel = new HarborLogsPanel();
        var ctx = Ctx(new HarborUiState(), services: new PanelServices { Diagnostics = diagnostics });

        await Assert.That(panel.OnKey(UiKey.ForChar('k'), ctx)).IsTrue();
        string older = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(older).Contains("offset:1");

        await Assert.That(panel.OnKey(UiKey.ForChar('f'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('f'), ctx)).IsTrue();
        string warnOnly = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(warnOnly).Contains("second message");
        await Assert.That(warnOnly).Contains("third message");
        await Assert.That(warnOnly).DoesNotContain("first message");

        await Assert.That(panel.OnKey(UiKey.ForChar('c'), ctx)).IsTrue();
        string cleared = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(cleared).Contains("No log entries yet.");
    }

    [Test]
    public async Task Tools_OnKey_SelectsFiltersAndShowsDetails()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                ToolCalls =
                [
                    new ToolCallSnapshot("c1", "read", "R", "{\"path\":\"a.cs\"}", ToolCallState.Success, "ok body", false),
                    new ToolCallSnapshot("c2", "bash", "B", "{\"cmd\":\"ls\"}", ToolCallState.Error, "boom", false),
                ],
            },
        };
        var panel = new HarborToolsPanel();
        var ctx = Ctx(state, width: 80, height: 20);

        await Assert.That(panel.OnKey(UiKey.ForChar('j'), ctx)).IsTrue();
        string selected = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(selected).Contains("▌ B bash  error");

        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
        string detail = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(detail).Contains("ARGS");
        await Assert.That(detail).Contains("boom");

        await Assert.That(panel.OnKey(UiKey.ForChar('f'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('f'), ctx)).IsTrue();
        string errorsOnly = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(errorsOnly).Contains("filter:errors");
        await Assert.That(errorsOnly).DoesNotContain("read");
    }

    [Test]
    public async Task Terminal_OnKey_ScrollsBackThroughScrollback()
    {
        var session = new Harbor.Tui.CellForge.Widgets.FloatingTerminalSession();
        for (int i = 1; i <= 30; i++)
        {
            session.AppendOutput("output-" + i);
        }

        var panel = new HarborTerminalPanel(() => session);
        var ctx = Ctx(new HarborUiState(), width: 80, height: 8);

        string tail = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(tail).Contains("output-30");

        await Assert.That(panel.OnKey(UiKey.ForChar('k'), ctx)).IsTrue();
        string older = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(older).Contains("line(s) below");
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.End), ctx)).IsTrue();
        string back = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(back).DoesNotContain("line(s) below");
    }

    [Test]
    public async Task FileTree_OnKey_EnterOnFile_AttachesPathInsteadOfSubmitting()
    {
        const string dir = "/workspace";
        var snapshot = FileTreeSnapshot.Completed(
            dir,
            [new FileTreeEntry("alpha.txt", dir + "/alpha.txt", false, false)]);
        var store = HarborAppReducer.CreateStore(new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", dir),
                FileTrees = ImmutableDictionary<string, FileTreeSnapshot>.Empty.Add("file-tree", snapshot)
            },
        });
        var panel = new HarborFileTreePanel();
        var ctx = Ctx(store.State, services: new PanelServices { Store = store });

        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
        await Assert.That(store.State.Workspace.Input.Text).Contains("@/workspace/alpha.txt");
        await Assert.That(store.State.Chat.Lines.Length).IsEqualTo(0);
    }

    [Test]
    public async Task Help_OnKey_EnterOpensSelectedPanelAndPrefillsSlash()
    {
        var registry = new PanelRegistry();
        _ = registry.Register(new TestPanelProvider("stub-a", "Stub A", "stub"));
        var store = HarborAppReducer.CreateStore();
        store.Dispatch(new HarborAppMsg.SeedPanels(
            ImmutableArray.Create("stub-a", "help"),
            ImmutableDictionary<string, TuiPanelState>.Empty
                .Add("stub-a", TuiPanelState.Hidden)
                .Add("help", TuiPanelState.Focused),
            ImmutableDictionary<string, int>.Empty
                .Add("stub-a", 32)
                .Add("help", 48)));
        var services = new PanelServices { Store = store, PanelRegistry = registry };
        var panel = new HarborHelpPanel();
        var ctx = Ctx(store.State, services: services);

        // First selectable action is the one listed panel.
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
        await Assert.That(store.State.Ui.PanelStates["stub-a"]).IsEqualTo(TuiPanelState.Focused);

        // Walk to the end of the action list: the last slash command.
        for (int i = 0; i < 60; i++)
        {
            _ = panel.OnKey(new UiKey(UiKeyCode.Down), ctx);
        }

        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
        await Assert.That(store.State.Workspace.Input.Text).StartsWith("/");
    }

    [Test]
    public async Task FileTree_Build_RendersHeader()
    {
        string text = WidgetFixtures.Joined(new HarborFileTreePanel().Build(Ctx(new HarborUiState())));
        await Assert.That(text).Contains("File Tree");
    }

    [Test]
    public async Task FileTree_OnKey_NavigationKeys_Consumed()
    {
        var panel = new HarborFileTreePanel();
        var ctx = Ctx(new HarborUiState());
        await Assert.That(panel.OnKey(UiKey.ForChar('j'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('k'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('h'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('r'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
    }

    [Test]
    public async Task FileTree_OnKey_UnknownKey_NotConsumed()
    {
        bool consumed = new HarborFileTreePanel().OnKey(UiKey.ForChar('z'), Ctx(new HarborUiState()));
        await Assert.That(consumed).IsFalse();
    }

    [Test]
    public async Task FileTree_BuildAfterNavigationKeys_StaysConsistent()
    {
        var panel = new HarborFileTreePanel();
        var ctx = Ctx(new HarborUiState());
        _ = panel.OnKey(UiKey.ForChar('j'), ctx);
        _ = panel.OnKey(UiKey.ForChar('k'), ctx);
        string text = WidgetFixtures.Joined(panel.Build(ctx));
        await Assert.That(text).Contains("File Tree");
    }

    // ── #667: the panel is now a pure reader of state ─────────────────────
    //
    // Before this issue the panel listed the real working directory from Build.
    // There was no fixture to assert against, because there was nothing to
    // assert: the only observable was "it did not crash". These tests give the
    // panel an observable — the state it renders — and pin the one thing that
    // must be true of a view with a demand signal: the signal is a REQUEST, and
    // what gets drawn comes from the store and nowhere else.

    [Test]
    public async Task FileTree_RendersEntriesFromState_NotFromDisk()
    {
        // A directory name that cannot exist on any test machine, so if the panel
        // were still reading the disk this row could not appear.
        var snapshot = FileTreeSnapshot.Completed(
            "/nowhere/loaded-from-state",
            [new FileTreeEntry("alpha.txt", "/nowhere/loaded-from-state/alpha.txt", false, false)]);

        var state = new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", "/nowhere/loaded-from-state"),
                FileTrees = ImmutableDictionary<string, FileTreeSnapshot>.Empty.Add("file-tree", snapshot)
            },
        };

        string text = WidgetFixtures.Joined(new HarborFileTreePanel().Build(Ctx(state)));
        await Assert.That(text).Contains("alpha.txt");
    }

    [Test]
    public async Task FileTree_AsksTheLoader_AndRendersNothingUntilItAnswers()
    {
        var loader = new RecordingLoader();
        var store = HarborAppReducer.CreateStore();
        string dir = Path.Combine(Path.GetTempPath(), "harbor-667-no-such-dir");
        var state = new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", dir)
            },
        };

        string text = WidgetFixtures.Joined(new HarborFileTreePanel().Build(
            Ctx(state, services: new PanelServices { Store = store, PanelData = loader })));

        await Assert.That(loader.Requests.Count).IsEqualTo(1);
        await Assert.That(loader.Requests[0].PanelId).IsEqualTo("file-tree");
        await Assert.That(loader.Requests[0].Directory).IsEqualTo(dir);
        await Assert.That(text).Contains("File Tree")
            .Because("the panel must still draw its frame; an unloaded tree is a state, not a blank");
    }

    [Test]
    public async Task FileTree_WithoutALoader_DegradesInsteadOfReadingTheDisk()
    {
        // No IFileTreeLoader in the bag: the panel must still render, and must
        // not have quietly become a filesystem reader again.
        var store = HarborAppReducer.CreateStore();
        string text = WidgetFixtures.Joined(new HarborFileTreePanel().Build(
            Ctx(new HarborUiState(), services: new PanelServices { Store = store })));
        await Assert.That(text).Contains("File Tree");
    }

    [Test]
    public async Task FileTree_Build_DoesNotRaiseOnAStoreWithNoLoader()
    {
        // The degraded path has no loader to call, so nothing about the request
        // branch may dereference null. Two frames, to be sure it is stable and
        // not just survivable once.
        var panel = new HarborFileTreePanel();
        var store = HarborAppReducer.CreateStore();
        var services = new PanelServices { Store = store };
        _ = WidgetFixtures.Joined(panel.Build(Ctx(new HarborUiState(), services: services)));
        string second = WidgetFixtures.Joined(panel.Build(Ctx(store.State, services: services)));
        await Assert.That(second).Contains("File Tree");
    }

    [Test]
    public async Task FileTree_Refresh_InvalidatesTheListing()
    {
        // `r` used to clear a private cache field. It now clears STATE, so the
        // reload is observable: the snapshot is gone and the next frame asks
        // again.
        var store = HarborAppReducer.CreateStore();
        string dir = Path.Combine(Path.GetTempPath(), "harbor-667-refresh");
        var state = new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", dir),
                FileTrees = ImmutableDictionary<string, FileTreeSnapshot>.Empty.Add(
                    "file-tree",
                    FileTreeSnapshot.Completed(dir, [new FileTreeEntry("x", dir + "/x", false, false)]))
            },
        };

        var services = new PanelServices { Store = store, PanelData = new RecordingLoader() };
        var panel = new HarborFileTreePanel();
        var ctx = Ctx(state, services: services);

        await Assert.That(WidgetFixtures.Joined(panel.Build(ctx))).Contains("x");

        await Assert.That(panel.OnKey(UiKey.ForChar('r'), ctx)).IsTrue();

        await Assert.That(store.State.Workspace.FileTreeFor("file-tree", dir).Status).IsEqualTo(AsyncStatus.Idle)
            .Because("`r` must drop the listing so the next demand re-loads; a refresh "
                   + "that left the old rows in state would be a no-op with a keypress attached");
    }

    [Test]
    public async Task FileTree_Enter_TogglesInPlaceExpansionFromState()
    {
        // #1487: Enter no longer descends. It flips expansion state in the store
        // and leaves PanelDirs alone, so the current directory is untouched.
        var store = HarborAppReducer.CreateStore();
        string dir = Path.Combine(Path.GetTempPath(), "harbor-667-descend");
        string child = Path.Combine(dir, "child");
        var state = new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", dir),
                FileTrees = ImmutableDictionary<string, FileTreeSnapshot>.Empty.Add(
                    "file-tree",
                    FileTreeSnapshot.Completed(dir, [new FileTreeEntry("child", child, true, false)]))
            },
        };

        var panel = new HarborFileTreePanel();
        var services = new PanelServices { Store = store };
        bool consumed = panel.OnKey(new UiKey(UiKeyCode.Enter), Ctx(state, services: services));

        await Assert.That(consumed).IsTrue();
        await Assert.That(store.State.Workspace.IsFileTreeNodeExpanded("file-tree", child)).IsTrue()
            .Because("Enter must open the directory node in place");
        await Assert.That(store.State.Workspace.PanelDirs.ContainsKey("file-tree")).IsFalse()
            .Because("in-place expansion must not dispatch a directory change");

        // A second Enter on the same node collapses it again. Rebuild the visible
        // state from the fixture (the store itself never held the listing) but with
        // the expansion set the first dispatch produced.
        var expandedState = store.State;
        var secondState = state with
        {
            Workspace = state.Workspace with { PanelExpandedDirs = expandedState.Workspace.PanelExpandedDirs }
        };
        _ = panel.OnKey(new UiKey(UiKeyCode.Enter), Ctx(secondState, services: services));
        await Assert.That(store.State.Workspace.IsFileTreeNodeExpanded("file-tree", child)).IsFalse();
    }

    [Test]
    public async Task FileTree_Enter_OnUnexpandedDirectory_InvalidatesListingForLazyChildren()
    {
        string dir = Path.Combine(Path.GetTempPath(), "harbor-667-lazy");
        string child = Path.Combine(dir, "src");
        var store = HarborAppReducer.CreateStore();
        store.Dispatch(new HarborAppMsg.SetPanelDirectory("file-tree", dir));
        store.Dispatch(new HarborAppMsg.SetFileTreeLoaded(
            "file-tree",
            dir,
            [new FileTreeEntry("src", child, true, false)]));

        var panel = new HarborFileTreePanel();
        var services = new PanelServices { Store = store, PanelData = new RecordingLoader() };
        var ctx = Ctx(store.State, services: services);
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();

        await Assert.That(store.State.Workspace.IsFileTreeNodeExpanded("file-tree", child)).IsTrue();
        await Assert.That(store.State.Workspace.FileTreeFor("file-tree", dir).Status).IsEqualTo(AsyncStatus.Idle)
            .Because("the expanded directory's children are fetched by the next loader demand");
    }

    [Test]
    public async Task FileTree_ExpandedChildRows_ShowGuides_AndSurviveRefresh()
    {
        // Golden frame of a three-level tree (#1487): the open nodes' loaded
        // children are visible with box-drawing guides, and `r` invalidates only
        // the listing, never the expansion set.
        const string root = "/tree";
        string leaf = root + "/a/a1/leaf.txt";
        var a1 = new FileTreeEntry("a1", root + "/a/a1", true, false,
            [new FileTreeEntry("leaf.txt", leaf, false, false)]);
        var a = new FileTreeEntry("a", root + "/a", true, false,
            [a1, new FileTreeEntry("b.txt", root + "/a/b.txt", false, false)]);
        var snapshot = FileTreeSnapshot.Completed(root, [a, new FileTreeEntry("c.txt", root + "/c.txt", false, false)]);

        var store = HarborAppReducer.CreateStore();
        store.Dispatch(new HarborAppMsg.ToggleFileTreeExpansion("file-tree", root + "/a"));
        store.Dispatch(new HarborAppMsg.ToggleFileTreeExpansion("file-tree", root + "/a/a1"));

        var state = new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", root),
                FileTrees = ImmutableDictionary<string, FileTreeSnapshot>.Empty.Add("file-tree", snapshot),
                PanelExpandedDirs = store.State.Workspace.PanelExpandedDirs
            },
        };

        string text = WidgetFixtures.Joined(new HarborFileTreePanel().Build(Ctx(state)));
        await Assert.That(text).Contains("├── a1");
        await Assert.That(text).Contains("└── b.txt");
        await Assert.That(text).Contains("│   └── leaf.txt");

        _ = new HarborFileTreePanel().OnKey(UiKey.ForChar('r'), Ctx(state, services: new PanelServices { Store = store }));
        await Assert.That(store.State.Workspace.IsFileTreeNodeExpanded("file-tree", root + "/a")).IsTrue()
            .Because("refresh invalidates the listing, not which nodes the user opened");
    }

    [Test]
    public async Task FileTree_LongNames_AreCutWithEllipsis()
    {
        string longName = new string('x', 120);
        var snapshot = FileTreeSnapshot.Completed(
            "/long",
            [new FileTreeEntry(longName, "/long/" + longName, false, false)]);
        var state = new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", "/long"),
                FileTrees = ImmutableDictionary<string, FileTreeSnapshot>.Empty.Add("file-tree", snapshot)
            },
        };

        string text = WidgetFixtures.Joined(new HarborFileTreePanel().Build(Ctx(state, width: 30)));
        await Assert.That(text).DoesNotContain(longName);
        await Assert.That(text).Contains("…");
    }

    [Test]
    public async Task FileTree_IgnoresASnapshotForADirectoryThePanelLeft()
    {
        // The staleness guard, seen from the panel: state holds a perfectly good
        // listing for a directory the panel is no longer pointed at, and none for
        // the one it is. The panel must render the current directory as
        // unloaded, not the stale entries.
        var state = new HarborUiState
        {
            Ui = new FrameworkUiState(),
            Workspace = new HarborWorkspaceState {
                PanelDirs = ImmutableDictionary<string, string>.Empty.Add("file-tree", "/nowhere/current"),
                FileTrees = ImmutableDictionary<string, FileTreeSnapshot>.Empty.Add(
                    "file-tree",
                    FileTreeSnapshot.Completed(
                        "/nowhere/stale",
                        [new FileTreeEntry("ghost.txt", "/nowhere/stale/ghost.txt", false, false)]))
            },
        };

        string text = WidgetFixtures.Joined(new HarborFileTreePanel().Build(Ctx(state)));
        await Assert.That(text).DoesNotContain("ghost.txt");
    }

    private sealed class RecordingLoader : IPanelDataGateway
    {
        public List<(string PanelId, string Directory)> Requests { get; } = [];

        public List<string> Cancels { get; } = [];

        public int InFlightCount => 0;

        public Task<CSharpFunctionalExtensions.Result<Harbor.Ipc.PanelDataResult>> QueryPanelDataAsync(
            Harbor.Ipc.PanelDataQuery query, CancellationToken ct = default) =>
            Harbor.Ipc.HarborClientErrors.UnsupportedAsync<Harbor.Ipc.PanelDataResult>(nameof(QueryPanelDataAsync));

        public void RequestFileTree(string panelId, string directory, HarborUiStore? store) =>
            Requests.Add((panelId, directory));

        public void CancelPanelLoad(string panelId) => Cancels.Add(panelId);
    }
}
