using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Abstractions.Filesystem;
using Harbor.Abstractions.Tools;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.State;
using Ensure = Harbor.Abstractions.Extensions.Ensure;
using Microsoft.Extensions.Logging;

namespace Harbor.Ui.App.Services;

/// <summary>
///     Owns the file-tree listing load: what is in flight, what cancels it, and
///     where the result lands (#667).
/// </summary>
/// <remarks>
/// <para>
///     <b>Why this type exists at all.</b> The listing is state, the walk is I/O,
///     and something has to sit between a view that wants to see a directory and
///     a filesystem that has to be asked. Before #667 that something was a private
///     field in the panel, and because a render-thread cache can only be filled by
///     the render thread, the walk had to run inside a painted frame. This is the
///     part that was actually missing: not a call to move, but the owner of its
///     lifetime.
/// </para>
/// <para>
///     <b>Why the view ASKS, rather than subscribing.</b> The obvious alternative
///     is a service that subscribes to <c>UiStore.Changed</c> and reconciles
///     "every panel with a directory in it" on every dispatch. It was rejected on
///     one concrete ground: a panel that is hidden is never built, so the user may
///     not open the file tree for the whole session, and a subscription would walk
///     the CWD anyway. A demand signal fires when there is a frame to draw and
///     stops when there is not. It is also the only one of the two that stays
///     correct across renderer swaps and per-session stores, where a subscription's
///     lifetime has to be re-established by hand.
/// </para>
/// <para>
///     <b>Why demand is a method rather than a message.</b> A message would need
///     an effect arm, and an effect arm needs a runner that knows about file
///     trees — every host would grow a dependency it otherwise does not have, in
///     exchange for a hop through a union that carries no extra information. The
///     store still owns the RESULT; only the ASK is a direct call, and it is a
///     call that does nothing but start a cancellable task.
/// </para>
/// <para>
///     <b>Single-flight per panel.</b> One in-flight walk per panel id, and a
///     second request for the same directory is a no-op. Holding a per-panel
///     <see cref="CancellationTokenSource" /> rather than one global source is
///     deliberate: navigating the file tree must not cancel an unrelated panel's
///     load, and closing the panel must not either.
/// </para>
/// <para>
///     <b>Thread safety.</b> <see cref="Request" /> is called from the render
///     thread; the walk completes on a thread-pool thread and dispatches from
///     there. The in-flight map is guarded by a lock and every entry is compared
///     by reference before it is acted on, so a superseded walk that finishes
///     late cannot overwrite the walk that replaced it.
/// </para>
/// </remarks>
public sealed class FileTreeLoader : IFileTreeLoader, IDisposable
{
    /// <summary>Hard ceiling on one walk, mirroring the port's own limit.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     How many levels of children the loader fetches for the in-place tree
    ///     (#1487). Only directories the user has expanded are walked. The root
    ///     listing is level 1, so expansion can show two nested levels below it.
    ///     This is also the hard stop for a symlink cycle: a link that points
    ///     back at an ancestor produces a fresh path string at every level, so
    ///     the visited-path guard below cannot see it, but the walk still cannot
    ///     descend past this cap.
    /// </summary>
    public const int MaxTreeDepth = 3;

    /// <summary>
    ///     Maximum descendant nodes walked below the root listing (#1487). The
    ///     root listing itself is never cut by this budget: dropping root entries
    ///     after a wide early directory consumed the budget made a repository look
    ///     almost empty.
    /// </summary>
    public const int MaxTreeNodes = 256;

    private readonly IDirectoryLister _lister;
    private readonly ILogger<FileTreeLoader> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, InFlight> _inFlight = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>One walk in flight, identified so a late finisher can tell it lost the race.</summary>
    private sealed class InFlight(string directory, ImmutableHashSet<string> expanded, CancellationTokenSource cts)
    {
        public string Directory { get; } = directory;

        public ImmutableHashSet<string> Expanded { get; } = expanded;

        public CancellationTokenSource Cts { get; } = cts;
    }

    /// <summary>Construct a loader over the injected directory-listing seam.</summary>
    /// <param name="lister">The Domain port that performs the walk off the render thread.</param>
    /// <param name="logger">Logger for the diagnostic trail of a failed load.</param>
    public FileTreeLoader(IDirectoryLister lister, ILogger<FileTreeLoader> logger)
    {
        Ensure.NotNull(lister);
        _lister = lister;
        _logger = logger;
    }

