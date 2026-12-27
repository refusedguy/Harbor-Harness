using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Panels;

/// <summary>
///     Panel-data role used by the builtin panel providers: typed queries over
///     <see cref="Harbor.Ipc.IHarborPanelDataClient" /> plus the demand signal
///     for workspace file-tree loading. Local in-process and remote IPC clients
///     implement the same role, so panels never reach for a filesystem or git
///     service directly.
/// </summary>
public interface IPanelDataGateway : Harbor.Ipc.IHarborPanelDataClient
{
    /// <summary>Number of file-tree loads currently in flight (tests/diagnostics).</summary>
    public int InFlightCount { get; }

    /// <summary>
    ///     Ensure a panel-data file-tree load for <paramref name="directory" />
    ///     and <paramref name="panelId" /> is on its way or already settled.
    ///     Returns promptly; safe to call from a render path on every frame.
    /// </summary>
    /// <param name="panelId">The panel id that wants the listing.</param>
    /// <param name="directory">The resolved directory to list, never empty.</param>
    /// <param name="store">Where to publish the result. Null disables the request.</param>
    public void RequestFileTree(string panelId, string directory, HarborUiStore? store);

    /// <summary>Cancel any file-tree load in flight for <paramref name="panelId" />.</summary>
    /// <param name="panelId">The panel id whose load should stop.</param>
    public void CancelPanelLoad(string panelId);
}
