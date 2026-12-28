using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Application.Configuration;
using Harbor.Hosting.Rendering;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering.Input;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.App.Panels;
using System.Collections.Immutable;
using TUnit.Assertions;
using Harbor.Registries.Agents;
using Harbor.Registries.Events;
using Harbor.Registries.Providers;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Storage.Memory;
using Harbor.Tui.CellForge.Panels;
using FakeSessionStoreBase = Harbor.TestKit.Generated.FakeSessionStore; // #1769: generated double

using Harbor.Ui.App.State;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.App.Commands;
using Harbor.Ui.App.Commands.Handlers;
using Harbor.Ui.Framework.State;
using Harbor.Ui.App.Palette;
namespace Harbor.App.Cli.Tests;

/// <summary>
///     Panel-level tests for the slash-panel commands: rows are human
///     (title first, hash dimmed), the live palette filters them, and Enter
///     commits (tree switches, providers opens the key prompt, plugins math
///     is covered by <see cref="PluginsPanelCommand.ToggleTarget" />).
///     The palette is real; only the host is faked. No disk writes.
/// </summary>
public class SlashPanelsCommandTests
{

    private sealed class FakeHost : ITuiCommandSurface
    {
        private readonly Harbor.Tui.CellForge.Host.ReplHostPorts _ports;

        public Harbor.Tui.CellForge.Host.ReplHostPorts Ports => _ports;
        public bool IsAgentRunning => false;
        public void InitializeAgent(Harbor.Abstractions.Models.Session session, Harbor.Abstractions.Agents.AgentDefinition agent) { }
        public Harbor.Tui.CellForge.Host.IReplConfigPort Config => null!;
        public Harbor.Tui.CellForge.Host.IReplCatalogPort Catalog => null!;
        public Harbor.Tui.CellForge.Host.IReplRendererPort? Renderer => null;
        public Harbor.Tui.CellForge.Host.IReplPluginsPort Plugins => null!;
        public Harbor.Tui.CellForge.Host.IReplUpdatePort Update => TestUpdatePort.Inert;

        private readonly ChatTimelinePanel _timelinePanel = new("fake.timeline", minWidth: 1, minHeight: 1);

        public FakeHost(Session session, ISessionStore store, AuthStore auth, HarborUiState? initialState = null)
        {
            SessionModel = session;
            SessionStore = store;
            AuthStore = auth;
            Store = HarborAppReducer.CreateStore(initialState);
            var bus = new InMemoryEventBus();
            Bridge = new ChatScreenBridge(bus, _timelinePanel, Status, autoSubscribe: false);
            var config = new TestConfigStore();
            _ports = TestReplHostParts.Build(
                new TestReplAgent(),
                store,
                bus,
                config,
                auth,
                new FakeProviderRegistry(new ScriptedLlmClient()),
                new FakeAgentRegistry(TestAgents.AllowAll()),
                null!,
                Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
                session: session,
                agentDefinition: TestAgents.AllowAll()).Ports;
        }

        public List<string> Switched { get; } = [];

        public Session SessionModel { get; set; }
        public ChatScreenBridge Bridge { get; }
        public HarborUiStore Store { get; }
        public CommandPaletteController Palette { get; } = new(HarborAppReducer.CreateStore());
        public StatusViewModel Status { get; } = new();
        public ChatScreen Screen => null!;
        public SelectionEngine Selection => null!;
        public VirtualizedChatTimeline Timeline => null!;
        public ComposerController Composer => null!;
        public Harbor.Ipc.IHarborPanelDataClient? PanelData { get; set; }
        public Harbor.Ui.App.Panels.IPanelRegistry? PanelRegistry { get; set; }
        public Harbor.Tui.CellForge.Host.ImageAttachmentStash? Attachments => null;
        public void WakeUp() { }
        public void OpenSlashPalette() { }
        public void ToggleVimMode() { }
        public void ScrollTimelineToEnd() { }
        public Task CopyToClipboardAsync(string text, CancellationToken ct) => Task.CompletedTask;
        public void RequestQuit(int exitCode) { }
        public Task SwitchToSessionAsync(string sessionId, CancellationToken ct)
        {
            Switched.Add(sessionId);
            return Task.CompletedTask;
        }
        public Task ExecutePaletteItemAsync(CommandItem item, CancellationToken ct) => Task.CompletedTask;
        public Task ExecuteInfoAsync(string text, CancellationToken ct) => Task.CompletedTask;
        public Task SyncSessionsToStoreAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<int> ResolveContextWindowAsync(string providerId, string modelId, CancellationToken ct) => Task.FromResult(0);
        public string CurrentSessionId => SessionModel.Id;
        public Task<bool> TryOpenSessionPickerAsync(CancellationToken ct) => Task.FromResult(false);
        public bool HasProviderAuthModal => false;
        public Task OpenProviderAuthAsync(string? providerId, CancellationToken ct) => Task.CompletedTask;
        public bool HasSettingsOverlay => false;
        public void OpenSettings() { }
        public void ToggleSettings() { }
        public bool HasModelPicker => false;
        public Task OpenModelPickerAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private static Task RunProvidersCommandAsync(ITuiCommandSurface host)
    {
        var context = new CommandContext(
            line =>
            {
                host.Bridge.AppendSystemLine(line);
                host.WakeUp();
            },
            Reader: null,
            host.Store,
            new Harbor.Tui.CellForge.Host.Commands.TuiCommandPorts(host),
            "providers");
        return new ProvidersCommand().ExecuteAsync(context, CancellationToken.None);
    }

