namespace Harbor.Ipc.Protocol;

/// <summary>
///     Small liveness and identity payload returned in the <see cref="OkResponse" />
///     to a <see cref="ConnectRequest" />. Older clients ignore the payload, so
///     adding it does not change the request/response union.
/// </summary>
/// <param name="Pid">Operating-system process id of the serving daemon.</param>
/// <param name="Version">Assembly version string of the serving daemon binary.</param>
/// <param name="StartedUnixMs">Unix epoch milliseconds when the daemon process started, or 0 when unavailable.</param>
public sealed record DaemonHandshakeInfo(int Pid, string Version, long StartedUnixMs);
