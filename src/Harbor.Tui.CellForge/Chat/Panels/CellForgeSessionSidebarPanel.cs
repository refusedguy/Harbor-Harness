using System.Collections.Immutable;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Ui.Framework.Overlays;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Projection;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Panels;

/// <summary>
///     Cell-native session sidebar panel: lists known sessions with the active
///     row highlighted. Rows are selectable; Enter opens the selected session,
///     pin/rename/delete/scope keys fold through <see cref="SessionSidebarState"/>,
///     rename/delete persist through <see cref="ISessionStore"/> when present,
///     and F5 reloads the session snapshot from the store.
/// </summary>
public sealed class CellForgeSessionSidebarPanel : CellForgePanelBase
{
    private const string PinGlyph = "*";
    private const string ArmedGlyph = "!";

    private readonly object _gate = new();
    private SessionSidebarState _state = SessionSidebarState.Empty;
    private ImmutableArray<SessionInfo> _lastSessions;
    private bool _sessionsInitialized;
    private bool _loading;
    private string? _loadError;
    private string _notice = string.Empty;

    /// <inheritdoc />
    public override string Id => "session-sidebar";

    /// <inheritdoc />
    public override string Title => "Sessions";

    /// <inheritdoc />
    public override TuiPanelPlacement DefaultPlacement => TuiPanelPlacement.Left;

    /// <inheritdoc />
    public override int DefaultSize => 32;

    /// <summary>
    ///     Server-search debounce (ms) for the session-list dialog. Passthrough
    ///     of <see cref="SessionListSearchModel.ServerDebounceMs"/> so host
    ///     wiring and the pure model can never drift apart.
    /// </summary>
    internal static int SearchDebounceMs => SessionListSearchModel.ServerDebounceMs;

    /// <summary>Persistent scope key. Passthrough of the model key (issue #1483).</summary>
    internal static string ScopePersistKey => SessionSidebarState.ScopeKey;

    private protected override IReadOnlyList<PanelLine> Render(PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        var sessions = ctx.State.Chat.Sessions;
        List<PanelLine> rows;
        lock (_gate)
        {
            if (!_sessionsInitialized || !_lastSessions.Equals(sessions))
            {
                _state = _state.MergeSessions(ToRows(ctx, sessions));
                _lastSessions = sessions;
                _sessionsInitialized = true;
            }

            string cwd = ctx.State.Ui.ResolvePanelDirectory(Id);
            var visible = _state.VisibleRows(cwd);
            _state = _state.Move(0, visible.Count);
            rows = RenderRowsLocked(ctx, visible);
        }

        return rows;
    }

    private List<PanelLine> RenderRowsLocked(PanelContext ctx, IReadOnlyList<SessionListRow> visible)
    {
        SessionId? activeId = ctx.State.Chat.ActiveSessionId;
        string? selectedId = SessionSidebarState.SelectedId(visible, _state.Cursor);
        var rows = new List<PanelLine>(visible.Count + 5)
        {
            PanelView.Section($"Sessions ({visible.Count})"),
            PanelView.Rule(ctx.Width),
        };

        if (visible.Count == 0)
        {
            if (_loading)
            {
                rows.Add(PanelView.Hint("(loading sessions…)"));
            }
            else if (!string.IsNullOrEmpty(_loadError))
            {
                rows.Add(PanelView.Error(PanelText.Truncate(_loadError, Math.Max(1, ctx.Width - 2))));
                rows.Add(PanelView.Hint("F5 retry"));
            }
            else
            {
                rows.Add(PanelView.Hint("(no sessions)"));
                rows.Add(PanelView.Label("Start a new session to see it here."));
            }
        }
        else
        {
            int maxVisible = Math.Max(2, ctx.Height - 5);
            int start = Math.Max(0, Math.Min(_state.Cursor - maxVisible + 1, Math.Max(0, visible.Count - maxVisible)));
            int end = Math.Min(visible.Count, start + maxVisible);
            if (start > 0)
            {
                rows.Add(PanelView.Hint($"↑ {start} more above"));
            }

            for (int i = start; i < end; i++)
            {
                SessionListRow row = visible[i];
                bool active = activeId is { } activeSession
                    && string.Equals(row.SessionId, activeSession.Value, StringComparison.Ordinal);
                string pin = row.IsPinned ? PinGlyph + " " : string.Empty;
                string armed = _state.IsDeleteArmed(row.SessionId) ? ArmedGlyph : string.Empty;
                string title = _state.RenameDraft is not null && i == _state.Cursor
                    ? _state.RenameDraft + "|"
                    : row.Title;
                string body = $"{(active ? "●" : " ")} {pin}{PanelText.Truncate(title, Math.Max(1, ctx.Width - 6))}{armed}";
                PanelLine line = PanelView.Row(body, i == _state.Cursor);
                if (i != _state.Cursor && active)
                {
                    line = line with { Kind = PanelLineKind.Success };
                }

                rows.Add(line);
            }

            if (end < visible.Count)
            {
                rows.Add(PanelView.Hint($"↓ {visible.Count - end} more below"));
            }
        }

        string scope = _state.Scope == SessionListScope.Cwd ? "cwd" : "all";
        string status = !string.IsNullOrEmpty(_notice)
            ? _notice + " · "
            : !string.IsNullOrEmpty(_loadError) ? _loadError + " · " : string.Empty;
        string editing = _state.RenameDraft is not null
            ? "Enter save · Esc cancel"
            : "Enter open · p pin · r rename · d delete · s scope · F5 refresh · Esc cancel";
        rows.Add(PanelView.Hint($"scope:{scope} · {status}{editing}"));
        return rows;
    }

