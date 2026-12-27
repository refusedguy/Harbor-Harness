namespace Harbor.Ipc.Protocol;

/// <summary>
///     IPC protocol version and capability names advertised in the
///     <see cref="DaemonHandshakeInfo" /> on <see cref="ConnectRequest" />.
/// </summary>
public static class HarborProtocol
{
    /// <summary>Current protocol version. Older handshakes without the field decode as 0.</summary>
    public const int CurrentVersion = 1;

    /// <summary>Server pushes the live event stream.</summary>
    public const string EventsStream = "events.stream";

    /// <summary>Server retains a replay ring for reconnect resumption.</summary>
    public const string EventsReplay = "events.replay";

    /// <summary>Server owns tail-anchored message paging.</summary>
    public const string SessionPaging = "sessions.paging";

    /// <summary>Owner-targeted approval/question interaction requests and replies.</summary>
    public const string Interactions = "interactions";

    /// <summary>Session-scoped steering and abort.</summary>
    public const string Steering = "steering";

    /// <summary>Daemon-owned settings and masked provider auth.</summary>
    public const string Settings = "settings";

    /// <summary>Typed panel-data query surface.</summary>
    public const string PanelData = "panel.data";

    /// <summary>Capabilities this build's daemon currently serves.</summary>
    public static string[] SupportedCapabilities { get; } =
    [
        EventsStream,
        EventsReplay,
        SessionPaging,
        Interactions,
        Steering,
        Settings,
        PanelData,
    ];
}
