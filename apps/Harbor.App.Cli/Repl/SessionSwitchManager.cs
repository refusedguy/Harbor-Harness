using Harbor.Ui.App.Sessions;
using System.Collections.Immutable;
using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.App.Cli.Commands;
using Harbor.App.Cli.Repl.Commands;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.Projection;
using Harbor.Registries.Agents;

using Harbor.Ui.App.State;
namespace Harbor.App.Cli.Repl;

/// <summary>
///     Narrow target surface for the session-switch coordinator steps (#197):
///     steps talk to this contract, never directly to <see cref="ITuiCommandSurface" />
///     (fixes the Feature Envy spread across Bridge/Timeline/Selection/Screen).
/// </summary>
internal interface ISessionSwitchTarget
{
    /// <summary>Denial message when the switch must not start, null when clear.</summary>
    string? CheckGuard(string sessionId);
    /// <summary>Load the session (announces store/load failures, null on failure).</summary>
    Task<Session?> LoadSessionAsync(string sessionId, CancellationToken ct);
    /// <summary>Resolve the session's agent (announces failures, null on failure).</summary>
    AgentDefinition? ResolveAgent(Session session);
    /// <summary>Bind the loaded session + agent definition to the host.</summary>
    void ApplySession(Session session, AgentDefinition definition);
    /// <summary>Full context swap + history replay; returns history on success, null otherwise.</summary>
    Task<IReadOnlyList<AgentMessage>?> ReplayHistoryAsync(Session session, int restoreScrollOffset, CancellationToken ct);
    /// <summary>Recompute token totals + sidebar identity for the target session.</summary>
    Task RefreshSidebarAsync(Session session, IReadOnlyList<AgentMessage>? history, CancellationToken ct);
    /// <summary>Announce a status line.</summary>
    void Announce(string line);
}

