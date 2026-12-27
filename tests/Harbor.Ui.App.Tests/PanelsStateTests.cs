using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Ui.Framework.Diagnostics;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Harbor.Ui.App.Tests;

/// <summary>
///     ADR-088 S13: renderer-neutral panel state slice, metadata/row catalog and
///     builtin provider wiring over the shared store.
/// </summary>
public sealed class PanelsStateTests
{
    private static PanelsUiState Step(PanelsUiState state, PanelsMsg msg) => PanelsReducer.Reduce(state, msg);

    [Test]
    public async Task Reducer_CyclesFiltersAndTogglesDetails()
    {
        PanelsUiState state = PanelsUiState.Empty;
        state = Step(state, new PanelsMsg.CycleTodoFilter());
        await Assert.That(state.TodoFilter).IsEqualTo(PanelTodoFilter.Pending);
        state = Step(state, new PanelsMsg.CycleTodoFilter());
        await Assert.That(state.TodoFilter).IsEqualTo(PanelTodoFilter.Active);
        state = Step(state, new PanelsMsg.CycleTodoFilter());
        await Assert.That(state.TodoFilter).IsEqualTo(PanelTodoFilter.Done);
        state = Step(state, new PanelsMsg.CycleTodoFilter());
        await Assert.That(state.TodoFilter).IsEqualTo(PanelTodoFilter.All);

        state = Step(state, new PanelsMsg.ToggleDiagnosticsErrorsOnly());
        state = Step(state, new PanelsMsg.ToggleDiagnosticsDetails());
        await Assert.That(state.DiagnosticsErrorsOnly).IsTrue();
        await Assert.That(state.DiagnosticsDetails).IsTrue();

        state = Step(state, new PanelsMsg.CycleToolsFilter());
        await Assert.That(state.ToolsFilter).IsEqualTo(PanelToolFilter.Active);
        state = Step(state, new PanelsMsg.SetToolsDetailScroll(7));
        state = Step(state, new PanelsMsg.SetToolsDetailScroll(-3));
        await Assert.That(state.ToolsDetailScroll).IsEqualTo(0);
        state = Step(state, new PanelsMsg.ToggleToolsDetails());
        await Assert.That(state.ToolsDetails).IsTrue();

        state = Step(state, new PanelsMsg.CycleLogsFilter());
        await Assert.That(state.LogsFilter).IsEqualTo(PanelLogFilter.Information);
        state = Step(state, new PanelsMsg.SetLogsOffset(4));
        state = Step(state, new PanelsMsg.ToggleLogsDetails());
        state = Step(state, new PanelsMsg.ClearLogsView());
        await Assert.That(state.LogsOffset).IsEqualTo(0);
        await Assert.That(state.LogsDetails).IsFalse();
        await Assert.That(state.LogsFilter).IsEqualTo(PanelLogFilter.Information);

        state = Step(state, new PanelsMsg.SetDiffDetail(true, 12));
        await Assert.That(state.DiffDetailOpen).IsTrue();
        await Assert.That(state.DiffDetailScroll).IsEqualTo(12);
        state = Step(state, new PanelsMsg.TogglePrCommentsExpanded());
        await Assert.That(state.PrCommentsExpanded).IsTrue();
        state = Step(state, new PanelsMsg.SetTerminalScroll(5));
        state = Step(state, new PanelsMsg.SetTerminalScroll(-1));
        await Assert.That(state.TerminalScroll).IsEqualTo(0);
    }

