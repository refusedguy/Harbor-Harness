using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Tui.CellForge.Panels;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;

namespace Harbor.Tui.CellForge.Tests;

/// <summary>
///     #1483: the session sidebar paints pinned rows first and decodes the
///     pin/rename/delete/scope keys through <c>SessionSidebarState</c>. The
///     rendered first data row is the golden assertion for the pinned ordering.
/// </summary>
public class SessionSidebarPanelTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static SessionInfo SessionRow(string id, string title) =>
        new(SessionId.Create(id), title, T0, T0, "active");

    private static PanelContext Ctx() => new(
        new UiState
        {
            Chat = ChatDomainState.Empty with
            {
                Sessions =
                [
                    SessionRow("aaa11111", "Beta"),
                    SessionRow("bbb22222", "Alpha"),
                ],
            },
        },
        60,
        20);

    [Test]
    public async Task Pin_FloatsSelectedRowToTop_GoldenFirstDataRow()
    {
        var panel = new CellForgeSessionSidebarPanel();
        var ctx = Ctx();

        // Seed the provider-local rows, then select the second session and pin it.
        _ = panel.Build(ctx);
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Down), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('p'), ctx)).IsTrue();

        var rows = WidgetFixtures.Rows(panel.Build(ctx));
        await Assert.That(rows[2]).Contains("Alpha");
        await Assert.That(rows[3]).Contains("Beta");
    }

    [Test]
    public async Task Delete_ArmEscThenArm_DoesNotDelete_UntilSecondCommit()
    {
        var panel = new CellForgeSessionSidebarPanel();
        var ctx = Ctx();
        _ = panel.Build(ctx);

        await Assert.That(panel.OnKey(UiKey.ForChar('d'), ctx)).IsTrue();
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Escape), ctx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('d'), ctx)).IsTrue();

        var rows = WidgetFixtures.Rows(panel.Build(ctx));
        await Assert.That(rows.Any(r => r.Contains("Beta"))).IsTrue();
        await Assert.That(rows.Any(r => r.Contains("Alpha"))).IsTrue();
    }

    [Test]
    public async Task ScopeKey_TogglesScopeInRenderedFooter()
    {
        var panel = new CellForgeSessionSidebarPanel();
        var ctx = Ctx();
        _ = panel.Build(ctx);

        await Assert.That(panel.OnKey(UiKey.ForChar('s'), ctx)).IsTrue();

        var rows = WidgetFixtures.Rows(panel.Build(ctx));
        await Assert.That(rows[rows.Count - 1]).Contains("scope:cwd");
    }

    [Test]
    public async Task Enter_OpensSelectedSessionThroughGateway()
    {
        var gateway = new RecordingGateway();
        var panel = new CellForgeSessionSidebarPanel();
        var baseCtx = new PanelContext(
            new UiState
            {
                Chat = ChatDomainState.Empty with
                {
                    Sessions = [SessionRow("aaa11111", "Beta"), SessionRow("bbb22222", "Alpha")],
                },
            },
            60,
            20,
            new PanelServices { Sessions = gateway });

        _ = panel.Build(baseCtx);
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Down), baseCtx)).IsTrue();
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), baseCtx)).IsTrue();

        await Assert.That(gateway.Opened).Contains("bbb22222");
    }

    [Test]
    public async Task Rename_PersistsUpdatedTitleToSessionStore()
    {
        Session session = MakeSession("aaa11111", "Beta");
        var store = new SessionStoreFake(session);
        var panel = new CellForgeSessionSidebarPanel();
        var baseCtx = new PanelContext(
            new UiState
            {
                Chat = ChatDomainState.Empty with
                {
                    Sessions = [new SessionInfo(SessionId.Create(session.Id), session.Title, session.CreatedAt, session.UpdatedAt, "active")],
                },
            },
            60,
            20,
            new PanelServices { SessionStore = store });

        _ = panel.Build(baseCtx);
        await Assert.That(panel.OnKey(UiKey.ForChar('r'), baseCtx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('X'), baseCtx)).IsTrue();
        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.Enter), baseCtx)).IsTrue();

        await Assert.That(store.Updated.Count).IsEqualTo(1);
        await Assert.That(store.Updated[0].Title).IsEqualTo("BetaX");
        await Assert.That(WidgetFixtures.Joined(panel.Build(baseCtx))).Contains("BetaX");
    }

    [Test]
    public async Task Delete_ConfirmsAndDeletesThroughSessionStore()
    {
        Session first = MakeSession("aaa11111", "Beta");
        Session second = MakeSession("bbb22222", "Alpha");
        var store = new SessionStoreFake(first, second);
        var panel = new CellForgeSessionSidebarPanel();
        var baseCtx = new PanelContext(
            new UiState
            {
                Chat = ChatDomainState.Empty with
                {
                    ActiveSessionId = SessionId.Create(first.Id),
                    Sessions =
                    [
                        new SessionInfo(SessionId.Create(first.Id), first.Title, first.CreatedAt, first.UpdatedAt, "active"),
                        new SessionInfo(SessionId.Create(second.Id), second.Title, second.CreatedAt, second.UpdatedAt, "active"),
                    ],
                },
            },
            60,
            20,
            new PanelServices { SessionStore = store });

        _ = panel.Build(baseCtx);
        _ = panel.OnKey(new UiKey(UiKeyCode.Down), baseCtx);
        await Assert.That(panel.OnKey(UiKey.ForChar('d'), baseCtx)).IsTrue();
        await Assert.That(store.Deleted.Count).IsEqualTo(0);

        // The active session cannot be deleted even after arming.
        _ = panel.OnKey(new UiKey(UiKeyCode.Up), baseCtx);
        _ = panel.OnKey(UiKey.ForChar('d'), baseCtx);
        await Assert.That(panel.OnKey(UiKey.ForChar('d'), baseCtx)).IsTrue();
        await Assert.That(store.Deleted.Count).IsEqualTo(0);
        await Assert.That(WidgetFixtures.Joined(panel.Build(baseCtx))).Contains("cannot delete the active session");

        _ = panel.OnKey(new UiKey(UiKeyCode.Down), baseCtx);
        await Assert.That(panel.OnKey(UiKey.ForChar('d'), baseCtx)).IsTrue();
        await Assert.That(panel.OnKey(UiKey.ForChar('d'), baseCtx)).IsTrue();
        await Assert.That(store.Deleted).Contains("bbb22222");
    }

    [Test]
    public async Task F5_RefreshesRowsFromSessionStore()
    {
        Session session = MakeSession("aaa11111", "Fresh title");
        var store = new SessionStoreFake(session);
        var panel = new CellForgeSessionSidebarPanel();
        var ctx = new PanelContext(
            new UiState
            {
                Chat = ChatDomainState.Empty,
            },
            60,
            20,
            new PanelServices { SessionStore = store });

        await Assert.That(panel.OnKey(new UiKey(UiKeyCode.F5), ctx)).IsTrue();
        await Assert.That(WidgetFixtures.Joined(panel.Build(ctx))).Contains("Fresh title");
    }

    private static Session MakeSession(string id, string title) =>
        Session.Create("/repo", "code", "test", "test-model", title) with { Id = id };

    private sealed class RecordingGateway : IPanelSessionGateway
    {
        public List<string> Opened { get; } = [];

        public string? GetDirectory(string sessionId) => null;

        public string? GetStatusText(string sessionId) => null;

        public string? GetBranch(string sessionId) => null;

        public bool GetIsDirty(string sessionId) => false;

        public bool? GetIsSubagent(string sessionId) => null;

        public Task<bool> OpenPanelSessionAsync(string sessionId)
        {
            Opened.Add(sessionId);
            return Task.FromResult(true);
        }
    }

    private sealed class SessionStoreFake(params Session[] sessions) : ISessionStore
    {
        private readonly Dictionary<string, Session> _sessions = sessions.ToDictionary(s => s.Id, StringComparer.Ordinal);

        public List<Session> Updated { get; } = [];

        public List<string> Deleted { get; } = [];

        public Task<Result<Session>> CreateAsync(string directory, string agentName, string providerId, string modelId, CancellationToken ct = default) =>
            Task.FromResult(Result.Failure<Session>("not supported"));

        public Task<Result<Session>> GetAsync(string sessionId, CancellationToken ct = default) =>
            _sessions.TryGetValue(sessionId, out Session? s)
                ? Task.FromResult(Result.Success(s))
                : Task.FromResult(Result.Failure<Session>($"Session '{sessionId}' not found."));

        public Task<Result<IReadOnlyList<Session>>> ListAsync(string? projectId = null, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<Session>>(_sessions.Values.ToList()));

        public Task<Result> AppendMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result> UpdateMessageAsync(string sessionId, AgentMessage message, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<IReadOnlyList<AgentMessage>>> GetMessagesAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success<IReadOnlyList<AgentMessage>>([]));

        public Task<Result> DeleteAsync(string sessionId, CancellationToken ct = default)
        {
            Deleted.Add(sessionId);
            _sessions.Remove(sessionId);
            return Task.FromResult(Result.Success());
        }

        public Task<Result> UpdateAsync(Session session, CancellationToken ct = default)
        {
            Updated.Add(session);
            _sessions[session.Id] = session;
            return Task.FromResult(Result.Success());
        }

        public Task<Result<SessionMetadata>> GetStatsAsync(string sessionId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success(SessionMetadata.Empty));

        public Task<Result> UpdateStatsAsync(string sessionId, SessionMetadata metadata, CancellationToken ct = default) =>
            Task.FromResult(Result.Success());

        public Task<Result<int>> DeleteMessagesAfterAsync(string sessionId, string messageId, CancellationToken ct = default) =>
            Task.FromResult(Result.Success(0));
    }
}