    /// <inheritdoc />
    public override bool OnKey(UiKey key, PanelContext ctx)
    {
        Ensure.NotNull(ctx);
        if (key.Mods.IsCommandModifier())
        {
            return false;
        }

        if (key.Code == UiKeyCode.F5)
        {
            RefreshSessions(ctx);
            return true;
        }

        lock (_gate)
        {
            string cwd = ctx.State.Ui.ResolvePanelDirectory(Id);
            var visible = _state.VisibleRows(cwd);
            string? id = SessionSidebarState.SelectedId(visible, _state.Cursor);
            bool editing = _state.RenameDraft is not null;

            switch (key.Code)
            {
                case UiKeyCode.Up:
                    _state = _state.Move(-1, visible.Count);
                    return true;
                case UiKeyCode.Down:
                    _state = _state.Move(1, visible.Count);
                    return true;
                case UiKeyCode.PageUp:
                    _state = _state.Move(-Math.Max(1, ctx.Height - 5), visible.Count);
                    return true;
                case UiKeyCode.PageDown:
                    _state = _state.Move(Math.Max(1, ctx.Height - 5), visible.Count);
                    return true;
                case UiKeyCode.Home:
                    _state = _state.Move(-Math.Max(0, _state.Cursor), visible.Count);
                    return true;
                case UiKeyCode.End:
                    _state = _state.Move(Math.Max(0, visible.Count - 1 - _state.Cursor), visible.Count);
                    return true;
                case UiKeyCode.Backspace:
                    _state = editing ? _state.RenameBackspace() : _state.SetQuery(Backspace(_state.Query));
                    return true;
                case UiKeyCode.Escape:
                    if (editing || _state.DeleteArmedId is not null)
                    {
                        _state = _state.CancelInteraction();
                    }
                    else
                    {
                        _state = _state.SetQuery(string.Empty);
                    }

                    return true;
                case UiKeyCode.Enter:
                    if (editing)
                    {
                        string draft = _state.RenameDraft ?? string.Empty;
                        _state.CommitRename(id, out var renamed);
                        _state = renamed;
                        if (id is not null)
                        {
                            PersistRename(ctx, id, draft.Trim());
                        }

                        return true;
                    }

                    if (id is null)
                    {
                        return true;
                    }

                    OpenSession(ctx, id);
                    return true;
                case UiKeyCode.Char when !key.Mods.AcceptsTypedChar():
                    return false;
                case UiKeyCode.Char when (key.Character is 'p' or 'P') && !editing:
                    _state = _state.TogglePin(id, cwd);
                    _notice = string.Empty;
                    return true;
                case UiKeyCode.Char when (key.Character is 'r' or 'R') && !editing:
                    _state = _state.BeginRename(CurrentTitle(visible, id));
                    _notice = string.Empty;
                    return true;
                case UiKeyCode.Char when (key.Character is 'd' or 'D') && !editing:
                    if (_state.IsDeleteArmed(id))
                    {
                        if (id is not null && IsActive(ctx, id))
                        {
                            _state = _state.CancelInteraction();
                            _notice = "cannot delete the active session";
                        }
                        else
                        {
                            _state.ConfirmDelete(id, out var deleted);
                            _state = deleted;
                            if (id is not null)
                            {
                                PersistDelete(ctx, id);
                            }
                        }
                    }
                    else
                    {
                        _state = _state.ArmDelete(id);
                        _notice = string.Empty;
                    }

                    return true;
                case UiKeyCode.Char when (key.Character is 's' or 'S') && !editing:
                    _state = _state.ToggleScope();
                    _notice = string.Empty;
                    return true;
                case UiKeyCode.Char when key.Character is not null:
                    _state = editing
                        ? _state.RenameType(key.Character.Value)
                        : _state.SetQuery(_state.Query + key.Character.Value);
                    return true;
                default:
                    return false;
            }
        }
    }