    /// <summary>How many walks are in flight right now. Diagnostics and tests only.</summary>
    public int InFlightCount
    {
        get
        {
            lock (_gate)
            {
                return _inFlight.Count;
            }
        }
    }

    /// <summary>
    ///     Ask for the listing of <paramref name="directory" /> for
    ///     <paramref name="panelId" />, starting a walk if one is not already on
    ///     its way. Returns immediately either way — this is called from the render
    ///     thread and must never block it.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A request for a directory the store has already settled is a no-op,
    ///         which is what makes calling this once per frame affordable. A request
    ///         for a DIFFERENT directory supersedes whatever is in flight for that
    ///         panel: the old source is cancelled, and the old walk's result is
    ///         discarded rather than painted.
    ///     </para>
    ///     <para>
    ///         <paramref name="store" /> is passed in rather than injected because
    ///         the same loader serves per-session stores; a singleton that captured
    ///         one store would be wrong the moment a session is rebound.
    ///     </para>
    /// </remarks>
    /// <param name="panelId">The panel id that wants the listing.</param>
    /// <param name="directory">The resolved directory to list. Must not be the empty "means CWD" marker.</param>
    /// <param name="store">The store to publish the result into. Null disables the request (degraded hosts).</param>
    public void Request(string panelId, string directory, UiStore<UiState, AppMsg, TuiEffect>? store) =>
        StartRequest(panelId, directory, store);

    /// <inheritdoc />
    public void CancelPanelLoad(string panelId) => StopPanelLoad(panelId);