/// <summary>
///     Session lifecycle behind the REPL (SRP extraction from the runner):
///     full-context switches with history replay, quick-switch slots, session
///     list sync into the TEA store, and welcome-time chrome seeding (sidebar
///     identity, slot seeding). Collaborates through <see cref="ITuiCommandSurface"/>.
///     The <c>onSwitched</c> hook lets the owner drop cross-cutting state
///     (queued prompts) without the manager knowing the prompt pipeline.
/// </summary>
internal sealed class SessionSwitchManager(
    ITuiCommandSurface host,
    Action onSwitched,
    Action? onSessionApplied = null)
{
    private readonly QuickSwitchSlots _quickSwitch = new();
    private IReadOnlyList<Session> _lastListedSessions = Array.Empty<Session>();
    // In-memory per-session scroll offsets only: rows are terminal-geometry
    // dependent and meaningless across a fresh terminal/reattach, so persistence
    // across process restarts is intentionally out of scope (decision for #37).
    private readonly Dictionary<string, int> _sessionScrollOffsets = new(StringComparer.Ordinal);
    private readonly Lock _sessionScrollLock = new();

    internal void RememberScroll(string sessionId, int offset)
    {
        lock (_sessionScrollLock)
        {
            _sessionScrollOffsets[sessionId] = Math.Max(0, offset);
        }
    }

    internal int RecallScroll(string sessionId)
    {
        lock (_sessionScrollLock)
        {
            return _sessionScrollOffsets.TryGetValue(sessionId, out int offset) ? offset : 0;
        }
    }

    /// <summary>Most recent store session snapshot shared by picker and shell rows.</summary>
    public IReadOnlyList<Session> LastListedSessions => _lastListedSessions;

    /// <summary>Messages requested per history page (initial tail and scroll-up).</summary>
    internal const int HistoryPageSize = 50;

    private readonly Lock _historyPagingLock = new();
    private string? _historySessionId;
    private string? _historyOldestCursor;
    private bool _historyHasEarlier;
    private bool _historyLoadingEarlier;

    /// <summary>Record the tail page loaded for <paramref name="sessionId" />.</summary>
    internal void RecordPagedHistory(string sessionId, SessionMessagePage page)
    {
        lock (_historyPagingLock)
        {
            _historySessionId = sessionId;
            _historyOldestCursor = page.NextCursor
                ?? (page.Messages.Count > 0 ? page.Messages[0].Id : null);
            _historyHasEarlier = page.HasEarlier;
            _historyLoadingEarlier = false;
        }
    }

    /// <summary>Drop paging state when a session is hydrated through another path.</summary>
    internal void ResetPagedHistory()
    {
        lock (_historyPagingLock)
        {
            _historySessionId = null;
            _historyOldestCursor = null;
            _historyHasEarlier = false;
            _historyLoadingEarlier = false;
        }
    }

    /// <summary>
    ///     Load the page before the oldest loaded message and prepend its blocks,
    ///     lines and timeline geometry without moving the anchored viewport.
    /// </summary>
    internal async Task<bool> LoadEarlierHistoryAsync(CancellationToken ct)
    {
        if (host.SessionStore is not IPagedSessionStore paged)
        {
            return false;
        }

        string sessionId = host.SessionModel.Id;
        string? before;
        lock (_historyPagingLock)
        {
            if (!string.Equals(_historySessionId, sessionId, StringComparison.Ordinal)
                || !_historyHasEarlier
                || _historyLoadingEarlier
                || string.IsNullOrEmpty(_historyOldestCursor))
            {
                return false;
            }

            _historyLoadingEarlier = true;
            before = _historyOldestCursor;
        }

        try
        {
            var pageResult = await paged
                .GetMessagesPageAsync(sessionId, HistoryPageSize, before, ct)
                .ConfigureAwait(false);
            if (pageResult.IsFailure)
            {
                host.Bridge.AppendSystemLine("! " + pageResult.Error);
                host.WakeUp();
                return false;
            }

            if (!string.Equals(host.SessionModel.Id, sessionId, StringComparison.Ordinal))
            {
                return false;
            }

            SessionMessagePage page = pageResult.Value;
            if (page.Messages.Count > 0)
            {
                host.Bridge.PrependHistory(page.Messages);
                var lines = ToChatLines(page.Messages);
                _ = host.Store.Dispatch(new HarborAppMsg.PrependLines(lines));
            }

            lock (_historyPagingLock)
            {
                if (string.Equals(_historySessionId, sessionId, StringComparison.Ordinal))
                {
                    _historyOldestCursor = page.NextCursor
                        ?? (page.Messages.Count > 0 ? page.Messages[0].Id : _historyOldestCursor);
                    _historyHasEarlier = page.HasEarlier;
                }
            }

            host.WakeUp();
            return true;
        }
        finally
        {
            lock (_historyPagingLock)
            {
                if (string.Equals(_historySessionId, sessionId, StringComparison.Ordinal))
                {
                    _historyLoadingEarlier = false;
                }
            }
        }
    }

    /// <summary>
    ///     Coordinator: guard → load → resolve → apply → replay → sidebar →
    ///     sync → announce. Each step lives on <see cref="ISessionSwitchTarget" />;
    ///     this method only sequences them (#197).
    /// </summary>
    public async Task SwitchToSessionAsync(string sessionId, CancellationToken ct)
    {
        ISessionSwitchTarget target = new HostSwitchTarget(host, this);

        if (target.CheckGuard(sessionId) is { } denial)
        {
            target.Announce(denial);
            return;
        }

        if (await target.LoadSessionAsync(sessionId, ct).ConfigureAwait(false) is not { } loaded)
        {
            return;
        }

        if (target.ResolveAgent(loaded) is not { } definition)
        {
            return;
        }

        string previousSessionId = host.SessionModel.Id;
        RememberScroll(previousSessionId, host.Store.State.Ui.ScrollOffset);
        host.Selection.Clear();
        _ = host.Store.Dispatch(new HarborAppMsg.MarkTabRead(SessionId.Create(previousSessionId)));
        _ = host.Store.Dispatch(new HarborAppMsg.MarkTabRead(SessionId.Create(loaded.Id)));

        target.ApplySession(loaded, definition);
        _quickSwitch.Push(loaded.Id);
        onSessionApplied?.Invoke();

        var history = await target.ReplayHistoryAsync(loaded, RecallScroll(loaded.Id), ct).ConfigureAwait(false);
        await target.RefreshSidebarAsync(loaded, history, ct).ConfigureAwait(false);

        await SyncSessionsToStoreAsync(ct).ConfigureAwait(false);
        target.Announce($"⇄ сессия → {loaded.Title} ({loaded.Id[..Math.Min(8, loaded.Id.Length)]})");
        // Issue #389 — a session switch is what opens a tab. Idempotent by
        // construction, since OpenTab activates an already-open session instead
        // of appending a duplicate, so this is safe on every switch.
        _ = host.Store.Dispatch(new HarborAppMsg.OpenTab(
            new SessionTab(
                SessionId.Create(loaded.Id),
                SessionTabLabel.Format(loaded.Id, loaded.Directory),
                WorkingDirectory: loaded.Directory)));
        onSwitched();
        host.WakeUp();
    }

    internal static ImmutableArray<ChatLine> ToChatLines(IReadOnlyList<AgentMessage> messages)
    {
        var lines = ImmutableArray.CreateBuilder<ChatLine>(messages.Count);
        for (int i = 0; i < messages.Count; i++)
        {
            (ChatRole role, string text) = SessionFactory.MessageToChatLine(messages[i]);
            lines.Add(new ChatLine(role, text));
        }

        return lines.ToImmutable();
    }

    public async Task SwitchToSlotAsync(char chord, CancellationToken ct)
    {
        if (_quickSwitch.Resolve(chord) is not { } sessionId)
        {
            host.Bridge.AppendSystemLine($"⇄ slot {chord}: пусто");
            return;
        }

        await SwitchToSessionAsync(sessionId, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     Session list sync (sprint UI-V2 P4): recent sessions from the store
    ///     go into the TEA store so the shell sidebar renders live.
    ///     The always-visible sidebar stays clean (session/model/agent/tokens
    ///     only). Best-effort — hosts without a session store skip silently.
    /// </summary>
    public async Task SyncSessionsToStoreAsync(CancellationToken ct)
    {
        if (host.SessionStore is not { } store)
        {
            return;
        }

        var listed = await store.ListAsync(ct: ct).ConfigureAwait(false);
        if (listed.IsFailure)
        {
            return;
        }

        PublishSessions(listed.Value);
    }

    private void PublishSessions(IReadOnlyList<Session> sessions)
    {
        _lastListedSessions = sessions;
        _ = host.Store.Dispatch(new HarborAppMsg.SyncSessions(
            sessions
                .Select(s => new SessionInfo(SessionId.Create(s.Id), s.Title, s.CreatedAt, s.UpdatedAt, "active", s.IsSubagent()))
                .ToImmutableArray(),
            SessionId.Create(host.SessionModel.Id)));
    }

    /// <summary>
    ///     Welcome-time chrome: sidebar identity + model before the first frame
    ///     paints, session list sync, quick-switch slot seeding (most-recent-
    ///     first, slot 1 = hottest). Best-effort — hosts without a session
    ///     store (smoke tests) skip slot seeding.
    /// </summary>
    public async Task SeedWelcomeChromeAsync(string model)
    {
        var ct = CancellationToken.None;
        if (host.Screen.Sidebar is { } sidebar)
        {
            int window = await host.ResolveContextWindowAsync(
                host.SessionModel.ProviderId, host.SessionModel.Model, ct).ConfigureAwait(false);
            sidebar.State = sidebar.State with
            {
                SessionTitle = host.SessionModel.Title,
                SessionId = host.SessionModel.Id,
                Model = model,
                Agent = host.SessionModel.Agent,
                MessageCount = 0,
                ContextWindow = window,
                Directory = host.SessionModel.Directory,
                DirectoryDisplay = SideBarDirectory.TailTruncate(host.SessionModel.Directory),
                ContextTokens = 0,
            };
        }

        await SyncSessionsToStoreAsync(ct).ConfigureAwait(false);
        // Attach's synthetic "connecting" row is replaced by the real session
        // tab once bootstrap resolves it; it is not a tab the user can switch
        // back to.
        if (!string.Equals(host.SessionModel.Id, AttachRunner.PlaceholderSessionId, StringComparison.Ordinal))
        {
            _ = host.Store.Dispatch(new HarborAppMsg.OpenTab(
                new SessionTab(
                    SessionId.Create(host.SessionModel.Id),
                    SessionTabLabel.Format(host.SessionModel.Id, host.SessionModel.Directory),
                    WorkingDirectory: host.SessionModel.Directory)));
        }

        if (host.SessionStore is { } store
            && await store.ListAsync(ct: ct).ConfigureAwait(false) is { IsSuccess: true } listed)
        {
            #pragma warning disable CFE0001
            // CFE0001 baseline: the CFE0001 census in CfeValueBaselineTests.
            // Guarded by a RECURSIVE PATTERN: 'is { IsSuccess: true } listed' -- the guard is a
            // property pattern on the result, which the analyzer does not model.
            var recent = listed.Value;
            #pragma warning restore CFE0001
            for (int i = 0; i < recent.Count && i < QuickSwitchSlots.Count; i++)
            {
                _quickSwitch.Assign(i + 1, recent[i].Id);
            }
        }

        host.WakeUp();
    }

    /// <summary>
    ///     Opens the session-switch palette — the REPL's answer to the tab
    ///     strip's <c>Ctrl+T</c> open/switch action (#389). Lives here, next to
    ///     the switch coordinator, so the keyboard and the palette can never
    ///     disagree about what "switch session" opens: both go through
    ///     <see cref="SessionsCommand" />.
    /// </summary>
    public void OpenSessionsPalette() =>
        TaskFireAndForget.Forget(
            SessionsCommand.ShowSwitchListAsync(host, CancellationToken.None));

    /// <summary>
    ///     Loads stored sessions and opens the grouped picker overlay. Returns
    ///     false when the host has no CellForge picker so the command keeps its
    ///     palette fallback.
    /// </summary>
    public async Task<bool> TryOpenSessionPickerAsync(CancellationToken ct)
    {
        if (host is not CellForgeReplRunner runner || host.SessionStore is not { } store)
        {
            return false;
        }

        runner.Overlays.SessionPicker.ShowLoading();
        var listed = await store.ListAsync(ct: ct).ConfigureAwait(false);
        if (listed.IsFailure)
        {
            runner.Overlays.SessionPicker.ShowError(listed.Error);
            return true;
        }

        PublishSessions(listed.Value);
        runner.Overlays.SessionPicker.Show(BuildPickerEntries(listed.Value));
        return true;
    }

    /// <summary>Persists an inline rename from the sessions picker.</summary>
    public async Task<bool> RenameSessionAsync(string sessionId, string newTitle, CancellationToken ct)
    {
        if (host is not CellForgeReplRunner runner || host.SessionStore is not { } store)
        {
            return false;
        }

        string title = (newTitle ?? string.Empty).Trim();
        if (title.Length == 0 || title.Length > SessionListSearchModel.MaxTitleLength)
        {
            runner.Overlays.SessionPicker.SetNotice($"Title must be 1–{SessionListSearchModel.MaxTitleLength} characters");
            return false;
        }

        if (string.Equals(sessionId, host.SessionModel.Id, StringComparison.Ordinal) && host.Agent.IsRunning())
        {
            runner.Overlays.SessionPicker.SetNotice("Session is busy — wait for the turn to finish");
            return false;
        }

        var loaded = await store.GetAsync(sessionId, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            runner.Overlays.SessionPicker.SetNotice("! " + loaded.Error);
            await RefreshPickerFromStoreAsync(ct).ConfigureAwait(false);
            return false;
        }

        Session updated = loaded.Value with { Title = title };
        var saved = await store.UpdateAsync(updated, ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            runner.Overlays.SessionPicker.SetNotice("! " + saved.Error);
            await RefreshPickerFromStoreAsync(ct).ConfigureAwait(false);
            return false;
        }

        if (string.Equals(sessionId, host.SessionModel.Id, StringComparison.Ordinal))
        {
            host.SessionModel = updated;
            if (host.Screen.Sidebar is { } sidebar)
            {
                sidebar.State = sidebar.State with { SessionTitle = title };
            }

            runner.ApplySessionTitle();
        }

        await RefreshPickerFromStoreAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Deletes a non-current session after the picker confirm.</summary>
    public async Task<bool> DeleteSessionAsync(SessionPickerEntry entry, CancellationToken ct)
    {
        if (host is not CellForgeReplRunner runner || host.SessionStore is not { } store)
        {
            return false;
        }

        if (entry.IsBusy || (entry.IsActive && entry.IsRunning))
        {
            runner.Overlays.SessionPicker.SetNotice("Session is busy — wait for the turn to finish");
            await RefreshPickerFromStoreAsync(ct).ConfigureAwait(false);
            return false;
        }

        if (entry.IsActive || string.Equals(entry.SessionId, host.SessionModel.Id, StringComparison.Ordinal))
        {
            runner.Overlays.SessionPicker.SetNotice("Cannot delete the current session");
            await RefreshPickerFromStoreAsync(ct).ConfigureAwait(false);
            return false;
        }

        var deleted = await store.DeleteAsync(entry.SessionId, ct).ConfigureAwait(false);
        if (deleted.IsFailure)
        {
            runner.Overlays.SessionPicker.SetNotice("! " + deleted.Error);
            await RefreshPickerFromStoreAsync(ct).ConfigureAwait(false);
            return false;
        }

        SessionId id = SessionId.Create(entry.SessionId);
        if (host.Store.State.Chat.TabStrip.Contains(id))
        {
            _ = host.Store.Dispatch(new HarborAppMsg.CloseTab(id));
        }

        await RefreshPickerFromStoreAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Creates a fresh session from Ctrl+N inside the picker.</summary>
    public async Task<bool> CreateSessionFromPickerAsync(CancellationToken ct)
    {
        if (host is not CellForgeReplRunner runner)
        {
            return false;
        }

        if (host.Agent.IsRunning())
        {
            runner.Overlays.SessionPicker.SetNotice("Agent is busy — wait for the turn to finish");
            return false;
        }

        string before = host.SessionModel.Id;
        await new NewSessionCommand()
            .ExecuteAsync(new TuiCommandContext(host, "new"), ct)
            .ConfigureAwait(false);
        if (string.Equals(host.SessionModel.Id, before, StringComparison.Ordinal))
        {
            return false;
        }

        runner.Overlays.SessionPicker.Hide();
        return true;
    }

    /// <summary>Loads the preview metadata and recent prompt on demand.</summary>
    public async Task LoadSessionPreviewAsync(SessionPickerEntry entry, CancellationToken ct)
    {
        if (host is not CellForgeReplRunner runner || host.SessionStore is not { } store)
        {
            return;
        }

        var messages = await store.GetMessagesAsync(entry.SessionId, ct).ConfigureAwait(false);
        if (messages.IsFailure)
        {
            return;
        }

        runner.Overlays.SessionPicker.UpdatePreview(
            entry.SessionId,
            messages.Value.Count,
            LastUserPrompt(messages.Value));
    }

    private async Task RefreshPickerFromStoreAsync(CancellationToken ct)
    {
        if (host is not CellForgeReplRunner runner || host.SessionStore is not { } store)
        {
            return;
        }

        var listed = await store.ListAsync(ct: ct).ConfigureAwait(false);
        if (listed.IsSuccess)
        {
            PublishSessions(listed.Value);
            if (runner.Overlays.SessionPicker.Visible)
            {
                runner.Overlays.SessionPicker.UpdateEntries(BuildPickerEntries(listed.Value));
            }
        }
        else
        {
            runner.Overlays.SessionPicker.SetNotice("! " + listed.Error);
        }
    }

    private IReadOnlyList<SessionPickerEntry> BuildPickerEntries(IReadOnlyList<Session> sessions)
    {
        CellForgeReplRunner? runner = host as CellForgeReplRunner;
        bool running = host.Agent.IsRunning();
        bool awaiting = host is CellForgeReplRunner awaitingRunner && awaitingRunner.IsAwaitingApproval;
        TabStripState strip = host.Store.State.Chat.TabStrip;
        string activeId = host.SessionModel.Id;
        var entries = new List<SessionPickerEntry>(sessions.Count);
        foreach (Session session in sessions)
        {
            if (session.IsSubagent())
            {
                continue;
            }

            bool active = string.Equals(session.Id, activeId, StringComparison.Ordinal);
            bool unread = strip.Find(SessionId.Create(session.Id))?.HasUnread == true;
            SessionPickerStatus status = SessionRowProjection.ResolveStatus(
                session,
                active,
                running,
                awaiting,
                unread);
            bool pinned = runner?.Overlays.SessionPicker.IsPinned(session.Id) == true;
            bool busy = active && running;
            entries.Add(SessionRowProjection.CreatePickerEntry(session, active, busy, status, pinned));
        }

        return entries;
    }

    private static string LastUserPrompt(IReadOnlyList<AgentMessage> messages)
    {
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i] is not UserMessage user || string.IsNullOrWhiteSpace(user.Content))
            {
                continue;
            }

            string line = user.Content
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split('\n')[0]
                .Trim();
            if (line.Length == 0)
            {
                continue;
            }

            return line.Length > 160 ? line[..159] + "…" : line;
        }

        return string.Empty;
    }

    /// <summary>Refresh sidebar identity/usage for <paramref name="session" />.</summary>
    public Task RefreshSidebarAsync(Session session, IReadOnlyList<AgentMessage>? history, CancellationToken ct) =>
        new HostSwitchTarget(host, this).RefreshSidebarAsync(session, history, ct);

    /// <summary>
    ///     Default <see cref="ISessionSwitchTarget" /> over <see cref="ITuiCommandSurface" />:
    ///     owns every host touchpoint (Bridge/Timeline/Selection/Screen/Sidebar/
    ///     Agent) so the coordinator steps stay envy-free (#197).
    /// </summary>
    private sealed class HostSwitchTarget(ITuiCommandSurface host, SessionSwitchManager manager) : ISessionSwitchTarget
    {
        public string? CheckGuard(string sessionId)
        {
            if (sessionId == host.SessionModel.Id)
            {
                return "⇄ уже в этой сессии";
            }

            if (host.Agent.IsRunning())
            {
                return "⇄ агент занят — сессия не переключена";
            }

            return null;
        }

        public async Task<Session?> LoadSessionAsync(string sessionId, CancellationToken ct)
        {
            if (host.SessionStore is not { } store)
            {
                Announce("⇄ переключение недоступно: хост без хранилища сессий");
                return null;
            }

            var loaded = await store.GetAsync(sessionId, ct).ConfigureAwait(false);
            if (loaded.IsFailure)
            {
                Announce("! " + loaded.Error);
                return null;
            }

            return loaded.Value;
        }

        public AgentDefinition? ResolveAgent(Session session)
        {
            var definition = host.AgentRegistry.GetAgent(AgentName.Create(session.Agent));
            if (definition.IsFailure)
            {
                Announce("! " + definition.Error);
                return null;
            }

            return definition.Value;
        }

        public void ApplySession(Session session, AgentDefinition definition)
        {
            host.Agent.Initialize(session, definition);
            host.SessionModel = session;
        }

        public async Task<IReadOnlyList<AgentMessage>?> ReplayHistoryAsync(
            Session session, int restoreScrollOffset, CancellationToken ct)
        {
            // Full context swap: drop old blocks/selection/tracking, then replay
            // the target session's persisted history so the switch lands on a
            // live transcript instead of an empty feed.
            host.Bridge.ResetMessageTracking();
            host.Timeline.Clear();
            host.Selection.Clear();
            host.ScrollTimelineToEnd();
            manager.ResetPagedHistory();

            IReadOnlyList<AgentMessage>? messages = null;
            if (host.SessionStore is { } store)
            {
                bool usedPage = false;
                if (store is IPagedSessionStore paged)
                {
                    var page = await paged
                        .GetMessagesPageAsync(session.Id, HistoryPageSize, null, ct)
                        .ConfigureAwait(false);
                    if (page.IsSuccess)
                    {
                        // Close unclosed turns at the true tail of the transcript;
                        // earlier pages are prepended raw because their tool calls
                        // may be answered in the already-loaded newer pages.
                        messages = TranscriptInspector.CloseUnclosedToolCalls(page.Value.Messages);
                        manager.RecordPagedHistory(session.Id, page.Value);
                        usedPage = true;
                    }
                    else
                    {
                        Announce("! " + page.Error + " — показан исходный журнал сессии");
                    }
                }

                if (!usedPage)
                {
                    // #1744: the TRANSCRIPT, not the raw message list. A session whose
                    // last turn was cut in half is replayed with the interrupted calls
                    // closed and marked, so the reader SEES that the turn was never
                    // closed instead of wondering why a tool call has no answer.
                    var transcript = await store.GetTranscriptAsync(session.Id, ct).ConfigureAwait(false);
                    if (transcript.IsSuccess)
                    {
                        messages = transcript.Value.Messages;
                    }
                    else
                    {
                        // The failure arm, and it is LOUD: a store that cannot report
                        // a transcript state (an out-of-tree one) still has its
                        // messages, so the reader gets them — without the
                        // interrupted-turn marker, which is less and not wrong — but
                        // the gap is said out loud instead of passing for a whole
                        // transcript.
                        Announce("! " + transcript.Error + " — показан исходный журнал сессии");

                        var history = await store.GetMessagesAsync(session.Id, ct).ConfigureAwait(false);
                        messages = history.IsSuccess ? history.Value : null;
                    }
                }
            }

            if (messages is { Count: > 0 })
            {
                host.Bridge.ReplayHistory(messages);
            }

            var lines = messages is null
                ? ImmutableArray<ChatLine>.Empty
                : ToChatLines(messages);
            SessionStoreHydration.Hydrate(host.Store, session, lines, restoreScrollOffset, messages);
            return messages;
        }

        public async Task RefreshSidebarAsync(Session session, IReadOnlyList<AgentMessage>? history, CancellationToken ct)
        {
            if (host.Screen.Sidebar is not { } sidebar)
            {
                return;
            }

            int window = await host.ResolveContextWindowAsync(
                session.ProviderId, session.Model, ct).ConfigureAwait(false);
            sidebar.State = sidebar.State with
            {
                SessionTitle = session.Title,
                SessionId = session.Id,
                Model = $"{session.ProviderId}/{session.Model}",
                Agent = session.Agent,
                MessageCount = host.Timeline.Count,
                ContextWindow = window,
                Directory = session.Directory,
                DirectoryDisplay = SideBarDirectory.TailTruncate(session.Directory),
            };
            CostSnapshot cost = host.Store.State.Chat.Cost;
            if (cost == default)
            {
                SessionMetadata seed = SideBarUsageSync.SeedMetadata(session, history);
                cost = SideBarUsageSync.CostFromMetadata(seed);
            }

            SideBarUsageSync.ApplyToSidebar(
                sidebar,
                cost,
                host.Timeline.Count,
                session.Directory);
        }

        public void Announce(string line) => host.Bridge.AppendSystemLine(line);
    }
}
