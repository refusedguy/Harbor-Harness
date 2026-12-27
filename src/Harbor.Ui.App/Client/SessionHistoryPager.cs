using CSharpFunctionalExtensions;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Sessions;
using Harbor.Ipc;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Tail-anchored history paging state shared by the client host and the
///     renderer session adapter. The pager owns the cursor, the has-earlier
///     flag and the single-flight guard; the caller owns fetching and painting.
/// </summary>
public sealed class SessionHistoryPager
{
    /// <summary>Messages requested per history page (initial tail and scroll-up).</summary>
    public const int DefaultPageSize = 50;

    private readonly Func<string, int, string?, CancellationToken, Task<Result<SessionMessagePage>>> _fetch;
    private readonly Lock _gate = new();
    private string? _sessionId;
    private string? _oldestCursor;
    private bool _hasEarlier;
    private bool _loadingEarlier;

    /// <summary>Construct a pager over a session role.</summary>
    public SessionHistoryPager(IHarborSessionClient client, int pageSize = DefaultPageSize)
        : this(
            (sessionId, limit, beforeMessageId, ct) =>
                client.GetMessagesPageAsync(sessionId, limit, beforeMessageId, ct),
            pageSize)
    {
        ArgumentNullException.ThrowIfNull(client);
    }

    /// <summary>Construct a pager over an arbitrary page fetch delegate.</summary>
    public SessionHistoryPager(
        Func<string, int, string?, CancellationToken, Task<Result<SessionMessagePage>>> fetch,
        int pageSize = DefaultPageSize)
    {
        _fetch = fetch ?? throw new ArgumentNullException(nameof(fetch));
        if (pageSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be positive.");
        }

        PageSize = pageSize;
    }

    /// <summary>Messages requested per page.</summary>
    public int PageSize { get; }

    /// <summary>Session id the current paging state belongs to, or null.</summary>
    public string? SessionId
    {
        get
        {
            lock (_gate)
            {
                return _sessionId;
            }
        }
    }

    /// <summary>Whether another earlier page is available.</summary>
    public bool HasEarlier
    {
        get
        {
            lock (_gate)
            {
                return _hasEarlier;
            }
        }
    }

    /// <summary>Record the tail page loaded for <paramref name="sessionId" />.</summary>
    public void Record(string sessionId, SessionMessagePage page)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionId);
        ArgumentNullException.ThrowIfNull(page);
        lock (_gate)
        {
            _sessionId = sessionId;
            _oldestCursor = page.NextCursor
                ?? (page.Messages.Count > 0 ? page.Messages[0].Id : null);
            _hasEarlier = page.HasEarlier;
            _loadingEarlier = false;
        }
    }

    /// <summary>Drop paging state when a session is hydrated through another path.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _sessionId = null;
            _oldestCursor = null;
            _hasEarlier = false;
            _loadingEarlier = false;
        }
    }

    /// <summary>
    ///     Claim the single-flight slot for loading one earlier page and return
    ///     the cursor to request. False when there is no earlier page, another
    ///     load is in flight, or the active session changed.
    /// </summary>
    public bool TryBeginEarlier(string sessionId, out string beforeMessageId)
    {
        lock (_gate)
        {
            if (!string.Equals(_sessionId, sessionId, StringComparison.Ordinal)
                || !_hasEarlier
                || _loadingEarlier
                || string.IsNullOrEmpty(_oldestCursor))
            {
                beforeMessageId = string.Empty;
                return false;
            }

            _loadingEarlier = true;
            beforeMessageId = _oldestCursor;
            return true;
        }
    }

    /// <summary>Fetch one page through the configured delegate.</summary>
    public Task<Result<SessionMessagePage>> FetchPageAsync(
        string sessionId,
        string? beforeMessageId,
        CancellationToken ct = default) =>
        _fetch(sessionId, PageSize, beforeMessageId, ct);

    /// <summary>Advance the cursor after an earlier page completed.</summary>
    public void CompleteEarlier(string sessionId, SessionMessagePage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        lock (_gate)
        {
            if (!string.Equals(_sessionId, sessionId, StringComparison.Ordinal))
            {
                return;
            }

            _oldestCursor = page.NextCursor
                ?? (page.Messages.Count > 0 ? page.Messages[0].Id : _oldestCursor);
            _hasEarlier = page.HasEarlier;
            _loadingEarlier = false;
        }
    }

    /// <summary>Release the single-flight guard after a failed or abandoned load.</summary>
    public void AbortEarlier(string sessionId)
    {
        lock (_gate)
        {
            if (string.Equals(_sessionId, sessionId, StringComparison.Ordinal))
            {
                _loadingEarlier = false;
            }
        }
    }
}
