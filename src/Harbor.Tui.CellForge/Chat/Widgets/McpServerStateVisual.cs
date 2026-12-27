using System.Collections.Frozen;
using System.Collections.Generic;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.App.Shell;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>
///     What one MCP server row paints — its glyph and colour, owned by the
///     state (State pattern, #1550). <c>PaintMcp</c> used to carry the
///     mapping as an inline switch over <see cref="McpServerState" />:
///     painting behaviour derived from internal state, every pixel pair
///     living as an arm of the paint method — and each new status meaning a
///     fresh edit to the painter. Now each state owns one instance of this
///     record and the painter asks the state for its row. Adding a status is
///     one enum member plus one table entry below, PaintMcp untouched;
///     pixels are identical to the switch it replaced.
/// </summary>
/// <remarks>
///     The three instances are the pixels; the frozen table is the only
///     state → visual declaration, built once — no per-lookup
///     allocation on the paint hot path. An out-of-range byte throws (fail
///     fast) instead of silently painting as some other state; the byte is
///     only ever produced inside this file, so the throw fires on corrupted
///     data only.
/// </remarks>
public sealed record McpServerStateVisual(char Glyph, PackedColor Color)
{
    /// <summary>Established session: filled dot, success colour.</summary>
    public static readonly McpServerStateVisual Connected = new('●', ChatPalette.Success);

    /// <summary>Handshake in flight: half-filled dot, warning colour.</summary>
    public static readonly McpServerStateVisual Connecting = new('◐', ChatPalette.Warning);

    /// <summary>Unreachable or failed: filled dot, error colour.</summary>
    public static readonly McpServerStateVisual Error = new('●', ChatPalette.Error);

    private static readonly FrozenDictionary<McpServerState, McpServerStateVisual> ByState =
        new Dictionary<McpServerState, McpServerStateVisual>(3)
        {
            [McpServerState.Connected] = Connected,
            [McpServerState.Connecting] = Connecting,
            [McpServerState.Error] = Error,
        }.ToFrozenDictionary();

    /// <summary>The visual this state paints with. An undefined byte throws.</summary>
    public static McpServerStateVisual Of(McpServerState state) => ByState[state];
}