    private static Session Make(string id, string title, DateTimeOffset at, string? parent = null) =>
        Session.Create("/panel-tests", "code", "kilocode", "kilo-auto", title) with
        {
            Id = id,
            CreatedAt = at,
            UpdatedAt = at,
            ParentSessionId = parent,
        };

    [Test]
    public async Task Tree_RowsAreTitleFirst_EnterSwitches()
    {
        var t0 = new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero);
        var store = new FakeStore();
        store.Add(Make("aaa11111bbbb2222", "Fix login bug", t0));
        store.Add(Make("ccc33333dddd4444", "Write docs", t0.AddMinutes(1), parent: "aaa11111bbbb2222"));
        var host = new FakeHost(store.Sessions["aaa11111bbbb2222"], store, new AuthStore(new JsonConfigStore()));

        await new SessionTreeCommand().ExecuteAsync(new TuiCommandContext(host, "tree"), CancellationToken.None);

        await Assert.That(host.Palette.State.Visible).IsTrue();
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(2);
        await Assert.That(host.Palette.State.Results[0].Title).Contains("Fix login bug");
        await Assert.That(host.Palette.State.Results[0].Title.Contains("aaa11111")).IsFalse();
        await Assert.That(host.Palette.State.Results[0].Detail).Contains("aaa11111");

        // Filter as you type, then Enter opens the filtered session.
        PaletteKeys.Type(host.Palette, "docs");
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(1);
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        await Assert.That(host.Switched).Contains("ccc33333dddd4444");
        await Assert.That(host.Palette.State.Visible).IsFalse();
    }
    private static PanelRegistry RegistryWith(params IPanelProvider[] panels)
    {
        var registry = new PanelRegistry();
        foreach (var p in panels)
        {
            _ = registry.Register(p);
        }

        return registry;
    }

    private static HarborUiState SeededPanelsState() => new()
    {
        Ui = FrameworkUiState.Empty with {
            PanelOrder = ["todo", "logs"],
            PanelStates = ImmutableDictionary<string, TuiPanelState>.Empty
                .SetItem("todo", TuiPanelState.Visible)
                .SetItem("logs", TuiPanelState.Hidden)
        }
    };

    private static FakeHost PanelsHost(FakeStore store, Session current)
    {
        var host = new FakeHost(current, store, new AuthStore(new JsonConfigStore()), SeededPanelsState())
        {
            PanelRegistry = RegistryWith(new TestPanelProvider("todo", "Todo", "stub"), new TestPanelProvider("logs", "Logs", "stub")),
        };
        return host;
    }

    [Test]
    public async Task Panels_ListsRegistryRows_WithLiveState()
    {
        var store = new FakeStore();
        var current = Make("cur00003", "current", DateTimeOffset.UtcNow);
        store.Add(current);
        var host = PanelsHost(store, current);

        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(host, "panels"), CancellationToken.None);

