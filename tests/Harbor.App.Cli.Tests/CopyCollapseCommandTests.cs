using System.Text;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Events;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Permissions;
using Harbor.App.Cli.Repl;
using Harbor.Tui.CellForge.Host;
using Harbor.Tui.CellForge.Host.Commands;
using Harbor.Application.Configuration;
using Harbor.Application.Permissions;
using Harbor.Registries.Events;
using Harbor.TestKit;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Rendering;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.Services;
using Microsoft.Extensions.Logging.Abstractions;
using AnsiWriter = Harbor.Tui.CellForge.Rendering.AnsiWriter;
using ComposerController = Harbor.Tui.CellForge.Rendering.ComposerController;

namespace Harbor.App.Cli.Tests;

public class CopyCollapseCommandTests
{
    private const int Cols = 80;
    private const int Rows = 24;

    private static string LongText(int lines) =>
        string.Join("\n", Enumerable.Range(1, lines).Select(i => $"line-{i:00}"));

    [Test]
    public async Task CopyCommand_CopiesFullRawAnswerViaOsc52_ShowsTransientToast_NoTimelineBlock()
    {
        var (runner, backend) = BuildRunner();
        string full = LongText(15);
        var answer = new AssistantMarkdownBlock(full);
        runner.Screen.Timeline.Timeline.Append(answer);
        int beforeCount = runner.Screen.Timeline.Timeline.Count;

        await new CopyCommand().ExecuteAsync(new TuiCommandContext((ITuiCommandSurface)runner, "copy"), CancellationToken.None);

        await Assert.That(runner.Screen.Timeline.Timeline.Count).IsEqualTo(beforeCount);
        await Assert.That(backend.Text).Contains(Harbor.Tui.CellForge.Rendering.Osc52Clipboard.Encode(full));
        await Assert.That(backend.Text).DoesNotContain("⧉ скопировано");

        var toasts = runner.Screen.Toasts;
        var buffer = TestRender.Buffer(Cols, Rows);
        toasts.Paint(buffer, toasts.ComputeBounds(new Rect(0, 0, Cols, Rows)));
        await Assert.That(toasts.Active.Count).IsEqualTo(1);
        await Assert.That(toasts.Active[0].Message).IsEqualTo($"⧉ скопировано {full.Length} симв.");
        await Assert.That(toasts.Active[0].Kind).IsEqualTo(ToastKind.Success);

        for (int i = 0; i < 240; i++)
        {
            toasts.Tick();
        }

        await Assert.That(toasts.IsEmpty).IsTrue();
    }

    [Test]
    public async Task CopyOnSelect_RealDragCopiesOnce_MicroDragAndClickDoNotCopy()
    {
        var (runner, backend) = BuildRunner();
        runner.ScreenSession.PaintBuffer.SetText(0, 0, "hello world", CellStyle.Plain);

        // Plain click: no copy, no toast.
        await SendMouseAsync(runner, MouseEventType.Press, 0, 0);
        await SendMouseAsync(runner, MouseEventType.Release, 0, 0);
        await Assert.That(backend.Text).IsEmpty();
        await Assert.That(runner.Screen.Toasts.IsEmpty).IsTrue();

        // One-cell micro-drag: no copy, no toast.
        await SendMouseAsync(runner, MouseEventType.Press, 0, 0);
        await SendMouseAsync(runner, MouseEventType.Drag, 1, 0);
        await SendMouseAsync(runner, MouseEventType.Release, 1, 0);
        await Assert.That(backend.Text).IsEmpty();
        await Assert.That(runner.Screen.Toasts.IsEmpty).IsTrue();

        // Real drag above threshold: one OSC 52 write and one toast.
        await SendMouseAsync(runner, MouseEventType.Press, 0, 0);
        await SendMouseAsync(runner, MouseEventType.Drag, 4, 0);
        await SendMouseAsync(runner, MouseEventType.Release, 4, 0);
        await Assert.That(backend.Text).Contains(Harbor.Tui.CellForge.Rendering.Osc52Clipboard.Encode("hello"));
        await Assert.That(runner.Screen.Toasts.Count).IsEqualTo(1);
        await Assert.That(runner.Screen.Timeline.Timeline.Count).IsEqualTo(0);

        // A repeat release without a new press copies nothing more.
        await SendMouseAsync(runner, MouseEventType.Release, 4, 0);
        await Assert.That(runner.Screen.Toasts.Count).IsEqualTo(1);
    }

    [Test]
    public async Task ExpandAllAndCollapseAllCommands_UpdateEligibleBlocks_AndSurviveRedraw()
    {
        var (runner, _) = BuildRunner();
        var timeline = runner.Screen.Timeline.Timeline;
        var user = new UserBlock(LongText(15));
        var answer = new AssistantMarkdownBlock(LongText(15));
        var notice = new SystemBlock("ok");
        timeline.Append(user);
        timeline.Append(answer);
        timeline.Append(notice);
        _ = timeline.PrepareFrame(Cols, 40);

        await new ExpandAllCommand().ExecuteAsync(new TuiCommandContext((ITuiCommandSurface)runner, "expand-all"), CancellationToken.None);
        await Assert.That(user.IsExpanded).IsTrue();
        await Assert.That(answer.IsExpanded).IsTrue();
        await Assert.That(notice.IsExpanded).IsFalse();

        _ = timeline.PrepareFrame(Cols, 40);
        timeline.Paint(TestRender.Buffer(Cols, 40), new Rect(0, 0, Cols, 40));
        await Assert.That(answer.IsExpanded).IsTrue();

        await new CollapseAllCommand().ExecuteAsync(new TuiCommandContext((ITuiCommandSurface)runner, "collapse-all"), CancellationToken.None);
        await Assert.That(user.IsExpanded).IsFalse();
        await Assert.That(answer.IsExpanded).IsFalse();
        await Assert.That(notice.IsExpanded).IsFalse();

        _ = timeline.PrepareFrame(Cols, 40);
        timeline.Paint(TestRender.Buffer(Cols, 40), new Rect(0, 0, Cols, 40));
        await Assert.That(answer.IsExpanded).IsFalse();
    }