    private static string Backspace(string value) => value.Length == 0 ? string.Empty : value[..^1];

    private static bool IsActive(PanelContext ctx, string id) =>
        ctx.State.Chat.ActiveSessionId is { } active
        && string.Equals(active.Value, id, StringComparison.Ordinal);

    private static string? CurrentTitle(IReadOnlyList<SessionListRow> visible, string? id)
    {
        if (id is null)
        {
            return null;
        }

        for (int i = 0; i < visible.Count; i++)
        {
            if (string.Equals(visible[i].SessionId, id, StringComparison.Ordinal))
            {
                return visible[i].Title;
            }
        }

        return null;
    }

    private static IReadOnlyList<SessionListRow> ToRows(
        PanelContext ctx, IReadOnlyList<SessionInfo> sessions)
    {
        var rows = new List<SessionListRow>(sessions.Count);
        var dirs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tab in ctx.State.Chat.TabStrip.Tabs)
        {
            dirs[tab.SessionId.Value] = tab.WorkingDirectory;
        }

        for (int i = 0; i < sessions.Count; i++)
        {
            var session = sessions[i];
            string id = session.SessionId.Value;
            string dir = dirs.TryGetValue(id, out string? fromTab)
                ? fromTab
                : ctx.Deps.Sessions?.GetDirectory(id) ?? string.Empty;
            rows.Add(new SessionListRow(
                id,
                session.Title,
                dir,
                false,
                session.LastActivityAt));
        }

