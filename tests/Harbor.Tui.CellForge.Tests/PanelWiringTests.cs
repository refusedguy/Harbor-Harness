using System.Collections.Immutable;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Panels;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Abstractions.Models;
using Microsoft.Extensions.Logging.Abstractions;

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.State;
using Harbor.Ui.Framework.Panels;
namespace Harbor.Tui.CellForge.Tests;

/// <summary>
/// CF-E-002 wiring (TOP-1 #27): the renderer owns a <see cref="CellForgePanelRegistry"/>
/// with the 10 cell-native builtins in Spectre slot order,
/// <c>InitializeAsync</c> seeds them into <see cref="HarborUiState"/>,
/// <see cref="ChatScreenPanelDock"/> draws visible panels through
/// <see cref="CellForgePanelAdapter"/> into <see cref="LayoutTree"/> dock regions
/// (or the bottom-stack fallback), and focused-panel keys route to <c>OnKey</c>.
/// </summary>
public class PanelWiringTests
{
    private static readonly string[] ExpectedOrder =
    [
        "help",
        "todo-list",
        "diff-preview",
        "file-tree",
        "token-breakdown",
        "diagnostics",
        "logs",
        "subagents",
        "tools",
        "terminal",
    ];

    private static CellForgeTuiRenderer Create(RecordingBackend backend) =>
        new(NullLogger<CellForgeTuiRenderer>.Instance, backend);

    private static CellForgeDockPanel FindDock(ChatScreen screen, string id)
    {
        foreach (var panel in screen.Tree.Panels)
        {
            if (panel is CellForgeDockPanel dock && dock.Id == id)
            {
                return dock;
            }
        }

        throw new InvalidOperationException($"dock leaf '{id}' not attached");
    }

    [Test]
    public async Task Registry_Has_Builtins_In_Spectre_Slot_Order()
    {
        var backend = new RecordingBackend();
        using var renderer = Create(backend);

        var all = renderer.Panels.Registry.All;
        await Assert.That(all.Count).IsEqualTo(ExpectedOrder.Length);
        for (int i = 0; i < ExpectedOrder.Length; i++)
        {
            await Assert.That(all[i].Id).IsEqualTo(ExpectedOrder[i]);
        }
    }

    [Test]
    public async Task InitializeAsync_Seeds_Panels_Hidden_With_Default_Sizes()
    {
        var backend = new RecordingBackend();
        using var renderer = Create(backend);
        await renderer.InitializeAsync();

        var state = renderer.Store.State;
        await Assert.That(state.Ui.PanelOrder.Length).IsEqualTo(ExpectedOrder.Length);
        for (int i = 0; i < ExpectedOrder.Length; i++)
        {
            await Assert.That(state.Ui.PanelOrder[i]).IsEqualTo(ExpectedOrder[i]);
        }

        foreach (string id in ExpectedOrder)
        {
            var provider = renderer.Panels.Registry.Get(id);
            await Assert.That(provider).IsNotNull();
            await Assert.That(state.Workspace.PanelStates[id]).IsEqualTo(TuiPanelState.Hidden);
            await Assert.That(state.Ui.PanelSizes[id]).IsEqualTo(provider!.DefaultSize);
        }
    }

    [Test]
    public async Task EnsureSeeded_WithEnabledFilter_OmitsDisabledAndPreservesLiveState()
    {
        var backend = new RecordingBackend();
        using var renderer = Create(backend);
        await renderer.InitializeAsync();
        _ = renderer.Store.Dispatch(new HarborAppMsg.FocusPanel("logs"));
        await Assert.That(renderer.Store.State.Workspace.PanelStates["logs"]).IsEqualTo(TuiPanelState.Focused);

        var enabled = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in renderer.Panels.Registry.All)
        {
            if (provider.Id is not ("logs" or "tools"))
            {
                enabled.Add(provider.Id);
            }
        }

        _ = renderer.Panels.EnsureSeeded(renderer.Store, enabled);
        await Assert.That(renderer.Store.State.Workspace.PanelStates.ContainsKey("logs")).IsFalse();
        await Assert.That(renderer.Store.State.Workspace.PanelStates.ContainsKey("tools")).IsFalse();
        await Assert.That(renderer.Store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Hidden);

        var enabledWithLogs = new HashSet<string>(enabled, StringComparer.Ordinal) { "logs" };
        _ = renderer.Panels.EnsureSeeded(renderer.Store, enabledWithLogs);
        await Assert.That(renderer.Store.State.Workspace.PanelStates.ContainsKey("tools")).IsFalse();
        await Assert.That(renderer.Store.State.Workspace.PanelStates.ContainsKey("logs")).IsTrue();
        await Assert.That(renderer.Store.State.Workspace.PanelStates["logs"]).IsEqualTo(TuiPanelState.Hidden);

