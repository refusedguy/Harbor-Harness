using Harbor.Abstractions.Permissions;
using Harbor.Terminal.Abstractions;
using Harbor.Tui.CellForge.Input;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;

namespace Harbor.Tui.CellForge.Host;

/// <summary>
///     Deferred CellForge screen graph (#63): the composition root supplies
///     this as a <c>Func</c> so stdin/screens resolve only when CellForge mode
///     is actually entered — the legacy/ask paths never touch them.
/// </summary>
internal sealed record CellForgeScreens(
    ScreenSession Session,
    ChatScreen Screen,
    ChatScreenBridge Bridge,
    TerminalInputSource Input,
    ITerminalBackend Backend,
    IApprovalCoordinator Coordinator);
