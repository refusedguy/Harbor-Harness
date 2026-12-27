using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Sessions;
using Harbor.Abstractions.Tools;
using Harbor.Ipc;
using Harbor.Ui.App.Overlays;
using Harbor.Ui.App.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Harbor.Ui.App.SessionPicker;

/// <summary>
///     Renderer-neutral sessions picker controller. Lists, loads, renames and
///     deletes sessions through <see cref="IHarborSessionClient" />, projects
///     stored sessions into picker rows, publishes session sync into the shared
///     <see cref="HarborUiStore" /> and owns <see cref="State" />.
/// </summary>
public sealed class SessionPickerController : ISessionPickerActions
{
    private readonly IHarborSessionClient? _client;
    private readonly HarborUiStore _store;
    private readonly Func<string, CancellationToken, Task>? _openSession;
    private readonly Func<CancellationToken, Task<bool>>? _createNewSession;
    private readonly Action<Session>? _sessionRenamed;
    private readonly Action? _changed;
    private readonly Action<SessionPickerEntry>? _pinChanged;
    private readonly Action<IReadOnlyList<Session>>? _sessionsListed;
    private readonly ILogger _logger;

    /// <summary>Creates a picker controller over the session role and shared store.</summary>
    public SessionPickerController(
        IHarborSessionClient? client,
        HarborUiStore store,
        Func<string, CancellationToken, Task>? openSession = null,
        Func<CancellationToken, Task<bool>>? createNewSession = null,
        Action<Session>? sessionRenamed = null,
        Action? changed = null,
        Action<SessionPickerEntry>? pinChanged = null,
        Action<IReadOnlyList<Session>>? sessionsListed = null,
        ILogger? logger = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _client = client;
        _openSession = openSession;
        _createNewSession = createNewSession;
        _sessionRenamed = sessionRenamed;
        _changed = changed;
        _pinChanged = pinChanged;
        _sessionsListed = sessionsListed;
        _logger = logger ?? NullLogger.Instance;
        State = new SessionPickerUiState(this);
    }

    /// <summary>Picker UI state painted by the renderer.</summary>
    public SessionPickerUiState State { get; }

    /// <summary>True when <paramref name="sessionId" /> is pinned.</summary>
    public bool IsPinned(string sessionId) => State.IsPinned(sessionId);

    /// <summary>Flips the pin flag for <paramref name="sessionId" />.</summary>
    public bool TogglePinned(string sessionId) => State.TogglePinned(sessionId);

    /// <summary>Opens the picker in the loading state and lists sessions.</summary>
    public async Task<bool> OpenAsync(CancellationToken ct)
    {
        if (_client is null)
        {
            return false;
        }

        State.ShowLoading();
        NotifyChanged();
        Result<IReadOnlyList<Session>> listed = await _client.ListSessionsAsync(ct).ConfigureAwait(false);
        if (listed.IsFailure)
        {
            State.ShowError(listed.Error);
            NotifyChanged();
            return true;
        }

        PublishSessions(listed.Value);
        State.Show(BuildPickerEntries(listed.Value));
        NotifyChanged();
        return true;
    }

    /// <summary>Shows the picker in the loading state.</summary>
    public void ShowLoading()
    {
        State.ShowLoading();
        NotifyChanged();
    }

    /// <summary>Shows the picker in the error state.</summary>
    public void ShowError(string error)
    {
        State.ShowError(error);
        NotifyChanged();
    }

    /// <summary>Shows or refreshes the picker with supplied entries.</summary>
    public void Show(IReadOnlyList<SessionPickerEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (State.IsOpen && !State.IsLoading && !State.IsError)
        {
            State.UpdateEntries(entries);
        }
        else
        {
            State.Show(entries);
        }

        NotifyChanged();
    }

    /// <summary>Updates entries while the picker is open.</summary>
    public void UpdateEntries(IReadOnlyList<SessionPickerEntry> entries)
    {
        State.UpdateEntries(entries);
        NotifyChanged();
    }

    /// <summary>Sets the transient notice line.</summary>
    public void SetNotice(string notice)
    {
        State.SetNotice(notice);
        NotifyChanged();
    }

    /// <summary>Updates one entry's preview metadata.</summary>
    public void UpdatePreview(string sessionId, int messageCount, string recentPrompt)
    {
        State.UpdateEntryPreview(sessionId, messageCount, recentPrompt);
        NotifyChanged();
    }

    /// <summary>Hides the picker when open.</summary>
    public void Hide()
    {
        if (!State.IsOpen)
        {
            return;
        }

        State.Hide();
        NotifyChanged();
    }

    /// <summary>Persists an inline rename and refreshes the picker entries.</summary>
    public async Task<bool> RenameAsync(string sessionId, string newTitle, CancellationToken ct)
    {
        string title = (newTitle ?? string.Empty).Trim();
        if (title.Length == 0 || title.Length > SessionListSearchModel.MaxTitleLength)
        {
            State.SetNotice($"Title must be 1–{SessionListSearchModel.MaxTitleLength} characters");
            NotifyChanged();
            return false;
        }

        bool active = string.Equals(sessionId, State.ActiveSessionId, StringComparison.Ordinal);
        if (active && State.AgentBusy)
        {
            State.SetNotice("Session is busy — wait for the turn to finish");
            NotifyChanged();
            return false;
        }

        if (_client is null)
        {
            return false;
        }

        Result<Session> loaded = await _client.GetSessionAsync(sessionId, ct).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            State.SetNotice("! " + loaded.Error);
            await RefreshAsync(ct).ConfigureAwait(false);
            return false;
        }