        // A live state survives a re-seed while its id stays enabled.
        _ = renderer.Store.Dispatch(new HarborAppMsg.FocusPanel("help"));
        _ = renderer.Panels.EnsureSeeded(renderer.Store, enabledWithLogs);
        await Assert.That(renderer.Store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Focused);
    }

    [Test]
    public async Task TogglePanel_Flips_Seeded_Visibility()
    {
        var backend = new RecordingBackend();
        using var renderer = Create(backend);
        await renderer.InitializeAsync();

        _ = renderer.Store.Dispatch(new HarborAppMsg.TogglePanel("help"));
        await Assert.That(renderer.Store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Visible);

        _ = renderer.Store.Dispatch(new HarborAppMsg.TogglePanel("help"));
        await Assert.That(renderer.Store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task AttachPanels_BottomDock_Paints_RenderToRows_Rows_In_Frame()
    {
        var backend = new RecordingBackend();
        using var renderer = Create(backend);
        await renderer.InitializeAsync();

        _ = renderer.Store.Dispatch(new HarborAppMsg.TogglePanel("token-breakdown"));

        var screen = ScreenFixtures.BuildScreen();
        await Assert.That(ChatScreenPanelDock.HasDocks(screen)).IsFalse();

        ChatScreenPanelDock.AttachPanels(
            screen, renderer.Panels.Registry, renderer.Store.State,
            services: null, viewportWidth: 100, viewportHeight: 40);

        await Assert.That(ChatScreenPanelDock.HasDocks(screen)).IsTrue();
        var dock = FindDock(screen, CellForgeDockPanel.BottomId);
        await Assert.That(dock.Providers.Count).IsEqualTo(1);

        var buffer = TestRender.Buffer(100, 40);
        ScreenFixtures.PaintAll(screen, buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Token Breakdown");
    }

    [Test]
    public async Task AttachPanels_RightDock_Paints_Side_Panel_Rows()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeTodoListPanel());
        var store = HarborAppReducer.CreateStore(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Lines = ImmutableArray.Create(new ChatLine(ChatRole.ToolResult, "[ ] Write code"))
            }
        });
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("todo-list"));

        var screen = ScreenFixtures.BuildScreen();
        ChatScreenPanelDock.AttachPanels(
            screen, owner.Registry, store.State,
            services: null, viewportWidth: 100, viewportHeight: 40);

        var dock = FindDock(screen, CellForgeDockPanel.RightId);
        await Assert.That(dock.Providers.Count).IsEqualTo(1);

        var buffer = TestRender.Buffer(100, 40);
        ScreenFixtures.PaintAll(screen, buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("Todo List");
    }

    [Test]
    public async Task UpdatePanels_Refreshes_Leaf_Without_Tree_Surgery()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeTokenBreakdownPanel());
        var store = HarborAppReducer.CreateStore(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Cost = new CostSnapshot(1500, 300, 0.0042m)
            }
        });
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("token-breakdown"));

        var screen = ScreenFixtures.BuildScreen();
        ChatScreenPanelDock.AttachPanels(
            screen, owner.Registry, store.State,
            services: null, viewportWidth: 100, viewportHeight: 40);

        var buffer = TestRender.Buffer(100, 40);
        ScreenFixtures.PaintAll(screen, buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("1.5K");

        // A fresh snapshot (same visible set, new numbers) refreshes the leaf
        // payload in place — no re-attach, no tree surgery — and repaints.
        var next = store.State with { Chat = store.State.Chat with { Cost = new CostSnapshot(2500, 100, 0.01m) } };
        ChatScreenPanelDock.UpdatePanels(screen, owner.Registry, next, services: null);

        var after = TestRender.Buffer(100, 40);
        ScreenFixtures.PaintAll(screen, after);
        string art = TestRender.Art(after);
        await Assert.That(art).Contains("2.5K");
        await Assert.That(art).DoesNotContain("1.5K");
    }

    [Test]
    public async Task UpdatePanels_EmptyProviderSet_ClearsStaleDockPixels()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeTokenBreakdownPanel());
        var store = HarborAppReducer.CreateStore(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Cost = new CostSnapshot(1500, 300, 0.0042m)
            }
        });
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("token-breakdown"));

        var screen = ScreenFixtures.BuildScreen();
        ChatScreenPanelDock.AttachPanels(
            screen, owner.Registry, store.State,
            services: null, viewportWidth: 100, viewportHeight: 40);
        var buffer = TestRender.Buffer(100, 40);
        ScreenFixtures.PaintAll(screen, buffer);
        await Assert.That(TestRender.Art(buffer)).Contains("Token Breakdown");

        HarborUiState hidden = store.State with
        {
            Ui = store.State.Ui with
            {
                FocusedPanelId = null,
            },
            Workspace = store.State.Workspace with
            {
                PanelStates = store.State.Workspace.PanelStates.SetItem("token-breakdown", TuiPanelState.Hidden),
            },
        };
        ChatScreenPanelDock.UpdatePanels(screen, owner.Registry, hidden, services: null);

        var after = TestRender.Buffer(100, 40);
        ScreenFixtures.PaintAll(screen, after);
        await Assert.That(TestRender.Art(after)).DoesNotContain("Token Breakdown");
    }

    [Test]
    public async Task RouteKey_Help_QuestionMark_Toggles_Panel()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeHelpPanel());
        var store = HarborAppReducer.CreateStore();
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("help"));
        _ = store.Dispatch(new HarborAppMsg.FocusPanel("help"));
        var services = new PanelServices { Store = store };

        bool consumed = ChatScreenPanelDock.RoutePanelKey(
            owner.Registry, store.State, UiKey.ForChar('?'), services);

        await Assert.That(consumed).IsTrue();
        await Assert.That(store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task RouteKey_Logs_F12_Toggles_Panel()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeLogsPanel());
        var store = HarborAppReducer.CreateStore();
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("logs"));
        _ = store.Dispatch(new HarborAppMsg.FocusPanel("logs"));
        var services = new PanelServices { Store = store };

        bool consumed = ChatScreenPanelDock.RoutePanelKey(
            owner.Registry, store.State, new UiKey(UiKeyCode.F12), services);

        await Assert.That(consumed).IsTrue();
        await Assert.That(store.State.Workspace.PanelStates["logs"]).IsEqualTo(TuiPanelState.Hidden);
    }

    [Test]
    public async Task RouteKey_Unfocused_Panel_Is_Not_Routed()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeHelpPanel());
        var store = HarborAppReducer.CreateStore();
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("help")); // Visible, never focused
        var services = new PanelServices { Store = store };

        bool consumed = ChatScreenPanelDock.RoutePanelKey(
            owner.Registry, store.State, UiKey.ForChar('?'), services);

        await Assert.That(consumed).IsFalse();
        await Assert.That(store.State.Workspace.PanelStates["help"]).IsEqualTo(TuiPanelState.Visible);
    }

    [Test]
    public async Task RouteKey_Unknown_Registry_Returns_False()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeHelpPanel());
        var store = HarborAppReducer.CreateStore();
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.FocusPanel("help"));
        var services = new PanelServices { Store = store };

        bool consumed = ChatScreenPanelDock.RoutePanelKey(
            new PanelRegistry(), store.State, UiKey.ForChar('?'), services);

        await Assert.That(consumed).IsFalse();
    }

    [Test]
    public async Task RouteKey_Pure_Panel_Delegates_To_Provider()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeTokenBreakdownPanel());
        var store = HarborAppReducer.CreateStore();
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.FocusPanel("token-breakdown"));
        var services = new PanelServices { Store = store };

        // Token-breakdown is non-interactive: OnKey returns false, routing must surface it.
        bool consumed = ChatScreenPanelDock.RoutePanelKey(
            owner.Registry, store.State, UiKey.ForChar('j'), services);

        await Assert.That(consumed).IsFalse();
    }

    [Test]
    public async Task Dock_PaintsStyledRows_OnSidebarPanelSurface()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeTodoListPanel());
        var store = HarborAppReducer.CreateStore(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Lines = ImmutableArray.Create(new ChatLine(ChatRole.ToolResult, "[ ] Write code")),
            },
        });
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("todo-list"));

        var screen = ScreenFixtures.BuildScreen();
        ChatScreenPanelDock.AttachPanels(
            screen, owner.Registry, store.State,
            services: null, viewportWidth: 100, viewportHeight: 40);
        var dock = FindDock(screen, CellForgeDockPanel.RightId);

        var buffer = TestRender.Buffer(100, 40);
        ScreenFixtures.PaintAll(screen, buffer);
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("● Todo List");
        await Assert.That(art).Contains("▌ ○  Write code");
        await Assert.That(buffer.Get(dock.Rect.X, dock.Rect.Y).Style.Bg)
            .IsEqualTo(Harbor.Ui.Framework.Rendering.Widgets.ChatPalette.Panel)
            .Because("panel rows sit on the sidebar Panel surface");
        await Assert.That(buffer.Get(dock.Rect.X, dock.Rect.Y).Style.Fg)
            .IsEqualTo(Harbor.Ui.Framework.Rendering.Widgets.ChatPalette.Accent)
            .Because("section headings use the sidebar accent heading style");
    }

    [Test]
    public async Task PaintBottomStack_Fallback_Paints_Visible_Panels_Under_Timeline()
    {
        var owner = new CellForgePanelRegistry();
        owner.Register(new CellForgeTokenBreakdownPanel());
        var store = HarborAppReducer.CreateStore(new HarborUiState
        {
            Chat = ChatDomainState.Empty with
            {
                Cost = new CostSnapshot(1500, 300, 0.0042m)
            }
        });
        _ = owner.EnsureSeeded(store);
        _ = store.Dispatch(new HarborAppMsg.TogglePanel("token-breakdown"));

        var screen = ScreenFixtures.BuildScreen();
        screen.Tree.Solve(100, 40);
        await Assert.That(ChatScreenPanelDock.HasDocks(screen)).IsFalse();

        var buffer = TestRender.Buffer(100, 40);
        int painted = ChatScreenPanelDock.PaintBottomStack(
            buffer, screen.Timeline.Rect, owner.Registry, store.State, services: null);

        await Assert.That(painted > 0).IsTrue();
        string art = TestRender.Art(buffer);
        await Assert.That(art).Contains("Token Breakdown");
        await Assert.That(art).Contains("1.5K");
    }
}
