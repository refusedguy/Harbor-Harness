using Harbor.Ui.App.Settings;

namespace Harbor.Ui.App.Panels;

/// <summary>
///     Static metadata descriptor for a panel provider: stable id, title,
///     default placement and size, and default shortcut. Renderers and row
///     projectors read these from the provider rather than keeping duplicate
///     tables.
/// </summary>
/// <param name="Id">Stable panel id.</param>
/// <param name="Title">Human-readable panel title.</param>
/// <param name="DefaultPlacement">Default dock placement.</param>
/// <param name="DefaultSize">Default rows/columns for that placement.</param>
/// <param name="DefaultShortcut">Default shortcut chord, or empty when none is assigned.</param>
public sealed record PanelMetadata(
    string Id,
    string Title,
    Harbor.Ui.Framework.Panels.TuiPanelPlacement DefaultPlacement,
    int DefaultSize,
    string DefaultShortcut)
{
    /// <summary>Project the metadata descriptor from a registered provider.</summary>
    /// <param name="provider">Panel provider.</param>
    public static PanelMetadata From(IPanelProvider provider)
    {
        Harbor.Abstractions.Extensions.Ensure.NotNull(provider);
        return new PanelMetadata(
            provider.Id,
            provider.Title,
            provider.DefaultPlacement,
            provider.DefaultSize,
            PanelShortcuts.DefaultFor(provider.Id));
    }
}