        Session updated = loaded.Value with { Title = title };
        Result saved = await _client.UpdateSessionAsync(updated, ct).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            State.SetNotice("! " + saved.Error);
            await RefreshAsync(ct).ConfigureAwait(false);
            return false;
        }

        if (active)
        {
            _sessionRenamed?.Invoke(updated);
        }

        await RefreshAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Deletes a non-current session after the picker confirm.</summary>
    public async Task<bool> DeleteAsync(SessionPickerEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.IsBusy || (entry.IsActive && entry.IsRunning))
        {
            State.SetNotice("Session is busy — wait for the turn to finish");
            await RefreshAsync(ct).ConfigureAwait(false);
            return false;
        }

        bool active = entry.IsActive
            || string.Equals(entry.SessionId, State.ActiveSessionId, StringComparison.Ordinal);
        if (active)
        {
            State.SetNotice("Cannot delete the current session");
            await RefreshAsync(ct).ConfigureAwait(false);
            return false;
        }

        if (_client is null)
        {
            return false;
        }

        Result deleted = await _client.DeleteSessionAsync(entry.SessionId, ct).ConfigureAwait(false);
        if (deleted.IsFailure)
        {
            State.SetNotice("! " + deleted.Error);
            await RefreshAsync(ct).ConfigureAwait(false);
            return false;
        }

        SessionId id = SessionId.Create(entry.SessionId);
        if (_store.State.Chat.TabStrip.Contains(id))
        {
            _ = _store.Dispatch(new HarborAppMsg.CloseTab(id));
        }

        await RefreshAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Lazy-loads message count and recent prompt for one entry.</summary>
    public async Task LoadPreviewAsync(SessionPickerEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_client is null)
        {
            return;
        }

        Result<IReadOnlyList<AgentMessage>> messages =
            await _client.GetMessagesAsync(entry.SessionId, ct).ConfigureAwait(false);
        if (messages.IsFailure)
        {
            return;
        }

        State.UpdateEntryPreview(
            entry.SessionId,
            messages.Value.Count,
            LastUserPrompt(messages.Value));
        NotifyChanged();
    }

    /// <inheritdoc />
    public void Open(SessionPickerEntry entry)
    {
        if (_openSession is null)
        {
            return;
        }

        Forget(ct => _openSession(entry.SessionId, ct));
    }

    /// <inheritdoc />
    public void Rename(SessionPickerEntry entry, string title) =>
        Forget(ct => RenameAsync(entry.SessionId, title, ct));

    /// <inheritdoc />
    public void Delete(SessionPickerEntry entry) =>
        Forget(ct => DeleteAsync(entry, ct));

    /// <inheritdoc />
    public void New()
    {
        if (_createNewSession is null)
        {
            return;
        }

        Forget(async ct =>
        {
            _ = await _createNewSession(ct).ConfigureAwait(false);
        });
    }

    /// <inheritdoc />
    public void Retry() => Forget(ct => OpenAsync(ct));

    /// <inheritdoc />
    public void Pin(SessionPickerEntry entry)
    {
        State.SetPinned(entry.SessionId, entry.IsPinned);
        NotifyChanged();
        _pinChanged?.Invoke(entry);
    }

    /// <inheritdoc />
    public void PreviewRequested(SessionPickerEntry entry) =>
        Forget(ct => LoadPreviewAsync(entry, ct));

    private void Forget(Func<CancellationToken, Task> operation) =>
        TaskFireAndForget.Forget(operation(CancellationToken.None), OnFault);

    private void OnFault(Exception exception) =>
        _logger.LogWarning(exception, "Session picker action failed");

    private void NotifyChanged() => _changed?.Invoke();

    private async Task RefreshAsync(CancellationToken ct)
    {
        if (_client is null)
        {
            NotifyChanged();
            return;
        }

        Result<IReadOnlyList<Session>> listed = await _client.ListSessionsAsync(ct).ConfigureAwait(false);
        if (listed.IsSuccess)
        {
            PublishSessions(listed.Value);
            if (State.IsOpen)
            {
                State.UpdateEntries(BuildPickerEntries(listed.Value));
            }
        }
        else
        {
            State.SetNotice("! " + listed.Error);
        }

        NotifyChanged();
    }

    private void PublishSessions(IReadOnlyList<Session> sessions)
    {
        _sessionsListed?.Invoke(sessions);
        SessionId? active = string.IsNullOrEmpty(State.ActiveSessionId)
            ? null
            : SessionId.Create(State.ActiveSessionId);
        _ = _store.Dispatch(new HarborAppMsg.SyncSessions(
            sessions
                .Select(s => new SessionInfo(
                    SessionId.Create(s.Id),
                    s.Title,
                    s.CreatedAt,
                    s.UpdatedAt,
                    "active",
                    s.IsSubagent()))
                .ToImmutableArray(),
            active));
    }

    private IReadOnlyList<SessionPickerEntry> BuildPickerEntries(IReadOnlyList<Session> sessions)
    {
        bool running = State.AgentBusy;
        bool awaiting = State.AwaitingApproval;
        TabStripState strip = _store.State.Chat.TabStrip;
        string activeId = State.ActiveSessionId;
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
            bool pinned = State.IsPinned(session.Id);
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
}
