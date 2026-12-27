// JsonlSessionCache.cs — the JSONL store's parsed-message and paged-tail
// caches (#459, #1740, WP10a).
//
// Owns both bounded dictionaries, their byte accounting and their incremental
// append refresh. The store reads and writes through this owner; a file stat
// identity is still (mtime, length), and a cache entry is still immutable so
// concurrent readers never see a half-published update.

using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace Harbor.Storage.Jsonl;

/// <summary>
///     Bounded cache of parsed session reads and paged tail windows for one
///     <see cref="JsonlSessionStore" />.
/// </summary>
internal sealed class JsonlSessionCache
{
    private readonly JsonlSessionWritePolicy _writes;
    private readonly ConcurrentDictionary<string, SessionCacheEntry> _messageCache = new();
    private readonly ConcurrentDictionary<string, SessionTailCacheEntry> _tailCache = new();
    private readonly object _cacheGate = new();
    private long _messageCacheBytes;
    private long _tailCacheBytes;

    /// <summary>Upper bound on cached session entries in one store instance.</summary>
    internal const int MessageCacheCapacity = 32;

    /// <summary>Upper bound on cached paged tail windows in one store instance.</summary>
    internal const int TailCacheCapacity = 16;

    /// <summary>Default byte cap for retained paged tail windows.</summary>
    internal const long TailCacheByteBudget = 4L * 1024 * 1024;

    /// <summary>
    ///     Default upper bound on the bytes of parsed session files the cache may
    ///     retain across all sessions. The entry cap alone still allowed 32
    ///     multi-megabyte sessions to sit in memory at once.
    /// </summary>
    internal const long MessageCacheByteBudget = 64L * 1024 * 1024;

    /// <summary>Byte-budget override for tests; defaults to <see cref="MessageCacheByteBudget" />.</summary>
    internal long MessageCacheByteLimit { get; set; } = MessageCacheByteBudget;

    /// <summary>Paged tail-window byte-budget override for tests.</summary>
    internal long TailCacheByteLimit { get; set; } = TailCacheByteBudget;

    /// <summary>Number of cached session entries (internal seam for the bounded-cache test).</summary>
    internal int CachedSessionCount => _messageCache.Count;

    /// <summary>Number of cached paged tail windows (internal seam for paging tests).</summary>
    internal int CachedTailSessionCount => _tailCache.Count;

    /// <summary>Bytes charged to the cache (internal seam for the byte-budget test).</summary>
    internal long CachedByteCount
    {
        get
        {
            lock (_cacheGate)
            {
                return _messageCacheBytes;
            }
        }
    }

    /// <summary>Bytes charged to the paged tail-window cache.</summary>
    internal long CachedTailByteCount
    {
        get
        {
            lock (_cacheGate)
            {
                return _tailCacheBytes;
            }
        }
    }

    internal JsonlSessionCache(JsonlSessionWritePolicy writes)
    {
        _writes = writes;
    }

    /// <summary>Look up a cached parsed read without checking freshness.</summary>
    internal bool TryGetMessage(string sessionId, [MaybeNullWhen(false)] out SessionCacheEntry? entry) =>
        _messageCache.TryGetValue(sessionId, out entry);

    /// <summary>
    ///     Return the cached tail window when it still matches the file stat;
    ///     a stale entry is dropped before returning null.
    /// </summary>
    internal SessionTailScanWindow? GetFreshTailWindow(string sessionId, SessionFileStat stat)
    {
        if (_tailCache.TryGetValue(sessionId, out SessionTailCacheEntry? cached) && cached.IsFreshFor(stat))
        {
            return cached.Window;
        }

        if (cached is not null)
        {
            RemoveTailEntry(sessionId);
        }

        return null;
    }

    /// <summary>
    ///     Drop both cache entries for one session (the file changed). The
    ///     parse cache and tail cache always invalidate together on a session
    ///     write.
    /// </summary>
    internal void InvalidateSession(string sessionId)
    {
        lock (_cacheGate)
        {
            if (_messageCache.TryRemove(sessionId, out SessionCacheEntry? removed))
            {
                _messageCacheBytes -= removed.EstimatedBytes;
            }

            if (_tailCache.TryRemove(sessionId, out SessionTailCacheEntry? removedTail))
            {
                _tailCacheBytes -= removedTail.EstimatedBytes;
            }
        }
    }

    /// <summary>Drop only the paged tail-window entry for one session.</summary>
    internal void RemoveTailEntry(string sessionId)
    {
        lock (_cacheGate)
        {
            if (_tailCache.TryRemove(sessionId, out SessionTailCacheEntry? removed))
            {
                _tailCacheBytes -= removed.EstimatedBytes;
            }
        }
    }

    internal void StoreTailEntry(string sessionId, SessionTailCacheEntry entry)
    {
        lock (_cacheGate)
        {
            if (_tailCache.TryRemove(sessionId, out SessionTailCacheEntry? previous))
            {
                _tailCacheBytes -= previous.EstimatedBytes;
            }

            long entryBytes = entry.EstimatedBytes;
            if (entryBytes > TailCacheByteLimit)
            {
                return;
            }

            _tailCache[sessionId] = entry;
            _tailCacheBytes += entryBytes;

            while (_tailCache.Count > TailCacheCapacity
                || _tailCacheBytes > TailCacheByteLimit)
            {
                string? victim = null;
                foreach (var pair in _tailCache)
                {
                    if (!string.Equals(pair.Key, sessionId, StringComparison.Ordinal))
                    {
                        victim = pair.Key;
                        break;
                    }
                }

                if (victim is null) break;
                if (_tailCache.TryRemove(victim, out SessionTailCacheEntry? removed))
                {
                    _tailCacheBytes -= removed.EstimatedBytes;
                }
            }
        }
    }

