using Harbor.Abstractions.Agents;
using Harbor.Ipc;
using Harbor.Abstractions.Models;
using Harbor.Abstractions.Providers;
using Harbor.Abstractions.Sessions;
using Harbor.Application.Configuration;
using Harbor.App.Cli.Update;
using Harbor.Hosting.Rendering;
using Harbor.Tui.CellForge.Rendering;
using Harbor.Tui.CellForge.Streaming;
using Harbor.Tui.CellForge.Widgets;
using Harbor.Ui.App.Panels;
using Harbor.Ui.App.Palette;
using Harbor.Ui.Framework.Rendering.Widgets;
using Harbor.Registries.Agents;
using Harbor.Registries.Providers;
using Harbor.Ui.App.State;

namespace Harbor.App.Cli.Repl.Commands;

/// <summary>
///     TUI adapter seam for interactive CellForge commands (ADR-088 S1): the
///     renderer-owned palette, screen and overlay capabilities a TUI-only command
///     may use. Renderer-neutral commands live in <c>Harbor.Ui.App.Commands</c>
///     and use <see cref="Harbor.Ui.App.Commands.CommandContext" /> + ports instead.
/// </summary>
internal interface ITuiCommandSurface
{
    IAgent Agent { get; }
    Session SessionModel { get; set; }
    ChatScreenBridge Bridge { get; }
    HarborUiStore Store { get; }
    CommandPaletteController Palette { get; }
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

    /// <summary>Panel registry for the <c>/panels</c> picker (list + toggle).</summary>
    IPanelRegistry? PanelRegistry { get; }

    /// <summary>Images staged by <c>/attach</c> for the next user turn (issue #386).</summary>
    ImageAttachmentStash? Attachments { get; }

    /// <summary>Plugin hot-reload + install listing for the <c>/plugins</c> panel.</summary>
    Harbor.Hosting.PluginReloadService? PluginReload { get; }

    /// <summary>Connection probe for the <c>/providers</c> panel.</summary>
    IProviderHealthCheck? HealthCheck { get; }

    /// <summary>Panel-data role for read-only panel queries such as the <c>/jump</c> worktree column (#857).</summary>
    IHarborPanelDataClient? PanelData { get; }

    /// <summary>Release check/install state behind About and the update indicator.</summary>
    UpdateService Update { get; }

    /// <summary>True when this host owns the provider auth modal.</summary>
    bool HasProviderAuthModal { get; }

    /// <summary>Loads provider statuses and opens the master-detail auth modal.</summary>
    Task OpenProviderAuthAsync(string? providerId, CancellationToken ct);

    /// <summary>True when this host owns the settings window.</summary>
    bool HasSettingsOverlay { get; }

    /// <summary>Opens the settings window (hides any palette first).</summary>
    void OpenSettings();

    /// <summary>Toggles the settings window open or closed.</summary>
    void ToggleSettings();

    /// <summary>True when this host owns the unified model picker.</summary>
    bool HasModelPicker { get; }

    /// <summary>Loads the catalogue and opens the model picker in the global view.</summary>
    Task OpenModelPickerAsync(CancellationToken ct);

    /// <summary>Id of the session currently open in this host.</summary>
    string CurrentSessionId { get; }

    /// <summary>Loads sessions and opens the grouped picker overlay.</summary>
    Task<bool> TryOpenSessionPickerAsync(CancellationToken ct);

    void WakeUp();
    void OpenSlashPalette();
    void ToggleVimMode();
    void ScrollTimelineToEnd();

    /// <summary>Writes <paramref name="text"/> to the terminal clipboard via OSC 52.</summary>
    Task CopyToClipboardAsync(string text, CancellationToken ct);

    /// <summary>Slash <c>/exit</c> path: quit the loop with an exit code.</summary>
    void RequestQuit(int exitCode);

    Task SwitchToSessionAsync(string sessionId, CancellationToken ct);
    Task ExecutePaletteItemAsync(CommandItem item, CancellationToken ct);
    Task ExecuteInfoAsync(string text, CancellationToken ct);
    Task SyncSessionsToStoreAsync(CancellationToken ct);
    Task<int> ResolveContextWindowAsync(string providerId, string modelId, CancellationToken ct);
}