        await Assert.That(host.Palette.State.Visible).IsTrue();
        await Assert.That(host.Palette.State.Results.Length).IsEqualTo(2);
        // Empty-query palette sorts by title: Logs before Todo.
        await Assert.That(host.Palette.State.Results[0].Title).IsEqualTo("Logs");
        await Assert.That(host.Palette.State.Results[0].Detail).Contains("closed");
        await Assert.That(host.Palette.State.Results[1].Title).IsEqualTo("Todo");
        await Assert.That(host.Palette.State.Results[1].Detail).Contains("open");
    }

    [Test]
    public async Task Panels_Enter_OpensAndFocusesAndCloses()
    {
        var store = new FakeStore();
        var current = Make("cur00004", "current", DateTimeOffset.UtcNow);
        store.Add(current);
        var host = PanelsHost(store, current);

        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(host, "panels"), CancellationToken.None);

        string firstId = host.Palette.State.Results[0].Id;
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        await Assert.That(host.Store.State.Ui.PanelStates[firstId]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(host.Store.State.Ui.FocusedPanelId).IsEqualTo(firstId);
        await Assert.That(host.Palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task Panels_NoRegistry_ReportsExplicitFeedback()
    {
        var store = new FakeStore();
        var current = Make("cur00005", "current", DateTimeOffset.UtcNow);
        store.Add(current);
        var host = new FakeHost(current, store, new AuthStore(new JsonConfigStore()));

        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(host, "panels"), CancellationToken.None);

        await Assert.That(host.Palette.State.Visible).IsTrue();
        CommandItem feedback = host.Palette.State.Results.Single();
        await Assert.That(feedback.Title).Contains("No panels available");
        await Assert.That(feedback.Detail).Contains("unavailable");
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(host.Palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task Panels_RealRunner_ListsBuiltins_AndTogglesVisiblePanel()
    {
        using var rig = ReplTestRig.Create();

        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);

        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        await Assert.That(rig.Runner._palette.State.Results.Length).IsEqualTo(10);
        CommandItem help = rig.Runner._palette.State.Results.Single(i => i.Id == "help");
        await Assert.That(help.Title).IsEqualTo("Help");
        await Assert.That(help.Detail).Contains("closed");
        await Assert.That(help.Shortcut).IsEqualTo("Alt+1");
        await Assert.That(rig.Runner._palette.State.Results.Single(i => i.Id == "tools").Title).IsEqualTo("Tools");
        await Assert.That(rig.Runner._palette.State.Results.Single(i => i.Id == "terminal").Title).IsEqualTo("Terminal");

        PaletteKeys.Type(rig.Runner._palette, "token");
        await Assert.That(rig.Runner._palette.State.Results.Length).IsEqualTo(1);
        _ = rig.Runner._palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await rig.Runner._palette.Controller.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["token-breakdown"]).IsEqualTo(TuiPanelState.Focused);
        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Providers.Single().Id).IsEqualTo("token-breakdown");

        rig.Screen.Tree.Solve(ReplTestRig.Cols, ReplTestRig.Rows);
        rig.Screen.Tree.PaintAll(rig.ScreenSession.PaintBuffer);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("Token Breakdown");

        // Enter on the already-focused panel keeps it open; Space toggles it
        // closed without closing the picker.
        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);
        CommandItem token = rig.Runner._palette.State.Results.Single(i => i.Id == "token-breakdown");
        await Assert.That(token.Detail).Contains("open");
        await Assert.That(token.Detail).Contains("focused");
        await Assert.That(token.Shortcut).IsEqualTo("Alt+5");
        _ = rig.Runner._palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await rig.Runner._palette.Controller.ExecutePendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["token-breakdown"]).IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();

        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);
        int tokenIndex = -1;
        for (int i = 0; i < rig.Runner._palette.State.Results.Length; i++)
        {
            if (rig.Runner._palette.State.Results[i].Id == "token-breakdown")
            {
                tokenIndex = i;
                break;
            }
        }

        await Assert.That(tokenIndex).IsGreaterThanOrEqualTo(0);
        for (int i = 0; i < tokenIndex; i++)
        {
            _ = rig.Runner._palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        }

        await rig.Runner.Input.HandleKeyAsync(
            new KeyEvent(KeyCode.Char, new System.Text.Rune(' '), KeyModifiers.None, KeyEventType.Press, false),
            CancellationToken.None);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["token-breakdown"]).IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._palette.State.Visible).IsTrue();
        _ = rig.Runner._palette.HandleKey(KeyEvent.Simple(KeyCode.Escape));
        rig.Runner.Panels.SyncPanelDock();
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();
    }

    [Test]
    public async Task SessionsSwitchList_FallbackPalette_MarksCurrentAndShowsAgeCountsDirectory()
    {
        var store = new MemorySessionStore();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Session current = (await store.CreateAsync("/repo/alpha", "code", "test", "test-model")).Value with
        {
            Title = "Current work",
            UpdatedAt = now.AddMinutes(-5),
            Metadata = SessionMetadata.Empty with { MessageCount = 3 },
        };
        Session other = (await store.CreateAsync("/repo/beta", "code", "test", "test-model")).Value with
        {
            Title = "Older task",
            UpdatedAt = now.AddDays(-2),
            Metadata = SessionMetadata.Empty with { MessageCount = 1 },
        };
        await store.UpdateAsync(current);
        await store.UpdateAsync(other);
        var host = new FakeHost(current, store, new AuthStore(new JsonConfigStore()));

        await ReplSessionSwitch.ShowSwitchListAsync(host, CancellationToken.None);

        await Assert.That(host.Palette.State.Visible).IsTrue();
        CommandItem currentItem = host.Palette.State.Results.Single(i => i.Id == current.Id);
        await Assert.That(currentItem.Title).Contains("● Current work");
        await Assert.That(currentItem.Detail).Contains("current");
        await Assert.That(currentItem.Detail).Contains("3 msgs");
        await Assert.That(currentItem.Detail).Contains("5m ago");
        await Assert.That(currentItem.Detail).Contains("/repo/alpha");
        CommandItem otherItem = host.Palette.State.Results.Single(i => i.Id == other.Id);
        await Assert.That(otherItem.Title).IsEqualTo("Older task");
        await Assert.That(otherItem.Detail).Contains("1 msg");
        await Assert.That(otherItem.Detail).Contains("2d ago");
        await Assert.That(otherItem.Detail).Contains("/repo/beta");
    }

    [Test]
    public async Task Providers_ListsPresets_EnterOpensKeyPrompt()
    {
        var store = new FakeStore();
        var current = Make("cur00001", "current", DateTimeOffset.UtcNow);
        store.Add(current);
        var host = new FakeHost(current, store, new AuthStore(new JsonConfigStore()));

        await RunProvidersCommandAsync(host);

        await Assert.That(host.Palette.State.Visible).IsTrue();
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(ProviderPresets.All.Count);
        await Assert.That(host.Palette.State.Results.Any(i => i.Title.Contains("Kilo"))).IsTrue();

        // A key-based provider opens the key prompt (no key saved — no disk writes).
        PaletteKeys.Type(host.Palette, "kilocode");
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(1);
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(host.Palette.State.CurrentBreadcrumb).IsEqualTo("providers / kilocode");
    }

    [Test]
    public async Task Providers_LocalProvider_SkipsKeyPrompt()
    {
        var store = new FakeStore();
        var current = Make("cur00002", "current", DateTimeOffset.UtcNow);
        store.Add(current);
        var host = new FakeHost(current, store, new AuthStore(new JsonConfigStore()));

        await RunProvidersCommandAsync(host);

        // Local providers probe straight away; with no health service the
        // panel just closes (wizard parity) — no prompt, no writes.
        PaletteKeys.Type(host.Palette, "ollama");
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(1);
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(host.Palette.State.Visible).IsFalse();
    }
    [Test]
    public async Task Jump_OpensFrame_WithSessionRows()
    {
        var t0 = new DateTimeOffset(2026, 5, 2, 0, 0, 0, TimeSpan.Zero);
        var store = new FakeStore();
        store.Add(Make("jump0001", "Refactor parser", t0) with
        {
            Directory = "/wts/parser",
            GitBranch = "feat/parser",
        });
        var host = new FakeHost(store.Sessions["jump0001"], store, new AuthStore(new JsonConfigStore()));

        await new JumpCommand().ExecuteAsync(new TuiCommandContext(host, "jump"), CancellationToken.None);

        await Assert.That(host.Palette.State.Visible).IsTrue();
        await Assert.That(host.Palette.State.CurrentBreadcrumb).IsEqualTo("worktrees / jump");
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(1);

        // Title bold, the rest of the row dimmed — the same split RowText used.
        CommandItem row = host.Palette.State.Results[0];
        await Assert.That(row.Title).IsEqualTo("Refactor parser");
        await Assert.That(row.Detail).Contains("feat/parser");
        await Assert.That(row.Detail).Contains("/wts/parser");
        await Assert.That(row.Id).IsEqualTo("jump0001");
    }

    [Test]
    public async Task Jump_FiltersAsYouType_ThenEnterSwitches()
    {
        var t0 = new DateTimeOffset(2026, 5, 3, 0, 0, 0, TimeSpan.Zero);
        var store = new FakeStore();
        store.Add(Make("aaa00001", "Fix login bug", t0) with { Directory = "/wts/one" });
        store.Add(Make("bbb00002", "Write docs", t0) with { Directory = "/wts/two" });
        var host = new FakeHost(store.Sessions["aaa00001"], store, new AuthStore(new JsonConfigStore()));

        await new JumpCommand().ExecuteAsync(new TuiCommandContext(host, "jump"), CancellationToken.None);
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(2);

        PaletteKeys.Type(host.Palette, "docs");
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(1);
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await host.Palette.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        await Assert.That(host.Switched).Contains("bbb00002");
        await Assert.That(host.Palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task Jump_AppendsWorktreesWithNoSession_AndEnterOnOneOnlyCloses()
    {
        var t0 = new DateTimeOffset(2026, 5, 4, 0, 0, 0, TimeSpan.Zero);
        var store = new FakeStore();
        store.Add(Make("ccc00003", "Only session", t0) with { Directory = "/wts/one" });
        var git = new TestWorktreePanelData([
            new GitWorktreeInfo("/wts/one", "main", IsBare: false),
            new GitWorktreeInfo("/wts/scratch", "wip", IsBare: false),
            // A bare store is never a jump target — the seeder drops it.
            new GitWorktreeInfo("/wts/bare.git", null, IsBare: true)]);
        var host = new FakeHost(store.Sessions["ccc00003"], store, new AuthStore(new JsonConfigStore())) { PanelData = git };

        await new JumpCommand().ExecuteAsync(new TuiCommandContext(host, "jump"), CancellationToken.None);

        // One session row + the one non-bare worktree it does not own. The
        // merge order (sessions first, then unmatched worktrees path-sorted)
        // survives because the frame is pushed with PreserveOrder — the
        // palette's default empty-query sort is group-then-title, which would
        // have reordered these two and made row 0 a coin flip.
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(2);
        await Assert.That(git.AskedFor).IsEqualTo(Environment.CurrentDirectory);

        CommandItem sessionRow = host.Palette.State.Results[0];
        await Assert.That(sessionRow.Id).IsEqualTo("ccc00003");
        // The stored session carries no GitBranch, so the seeder's documented
        // fallback applies: the worktree whose Path equals the session's
        // Directory supplies the branch. This is the arm that makes the worktree
        // list worth merging rather than appending, and it is the reason the
        // command needs IGitQuery even when every row is a session.
        await Assert.That(sessionRow.Detail).Contains("main");
        await Assert.That(sessionRow.Detail).Contains("/wts/one");

        CommandItem worktreeRow = host.Palette.State.Results[1];
        await Assert.That(worktreeRow.Title).IsEqualTo("scratch");
        await Assert.That(worktreeRow.Id).IsEqualTo(string.Empty);
        await Assert.That(worktreeRow.Detail).Contains("no-session");
        await Assert.That(worktreeRow.Detail).Contains("/wts/scratch");

        // Move onto the session-LESS row before confirming. Enter with the
        // selection still on row 0 would have switched the session instead,
        // which is the row-0-is-a-session point above; the point here is that
        // a row with no session id is confirmable and inert.
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Down));
        await Assert.That(host.Palette.State.SelectedIndex).IsEqualTo(1);
        _ = host.Palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        var action = host.Palette.TakePendingAction();
        await Assert.That(action).IsNotNull();
        var commit = (CommandPaletteAction.Commit)action!;
        await Assert.That(commit.Item.Id).IsEqualTo(string.Empty).Because(
            "the committed row is the session-less worktree, so the handler must "
            + "see the empty id the seeder writes and take the close-only branch");
        await host.Palette.ExecuteAsync(commit, CancellationToken.None);

        await Assert.That(host.Switched).IsEmpty();
        await Assert.That(host.Palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task Jump_WithoutGitQuery_StillListsSessions()
    {
        var t0 = new DateTimeOffset(2026, 5, 5, 0, 0, 0, TimeSpan.Zero);
        var store = new FakeStore();
        store.Add(Make("ddd00004", "Solo", t0) with { Directory = "/wts/solo" });
        var host = new FakeHost(store.Sessions["ddd00004"], store, new AuthStore(new JsonConfigStore()));

        await new JumpCommand().ExecuteAsync(new TuiCommandContext(host, "jump"), CancellationToken.None);

        // Documented degradation: no query, sessions only — never a git fork.
        await Assert.That(host.Palette.State.Visible).IsTrue();
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(1);
        await Assert.That(host.Palette.State.Results[0].Title).IsEqualTo("Solo");
    }

    [Test]
    public async Task Jump_HidesSubagentSessions_ButKeepsUserForks()
    {
        var t0 = new DateTimeOffset(2026, 5, 6, 0, 0, 0, TimeSpan.Zero);
        var store = new FakeStore();
        store.Add(Make("usr00001", "User session", t0) with { Directory = "/wts/a" });
        store.Add(Make("sub00002", "task(code): delegated", t0) with
        {
            Directory = "/wts/b",
            ParentSessionId = "usr00001",
        });
        var host = new FakeHost(store.Sessions["usr00001"], store, new AuthStore(new JsonConfigStore()));

        await new JumpCommand().ExecuteAsync(new TuiCommandContext(host, "jump"), CancellationToken.None);

        // The legacy parent-id + "task(" shape classifies as subagent without
        // the Kind stamp, and is hidden the way the seeder documents.
        await Assert.That(host.Palette.State.Results).Count().IsEqualTo(1);
        await Assert.That(host.Palette.State.Results[0].Title).IsEqualTo("User session");
    }

    [Test]
    public async Task Plugins_ToggleTarget_RenamesBothWays()
    {
        string disabled = PluginsPanelCommand.ToggleTarget("/p/Alpha.cs", out bool disabling);
        await Assert.That(disabling).IsTrue();
        await Assert.That(disabled).IsEqualTo("/p/Alpha.cs.disabled");

        string enabled = PluginsPanelCommand.ToggleTarget("/p/Alpha.cs.disabled", out bool enabling);
        await Assert.That(enabling).IsFalse();
        await Assert.That(enabled).IsEqualTo("/p/Alpha.cs");
    }

    private static async Task RenderAsync(ReplTestRig rig)
    {
        var renderer = new ReplFrameRenderer(rig.Runner);
        await renderer.RenderFrameAsync(CancellationToken.None);
    }

    private static async Task CommitPanelsSelectionAsync(
        ReplTestRig rig, string filter, string expectedId)
    {
        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);
        PaletteKeys.Type(rig.Runner._palette, filter);
        await Assert.That(rig.Runner._palette.State.Results.Length).IsEqualTo(1);
        await Assert.That(rig.Runner._palette.State.Results[0].Id).IsEqualTo(expectedId);
        _ = rig.Runner._palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await rig.Runner._palette.Controller.ExecutePendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
    }

    [Test]
    public async Task Panels_Enter_OnWelcome_OpensFocusedPanelInWorkspaceLayout_AndClosesItBackToWelcome()
    {
        using var rig = ReplTestRig.Create();
        rig.Runner.EnableWelcomeSplash("model: test-model");

        await RenderAsync(rig);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);

        await CommitPanelsSelectionAsync(rig, "token", "token-breakdown");

        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["token-breakdown"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("token-breakdown");
        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Providers.Single().Id).IsEqualTo("token-breakdown");

        await RenderAsync(rig);

        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);
        await Assert.That(rig.Screen.Timeline.Rect.Height).IsGreaterThan(0);
        await Assert.That(rig.Screen.Composer.Rect.Height).IsGreaterThan(0);
        await Assert.That(rig.Screen.Status.Rect.Height).IsEqualTo(1);
        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Rect.Height).IsEqualTo(10);
        await Assert.That(dock.Rect.Y + dock.Rect.Height)
            .IsLessThanOrEqualTo(rig.Screen.Composer.Rect.Y);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("Token Breakdown");

        // The picker reports the focused state; Enter focuses and keeps the
        // panel open, and Ctrl+Shift+D closes it back to Welcome.
        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);
        CommandItem token = rig.Runner._palette.State.Results.Single(i => i.Id == "token-breakdown");
        await Assert.That(token.Detail).Contains("open");
        await Assert.That(token.Detail).Contains("focused");
        _ = rig.Runner._palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await rig.Runner._palette.Controller.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["token-breakdown"])
            .IsEqualTo(TuiPanelState.Focused);
        rig.Runner.Panels.ToggleShellDockPanel();
        rig.Runner.Panels.SyncPanelDock();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["token-breakdown"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();

        await RenderAsync(rig);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Welcome);
    }

    [Test]
    public async Task Panels_Enter_OnWorkspace_OpensFocusesSingleActiveAndClosesPanel()
    {
        using var rig = ReplTestRig.Create();
        rig.Bridge.AppendSystemLine("existing line");

        await RenderAsync(rig);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();

        await CommitPanelsSelectionAsync(rig, "logs", "logs");
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["logs"])
            .IsEqualTo(TuiPanelState.Focused);
        await RenderAsync(rig);
        CellForgeDockPanel dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Providers.Single().Id).IsEqualTo("logs");
        await Assert.That(dock.Rect.Height).IsEqualTo(10);
        await Assert.That(TestRender.Art(rig.ScreenSession.PaintBuffer)).Contains("Logs");

        // Opening another panel focuses it, closes the previous one, and swaps
        // the single dock slot.
        await CommitPanelsSelectionAsync(rig, "todo-list", "todo-list");
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["todo-list"])
            .IsEqualTo(TuiPanelState.Focused);
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["logs"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsEqualTo("todo-list");
        await RenderAsync(rig);
        dock = rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Single();
        await Assert.That(dock.Placement).IsEqualTo(TuiPanelPlacement.Right);
        await Assert.That(dock.Providers.Single().Id).IsEqualTo("todo-list");
        await Assert.That(rig.Screen.Composer.Rect.Height).IsGreaterThan(0);

        await new PanelsCommand().ExecuteAsync(new TuiCommandContext(rig.Runner, "panels"), CancellationToken.None);
        CommandItem todo = rig.Runner._palette.State.Results.Single(i => i.Id == "todo-list");
        await Assert.That(todo.Detail).Contains("focused");
        PaletteKeys.Type(rig.Runner._palette, "todo-list");
        _ = rig.Runner._palette.HandleKey(KeyEvent.Simple(KeyCode.Enter));
        await Assert.That(await rig.Runner._palette.Controller.ExecutePendingAsync(CancellationToken.None)).IsTrue();

        await Assert.That(rig.Runner._palette.State.Visible).IsFalse();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["todo-list"])
            .IsEqualTo(TuiPanelState.Focused);
        rig.Runner.Panels.ToggleShellDockPanel();
        rig.Runner.Panels.SyncPanelDock();
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["todo-list"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Runner._replStore.State.Ui.FocusedPanelId).IsNull();
        // Single-active: no background panel takes the dock back.
        await Assert.That(rig.Runner._replStore.State.Ui.PanelStates["logs"])
            .IsEqualTo(TuiPanelState.Hidden);
        await Assert.That(rig.Screen.Tree.Panels.OfType<CellForgeDockPanel>().Any()).IsFalse();
        await RenderAsync(rig);
        await Assert.That(rig.Screen.Shell.Mode).IsEqualTo(ChatScreenMode.Workspace);
    }

    private sealed class TestWorktreePanelData(IReadOnlyList<GitWorktreeInfo> worktrees) : Harbor.Ipc.IHarborPanelDataClient
    {
        public string? AskedFor { get; private set; }

        public Task<CSharpFunctionalExtensions.Result<Harbor.Ipc.PanelDataResult>> QueryPanelDataAsync(
            Harbor.Ipc.PanelDataQuery query,
            CancellationToken ct = default)
        {
            AskedFor = query.Path;
            var builder = new System.Text.StringBuilder("{\"worktrees\":[");
            for (int i = 0; i < worktrees.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append(',');
                }

                GitWorktreeInfo info = worktrees[i];
                builder.Append("{\"path\":\"").Append(System.Text.Json.JsonEncodedText.Encode(info.Path).Value).Append("\",\"branch\":");
                builder.Append(info.Branch is null
                    ? "null"
                    : "\"" + System.Text.Json.JsonEncodedText.Encode(info.Branch).Value + "\"");
                builder.Append(",\"isBare\":").Append(info.IsBare ? "true" : "false").Append('}');
            }

            builder.Append("]}");
            return Task.FromResult(CSharpFunctionalExtensions.Result.Success(
                new Harbor.Ipc.PanelDataResult((int)query.Kind, builder.ToString())));
        }
    }
}
