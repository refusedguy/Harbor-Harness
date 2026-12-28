using Harbor.Abstractions.Models;
using Harbor.Ui.App.State;
using Microsoft.Extensions.Logging;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Wires the host diagnostics snapshot source to the REPL's UI store:
///     every snapshot is dispatched as <see cref="HarborAppMsg.SyncDiagnostics" />,
///     and the reducer stores it.
/// </summary>
internal sealed class DiagnosticsSync : IDisposable
{
    private readonly HarborUiStore _store;
    private readonly IReplDiagnosticsSource? _source;
    private readonly ILogger _logger;
    private bool _disposed;

    /// <summary>Subscribe to <paramref name="source" /> and seed the store.</summary>
    public DiagnosticsSync(HarborUiStore store, IReplDiagnosticsSource? source, ILogger logger)
    {
        _store = store;
        _logger = logger;

        if (source is null)
        {
            return;
        }

        _source = source;
        source.Changed += OnChanged;
        Push(source.Snapshot);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_source is not null)
        {
            _source.Changed -= OnChanged;
        }
    }

    private void OnChanged(object? sender, ReplDiagnosticsSnapshotEventArgs args) => Push(args.Snapshot);

    private void Push(IReadOnlyList<DiagnosticIssue> snapshot)
    {
        try
        {
            _ = _store.Dispatch(new HarborAppMsg.SyncDiagnostics([.. snapshot]));
        }
        catch (Exception ex)
        {
            DiagnosticsSyncLog.DispatchFailed(_logger, ex);
        }
    }
}

/// <summary>
///     SG9: BCL <c>[LoggerMessage]</c> delegates for <see cref="DiagnosticsSync" />.
///     Templates, levels and operands are 1-to-1 with the former <c>LogX</c> calls.
/// </summary>
internal static partial class DiagnosticsSyncLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Diagnostics: dispatching the snapshot failed")]
    public static partial void DispatchFailed(ILogger logger, Exception ex);
}
