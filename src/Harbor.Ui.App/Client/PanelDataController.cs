using Harbor.Ui.Framework.State;
using System.Collections.Immutable;
using CSharpFunctionalExtensions;
using Harbor.Ipc;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Client;

/// <summary>
///     Client-side panel-data controller: one path over
///     <see cref="IHarborPanelDataClient" /> for typed panel documents and the
///     demand-driven file-tree load. Local <c>InProcessHarborClient</c> and
///     remote <c>IpcHarborClient</c>/<c>ReconnectingHarborClient</c> both satisfy
///     the role, so panels get the same data and error shape in both modes.
/// </summary>
public sealed class PanelDataController : IPanelDataGateway, IDisposable
{
    /// <summary>Hard ceiling on one file-tree query, matching the local loader budget.</summary>
    public static readonly TimeSpan FileTreeTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Entry cap passed to the daemon file-tree query.</summary>
    public const int FileTreeLimit = 256;

    private readonly IHarborPanelDataClient _client;
    private readonly IFileTreeLoader? _localFallback;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, InFlight> _inFlight = new(StringComparer.Ordinal);
    private bool _disposed;

    private sealed class InFlight(string directory, CancellationTokenSource cts)
    {
        public string Directory { get; } = directory;

        public CancellationTokenSource Cts { get; } = cts;
    }

    /// <summary>Construct over the panel-data role and an optional workspace-local file-tree fallback.</summary>
    /// <param name="client">The panel-data role facade (local or remote).</param>
    /// <param name="localFallback">
    ///     Workspace-local directory walker used only when the panel-data role
    ///     answers <see cref="HarborClientErrors.Unsupported" /> for
    ///     <see cref="PanelDataKind.FileTree" />. Null on hosts without one.
    /// </param>
    public PanelDataController(IHarborPanelDataClient client, IFileTreeLoader? localFallback = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _localFallback = localFallback;
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public Task<Result<PanelDataResult>> QueryPanelDataAsync(
        PanelDataQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        return _client.QueryPanelDataAsync(query, ct);
    }

    /// <summary>Query a diagnostics snapshot.</summary>
    public Task<Result<DiagnosticsPanelDocument>> GetDiagnosticsAsync(
        int limit = 200,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.Diagnostics, Limit: limit),
            PanelDataKind.Diagnostics,
            static result => PanelDataDocuments.ParseDiagnostics(result.DataJson),
            ct);

