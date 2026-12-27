// JsonlSessionLocks.cs — the JSONL store's per-session lock registry.
//
// Owns the store's lock strip. The shared acquire/evict helpers in
// Harbor.Storage.Shared operate on this dictionary; keeping the dictionary in
// one owner is what keeps a checkpoint, a message append and a compaction
// record serialized against the same session.

using System.Collections.Concurrent;
using Harbor.Storage.Shared;

namespace Harbor.Storage.Jsonl;

/// <summary>
///     Per-session mutex registry for one <see cref="JsonlSessionStore" />
///     instance. Unrelated sessions never block each other; writes to the same
///     session share this one semaphore.
/// </summary>
internal sealed class JsonlSessionLockRegistry
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    /// <summary>
    ///     Get (creating on first use) the mutex for a session. Observes
    ///     <paramref name="ct" /> before touching the strip (§3.4: an Esc must
    ///     never surface as a store failure).
    /// </summary>
    internal ValueTask<SemaphoreSlim> AcquireAsync(string sessionId, CancellationToken ct) =>
        SessionLockStrip.AcquireAsync(_locks, sessionId, ct);

    /// <summary>Drop a session's mutex on delete.</summary>
    internal void Evict(string sessionId) =>
        SessionLockStrip.Evict(_locks, sessionId);

    /// <summary>Whether a mutex entry currently exists for the session (test seam).</summary>
    internal bool Contains(string sessionId) => _locks.ContainsKey(sessionId);
}