    [Test]
    public async Task CopyExpandCollapse_AreRegisteredInReplPaletteCatalog()
    {
        var catalog = ReplCommandCatalog.CreateDefault();

        foreach ((string id, string alias) in new[]
                 {
                     ("copy", "copy-last"),
                     ("expand-all", "expand"),
                     ("collapse-all", "collapse"),
                 })
        {
            await Assert.That(catalog.TryResolve(id, out IReplCommand? command)).IsTrue();
            await Assert.That(command).IsNotNull();
            await Assert.That(command!.Id).IsEqualTo(id);
            await Assert.That(command.Description.Length).IsGreaterThan(0);
            await Assert.That(command.Group.Length).IsGreaterThan(0);
            await Assert.That(catalog.TryResolve(alias, out IReplCommand? aliasCommand)).IsTrue();
            await Assert.That(aliasCommand!.Id).IsEqualTo(id);
        }

        await Assert.That(catalog.GetAll().Any(c => c.Id == "copy")).IsTrue();
        await Assert.That(catalog.GetAll().Any(c => c.Id == "expand-all")).IsTrue();
        await Assert.That(catalog.GetAll().Any(c => c.Id == "collapse-all")).IsTrue();
    }

    private static async Task SendMouseAsync(CellForgeReplRunner runner, MouseEventType type, int col, int row) =>
        await runner.Input.HandleInputAsync(
            InputEvent.FromMouse(new MouseEvent(type, MouseButton.Left, col, row, KeyModifiers.None)),
            CancellationToken.None);

    private static (CellForgeReplRunner Runner, AsyncOnlyBackend Backend) BuildRunner()
    {
        var backend = new AsyncOnlyBackend();
        var writer = new AnsiWriter(backend, syncUpdates: true);
        var screenSession = new ScreenSession(writer, Cols, Rows, sizeSource: () => (Cols, Rows));
        var composer = new ComposerController();
        var status = new StatusViewModel { Model = "mock/mock-model" };
        var screen = ChatScreen.Build(composer, status);
        screen.Timeline.Timeline.DisableEntranceFx();

        var bus = new InMemoryEventBus();
        var agentDef = TestAgents.AllowAll();
        var agentRegistry = new FakeAgentRegistry(agentDef);
        var configStore = new StubConfigStore();
        var authStore = new AuthStore(configStore);
        var providerRegistry = new FakeProviderRegistry(new ScriptedLlmClient());
        var agent = new FakeAgent();
        var sessionModel = new Session(
            "copy-collapse", "proj", Directory.GetCurrentDirectory(), "copy collapse",
            "code", "mock-model", "mock",
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, SessionMetadata.Empty);

        var bridge = new ChatScreenBridge(bus, screen.Timeline, status, autoSubscribe: false);
        var input = new TerminalInputSource(
            new MemoryStream(Encoding.UTF8.GetBytes(string.Empty)),
            new TerminalInputSourceOptions { SizeProvider = () => (Cols, Rows) });
        var slashes = new SlashCommandDispatcher(
                NullLogger<SlashCommandDispatcher>.Instance,
                new FakeToolRegistry(),
                new FakeSessionStore(),
                new OnboardingWizard(configStore, authStore),
                new PermissionService(agentRegistry, NullLogger<PermissionService>.Instance));

        var parts = TestReplHostParts.Build(
            agent,
            new FakeSessionStore(sessionModel),
            bus,
            configStore,
            authStore,
            providerRegistry,
            agentRegistry,
            slashes,
            NullLogger<CellForgeReplRunner>.Instance,
            session: sessionModel,
            agentDefinition: agentDef);
        var runner = new CellForgeReplRunner(
            parts.Ports,
            new CellForgeScreens(
                screenSession, screen, bridge, input, backend,
                new ApprovalCoordinator(NullLogger<ApprovalCoordinator>.Instance)),
            sessionModel,
            new NullModeController(),
            parts.Host.Store);
        runner.WelcomeController.SetTransitionEnabled(false);

        return (runner, backend);
    }

    private sealed class StubConfigStore : IConfigStore
    {
        public Task<Result<HarborConfig>> LoadAsync(CancellationToken ct = default) =>
            Task.FromResult(Result.Success(HarborConfig.Default));

        public Task<Result> SaveAsync(HarborConfig config, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> UpdateAsync(Func<HarborConfig, HarborConfig> updater, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<string>> GetApiKeyAsync(string providerId, CancellationToken ct = default) =>
            Task.FromResult(Result.Failure<string>("no api key in copy harness"));
    }
}