    /// <summary>Query a session usage/cost document.</summary>
    public Task<Result<SessionUsageDocument>> GetSessionUsageAsync(
        string sessionId,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.SessionUsage, SessionId: sessionId),
            PanelDataKind.SessionUsage,
            static result => PanelDataDocuments.ParseSessionUsage(result.DataJson),
            ct);

    /// <summary>Query subagent sessions.</summary>
    public Task<Result<SubagentsPanelDocument>> GetSubagentsAsync(
        string? sessionId = null,
        int limit = 100,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.Subagents, SessionId: sessionId, Limit: limit),
            PanelDataKind.Subagents,
            static result => PanelDataDocuments.ParseSubagents(result.DataJson),
            ct);

    /// <summary>Query the daemon logs tail.</summary>
    public Task<Result<LogsTailDocument>> GetLogsTailAsync(
        int limit = 200,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.LogsTail, Limit: limit),
            PanelDataKind.LogsTail,
            static result => PanelDataDocuments.ParseLogsTail(result.DataJson),
            ct);

    /// <summary>Query a workspace file tree.</summary>
    public Task<Result<FileTreeDocument>> GetFileTreeAsync(
        string? path,
        int limit = FileTreeLimit,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.FileTree, Path: path, Limit: limit),
            PanelDataKind.FileTree,
            static result => PanelDataDocuments.ParseFileTree(result.DataJson),
            ct);

    /// <summary>Query one directory listing.</summary>
    public Task<Result<DirectoryListingDocument>> GetDirectoryListingAsync(
        string? path,
        int limit = 200,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.DirectoryListing, Path: path, Limit: limit),
            PanelDataKind.DirectoryListing,
            static result => PanelDataDocuments.ParseDirectoryListing(result.DataJson),
            ct);

    /// <summary>Query git status for a directory or session.</summary>
    public Task<Result<GitStatusDocument>> GetGitStatusAsync(
        string? path,
        string? sessionId = null,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.GitStatus, SessionId: sessionId, Path: path),
            PanelDataKind.GitStatus,
            static result => PanelDataDocuments.ParseGitStatus(result.DataJson),
            ct);

    /// <summary>Query linked worktrees for a directory or session.</summary>
    public Task<Result<WorktreeListDocument>> GetWorktreeListAsync(
        string? path,
        string? sessionId = null,
        int limit = 100,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.WorktreeList, SessionId: sessionId, Path: path, Limit: limit),
            PanelDataKind.WorktreeList,
            static result => PanelDataDocuments.ParseWorktreeList(result.DataJson),
            ct);

    /// <summary>Query turn-change reports.</summary>
    public Task<Result<TurnChangesDocument>> GetTurnChangesAsync(
        string? sessionId = null,
        int limit = 100,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.TurnChanges, SessionId: sessionId, Limit: limit),
            PanelDataKind.TurnChanges,
            static result => PanelDataDocuments.ParseTurnChanges(result.DataJson),
            ct);

    /// <summary>Query skill freshness entries.</summary>
    public Task<Result<SkillFreshnessDocument>> GetSkillFreshnessAsync(
        string? path,
        int limit = 100,
        CancellationToken ct = default) =>
        QueryDocumentAsync(
            new PanelDataQuery(PanelDataKind.SkillFreshnessReport, Path: path, Limit: limit),
            PanelDataKind.SkillFreshnessReport,
            static result => PanelDataDocuments.ParseSkillFreshness(result.DataJson),
            ct);

    /// <inheritdoc />
    public void RequestFileTree(string panelId, string directory, HarborUiStore? store)
    {
        if (string.IsNullOrEmpty(panelId) || string.IsNullOrEmpty(directory) || store is null)
        {
            return;
        }

        if (store.State.Workspace.FileTreeFor(panelId, directory).Status is AsyncStatus.Success or AsyncStatus.Error)
        {
            return;
        }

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
                if (string.Equals(existing.Directory, directory, StringComparison.Ordinal))
                {
                    return;
                }

                superseded = existing.Cts;
                started = new InFlight(directory, new CancellationTokenSource(FileTreeTimeout));
                _inFlight[panelId] = started;
            }
            else
            {
                started = new InFlight(directory, new CancellationTokenSource(FileTreeTimeout));
                _inFlight[panelId] = started;
            }
        }

        Cancel(superseded);
        _ = store.Dispatch(new HarborAppMsg.SetFileTreePending(panelId, directory));
        _ = LoadFileTreeAsync(panelId, directory, started, store);
    }

    /// <inheritdoc />
    public void CancelPanelLoad(string panelId)
    {
        CancellationTokenSource? cancelled = null;
        lock (_gate)
        {
            if (!string.IsNullOrEmpty(panelId) && _inFlight.Remove(panelId, out InFlight? existing))
            {
                cancelled = existing.Cts;
            }
        }

        Cancel(cancelled);
    }

    /// <inheritdoc />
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
            cancelled = [.. _inFlight.Values.Select(static flight => flight.Cts)];
            _inFlight.Clear();
        }

        foreach (CancellationTokenSource cts in cancelled)
        {
            Cancel(cts);
        }
    }

    private async Task LoadFileTreeAsync(
        string panelId,
        string directory,
        InFlight flight,
        HarborUiStore store)
    {
        try
        {
            Result<PanelDataResult> result = await _client
                .QueryPanelDataAsync(
                    new PanelDataQuery(PanelDataKind.FileTree, Path: directory, Limit: FileTreeLimit),
                    flight.Cts.Token)
                .ConfigureAwait(false);
            if (result.IsFailure)
            {
                if (_localFallback is not null
                    && result.Error.Contains(HarborClientErrors.Unsupported, StringComparison.Ordinal))
                {
                    _localFallback.Request(panelId, directory, store);
                    return;
                }

                PublishFailed(panelId, directory, result.Error, flight, store);
                return;
            }

            Result<FileTreeDocument> parsed = PanelDataDocuments.ParseFileTree(result.Value.DataJson);
            if (parsed.IsFailure)
            {
                PublishFailed(panelId, directory, parsed.Error, flight, store);
                return;
            }

            FileTreeDocument document = parsed.Value;
            ImmutableArray<FileTreeEntry> entries = MapEntries(document.Entries);
            int total = document.Truncated ? 0 : entries.Length;
            if (IsCurrent(panelId, flight, store))
            {
                _ = store.Dispatch(new HarborAppMsg.SetFileTreeLoaded(
                    panelId,
                    directory,
                    entries,
                    document.Truncated,
                    total));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            PublishFailed(panelId, directory, ex.Message, flight, store);
        }
        finally
        {
            Release(panelId, flight);
        }
    }

    private void PublishFailed(
        string panelId,
        string directory,
        string error,
        InFlight flight,
        HarborUiStore store)
    {
        if (IsCurrent(panelId, flight, store))
        {
            _ = store.Dispatch(new HarborAppMsg.SetFileTreeFailed(panelId, directory, error));
        }
    }

    private bool IsCurrent(string panelId, InFlight flight, HarborUiStore store)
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
        }
    }

    private static ImmutableArray<FileTreeEntry> MapEntries(FileTreePanelNode[]? nodes)
    {
        if (nodes is null || nodes.Length == 0)
        {
            return ImmutableArray<FileTreeEntry>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<FileTreeEntry>(nodes.Length);
        for (int i = 0; i < nodes.Length; i++)
        {
            FileTreePanelNode node = nodes[i];
            bool isDirectory = string.Equals(node.Type, "directory", StringComparison.OrdinalIgnoreCase);
            ImmutableArray<FileTreeEntry> children = MapEntries(node.Children);
            builder.Add(new FileTreeEntry(
                node.Name ?? string.Empty,
                node.Path ?? string.Empty,
                isDirectory,
                IsHiddenName(node.Name),
                children));
        }

        return builder.ToImmutable();
    }

    private static bool IsHiddenName(string? name) =>
        !string.IsNullOrEmpty(name) && name[0] == '.';

    private async Task<Result<TDocument>> QueryDocumentAsync<TDocument>(
        PanelDataQuery query,
        PanelDataKind expectedKind,
        Func<PanelDataResult, Result<TDocument>> parse,
        CancellationToken ct)
    {
        Result<PanelDataResult> result = await _client.QueryPanelDataAsync(query, ct).ConfigureAwait(false);
        return result.Bind(payload =>
            payload.Kind != expectedKind
                ? Result.Failure<TDocument>(
                    $"panel data kind mismatch: expected {expectedKind}, got {payload.Kind}")
                : parse(payload));
    }
}
