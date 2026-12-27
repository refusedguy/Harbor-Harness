using System.Collections.Generic;
using Harbor.Abstractions.Models.Identifiers;
using Harbor.Abstractions.Models;
using Harbor.Ui.App.Settings;
using Harbor.Ui.App.State;

namespace Harbor.Ui.App.Shell;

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
