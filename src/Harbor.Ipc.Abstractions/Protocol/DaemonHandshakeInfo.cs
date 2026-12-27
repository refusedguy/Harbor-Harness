namespace Harbor.Ipc.Protocol;

/// <summary>
///     Small liveness, identity, version and capability payload returned in the
///     <see cref="OkResponse" /> to a <see cref="ConnectRequest" />. Older
///     clients ignore the appended fields; older 3-field payloads decode with
///     <see cref="ProtocolVersion" /> 0 and no capabilities.
/// </summary>
/// <param name="Pid">Operating-system process id of the serving daemon.</param>
/// <param name="Version">Assembly version string of the serving daemon binary.</param>
/// <param name="StartedUnixMs">Unix epoch milliseconds when the daemon process started, or 0 when unavailable.</param>
/// <param name="ProtocolVersion">Wire protocol version (<see cref="HarborProtocol.CurrentVersion" /> when omitted).</param>
/// <param name="Capabilities">Capability names advertised by this daemon, or null on older servers.</param>
public sealed record DaemonHandshakeInfo(
    int Pid,
    string Version,
    long StartedUnixMs,
    int ProtocolVersion = HarborProtocol.CurrentVersion,
    string[]? Capabilities = null);