    /// <summary>
    ///     The body of <see cref="Request" />. Split out so the public member
    ///     carries the contract and this carries the reasoning, which is long
    ///     enough that burying it in the interface implementation would make the
    ///     part that must be right — the lock boundaries — hard to see.
    /// </summary>
    private void StartRequest(string panelId, string directory, UiStore<UiState, AppMsg, TuiEffect>? store)
    {
        if (string.IsNullOrEmpty(panelId) || string.IsNullOrEmpty(directory) || store is null)
        {
            return;
        }

        // Already settled for this exact directory: nothing to do, ever again
        // until something invalidates it. Evaluated BEFORE the gate (#1136
        // slice 2): store.State is a volatile lock-free read (UiStore
        // confinement) and FileTreeFor is a pure function of that immutable
        // snapshot, so taking _gate first would serialize the render thread
        // behind in-flight map churn for a check that needs no shared state
        // at all. The residual race (a settle landing between this read and
        // the map insert) is benign: the walk re-publishes an identical
        // listing, and Publish/Release still arbitrate by reference identity.
        if (store.State.Ui.FileTreeFor(panelId, directory).Status is AsyncStatus.Success or AsyncStatus.Error)
        {
            return;
        }

        ImmutableHashSet<string> expanded = store.State.Ui.PanelExpandedDirs.TryGetValue(
            panelId, out ImmutableHashSet<string>? expandedSet)
            ? expandedSet
            : ImmutableHashSet<string>.Empty;

        CancellationTokenSource? superseded = null;
        InFlight? started = null;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_inFlight.TryGetValue(panelId, out InFlight? existing))
            {
                if (string.Equals(existing.Directory, directory, StringComparison.Ordinal)
                    && existing.Expanded.SetEquals(expanded))
                {
                    return; // same walk, still running
                }

                superseded = existing.Cts;
                started = new InFlight(directory, expanded, new CancellationTokenSource(Timeout));
                _inFlight[panelId] = started;
            }
            else
            {
                started = new InFlight(directory, expanded, new CancellationTokenSource(Timeout));
                _inFlight[panelId] = started;
            }
        }

        // Outside the lock: cancel the loser, publish the intent, then start.
        // A dispatch inside the lock would run arbitrary store subscribers under
        // it, which is how a lock becomes a deadlock.
        Cancel(superseded);

        // Publish "loading" BEFORE the walk so the next frame has something honest
        // to draw, and so a frame that arrives before the walk finishes does not
        // issue a second request for the same directory.
        store.Dispatch(new AppMsg.SetFileTreePending(panelId, directory));

        TaskFireAndForget.Forget(
            LoadAsync(panelId, directory, started, store),
            ex => _logger.LogError(ex, "File-tree load failed for {Dir}", directory));
    }

    /// <summary>
    ///     Cancel whatever walk is in flight for <paramref name="panelId" />, if
    ///     any. Used when a panel closes; the store entry is left alone, because
    ///     the listing is still a true statement about that directory.
    /// </summary>
    private void StopPanelLoad(string panelId)
    {
        CancellationTokenSource? cancelled;
        lock (_gate)
        {
            // Remove rather than only cancel: the slot must be free for a future
            // request, and a walk that is still unwinding must not be able to
            // publish — Publish checks map identity, and it is no longer there.
            if (string.IsNullOrEmpty(panelId) || !_inFlight.Remove(panelId, out InFlight? existing))
            {
                return;
            }

            cancelled = existing.Cts;
        }

        Cancel(cancelled);
    }

    /// <summary>
    ///     Cancel every in-flight walk. Safe to call more than once.
    /// </summary>
    /// <remarks>
    ///     Cancel, not dispose: each walk disposes its own source when it unwinds
    ///     (<see cref="Release" />), and disposing a source out from under a walk
    ///     that is still holding its token is the race this avoids. The map is
    ///     cleared here so no new walk starts and no walk can publish.
    /// </remarks>
    public void Dispose()
    {
        CancellationTokenSource[] cancelled;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            cancelled = _inFlight.Values.Select(static f => f.Cts).ToArray();
            _inFlight.Clear();
        }

        foreach (CancellationTokenSource cts in cancelled)
        {
            Cancel(cts);
        }
    }

    /// <summary>The walk itself. Never touches the render thread's stack.</summary>
    private async Task LoadAsync(string panelId, string directory, InFlight flight, UiStore<UiState, AppMsg, TuiEffect> store)
    {
        try
        {
            Result<TreeResult> result = await LoadTreeAsync(directory, flight.Expanded, flight.Cts.Token)
                .ConfigureAwait(false);

            if (!Publish(panelId, flight))
            {
                return; // superseded or disposed while the walk was running
            }

            if (result.IsSuccess)
            {
                store.Dispatch(new AppMsg.SetFileTreeLoaded(
                    panelId,
                    directory,
                    result.Value.Entries,
                    result.Value.Truncated,
                    result.Value.TotalCount));
                return;
            }

            store.Dispatch(new AppMsg.SetFileTreeFailed(panelId, directory, result.Error));
        }
        catch (OperationCanceledException ex)
        {
            // Superseded, timed out, or the host is shutting down. NOT an error:
            // the newer walk owns the state, and painting a failure for a result
            // nobody is waiting for is a lie the user would have to read. The
            // exception is still passed to the logger (S6667) because a
            // cancellation that is NOT the expected one — a token this loader
            // never owned, say — is worth being able to see in a trace.
            _logger.LogDebug(ex, "File-tree load for {Dir} cancelled", directory);
        }
        catch (Exception ex)
        {
            // The contract says an expected failure is a Result, so anything here
            // is a bug or a genuinely exotic IO error. It is still not allowed to
            // take the renderer down with it, and the panel still needs to be told
            // something.
            _logger.LogError(ex, "File-tree load threw for {Dir}", directory);
            if (Publish(panelId, flight))
            {
                store.Dispatch(new AppMsg.SetFileTreeFailed(panelId, directory, ex.Message));
            }
        }
        finally
        {
            Release(panelId, flight);
        }
    }

    /// <summary>
    ///     Whether <paramref name="flight" /> is still the walk this panel is
    ///     waiting for. Reference identity, deliberately: two walks of the SAME
    ///     directory can overlap (a refresh that raced a re-request), and the
    ///     older one must lose even though the directory matches.
    /// </summary>
    private bool Publish(string panelId, InFlight flight)
    {
        lock (_gate)
        {
            return !_disposed
                && _inFlight.TryGetValue(panelId, out InFlight? current)
                && ReferenceEquals(current, flight);
        }
    }

    private void Release(string panelId, InFlight flight)
    {
        lock (_gate)
        {
            if (_inFlight.TryGetValue(panelId, out InFlight? current) && ReferenceEquals(current, flight))
            {
                _inFlight.Remove(panelId);
            }
        }

        // Every walk disposes its OWN source, whether or not it still owned the
        // map slot when it finished. The earlier shape — dispose only if still
        // ours — leaked the source of every superseded walk, because by the time
        // a superseded walk finishes the slot belongs to its replacement and the
        // branch that would have disposed it is unreachable. Navigating a file
        // tree is the common case, so "common" is where a leak is not affordable.
        flight.Cts.Dispose();
    }

    private static void Cancel(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The walk already finished and released its own source. Losing a
            // cancel race against your own completion is normal, not an error.
        }
    }

    /// <summary>Root listing plus the flags the store's snapshot needs (#1487).</summary>
    private sealed record TreeResult(ImmutableArray<FileTreeEntry> Entries, bool Truncated, int TotalCount);

    /// <summary>Counts nodes across every level so a wide tree cannot exhaust memory (#1487).</summary>
    private sealed class NodeBudget(int max)
    {
        private int _remaining = max;

        public bool Take()
        {
            if (_remaining <= 0)
            {
                return false;
            }

            _remaining--;
            return true;
        }
    }

    /// <summary>
    ///     Fetch the root listing and its bounded subtree, all off the render thread
    ///     (#1487). The recursion goes through the same <see cref="IDirectoryLister" />
    ///     port as the root, so the "no I/O in Build" guarantee of #667 is untouched;
    ///     the walk simply asks the port for a few more directories while it is
    ///     already on a worker. A child that fails is left with empty children —
    ///     a partial tree is still a true statement about what could be read.
    /// </summary>
    private async Task<Result<TreeResult>> LoadTreeAsync(
        string directory,
        ImmutableHashSet<string> expanded,
        CancellationToken cancellationToken)
    {
        // Bind keeps a failed root listing as a failure without an IsFailure guard.
        // Exact repeats of a reported path are skipped (a symlink pointing at an
        // already-seen directory). Depth and node caps cover the case where a link
        // produces a NEW path string at each level. Only expanded directories are
        // walked below the root, so an unexpanded repository stays one directory
        // read and the root listing is never starved by descendant nodes.
        return await (await _lister
            .ListAsync(directory, cancellationToken)
            .ConfigureAwait(false))
            .Bind(async root =>
            {
                var visited = new HashSet<string>(StringComparer.Ordinal) { NormalizePath(directory) };
                var budget = new NodeBudget(MaxTreeNodes);
                ImmutableArray<FileTreeEntry> entries = await BuildLevelAsync(
                    root.Entries,
                    1,
                    visited,
                    budget,
                    expanded,
                    isRoot: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                return Result.Success(new TreeResult(entries, root.Truncated, root.TotalCount));
            })
            .ConfigureAwait(false);
    }

    /// <summary>Build one level, recursing only into expanded directory children while the caps allow.</summary>
    private async Task<ImmutableArray<FileTreeEntry>> BuildLevelAsync(
        IReadOnlyList<DirectoryEntry> listing,
        int depth,
        HashSet<string> visited,
        NodeBudget budget,
        ImmutableHashSet<string> expanded,
        bool isRoot,
        CancellationToken cancellationToken)
    {
        var builder = ImmutableArray.CreateBuilder<FileTreeEntry>(listing.Count);
        foreach (DirectoryEntry entry in listing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isRoot && !budget.Take())
            {
                break;
            }

            // Project the port's vocabulary into the state's. Both sides define
            // their own entry type on purpose — see FileTreeEntry — so the seam
            // can be reshaped without a state migration.
            FileTreeEntry view = FileTreeEntry.From(entry);

            if (entry.IsDirectory
                && depth < MaxTreeDepth
                && expanded.Contains(entry.FullPath)
                && visited.Add(NormalizePath(entry.FullPath)))
            {
                try
                {
                    Result<DirectoryListing> children = await _lister
                        .ListAsync(entry.FullPath, cancellationToken)
                        .ConfigureAwait(false);
                    if (children.IsSuccess)
                    {
                        view = view.WithChildren(await BuildLevelAsync(
                            children.Value.Entries,
                            depth + 1,
                            visited,
                            budget,
                            expanded,
                            isRoot: false,
                            cancellationToken: cancellationToken).ConfigureAwait(false));
                    }
                }
                catch (OperationCanceledException)
                {
                    throw; // superseded or timed out: cancellation is not a failed subtree
                }
                catch (Exception ex)
                {
                    // A broken child subtree must not take down the whole tree.
                    _logger.LogDebug(ex, "File-tree child {Dir} could not be expanded", entry.FullPath);
                }
            }

            builder.Add(view);
        }

        return builder.ToImmutable();
    }

    /// <summary>Normalise a reported path for the cycle guard without touching the filesystem.</summary>
    private static string NormalizePath(string path)
        => path.Replace('\\', '/').TrimEnd('/');
}
