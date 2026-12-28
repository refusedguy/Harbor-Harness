using Harbor.Abstractions.Models;

using Harbor.Tui.CellForge.Host;

namespace Harbor.Tui.CellForge.Host.Commands;

/// <summary>Host-supplied input for one TUI command invocation.</summary>
internal readonly record struct TuiCommandContext(
    ITuiCommandSurface Host,
    string RawId,
    string? RawInput = null);
