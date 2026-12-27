using Harbor.Abstractions.Agents;
using Harbor.Abstractions.Git;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Configuration;
using Harbor.App.Cli.Update;
using Harbor.Hosting.Rendering;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.Framework.Panels;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Ui.Framework.State;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;

namespace Harbor.App.Cli.Repl.Commands;

// TODO(principles)[DIP, ISP]: narrow further — Screen/Composer/Timeline are
// only needed by NewSession; next step is a dedicated INewSessionHost.
internal interface IReplHost
{
    IAgent Agent { get; }
    Session SessionModel { get; set; }
    ChatScreenBridge Bridge { get; }
    UiStore<UiState, AppMsg, TuiEffect> Store { get; }
    CommandPaletteView Palette { get; }
    StatusViewModel Status { get; }
    ChatScreen Screen { get; }
    SelectionEngine Selection { get; }
    VirtualizedChatTimeline Timeline { get; }
    ComposerController Composer { get; }

    // Typed dependencies (DIP: commands never touch IServiceProvider —
    // the host is composed at the root, lookup happens once here).
    IConfigStore ConfigStore { get; }
    IProviderRegistry ProviderRegistry { get; }
    IAgentRegistry AgentRegistry { get; }
    AuthStore AuthStore { get; }
    ISessionStore? SessionStore { get; }
    IRendererPipeline? RendererPipeline { get; }

    /// <summary>
    ///     Panel registry for the <c>/panels</c> picker (list + toggle). The
    ///     CellForge runner supplies the real builtin+plugin registry; test
    ///     doubles may return null, in which case the command reports explicit
    ///     feedback instead of failing silently.
    /// </summary>
    IPanelRegistry? PanelRegistry { get; }

    /// <summary>
    ///     Images staged by <c>/attach</c> for the next user turn (issue #386).
    ///     Null in test doubles — <c>AttachCommand</c> then reports the feature
    ///     as unavailable instead of failing.
    /// </summary>
    ImageAttachmentStash? Attachments { get; }

    /// <summary>
    ///     Plugin hot-reload + install listing for the <c>/plugins</c> panel.
    ///     Null on hosts without the plugin runtime (HARBOR_MINIMAL) — the
    ///     command falls back to the text line instead of failing.
    /// </summary>
    Harbor.Hosting.PluginReloadService? PluginReload { get; }

    /// <summary>
    ///     Connection probe for the <c>/providers</c> panel (same probe the
    ///     onboarding wizard runs). Null skips the check silently.
    /// </summary>
    IProviderHealthCheck? HealthCheck { get; }

    /// <summary>
    ///     Read-only git facts for the <c>/jump</c> palette's worktree column
    ///     (#857). Null in test doubles and in a host that registered no query
    ///     — the command then lists sessions only, which is the same
    ///     degradation the jump panel documents, and never forks <c>git</c>
    ///     itself (#666).
    /// </summary>
    IGitQuery? Git { get; }

    void WakeUp();
    void OpenSlashPalette();
    void ToggleVimMode();
    void ScrollTimelineToEnd();

    /// <summary>Writes <paramref name="text"/> to the terminal clipboard via
    /// OSC 52 and confirms it with one transient toast (never a feed block).</summary>
    Task CopyToClipboardAsync(string text, CancellationToken ct);

    /// <summary>Slash <c>/exit</c> path: quit the loop with an exit code.</summary>
    void RequestQuit(int exitCode);

    Task SwitchToSessionAsync(string sessionId, CancellationToken ct);
    Task ExecutePaletteItemAsync(CommandItem item, CancellationToken ct);
    Task ExecuteInfoAsync(string text, CancellationToken ct);
    Task SyncSessionsToStoreAsync(CancellationToken ct);
    Task<int> ResolveContextWindowAsync(string providerId, string modelId, CancellationToken ct);
}

/// <summary>Narrow host seam for the About command and update indicator.</summary>
internal interface IUpdateHost
{
    /// <summary>Release check/install state behind About and the update indicator.</summary>
    UpdateService Update { get; }
}