    [Test]
    public async Task Store_FoldsPanelMessages_AndResetClearsSlice()
    {
        var store = HarborAppReducer.CreateStore();
        _ = store.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.CycleTodoFilter()));
        _ = store.Dispatch(new HarborAppMsg.Panels(new PanelsMsg.SetTerminalScroll(3)));

        await Assert.That(store.State.Panels.TodoFilter).IsEqualTo(PanelTodoFilter.Pending);
        await Assert.That(store.State.Panels.TerminalScroll).IsEqualTo(3);

        _ = store.Dispatch(new HarborAppMsg.Reset());
        await Assert.That(store.State.Panels).IsEqualTo(PanelsUiState.Empty);
    }

    [Test]
    public async Task TodoPanel_UsesStoreBackedFilter_WhenStoreWired()
    {
        var state = new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Lines = ImmutableArray.Create(new ChatLine(ChatRole.ToolResult, "[ ] pending\n[x] done")),
            },
        };
        var store = HarborAppReducer.CreateStore(state);
        var services = new PanelServices { Store = store };
        var panel = new HarborTodoListPanel();
        var ctx = new PanelContext(store.State, 80, 24, services);

        await Assert.That(panel.OnKey(UiKey.ForChar('f'), ctx)).IsTrue();
        await Assert.That(store.State.Panels.TodoFilter).IsEqualTo(PanelTodoFilter.Pending);
        string filtered = string.Join("\n", (IReadOnlyList<string>)panel.Build(
            new PanelContext(store.State, 80, 24, services))!);
        await Assert.That(filtered).Contains("pending");
        await Assert.That(filtered).DoesNotContain("done");
    }

    [Test]
    public async Task DiagnosticsAndLogsPanels_UseStoreBackedDetailState()
    {
        var store = HarborAppReducer.CreateStore();
        var services = new PanelServices { Store = store };
        var diagnostics = new HarborDiagnosticsPanel();
        var ctx = new PanelContext(store.State, 80, 24, services);

        await Assert.That(diagnostics.OnKey(new UiKey(UiKeyCode.Enter), ctx)).IsTrue();
        await Assert.That(store.State.Panels.DiagnosticsDetails).IsTrue();

        var logs = new HarborLogsPanel();
        var logStore = HarborAppReducer.CreateStore();
        var logServices = new PanelServices { Store = logStore, Diagnostics = new InMemoryDiagnosticsPanel() };
        var logCtx = new PanelContext(logStore.State, 80, 24, logServices);
        await Assert.That(logs.OnKey(UiKey.ForChar('f'), logCtx)).IsTrue();
        await Assert.That(logStore.State.Panels.LogsFilter).IsEqualTo(PanelLogFilter.Information);
        await Assert.That(logs.OnKey(new UiKey(UiKeyCode.Enter), logCtx)).IsTrue();
        await Assert.That(logStore.State.Panels.LogsDetails).IsTrue();
    }

    [Test]
    public async Task Metadata_RowCatalogAndArbiter_ProjectFromRegistry()
    {
        var catalog = HarborPanelCatalog.CreateDefault();
        IPanelProvider provider = catalog.Registry.Get("todo-list")!;
        PanelMetadata metadata = PanelMetadata.From(provider);
        await Assert.That(metadata.Id).IsEqualTo("todo-list");
        await Assert.That(metadata.Title).IsEqualTo("Todo List");
        await Assert.That(metadata.DefaultPlacement).IsEqualTo(TuiPanelPlacement.Right);
        await Assert.That(metadata.DefaultShortcut).IsEqualTo("Alt+2");

        var store = HarborAppReducer.CreateStore();
        _ = catalog.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.FocusPanel("todo-list"));

        IReadOnlyList<PanelRow> rows = PanelRowCatalog.Rows(catalog.Registry, store.State, UiSettings.Default);
        PanelRow todo = rows.Single(row => row.Id == "todo-list");
        await Assert.That(todo.IsOpen).IsTrue();
        await Assert.That(todo.IsFocused).IsTrue();
        await Assert.That(todo.Shortcut).IsEqualTo("Alt+2");

        await Assert.That(PanelArbiter.ResolveActive(catalog.Registry, store.State)?.Id)
            .IsEqualTo("todo-list");
    }

    [Test]
    public async Task PanelsState_ToString_DoesNotCarrySecretSentinel()
    {
        const string sentinel = "sk-PANELS-SENTINEL-DO-NOT-LEAK";
        PanelsUiState state = PanelsUiState.Empty;
        await Assert.That(state.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
        await Assert.That(PanelServices.Empty.ToString().Contains(sentinel, StringComparison.Ordinal)).IsFalse();
    }
}
