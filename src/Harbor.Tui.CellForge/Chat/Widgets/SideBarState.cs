using System.Collections.Frozen;
using System.Collections.Generic;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Models;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Ui.Framework.State;

namespace Harbor.Tui.CellForge.Widgets;

/// <summary>MCP server connectivity for the sidebar widget.</summary>
public enum McpServerState : byte
{
    Connected = 0,
    Connecting = 1,
    Error = 2,
}

/// <summary>One MCP server row of the sidebar.</summary>
public sealed record McpServerStatus(string Name, McpServerState State);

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

/// <summary>
/// Immutable sidebar snapshot — session info, token counter, model, modified
/// files, LSP/MCP health, and the full session list. The host refreshes the
/// instance; the sidebar itself holds no state (pure paint function).
/// </summary>
public sealed record SideBarState(
    string? SessionTitle = null,
    string? SessionId = null,
    string? Model = null,
    long TokensIn = 0,
    long TokensOut = 0,
    double CostUsd = 0,
    IReadOnlyList<string>? ModifiedFiles = null,
    int LspErrors = 0,
    int LspWarnings = 0,
    IReadOnlyList<McpServerStatus>? McpServers = null,
    SessionId? ActiveSessionId = null,
    IReadOnlyList<SessionInfo>? Sessions = null,
    string? Agent = null,
    int MessageCount = 0,
    int ContextWindow = 0,
    long TokensCacheRead = 0,
    long TokensCacheWrite = 0,
    int TraceErrors = 0,
    int TraceDebug = 0,
    string? Directory = null,
    string? DirectoryDisplay = null,
    long ContextTokens = 0,
    TokenDetailMode TokenDetail = TokenDetailMode.Compact)
{
    /// <summary>Static «nothing to show» snapshot.</summary>
    public static readonly SideBarState Empty = new();

    /// <summary>Current context occupancy percent; never derived from cumulative totals.</summary>
    public int ContextPercent => ContextWindow > 0 ? ContextUsage.PercentUsed(ContextTokens, ContextWindow) : 0;
}

/// <summary>One plugin-contributed sidebar line (title row → value row).</summary>
public sealed record SideBarLine(string Title, string Value);

/// <summary>
/// Named mount point for a sidebar slot (opencode sidebar parity, #1181):
/// <see cref="Content" /> sections flow below the built-in sections (every
/// contributor paints, ordered by <see cref="SideBarSlot.Order" />),
/// <see cref="Footer" /> is single-winner (lowest order wins, registration
/// order breaks ties) pinned to the bottom rows — the same contract as
/// opencode's <c>sidebar_content</c> / <c>sidebar_footer</c> slots.
/// </summary>
public enum SideBarSlotPoint : byte
{
    /// <summary>Flowing section below the built-ins (multi-contributor).</summary>
    Content = 0,

    /// <summary>Pinned bottom block (single winner).</summary>
    Footer = 1,
}

/// <summary>
/// Plugin-extensible sidebar slot (widgets §3.x): a section title plus a
/// pure line provider evaluated per paint. Providers must not allocate
/// heavily — they run every paint frame while the sidebar is visible.
/// <see cref="Point" /> selects the opencode-parity mount point
/// (<c>sidebar_content</c> vs <c>sidebar_footer</c>); <see cref="Order" />
/// sorts contributors (and picks the footer winner). Both default to the
/// pre-#1181 behaviour (flowing content, order 100), so existing call sites
/// — and their goldens — compile and paint unchanged.
/// </summary>
public sealed record SideBarSlot(
    string Title,
    Func<SideBarState, IReadOnlyList<SideBarLine>> Lines,
    SideBarSlotPoint Point = SideBarSlotPoint.Content,
    int Order = 100);