    internal void StoreMessageEntry(string sessionId, SessionCacheEntry entry)
    {
        lock (_cacheGate)
        {
            if (_messageCache.TryRemove(sessionId, out SessionCacheEntry? previous))
            {
                _messageCacheBytes -= previous.EstimatedBytes;
            }

            long entryBytes = entry.EstimatedBytes;
            if (entryBytes > MessageCacheByteLimit)
            {
                return;
            }

            _messageCache[sessionId] = entry;
            _messageCacheBytes += entryBytes;

            while (_messageCache.Count > MessageCacheCapacity
                || _messageCacheBytes > MessageCacheByteLimit)
            {
                string? victim = null;
                foreach (var pair in _messageCache)
                {
                    if (!string.Equals(pair.Key, sessionId, StringComparison.Ordinal))
                    {
                        victim = pair.Key;
                        break;
                    }
                }

                if (victim is null) break;
                if (_messageCache.TryRemove(victim, out SessionCacheEntry? removed))
                {
                    _messageCacheBytes -= removed.EstimatedBytes;
                }
            }
        }
    }

    /// <summary>
    ///     Refresh the cached file identity after appending a non-message
    ///     record (operation marker) to the log. The surface and log are
    ///     unchanged, so only the stat moves; keeping it fresh lets the next
    ///     message append update the cache instead of dropping it, which would
    ///     make the per-turn stats read re-parse the whole file.
    /// </summary>
    internal bool TryRefreshAfterNonMessageAppend(
        string sessionId,
        string sessionFile,
        SessionCacheEntry cached,
        SessionFileStat preStat,
        int appendedBytes)
    {
        if (!cached.IsFreshFor(preStat)) return false;

        SessionFileStat postStat = SessionFileStat.Read(sessionFile);
        if (postStat.Length != preStat.Length + appendedBytes) return false;

        StoreMessageEntry(sessionId, cached with
        {
            FileLastWriteUtc = postStat.LastWriteUtc,
            FileLength = postStat.Length,
        });
        return true;
    }

    /// <summary>
    ///     Extend a warm cache entry for an appended message. Returns false when
    ///     the cached read cannot prove the new tail (moved file, rewinds,
    ///     unreadable records, ordering) so the caller invalidates instead.
    /// </summary>
    internal bool TryUpdateAfterAppend(
        string sessionId,
        string sessionFile,
        SessionCacheEntry cached,
        SessionFileStat preStat,
        AgentMessage message,
        int appendedBytes)
    {
        if (!cached.IsFreshFor(preStat)) return false;
        if (cached.HasRewinds) return false;
        if (cached.Transcript.Integrity.UnreadableRecordCount != 0
            || cached.Transcript.Integrity.IsTailTruncated)
        {
            return false;
        }

        SessionFileStat postStat = SessionFileStat.Read(sessionFile);
        if (postStat.Length != preStat.Length + appendedBytes) return false;

        AgentMessage stored = _writes.ForWrite(message);
        int existingIndex = -1;
        for (int i = 0; i < cached.Surface.Count; i++)
        {
            if (string.Equals(cached.Surface[i].Id, stored.Id, StringComparison.Ordinal))
            {
                existingIndex = i;
                break;
            }
        }

        ImmutableList<AgentMessage> surface;
        if (existingIndex >= 0)
        {
            if (existingIndex > 0 && cached.Surface[existingIndex - 1].CreatedAt > stored.CreatedAt)
                return false;
            if (existingIndex + 1 < cached.Surface.Count
                && stored.CreatedAt > cached.Surface[existingIndex + 1].CreatedAt)
            {
                return false;
            }

            surface = cached.Surface.SetItem(existingIndex, stored);
        }
        else
        {
            if (cached.Surface.Count > 0
                && cached.Surface[cached.Surface.Count - 1].CreatedAt > stored.CreatedAt)
            {
                return false;
            }

            surface = cached.Surface.Add(stored);
        }

        ImmutableList<SessionLogEntry> log = cached.Log.Add(new SessionLogEntry
        {
            Kind = SessionLogEntryKind.Message,
            Id = stored.Id,
            Position = cached.Log.Count,
            Message = stored,
        });

        SessionTranscript transcript = UpdateTranscriptForAppend(cached.Transcript, surface, stored);
        var updated = new SessionCacheEntry(
            postStat.LastWriteUtc,
            postStat.Length,
            surface,
            transcript,
            log,
            HasRewinds: false);

        StoreMessageEntry(sessionId, updated);

        return true;
    }

    private static SessionTranscript UpdateTranscriptForAppend(
        SessionTranscript existing,
        ImmutableList<AgentMessage> surface,
        AgentMessage appended)
    {
        bool hadUnclosed = existing.Integrity.UnclosedToolCalls.Count > 0;
        bool addsToolCall = appended is AssistantMessage assistant && HasToolCallPart(assistant);
        if (!hadUnclosed && !addsToolCall)
        {
            return new SessionTranscript(surface, existing.Integrity);
        }

        var unclosed = TranscriptInspector.FindUnclosedToolCalls(surface);
        var integrity = new TranscriptIntegrity(
            existing.Integrity.UnreadableRecordCount,
            existing.Integrity.IsTailTruncated,
            unclosed);
        var balanced = TranscriptInspector.CloseUnclosedToolCalls(surface);
        return new SessionTranscript(balanced, integrity);
    }

    private static bool HasToolCallPart(AssistantMessage assistant)
    {
        for (int i = 0; i < assistant.Parts.Count; i++)
        {
            if (assistant.Parts[i] is ToolCallPart) return true;
        }

        return false;
    }
}
