namespace Harbor.Ipc;

/// <summary>
///     Client-facing Harbor API facade. Every UI layer talks to Harbor through
///     this interface and its role contracts:
///     <see cref="IHarborConnection" />, <see cref="IHarborRunClient" />,
///     <see cref="IHarborSessionClient" />, <see cref="IHarborCatalogClient" />,
///     <see cref="IHarborInteractionClient" />,
///     <see cref="IHarborSettingsClient" /> and
///     <see cref="IHarborPanelDataClient" />.
/// </summary>
/// <remarks>
///     <para>
///         <b>Two implementations:</b>
///     </para>
///     <list type="bullet">
///         <item>
///             <c>InProcessHarborClient</c> (in <c>Harbor.Ipc.InProcess</c>) —
///             default. Calls <see cref="Harbor.Abstractions.Agents.IAgent" />,
///             <see cref="Harbor.Abstractions.Sessions.ISessionStore" />, etc.
///             directly. Zero serialization overhead.
///         </item>
///         <item>
///             <c>IpcHarborClient</c> (in <c>Harbor.Ipc.Client</c>) — talks to a
///             remote <c>HarborIpcServer</c> over MessagePack-on-named-pipe
///             (Windows) or MessagePack-on-Unix-domain-socket (Linux/Mac).
///         </item>
///     </list>
///     <para>
///         <b>Streaming events:</b> use <see cref="SubscribeToEventsAsync" /> to
///         receive <see cref="HarborEvent" /> deltas (token streaming, tool
///         execution progress, compaction, interaction requests, errors).
///     </para>
/// </remarks>
public interface IHarborClient :
    IHarborConnection,
    IHarborRunClient,
    IHarborSessionClient,
    IHarborCatalogClient,
    IHarborInteractionClient,
    IHarborSettingsClient,
    IHarborPanelDataClient,
    IAsyncDisposable
{
    /// <summary>
    ///     Subscribe to the live stream of <see cref="HarborEvent" />s. The
    ///     enumerable completes when <paramref name="ct" /> is cancelled or
    ///     the client is disposed.
    /// </summary>
    /// <param name="ct">Cancellation token that ends the subscription.</param>
    /// <param name="sinceSequence">
    ///     Replay envelopes newer than this server sequence before going live
    ///     (the daemon's replay ring). Null = live from now. In-process
    ///     clients always stream live (no history); IPC clients replay from
    ///     the server ring when the gap fits.
    /// </param>
    /// <returns>An async stream of events.</returns>
    public IAsyncEnumerable<HarborEvent> SubscribeToEventsAsync(CancellationToken ct = default, ulong? sinceSequence = null);
}