        return rows;
    }

    private static IReadOnlyList<SessionListRow> ToRows(
        PanelContext ctx, IReadOnlyList<Session> sessions)
    {
        var rows = new List<SessionListRow>(sessions.Count);
        for (int i = 0; i < sessions.Count; i++)
        {
            Session session = sessions[i];
            rows.Add(new SessionListRow(
                session.Id,
                session.Title,
                session.Directory,
                false,
                session.UpdatedAt));
        }

        return rows;
    }

    private static ImmutableArray<SessionInfo> ToInfos(IReadOnlyList<Session> sessions)
    {
        var builder = ImmutableArray.CreateBuilder<SessionInfo>(sessions.Count);
        for (int i = 0; i < sessions.Count; i++)
        {
            Session session = sessions[i];
            builder.Add(new SessionInfo(
                SessionId.Create(session.Id),
                session.Title,
                session.CreatedAt,
                session.UpdatedAt,
                "active",
                session.IsSubagent()));
        }

        return builder.ToImmutable();
    }

    private void SetNotice(string message)
    {
        lock (_gate)
        {
            _notice = message;
        }
    }

    private void OpenSession(PanelContext ctx, string id)
    {
        if (ctx.Deps.Sessions is not { } gateway)
        {
            SetNotice("session switching unavailable");
            return;
        }

        Task<bool> task = gateway.OpenPanelSessionAsync(id);
        Continue(
            task,
            opened =>
            {
                if (!opened)
                {
                    SetNotice("session not found");
                }
            },
            _ => SetNotice("session switch failed"));
    }

    private void PersistRename(PanelContext ctx, string id, string title)
    {
        if (ctx.Deps.SessionStore is not { } store)
        {
            SetNotice("renamed in view only (no session store)");
            return;
        }

        Task<string?> task = PersistRenameAsync(store, id, title);
        Continue(
            task,
            error =>
            {
                if (error is null)
                {
                    SetNotice($"renamed to {title}");
                    RefreshSessions(ctx);
                }
                else
                {
                    SetNotice("rename failed: " + error);
                }
            },
            _ => SetNotice("rename failed"));
    }

    private void PersistDelete(PanelContext ctx, string id)
    {
        if (ctx.Deps.SessionStore is not { } store)
        {
            SetNotice("deleted in view only (no session store)");
            return;
        }

        Task<string?> task = PersistDeleteAsync(store, id);
        Continue(
            task,
            error =>
            {
                if (error is null)
                {
                    SetNotice("session deleted");
                    if (ctx.Deps.Store is { } uiStore)
                    {
                        _ = uiStore.Dispatch(new ChatAppMsg.CloseTab(SessionId.Create(id)));
                    }

                    RefreshSessions(ctx);
                }
                else
                {
                    SetNotice("delete failed: " + error);
                    RefreshSessions(ctx);
                }
            },
            _ => SetNotice("delete failed"));
    }

    private void RefreshSessions(PanelContext ctx)
    {
        if (ctx.Deps.SessionStore is not { } store)
        {
            SetNotice("session store unavailable");
            lock (_gate)
            {
                _loadError = "session store unavailable";
                _loading = false;
            }

            return;
        }

        lock (_gate)
        {
            _loading = true;
            _loadError = null;
            _notice = "refreshing…";
        }

        Task<CSharpFunctionalExtensions.Result<IReadOnlyList<Session>>> task = store.ListAsync();
        Continue(
            task,
            result =>
            {
                if (result.IsFailure)
                {
                    lock (_gate)
                    {
                        _loading = false;
                        _loadError = "store listing failed: " + result.Error;
                        _notice = string.Empty;
                    }

                    return;
                }

                IReadOnlyList<Session> sessions = result.Value;
                ImmutableArray<SessionInfo> infos = ToInfos(sessions);
                IReadOnlyList<SessionListRow> fresh = ToRows(ctx, sessions);
                lock (_gate)
                {
                    _state = _state.MergeSessions(fresh);
                    _lastSessions = ctx.State.Chat.Sessions;
                    _sessionsInitialized = true;
                    _loading = false;
                    _loadError = null;
                    _notice = string.Empty;
                }

                if (ctx.Deps.Store is { } uiStore)
                {
                    _ = uiStore.Dispatch(new ChatAppMsg.SyncSessions(infos, ctx.State.Chat.ActiveSessionId));
                }
            },
            _ =>
            {
                lock (_gate)
                {
                    _loading = false;
                    _loadError = "store listing failed";
                    _notice = string.Empty;
                }
            });
    }

    private static async Task<string?> PersistRenameAsync(ISessionStore store, string id, string title)
    {
        var loaded = await store.GetAsync(id).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return loaded.Error;
        }

        var saved = await store.UpdateAsync(loaded.Value with { Title = title }).ConfigureAwait(false);
        return saved.IsFailure ? saved.Error : null;
    }

    private static async Task<string?> PersistDeleteAsync(ISessionStore store, string id)
    {
        var deleted = await store.DeleteAsync(id).ConfigureAwait(false);
        return deleted.IsFailure ? deleted.Error : null;
    }

    /// <summary>Run a synchronous-fast-path continuation and observe faults.</summary>
    private static void Continue<T>(
        Task<T> task,
        Action<T> onSuccess,
        Action<Exception?> onError)
    {
        if (task.IsCompletedSuccessfully)
        {
            onSuccess(task.Result);
            return;
        }

        _ = task.ContinueWith(
            finished =>
            {
                if (finished.IsFaulted || finished.IsCanceled)
                {
                    Exception? exception = finished.Exception;
                    _ = exception;
                    onError(exception);
                }
                else
                {
                    onSuccess(finished.Result);
                }
            },
            TaskScheduler.Default);
    }
}
